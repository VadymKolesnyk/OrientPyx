using System.Globalization;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Iof;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Default <see cref="IIofExportBuilder"/>. Writes the computed results
/// the protocols show — no judging of its own — in the IOF 3.0 shape the format of each group calls for: a person per
/// runner (individual formats), a patrol per team with every member's own result (rogaine, <c>Leg</c> = 1), a team per
/// relay team with a member per leg. Nothing is compared with a discipline id: only the group's
/// <see cref="IofClassInfo"/> answers. A file of several days writes one <c>Race</c> per day and a <c>raceNumber</c> on
/// every result / start; individual groups then carry the running «по сумі днів» total in <c>OverallResult</c>.
/// </summary>
public sealed partial class IofExportBuilder : IIofExportBuilder
{
    private const string ScoreType = "Score";
    private const string PenaltyType = "Penalty";
    private const string BonusType = "Bonus";
    private const string PointsType = "RankingPoints";

    private static readonly IofClassInfo UnknownClass = new(null, null, CompetitorModel.Individual, false, false);

    private readonly ISummaryProtocolBuilder _summary;
    private readonly ICourseDistanceCalculator _distance;

    public IofExportBuilder(ISummaryProtocolBuilder summary, ICourseDistanceCalculator distance)
    {
        _summary = summary;
        _distance = distance;
    }

    // ---------------------------------------------------------------------------------------------- ResultList

    public IofResultList BuildResultList(IofExportData data, IofExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);

        var multi = data.Days.Count > 1;
        var totals = multi ? RunningTotals(data) : new Dictionary<string, IofOverallResult>();
        var classes = new ClassBag<ResultClass>(name => new ResultClass(name));

        foreach (var day in data.Days)
        {
            if (day.Results is not { } results)
                continue;
            var race = multi ? day.Race.DayNumber : (int?)null;
            // «Заліки»: a team is written in every class it is ranked in.
            foreach (var group in results.Sections.OrderBy(g => g.Order))
            {
                if (!Included(options, group.Name))
                    continue;
                var info = ClassInfo(day, group.Name);
                var cls = classes.Get(group.Name);
                if (ClassCourse(info, group.Name, race) is { } course)
                    cls.Courses.Add(course);

                switch (info.Competitors)
                {
                    case CompetitorModel.TeamWithLegs when options.RelayLegsAsPersons:
                        AddRelayLegs(classes, day, group, info, race, options);
                        break;
                    case CompetitorModel.TeamWithLegs:
                        AddRelay(cls, day, group, info, race, options);
                        break;
                    case CompetitorModel.Team:
                        AddPatrols(cls, day, group, info, race, options);
                        break;
                    default:
                        AddIndividuals(cls, day, group, info, race, options, totals);
                        break;
                }
            }
        }

        var status = data.Days.Count > 0 && data.Days.All(d => d.Race.IsLocked)
            ? IofResultListStatus.Complete
            : IofResultListStatus.Snapshot;
        return new IofResultList(
            Header(options),
            Event(data, options),
            status,
            classes.All
                .Where(c => c.Persons.Count > 0 || c.Teams.Count > 0)
                .Select(c => new IofClassResult(
                    c.Name, c.Courses,
                    c.Persons.Select(p => new IofPersonResult(p.Person, p.Organisation, p.Results)).ToList(),
                    c.Teams))
                .ToList());
    }

    // Individual formats: a person per row — placed first by place, then the rest by name, as in the protocol.
    private static void AddIndividuals(
        ResultClass cls, IofDayExport day, ResultProtocolGroup group, IofClassInfo info, int? race,
        IofExportOptions options, IReadOnlyDictionary<string, IofOverallResult> totals)
    {
        var leader = LeaderTime(group.Rows);
        foreach (var row in OrderedByPlace(group.Rows))
        {
            var runner = day.Runners.GetValueOrDefault(row.ParticipantId);
            var result = PersonResult(options, day, info, group.Name, row, runner, race, leader) with
            {
                Overall = totals.GetValueOrDefault(TotalKey(day.Race.DayId, row.ParticipantId, group.Name))
            };
            cls.AddPerson(row.ParticipantId, Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName, runner, options),
                Organisation(row.ClubName, row.RegionName, options), result);
        }
    }

    // Rogaine: a patrol per team (members on leg 1, each with their own result; the team result in OverallResult);
    // the teamless runners (поза конкурсом) as persons.
    private static void AddPatrols(
        ResultClass cls, IofDayExport day, ResultProtocolGroup group, IofClassInfo info, int? race, IofExportOptions options)
    {
        var teams = group.Rows
            .Where(r => r.TeamId is not null)
            .GroupBy(r => r.TeamId)
            .OrderBy(g => g.Min(r => r.Result.Place) is { } p ? p : int.MaxValue)
            .ThenByDescending(g => g.Max(r => r.Result.Score) ?? 0)
            .ThenBy(g => g.First().Team, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var team in teams)
        {
            var members = team.OrderBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase).ToList();
            var overall = PatrolResult(day, members);
            var memberResults = new List<IofTeamMemberResult>(members.Count);
            for (var i = 0; i < members.Count; i++)
            {
                var row = members[i];
                var runner = day.Runners.GetValueOrDefault(row.ParticipantId);
                var result = PersonResult(options, day, info, group.Name, row, runner, race, leader: null, teamScores: false) with
                {
                    Leg = 1,
                    LegOrder = i + 1,
                    Overall = overall
                };
                memberResults.Add(new IofTeamMemberResult(
                    Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName, runner, options),
                    Organisation(row.ClubName, row.RegionName, options),
                    result));
            }
            cls.Teams.Add(new IofTeamResult(
                members[0].Team, Organisation(members[0].ClubName, members[0].RegionName, options), null, memberResults));
        }

        // A runner of a team format without a team is «поза конкурсом»: an OK run is NotCompeting.
        foreach (var row in group.Rows.Where(r => r.TeamId is null)
                     .OrderBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase))
        {
            var runner = day.Runners.GetValueOrDefault(row.ParticipantId);
            var result = PersonResult(options, day, info, group.Name, row, runner, race, leader: null);
            if (result.Status == IofResultStatus.OK)
                result = result with { Status = IofResultStatus.NotCompeting, Position = null };
            cls.AddPerson(row.ParticipantId, Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName, runner, options),
                Organisation(row.ClubName, row.RegionName, options), result);
        }
    }

    // The patrol's result, stamped on every member: the time of its slowest in-competition member (what the protocol's
    // team row shows), its place, OK when placed — else the worst member status (all «П/К» ⇒ NotCompeting) — and its
    // points.
    private static IofOverallResult PatrolResult(IofDayExport day, IReadOnlyList<ResultProtocolRow> members)
    {
        var lead = members
            .Where(r => r.Result.ResultTime is not null && !r.Result.OutOfCompetition)
            .MaxBy(r => r.Result.ResultTime) ?? members[0];
        var place = members.Select(r => r.Result.Place).Where(p => p is not null).DefaultIfEmpty(null).Min();
        var statuses = members
            .Select(r => IofStatusMap.Of(r.Result.Status, r.Result.OutOfCompetition, r.Result.HasReadout, day.Race.IsLocked))
            .ToList();
        var status = place is not null ? IofResultStatus.OK
            : statuses.All(s => s == IofResultStatus.NotCompeting) ? IofResultStatus.NotCompeting
            : statuses.MaxBy(IofStatusMap.Severity);

        var r = lead.Result;
        var scores = new List<IofScore>();
        if (r.Score is { } score)
            scores.Add(new IofScore(ScoreType, score));
        if (r.ScorePenalty is > 0 and { } penalty)
            scores.Add(new IofScore(PenaltyType, penalty));
        if (r.Bonus is { } bonus && bonus != 0)
            scores.Add(new IofScore(BonusType, bonus));
        return new IofOverallResult(
            r.ResultTime is { } t ? IofClock.Seconds(t) : null,
            null,
            status == IofResultStatus.OK ? place : null,
            status,
            scores);
    }

    // Relay: a team per relay team (standing order), a member per leg with a runner — the leg's own start, finish, time,
    // status, course and splits, its place / gap on the leg (and among its course when the legs run named courses), and
    // in OverallResult the cumulative time and the team status (the team's place and gap on its last run leg); the
    // group's runners on no team as persons.
    private static void AddRelay(
        ResultClass cls, IofDayExport day, ResultProtocolGroup group, IofClassInfo info, int? race, IofExportOptions options)
    {
        var teams = group.RelayTeams ?? [];
        var ranks = LegRanks(teams, info.HasLegCourses);
        var standings = StandingsAfterLegs(teams, day.Race.IsLocked);
        var best = teams
            .Where(t => t.Result is { Place: not null, Time: not null, OutOfCompetition: false })
            .Select(t => t.Result!.Time)
            .DefaultIfEmpty(null)
            .Min();

        foreach (var team in TeamOrder.Sort(teams, t => t.Result, t => t.Number))
        {
            var runs = team.Legs.Where(l => l.Runner is not null).OrderBy(l => l.Leg).ToList();
            if (runs.Count == 0)
                continue;
            var tr = team.Result;
            var teamStatus = tr is null
                ? IofStatusMap.OpenTeam(runs.Any(l => l.Runner!.Result.HasReadout), day.Race.IsLocked)
                : tr.Status == FinishStatus.None
                    ? IofStatusMap.OpenTeam(runs.Any(l => l.Runner!.Result.HasReadout), day.Race.IsLocked)
                    : IofStatusMap.Of(tr.Status, tr.OutOfCompetition, hasReadout: true, day.Race.IsLocked);
            var lastLeg = runs[^1].Leg;

            var members = new List<IofTeamMemberResult>(runs.Count);
            foreach (var leg in runs)
            {
                var row = leg.Runner!;
                var runner = day.Runners.GetValueOrDefault(row.ParticipantId);
                // The team after this leg (MeOS writes the same): its running total, status and standing; on the team's
                // last leg the team's own result. LiveResults shows a relay runner by this, not by their own leg.
                var total = row.Result.Leg?.Cumulative is { } c ? IofClock.Seconds(c) : (int?)null;
                var teamOk = teamStatus == IofResultStatus.OK;
                var standing = standings.GetValueOrDefault(row.ParticipantId);
                var overall = leg.Leg == lastLeg || standing is null
                    ? new IofOverallResult(
                        total,
                        teamOk && tr is { Place: not null, Time: { } tt } && best is { } b ? IofClock.Seconds(tt) - IofClock.Seconds(b) : null,
                        teamOk ? tr?.Place : null,
                        teamStatus,
                        [])
                    : new IofOverallResult(total, standing.TimeBehindSeconds, standing.Position, standing.Status, []);

                members.Add(new IofTeamMemberResult(
                    Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName, runner, options),
                    Organisation(row.ClubName, row.RegionName, options),
                    LegResult(options, day, group, info, row, runner, race) with
                    {
                        Leg = leg.Leg,
                        LegRanks = ranks.GetValueOrDefault(row.ParticipantId) ?? [],
                        Overall = overall
                    }));
            }

            cls.Teams.Add(new IofTeamResult(
                team.Name.Trim(),
                Organisation(team.ClubName, team.RegionName, options),
                team.Number?.ToString(CultureInfo.InvariantCulture),
                members));
        }

        AddTeamless(cls, day, group, info, race, options);
    }

    // «Етапи естафети — окремими учасниками» (RouteGadget reads only PersonResult): every leg is a class of its own,
    // «<група> — етап N», with each team's runner of that leg as a person — the leg's place and gap among the leg, its
    // splits from the leg start and its course. A leg of a team «поза конкурсом» run OK is NotCompeting. The runners on no
    // team stay in the group's class.
    private static void AddRelayLegs(
        ClassBag<ResultClass> classes, IofDayExport day, ResultProtocolGroup group, IofClassInfo info, int? race,
        IofExportOptions options)
    {
        var teams = group.RelayTeams ?? [];
        var ranks = LegRanks(teams, byCourse: false);
        var legs = teams.SelectMany(t => t.Legs.Where(l => l.Runner is not null).Select(l => (Team: t, l.Leg, Row: l.Runner!)))
            .ToList();
        foreach (var byLeg in legs.GroupBy(l => l.Leg).OrderBy(g => g.Key))
        {
            var cls = classes.Get(
                $"{group.Name.Trim()} — {options.LegLabel.Trim()} {byLeg.Key.ToString(CultureInfo.InvariantCulture)}".Trim());
            if (ClassCourse(info, group.Name, race) is { } course)
                cls.Courses.Add(course);

            foreach (var (team, _, row) in byLeg
                         .OrderBy(l => ranks.GetValueOrDefault(l.Row.ParticipantId)?.FirstOrDefault()?.Position ?? int.MaxValue)
                         .ThenBy(l => l.Row.FullName, StringComparer.CurrentCultureIgnoreCase))
            {
                var runner = day.Runners.GetValueOrDefault(row.ParticipantId);
                var rank = ranks.GetValueOrDefault(row.ParticipantId)?.FirstOrDefault();
                var result = LegResult(options, day, group, info, row, runner, race);
                result = result.Status == IofResultStatus.OK && team.Result is { OutOfCompetition: true }
                    ? result with { Status = IofResultStatus.NotCompeting }
                    : result with { Position = rank?.Position, TimeBehindSeconds = rank?.TimeBehindSeconds };
                cls.AddPerson(row.ParticipantId, Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName, runner, options),
                    Organisation(row.ClubName, row.RegionName, options), result);
            }
        }

        AddTeamless(classes.Get(group.Name), day, group, info, race, options);
    }

    // One relay leg as run: the leg's start, finish, time, status, points, course, splits (from the leg start) and chip.
    private static IofRaceResult LegResult(
        IofExportOptions options, IofDayExport day, ResultProtocolGroup group, IofClassInfo info, ResultProtocolRow row, IofRunnerData? runner, int? race)
    {
        var r = row.Result;
        var lr = r.Leg;
        var status = IofStatusMap.Of(lr?.Status ?? r.Status, outOfCompetition: false, r.HasReadout, day.Race.IsLocked);
        var (start, finish) = IofClock.Stamps(day.Race, lr?.Start, lr?.Finish ?? r.FinishTime);
        var legTime = lr?.AdjustedTime ?? lr?.LegTime;
        int? time = status == IofResultStatus.OK && legTime is { } lt ? IofClock.Seconds(lt)
            : lr?.Start is { } ls && (lr.Finish ?? r.FinishTime) is { } lf ? IofClock.Seconds(lf - ls)
            : null;
        return new IofRaceResult
        {
            RaceNumber = race,
            Bib = Blank(row.Number),
            Start = start,
            Finish = finish,
            TimeSeconds = time,
            Status = status,
            Scores = Points(r),
            Course = RunnerCourse(runner, group.Name),
            Splits = IofSplitList.From(runner?.Splits, info.UsesScore),
            Chip = Chip(runner),
            Extensions = ResultExtensions(day, r, lr?.LegTime, lr?.AdjustedTime, options)
        };
    }

    // A relay runner on no team (or on no leg) is judged alone and never placed: an OK run is NotCompeting.
    private static void AddTeamless(
        ResultClass cls, IofDayExport day, ResultProtocolGroup group, IofClassInfo info, int? race, IofExportOptions options)
    {
        foreach (var row in group.Rows.Where(r => r.Result.Team is null)
                     .OrderBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase))
        {
            var runner = day.Runners.GetValueOrDefault(row.ParticipantId);
            var result = PersonResult(options, day, info, group.Name, row, runner, race, leader: null);
            if (result.Status == IofResultStatus.OK)
                result = result with { Status = IofResultStatus.NotCompeting, Position = null };
            cls.AddPerson(row.ParticipantId, Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName, runner, options),
                Organisation(row.ClubName, row.RegionName, options), result);
        }
    }

    // Every relay runner's place and gap on their leg (IOF «Leg»: all the teams' runners of that leg number) and — with
    // byCourse, when the legs run named courses — among the runners of the same course on any leg («Course»; a «своя на
    // кожен етап» course is its leg's own). Only OK legs of teams in competition are ranked, by the counted leg time
    // (AdjustedTime, else LegTime) in full precision; equal times share a place, the next place is skipped. The gap is
    // the difference of the whole seconds, as everywhere in the file. Keyed by participant.
    internal static Dictionary<Guid, IReadOnlyList<IofLegRank>> LegRanks(IReadOnlyList<RelayProtocolTeam> teams, bool byCourse)
    {
        var runs = new List<(Guid Runner, int Leg, TimeSpan Time, string? Course)>();
        foreach (var team in teams)
        {
            if (team.Result is { OutOfCompetition: true })
                continue;
            foreach (var leg in team.Legs)
            {
                if (leg.Runner is not { } row || row.Result.Leg is not { Status: FinishStatus.Ok } lr
                    || (lr.AdjustedTime ?? lr.LegTime) is not { } time)
                    continue;
                var course = lr.CourseCode?.Trim() is { Length: > 0 } code
                    ? lr.CoursePerLeg ? $"{lr.Leg.ToString(CultureInfo.InvariantCulture)}|{TextKey.Of(code)}" : TextKey.Of(code)
                    : null;
                runs.Add((row.ParticipantId, leg.Leg, time, course));
            }
        }

        var ranks = new Dictionary<Guid, List<IofLegRank>>();
        void Rank(IEnumerable<(Guid Runner, int Leg, TimeSpan Time, string? Course)> set, IofLegRankType type)
        {
            var list = set.ToList();
            if (list.Count == 0)
                return;
            var bestSeconds = IofClock.Seconds(list.Min(r => r.Time));
            foreach (var run in list)
            {
                var place = 1 + list.Count(o => o.Time < run.Time);
                if (!ranks.TryGetValue(run.Runner, out var own))
                    ranks[run.Runner] = own = [];
                own.Add(new IofLegRank(type, place, IofClock.Seconds(run.Time) - bestSeconds));
            }
        }

        foreach (var byLeg in runs.GroupBy(r => r.Leg))
            Rank(byLeg, IofLegRankType.Leg);
        if (byCourse)
            foreach (var byCourseCode in runs.Where(r => r.Course is not null).GroupBy(r => r.Course!))
                Rank(byCourseCode, IofLegRankType.Course);
        return ranks.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<IofLegRank>)kv.Value);
    }

    /// <summary>A relay team's standing after one of its legs: its status through that leg and, when OK, its place and
    /// gap (whole seconds).</summary>
    internal sealed record LegStanding(IofResultStatus Status, int? Position, int? TimeBehindSeconds);

    // Every relay runner's team after their leg, keyed by participant: the status through that leg (the first leg not OK —
    // a leg before it with no runner counts as not started — else OK, NotCompeting for a team «поза конкурсом») and, among
    // the teams in competition OK through the same leg, the place by the running total in full precision (equal totals
    // share a place) and the gap of the whole seconds.
    internal static Dictionary<Guid, LegStanding> StandingsAfterLegs(IReadOnlyList<RelayProtocolTeam> teams, bool dayLocked)
    {
        var after = new List<(Guid Runner, int Leg, IofResultStatus Status, TimeSpan? Total)>();
        foreach (var team in teams)
        {
            var status = IofResultStatus.OK;
            var next = 1;
            foreach (var leg in team.Legs.Where(l => l.Runner is not null).OrderBy(l => l.Leg))
            {
                var r = leg.Runner!.Result;
                if (leg.Leg != next && status == IofResultStatus.OK)
                    status = IofResultStatus.DidNotStart;
                next = leg.Leg + 1;
                if (status == IofResultStatus.OK)
                    status = IofStatusMap.Of(r.Leg?.Status ?? r.Status, outOfCompetition: false, r.HasReadout, dayLocked);
                var shown = status == IofResultStatus.OK && team.Result is { OutOfCompetition: true }
                    ? IofResultStatus.NotCompeting
                    : status;
                after.Add((leg.Runner.ParticipantId, leg.Leg, shown, r.Leg?.Cumulative));
            }
        }

        var standings = new Dictionary<Guid, LegStanding>();
        foreach (var byLeg in after.GroupBy(a => a.Leg))
        {
            var ranked = byLeg.Where(a => a.Status == IofResultStatus.OK && a.Total is not null).ToList();
            var bestSeconds = ranked.Count > 0 ? IofClock.Seconds(ranked.Min(a => a.Total!.Value)) : 0;
            foreach (var a in byLeg)
                standings[a.Runner] = a.Status == IofResultStatus.OK && a.Total is { } total
                    ? new LegStanding(a.Status, 1 + ranked.Count(o => o.Total!.Value < total), IofClock.Seconds(total) - bestSeconds)
                    : new LegStanding(a.Status, null, null);
        }
        return standings;
    }

    // One runner's own race result (individual, patrol member, relay runner off a team).
    private static IofRaceResult PersonResult(
        IofExportOptions options, IofDayExport day, IofClassInfo info, string groupName, ResultProtocolRow row, IofRunnerData? runner,
        int? race, TimeSpan? leader, bool teamScores = true)
    {
        var r = row.Result;
        var status = IofStatusMap.Of(r.Status, r.OutOfCompetition, r.HasReadout, day.Race.IsLocked);

        DateTimeOffset? start;
        DateTimeOffset? finish;
        if (r.HasReadout)
            (start, finish) = IofClock.Stamps(day.Race, runner?.ResolvedStart, r.FinishTime);
        else
        {
            start = runner?.AssignedStart is { } assigned ? IofClock.OnDay(day.Race, assigned) : null;
            finish = null;
        }

        int? time = r.Status == FinishStatus.Ok && r.RankingTime is { } rt ? IofClock.Seconds(rt)
            : runner?.ResolvedStart is { } rs && r.FinishTime is { } ft ? IofClock.Seconds(ft - rs)
            : null;
        var ok = status == IofResultStatus.OK;
        int? behind = ok && !info.UsesScore && r.Place is not null && r.RankingTime is { } own && leader is { } lead
            ? IofClock.Seconds(own) - IofClock.Seconds(lead)
            : null;

        var scores = new List<IofScore>();
        if (info.UsesScore && teamScores)
        {
            if (r.Score is { } score)
                scores.Add(new IofScore(ScoreType, score));
            if (r.ScorePenalty is > 0 and { } penalty)
                scores.Add(new IofScore(PenaltyType, penalty));
            if (r.Bonus is { } bonus && bonus != 0)
                scores.Add(new IofScore(BonusType, bonus));
        }
        scores.AddRange(Points(r));

        return new IofRaceResult
        {
            RaceNumber = race,
            Bib = Blank(row.Number),
            Start = start,
            Finish = finish,
            TimeSeconds = time,
            TimeBehindSeconds = behind,
            Position = ok ? r.Place : null,
            Status = status,
            Scores = scores,
            Course = RunnerCourse(runner, groupName),
            Splits = IofSplitList.From(runner?.Splits, info.UsesScore),
            Chip = Chip(runner),
            Extensions = ResultExtensions(day, r, r.ResultTime, r.AdjustedTime, options)
        };
    }

    // «Очки» of the points rule, in any group.
    private static IReadOnlyList<IofScore> Points(ParticipantDayResult r) =>
        r.Points is { } points ? [new IofScore(PointsType, points)] : [];

    // The «по сумі днів» total after each day of a multi-day file (plan §3.10), for the individual groups: the
    // «Підсумковий протокол» settings unchanged, but only the counted days up to that one; a day the summary does not
    // count gets none; a priority day still to come falls back to the first counted day. Keyed by TotalKey.
    private Dictionary<string, IofOverallResult> RunningTotals(IofExportData data)
    {
        var totals = new Dictionary<string, IofOverallResult>(StringComparer.Ordinal);
        if (data.Summary is not { } summary)
            return totals;
        var settings = data.SummarySettings ?? new SummaryProtocolSettings();

        var numberOf = summary.Days.ToDictionary(d => d.Id, d => d.Number);
        var counted = settings.Days.Count > 0
            ? settings.Days.Where(d => d.Counted).Select(d => d.DayId).ToHashSet()
            : summary.Days.Select(d => d.Id).ToHashSet();
        var byPoints = settings.Mode == SummaryMode.ByPoints;

        foreach (var day in data.Days)
        {
            if (!counted.Contains(day.Race.DayId))
                continue;
            var upTo = day.Race.DayNumber;
            var cut = Clone(settings);
            cut.Days = (settings.Days.Count > 0
                    ? settings.Days.Select(d => (d.DayId, d.DayNumber))
                    : summary.Days.OrderBy(d => d.Number).Select(d => (DayId: d.Id, DayNumber: d.Number)))
                .Select(d => new SummaryDaySetting
                {
                    DayId = d.DayId,
                    DayNumber = d.DayNumber,
                    Counted = counted.Contains(d.DayId) && numberOf.TryGetValue(d.DayId, out var n) && n <= upTo
                })
                .ToList();
            if (cut.PriorityDayId is { } priority && numberOf.TryGetValue(priority, out var pn) && pn > upTo)
                cut.PriorityDayId = null;

            foreach (var group in _summary.RankGroups(summary, cut))
            {
                var leader = group.Entries.Where(e => e.Place is not null).Select(e => (TimeSpan?)e.TotalTime)
                    .DefaultIfEmpty(null).Min();
                foreach (var entry in group.Entries)
                {
                    if (entry.Place is not { } place)
                        continue;
                    totals[TotalKey(day.Race.DayId, entry.Member.ParticipantId, group.GroupName)] = byPoints
                        ? new IofOverallResult(null, null, place, IofResultStatus.OK, [new IofScore(PointsType, entry.TotalPoints)])
                        : new IofOverallResult(
                            IofClock.Seconds(entry.TotalTime),
                            leader is { } l ? IofClock.Seconds(entry.TotalTime) - IofClock.Seconds(l) : null,
                            place, IofResultStatus.OK, []);
                }
            }
        }
        return totals;
    }

    private static string TotalKey(Guid dayId, Guid participantId, string groupName) =>
        $"{dayId:N}|{participantId:N}|{TextKey.Of(groupName)}";

    private static SummaryProtocolSettings Clone(SummaryProtocolSettings settings) =>
        System.Text.Json.JsonSerializer.Deserialize<SummaryProtocolSettings>(
            System.Text.Json.JsonSerializer.Serialize(settings)) ?? new SummaryProtocolSettings();

    // ---------------------------------------------------------------------------------------------- StartList

    public IofStartList BuildStartList(IofExportData data, IofExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);

        var multi = data.Days.Count > 1;
        var classes = new ClassBag<StartClass>(name => new StartClass(name));

        foreach (var day in data.Days)
        {
            if (day.Starts is not { } starts)
                continue;
            var race = multi ? day.Race.DayNumber : (int?)null;
            foreach (var group in starts.Groups.OrderBy(g => g.Order))
            {
                if (!Included(options, group.Name))
                    continue;
                var info = ClassInfo(day, group.Name);
                var cls = classes.Get(group.Name);
                if (ClassCourse(info, group.Name, race) is { } course)
                    cls.Courses.Add(course);

                if (info.Competitors == CompetitorModel.TeamWithLegs && group.RelayTeams is { } relayTeams)
                {
                    foreach (var team in relayTeams.OrderBy(t => TeamNumbers.SortKey(t.Number))
                                 .ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase))
                    {
                        var members = team.Legs.Where(l => l.Runner is not null).OrderBy(l => l.Leg)
                            .Select(l =>
                            {
                                var row = l.Runner!;
                                var runner = day.Runners.GetValueOrDefault(row.ParticipantId);
                                return new IofTeamMemberStart(
                                    Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName, runner, options),
                                    Organisation(row.ClubName, row.RegionName, options),
                                    new IofRaceStart
                                    {
                                        RaceNumber = race,
                                        Leg = l.Leg,
                                        Bib = Blank(row.Number),
                                        // Only leg 1 has a start of its own (drawn, else the mass start); the others
                                        // start at the previous leg's finish.
                                        Start = l.Leg == 1 && team.StartTime is { } st ? IofClock.OnDay(day.Race, st) : null,
                                        Course = RunnerCourse(runner, group.Name),
                                        Chip = ChipOf(row.Chip)
                                    });
                            })
                            .ToList();
                        if (members.Count == 0)
                            continue;
                        cls.Teams.Add(new IofTeamStart(
                            team.Name.Trim(),
                            Organisation(team.ClubName, team.RegionName, options),
                            team.Number?.ToString(CultureInfo.InvariantCulture),
                            members));
                    }
                }
                else if (info.Competitors == CompetitorModel.Team)
                {
                    var teams = group.Rows.Where(r => r.TeamId is not null)
                        .GroupBy(r => r.TeamId)
                        .OrderBy(g => g.Min(r => r.StartTime) ?? TimeSpan.MaxValue)
                        .ThenBy(g => g.First().Team, StringComparer.CurrentCultureIgnoreCase);
                    foreach (var team in teams)
                    {
                        var rows = team.OrderBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase).ToList();
                        var members = rows.Select((row, i) =>
                        {
                            var runner = day.Runners.GetValueOrDefault(row.ParticipantId);
                            return new IofTeamMemberStart(
                                Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName, runner, options),
                                Organisation(row.ClubName, row.RegionName, options),
                                StartOf(day, row, runner, race, group.Name) with { Leg = 1, LegOrder = i + 1 });
                        }).ToList();
                        cls.Teams.Add(new IofTeamStart(
                            rows[0].Team, Organisation(rows[0].ClubName, rows[0].RegionName, options), null, members));
                    }
                }

                // Persons: everyone of an individual group; the runners off a team / patrol otherwise.
                var persons = info.Competitors switch
                {
                    CompetitorModel.Team => group.Rows.Where(r => r.TeamId is null),
                    _ => group.Rows
                };
                foreach (var row in persons
                             .OrderBy(r => r.StartTime ?? TimeSpan.MaxValue)
                             .ThenBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase))
                {
                    var runner = day.Runners.GetValueOrDefault(row.ParticipantId);
                    cls.AddPerson(row.ParticipantId, Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName, runner, options),
                        Organisation(row.ClubName, row.RegionName, options),
                        StartOf(day, row, runner, race, group.Name));
                }
            }
        }

        return new IofStartList(
            Header(options),
            Event(data, options),
            classes.All
                .Where(c => c.Persons.Count > 0 || c.Teams.Count > 0)
                .Select(c => new IofClassStart(
                    c.Name, c.Courses,
                    c.Persons.Select(p => new IofPersonStart(p.Person, p.Organisation, p.Results)).ToList(),
                    c.Teams))
                .ToList());
    }

    private static IofRaceStart StartOf(IofDayExport day, StartProtocolRow row, IofRunnerData? runner, int? race, string groupName) =>
        new()
        {
            RaceNumber = race,
            Bib = Blank(row.Number),
            Start = row.StartTime is { } st ? IofClock.OnDay(day.Race, st) : null,
            Course = RunnerCourse(runner, groupName),
            Chip = ChipOf(row.Chip)
        };

    // ---------------------------------------------------------------------------------------------- shared

    // <Event>: the name, the date (first … last day of a multi-day file), the organiser and the races.
    private static IofEvent Event(IofExportData data, IofExportOptions options)
    {
        var days = data.Days;
        var first = days.Count > 0 ? days[0].Race.Date : DateOnly.FromDateTime(DateTime.Today);
        var multi = days.Count > 1;
        return new IofEvent(
            options.EventName.Trim(),
            first,
            multi ? days[^1].Race.Date : null,
            data.Event.Organiser.Trim(),
            multi
                ? days.Select(d => new IofRace(
                        d.Race.DayNumber,
                        $"{options.DayLabel} {d.Race.DayNumber.ToString(CultureInfo.InvariantCulture)}".Trim(),
                        d.Race.Date))
                    .ToList()
                : []);
    }

    // The class course: the group's name, length and control count, when anything is known — none for a relay whose
    // legs run named courses (each member carries their own).
    private static IofSimpleCourse? ClassCourse(IofClassInfo info, string groupName, int? race)
    {
        if (info.HasLegCourses || (info.DistanceKm is null && info.ControlCount is null && info.ClimbMeters is null))
            return null;
        return new IofSimpleCourse(
            race,
            groupName.Trim(),
            null,
            info.DistanceKm is { } km ? (int)Math.Round(km * 1000m, MidpointRounding.AwayFromZero) : null,
            info.ControlCount,
            info.ClimbMeters);
    }

    // A runner's own course (scatter variant, relay leg course): the name and family the course file gave, else the
    // «група_код» / «група» the course import reads back into the same group and code.
    private static IofSimpleCourse? RunnerCourse(IofRunnerData? runner, string groupName)
    {
        if (runner?.Course is not { } course || course.Code.Trim().Length == 0)
            return null;
        var group = groupName.Trim();
        return new IofSimpleCourse(
            null,
            Blank(course.SourceName) ?? $"{group}_{course.Code.Trim()}",
            Blank(course.SourceFamily) ?? group,
            null,
            course.ControlCount);
    }

    private static IofPerson Person(
        string fullName, DateTimeOffset? birthDate, string club, string region, IofRunnerData? runner, IofExportOptions options)
    {
        var (family, given) = IofNames.Split(fullName);
        return new IofPerson(
            family,
            given,
            options.IncludeBirthDates && birthDate is { } bd ? DateOnly.FromDateTime(bd.Date) : null,
            Blank(runner?.FsouCode),
            runner?.Sex)
        {
            Extensions = PersonExtensions(club, region, runner, options)
        };
    }

    // The runner's single organisation: club or region per the option, the other one when that is blank.
    private static IofOrganisation? Organisation(string club, string region, IofExportOptions options)
    {
        var c = (club ?? string.Empty).Trim();
        var r = (region ?? string.Empty).Trim();
        if (options.Organisation == IofOrganisationSource.Region)
            return r.Length > 0 ? Organisation(r, IofOrganisationType.NationalRegion)
                : c.Length > 0 ? Organisation(c, IofOrganisationType.Club)
                : null;
        return c.Length > 0 ? Organisation(c, IofOrganisationType.Club)
            : r.Length > 0 ? Organisation(r, IofOrganisationType.NationalRegion)
            : null;
    }

    // With the id MeOS needs to import the club and the name again as ShortName, the field LiveResults shows.
    private static IofOrganisation Organisation(string name, IofOrganisationType type) =>
        new(name, type, IofOrganisationIds.Of(type, name), name);

    private static IofClassInfo ClassInfo(IofDayExport day, string groupName) =>
        day.Classes.TryGetValue(groupName, out var info) ? info
        : day.Classes.FirstOrDefault(kv => TextKey.Same(kv.Key, groupName)).Value ?? UnknownClass;

    private static bool Included(IofExportOptions options, string groupName) =>
        options.Groups is null || options.Groups.Any(g => TextKey.Same(g, groupName));

    private static IEnumerable<ResultProtocolRow> OrderedByPlace(IEnumerable<ResultProtocolRow> rows) =>
        rows.OrderBy(r => r.Result.Place is { } p ? p : int.MaxValue)
            .ThenBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase);

    // The best ranking time among the placed runners — the «Відставання» reference of the protocol.
    private static TimeSpan? LeaderTime(IReadOnlyList<ResultProtocolRow> rows) =>
        rows.Where(r => r.Result.Place is not null && r.Result.RankingTime is not null)
            .Select(r => r.Result.RankingTime)
            .DefaultIfEmpty(null)
            .Min();

    private static string? Chip(IofRunnerData? runner) => ChipOf(runner?.Chip);

    private static string? ChipOf(string? chip) =>
        Blank(chip) is { } c && c != "0" ? c : null;

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // ---------------------------------------------------------------------------------------------- class bags

    // Classes by name in first-seen order (TextKey), so a group met again on a later day extends the same class.
    private sealed class ClassBag<T>(Func<string, T> create) where T : class
    {
        private readonly Dictionary<string, T> _byKey = new(StringComparer.Ordinal);
        private readonly List<T> _all = [];

        public IReadOnlyList<T> All => _all;

        public T Get(string name)
        {
            var key = TextKey.Of(name);
            if (!_byKey.TryGetValue(key, out var item))
            {
                item = create(name.Trim());
                _byKey[key] = item;
                _all.Add(item);
            }
            return item;
        }
    }

    // A person of a class with their results / starts, one per race, in first-seen order.
    private sealed class PersonEntry<TRace>(IofPerson person, IofOrganisation? organisation)
    {
        public IofPerson Person { get; } = person;
        public IofOrganisation? Organisation { get; } = organisation;
        public List<TRace> Results { get; } = [];
    }

    private abstract class ClassEntry<TRace, TTeam>(string name)
    {
        private readonly Dictionary<Guid, PersonEntry<TRace>> _byParticipant = [];

        public string Name { get; } = name;
        public List<IofSimpleCourse> Courses { get; } = [];
        public List<PersonEntry<TRace>> Persons { get; } = [];
        public List<TTeam> Teams { get; } = [];

        public void AddPerson(Guid participantId, IofPerson person, IofOrganisation? organisation, TRace race)
        {
            if (participantId == Guid.Empty || !_byParticipant.TryGetValue(participantId, out var entry))
            {
                entry = new PersonEntry<TRace>(person, organisation);
                if (participantId != Guid.Empty)
                    _byParticipant[participantId] = entry;
                Persons.Add(entry);
            }
            entry.Results.Add(race);
        }
    }

    private sealed class ResultClass(string name) : ClassEntry<IofRaceResult, IofTeamResult>(name);

    private sealed class StartClass(string name) : ClassEntry<IofRaceStart, IofTeamStart>(name);
}
