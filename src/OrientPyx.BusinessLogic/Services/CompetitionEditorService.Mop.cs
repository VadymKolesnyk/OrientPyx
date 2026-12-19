using System.Globalization;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.BusinessLogic.Services.Iof;
using OrientPyx.BusinessLogic.Services.Mop;
using static OrientPyx.BusinessLogic.Services.Results.CourseCodes;

namespace OrientPyx.BusinessLogic.Services;

// MOP 2.0 (live results to liveresultat / OResults): the raw data of one day from one snapshot — the IOF day read (the
// protocol's rows, places, relay teams, splits and resolved starts) plus the Guids and affiliations MOP keys by.
public sealed partial class CompetitionEditorService
{
    public async Task<MopCompetitionSettings> GetMopCompetitionSettingsAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return new MopCompetitionSettings();

        var json = await _eventStore.GetMopJsonAsync(FolderPath, cancellationToken);
        if (string.IsNullOrWhiteSpace(json))
            return new MopCompetitionSettings();
        try
        {
            return (System.Text.Json.JsonSerializer.Deserialize<MopCompetitionSettings>(json) ?? new MopCompetitionSettings())
                .Normalized();
        }
        catch (System.Text.Json.JsonException)
        {
            return new MopCompetitionSettings(); // a broken row reads as "never set"
        }
    }

    public Task SaveMopCompetitionSettingsAsync(MopCompetitionSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (CurrentEvent is null)
            return Task.CompletedTask;

        var json = System.Text.Json.JsonSerializer.Serialize(settings.Normalized());
        return _eventStore.SaveMopJsonAsync(FolderPath, json, cancellationToken);
    }

    public async Task<MopExportData> GetMopExportDataAsync(
        Guid dayId, bool previousDays = false, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is not { } competition)
            return MopExportData.Empty;

        var folder = FolderPath;
        var snapshot = await _eventStore.GetDaySnapshotAsync(folder, dayId, cancellationToken);
        if (snapshot.Days.FirstOrDefault(d => d.Id == dayId) is not { } day)
            return MopExportData.Empty;

        var export = await ReadIofDayAsync(folder, snapshot, day, IofListKind.ResultList, cancellationToken);
        var previous = previousDays && day.Number > 1
            ? await MopPreviousDaysAsync(day, snapshot.Days, cancellationToken)
            : new Dictionary<Guid, MopInputData>();
        var participants = snapshot.Participants.ToDictionary(p => p.Id);
        var teamEntities = snapshot.RelayTeams.ToDictionary(t => t.Id);
        var groups = snapshot.Groups.ToDictionary(g => g.Id);
        var inputs = BuildDaySplitInputs(snapshot.ControlPoints);

        // A class's «ord» is its place in the day's order (1, 2, …): a receiver sorts by it, so two equal ones never
        // leave the order to chance.
        var classes = new List<MopClassData>();
        foreach (var s in snapshot.GroupDaySettings.OrderBy(s => s.Order))
        {
            if (!groups.TryGetValue(s.GroupId, out var group))
                continue;
            var strategy = _strategies.For(s.DisciplineOverride ?? day.DefaultDiscipline);
            classes.Add(new MopClassData(
                s.GroupId, group.Name, classes.Count + 1, s.DistanceKm, MopLegControls(snapshot, s, strategy, inputs))
            {
                Relay = strategy.Competitors == CompetitorModel.TeamWithLegs,
            });
        }

        var runners = new List<MopRunnerData>();
        var teams = new List<MopTeamData>();
        foreach (var group in export.Results?.Groups ?? [])
        {
            MopRunnerData Runner(ResultProtocolRow row, bool outOfCompetition, MopInputData? input) =>
                MopRunner(row, group, participants.GetValueOrDefault(row.ParticipantId),
                    export.Runners.GetValueOrDefault(row.ParticipantId), outOfCompetition, input);

            switch (group.Competitors)
            {
                case CompetitorModel.TeamWithLegs:
                    // A relay runner's place is on their leg (the IOF export's «Leg» rank), as MeOS places one.
                    var legRanks = IofExportBuilder.LegRanks(group.RelayTeams ?? [], byCourse: false);
                    foreach (var team in group.RelayTeams ?? [])
                    {
                        foreach (var row in team.Legs.Select(l => l.Runner).OfType<ResultProtocolRow>())
                            runners.Add(MopRelayRunner(row, group, participants.GetValueOrDefault(row.ParticipantId),
                                export.Runners.GetValueOrDefault(row.ParticipantId), team.Result,
                                legRanks.GetValueOrDefault(row.ParticipantId)?.FirstOrDefault(r => r.Type == IofLegRankType.Leg)?.Position));
                        teams.Add(MopTeam(team, group.GroupId, teamEntities.GetValueOrDefault(team.Id)));
                    }
                    // A runner on no team (or no leg) is judged alone and never placed.
                    foreach (var row in group.Rows.Where(r => r.Result.Team is null))
                        runners.Add(Runner(row, outOfCompetition: true, null));
                    break;
                case CompetitorModel.Team:
                    // Rogaine: every member with their own result; a member of no team is «поза конкурсом».
                    foreach (var row in group.Rows)
                        runners.Add(Runner(row, Unplaced(row.Result) || row.Team.Length == 0, null));
                    break;
                default:
                    foreach (var row in group.Rows)
                        runners.Add(Runner(row, Unplaced(row.Result), previous.GetValueOrDefault(row.ParticipantId)));
                    break;
            }
        }

        var info = snapshot.Info;
        var name = (info?.Name ?? string.Empty).Trim();
        return new MopExportData(
            new MopEventData(
                name.Length > 0 ? name : competition.Name.Trim(),
                (info?.Organisation ?? string.Empty).Trim(),
                IofRaceOf(day, info).Date,
                day.Number,
                snapshot.Days.Count,
                day.IsLocked),
            snapshot.ControlPoints.Select(c => c.Code).ToList(),
            snapshot.Participants.Select(p => p.Id).ToList(),
            snapshot.Groups.Select(g => g.Id).ToList(),
            snapshot.Clubs.ToDictionary(c => c.Id, c => c.Name),
            snapshot.Regions.ToDictionary(r => r.Id, r => r.Name),
            classes,
            runners,
            teams);
    }

    // A result that takes no place: «поза конкурсом», or withheld by a discipline rule (a plugin's «unranked»). MOP has one
    // code for both — 15, «out of competition» — which a receiver ranks after every placed runner, as our protocol does.
    private static bool Unplaced(ParticipantDayResult result) => result.OutOfCompetition || result.UnrankedReason is not null;

    private static bool Unplaced(TeamDayResult? team) => team is not null && (team.OutOfCompetition || team.UnrankedReason is not null);

    // A runner with their own result: the resolved start after a read-out, else the assigned one; the counted time of an
    // OK run, else finish − start.
    private static MopRunnerData MopRunner(
        ResultProtocolRow row, ResultProtocolGroup group, Participant? participant, IofRunnerData? runner,
        bool outOfCompetition, MopInputData? input)
    {
        var r = row.Result;
        var start = r.HasReadout && runner?.ResolvedStart is { } resolved ? resolved.TimeOfDay : runner?.AssignedStart;
        TimeSpan? time = r.Status == FinishStatus.Ok && r.RankingTime is { } t ? t
            : runner?.ResolvedStart is { } rs && r.FinishTime is { } f ? f - rs
            : null;
        var course = MopCourse(runner?.Splits, group.UsesScore);
        return new MopRunnerData(
            row.ParticipantId, row.FullName, group.GroupId, participant?.ClubId, participant?.RegionId, row.Number,
            runner?.Chip ?? string.Empty, r.Status, outOfCompetition, r.HasReadout, start, time, MopSplits(course), input)
        {
            Place = outOfCompetition ? null : r.Place,
            Score = group.UsesScore ? r.Score : null,
            TimeDecimals = r.TimeDecimals,
            Finish = r.FinishTime?.TimeOfDay,
            ExternalId = runner?.FsouCode.Trim() ?? string.Empty,
            Course = course,
        };
    }

    // A relay runner on their leg: the leg's start, status and counted time (else finish − leg start), and in
    // <input> the team's time and status before the leg. A leg of a team «поза конкурсом» run OK has no place.
    private static MopRunnerData MopRelayRunner(
        ResultProtocolRow row, ResultProtocolGroup group, Participant? participant, IofRunnerData? runner, TeamDayResult? team,
        int? legPlace)
    {
        var r = row.Result;
        var leg = r.Leg;
        var status = leg?.Status ?? r.Status;
        var legTime = leg?.AdjustedTime ?? leg?.LegTime;
        TimeSpan? time = status == FinishStatus.Ok && legTime is { } t ? t
            : leg?.Start is { } s && (leg.Finish ?? r.FinishTime) is { } f ? f - s
            : null;
        var course = MopCourse(runner?.Splits, group.UsesScore);
        return new MopRunnerData(
            row.ParticipantId, row.FullName, group.GroupId, participant?.ClubId, participant?.RegionId, row.Number,
            runner?.Chip ?? string.Empty, status, Unplaced(team), r.HasReadout, leg?.Start?.TimeOfDay, time,
            MopSplits(course), MopRelayInput(team, leg?.Leg))
        {
            Place = legPlace,
            Finish = (leg?.Finish ?? r.FinishTime)?.TimeOfDay,
            ExternalId = runner?.FsouCode.Trim() ?? string.Empty,
            Course = course,
        };
    }

    // The team before leg N (MeOS's input of a relay leg): the cumulative time after leg N−1 and the status of legs
    // 1…N−1 — OK when all are OK, the worst when one failed, else unknown (a leg still out). None for leg 1.
    private static MopInputData? MopRelayInput(TeamDayResult? team, int? leg)
    {
        if (team is null || leg is not > 1)
            return null;
        var before = team.Legs.Where(l => l.Leg < leg).ToList();
        var failed = before.Where(l => l.Status is not (FinishStatus.Ok or FinishStatus.None))
            .Select(l => MopBuilder.StatusOf(l.Status, outOfCompetition: false, hasReadout: true, dayLocked: false))
            .ToList();
        var status = failed.Count > 0 ? failed.Aggregate(MopBuilder.Worse)
            : before.All(l => l.Status == FinishStatus.Ok) ? MopStatus.OK
            : MopStatus.Unknown;
        return new MopInputData(before.FirstOrDefault(l => l.Leg == leg - 1)?.Cumulative ?? TimeSpan.Zero, status);
    }

    private static MopTeamData MopTeam(RelayProtocolTeam team, Guid groupId, RelayTeam? entity)
    {
        var result = team.Result;
        return new MopTeamData(
            team.Id,
            team.Name,
            groupId,
            entity?.ClubId,
            entity?.RegionId,
            team.Number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            result?.Status ?? FinishStatus.None,
            result is not null ? Unplaced(result) : entity?.OutOfCompetition ?? false,
            team.Legs.Any(l => l.Runner?.Result.HasReadout == true),
            result?.Legs.FirstOrDefault(l => l.Leg == 1)?.Start?.TimeOfDay,
            result?.Time,
            team.Legs.Select(l => l.Runner?.ParticipantId).ToList())
        {
            Place = result?.Place,
            TimeDecimals = result?.TimeDecimals ?? 0,
        };
    }

    // The course as run, from the splits view the discipline built (the IOF split list, extra punches left out): each
    // control with how many times the course visited it before, so a repeated visit gets MeOS's repeated id, and its
    // time from the start (null = missed).
    private static List<MopCourseSplit> MopCourse(SplitsView? splits, bool usesScore)
    {
        var result = new List<MopCourseSplit>();
        var visits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (code, elapsed, status) in IofSplitList.Timed(splits, usesScore))
        {
            if (status == IofSplitStatus.Additional)
                continue;
            var repeat = visits.GetValueOrDefault(code);
            visits[code] = repeat + 1;
            result.Add(new MopCourseSplit(
                code, repeat, status == IofSplitStatus.OK && elapsed is { } e && e > TimeSpan.Zero ? e : null));
        }
        return result;
    }

    // The course controls taken (MOP's radio times).
    private static List<MopSplitData> MopSplits(IEnumerable<MopCourseSplit> course) =>
        course.Where(c => c.Elapsed is not null).Select(c => new MopSplitData(c.Code, c.Repeat, c.Elapsed!.Value)).ToList();

    // A group's running controls per leg (MOP's class «radio»): the group's course (a scatter group's first variant
    // when it keeps no course of its own); a relay leg's own course — «своя на кожен етап» the first course of the leg,
    // a course by number the course of the first number on that leg — else the group's.
    private static IReadOnlyList<IReadOnlyList<string>> MopLegControls(
        EventDaySnapshot snapshot, GroupDaySettings settings, IDisciplineStrategy strategy, DaySplitInputs inputs)
    {
        var variants = snapshot.CourseVariants.Where(v => v.GroupId == settings.GroupId).OrderBy(v => v.Order).ToList();
        var own = string.IsNullOrWhiteSpace(settings.CourseOrder) ? variants.FirstOrDefault()?.CourseOrder : settings.CourseOrder;
        List<string> Controls(string? order) => CourseControls(order, inputs.StartFinishCodes, inputs.DisabledCodes);
        if (strategy.Competitors != CompetitorModel.TeamWithLegs)
            return [Controls(own)];

        var legs = new List<IReadOnlyList<string>>();
        for (var leg = 1; leg <= Math.Max(1, settings.LegCount ?? 1); leg++)
        {
            var order = settings.CourseAssignmentMode switch
            {
                RelayCourseMode.Group => null,
                RelayCourseMode.PerLeg => variants.FirstOrDefault(v => v.Leg == leg)?.CourseOrder,
                _ => snapshot.LegCourseAssignments
                    .Where(a => a.Leg == leg && a.GroupId == settings.GroupId)
                    .OrderBy(a => a.TeamNumber)
                    .Select(a => variants.FirstOrDefault(v => TextKey.Same(v.Code, a.CourseKey))?.CourseOrder)
                    .FirstOrDefault(o => o is not null)
            };
            legs.Add(Controls(order ?? own));
        }
        return legs;
    }

    // «Попередні дні»: per participant, the sum of the earlier days' counted times (the days «Підсумковий протокол»
    // counts — every day when it has no settings — whatever its mode: MOP carries no points) and the worst status of
    // those days; a day without a result is DNS.
    private async Task<Dictionary<Guid, MopInputData>> MopPreviousDaysAsync(
        EventDay day, IReadOnlyList<EventDay> days, CancellationToken cancellationToken)
    {
        var settings = await GetSummaryProtocolSettingsAsync(cancellationToken);
        var counted = settings is { Days.Count: > 0 }
            ? settings.Days.Where(d => d.Counted).Select(d => d.DayId).ToHashSet()
            : null;
        var earlier = days.Where(d => d.Number < day.Number && (counted is null || counted.Contains(d.Id)))
            .OrderBy(d => d.Number).ToList();
        var totals = new Dictionary<Guid, MopInputData>();
        if (earlier.Count == 0)
            return totals;

        var summary = await GetSummaryProtocolDataAsync(cancellationToken);
        foreach (var member in summary.Groups.SelectMany(g => g.Members))
        {
            var time = TimeSpan.Zero;
            var status = MopStatus.OK;
            foreach (var d in earlier)
            {
                var r = member.ResultsByDay.GetValueOrDefault(d.Id);
                if (r is { Status: FinishStatus.Ok, RankingTime: { } t })
                    time += t;
                else
                    status = MopBuilder.Worse(status, r is null
                        ? MopStatus.DidNotStart
                        : MopBuilder.StatusOf(r.Status, outOfCompetition: false, r.HasReadout, dayLocked: true));
            }
            totals.TryAdd(member.ParticipantId, new MopInputData(time, status));
        }
        return totals;
    }
}
