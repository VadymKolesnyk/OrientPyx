using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Disciplines.Plugins;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Results;

/// <summary>
/// Computes every participant's result on one day from an <see cref="EventDaySnapshot"/> (links, read-outs,
/// group settings, control points, scatter variants — one consistent read) plus the app-level
/// <see cref="DayResultsAppData"/>. No database access. The pipeline runs in explicit stages (Р-4):
/// <list type="number">
///   <item>competitors — each link is an individual or a team member, by the group's <see cref="CompetitorModel"/>;</item>
///   <item>evaluate — start (<see cref="IDisciplineStrategy.ResolveStart"/>), finish status, actual time, score;</item>
///   <item>adjust — <see cref="IDisciplineStrategy.AdjustTime"/> on every OK result (Р-6);</item>
///   <item>rank — <see cref="IDisciplineStrategy.Rank"/> per group (Р-8);</item>
///   <item>points («Очки», Р-9) and sports ranks («розряд», Р-7, Додаток 90).</item>
/// </list>
/// Results are keyed by participant-day link id. A chip read more than once on the day resolves to its
/// <b>latest</b> read-out (highest <c>Order</c>).
/// </summary>
internal sealed partial class DayResultsCalculator
{
    private readonly IDisciplineStrategyProvider _strategies;

    public DayResultsCalculator(IDisciplineStrategyProvider strategies) => _strategies = strategies;

    /// <summary>One link after the evaluate stage — what the later stages need about it.</summary>
    private sealed record Evaluated(
        ParticipantDay Link, IDisciplineStrategy Strategy, GroupDaySettings? Settings,
        FinishStatusResult Finish, bool HasReadout, TimeSpan? Elapsed, Dictionary<string, List<DateTimeOffset?>>? PunchedAllowed,
        FinishReadout? Readout = null);

    /// <param name="rankCalcs">When non-null, receives the per-group rank-award derivation built by the ranks
    /// pass — used only by the results protocol to print its explanatory line.</param>
    /// <param name="teamResults">When non-null, receives the day's relay team results keyed by team id (the same
    /// instances the runners' <see cref="ParticipantDayResult.Team"/> point to).</param>
    public Dictionary<Guid, ParticipantDayResult> Compute(
        EventDay day, EventDaySnapshot snapshot, DayResultsAppData app,
        Dictionary<Guid, GroupRankCalculation>? rankCalcs = null,
        Dictionary<Guid, TeamDayResult>? teamResults = null)
    {
        var links = snapshot.Links;
        if (links.Count == 0)
            return [];

        var settingsByGroup = snapshot.GroupDaySettings.ToDictionary(s => s.GroupId);
        var controlPoints = snapshot.ControlPoints;
        var startFinishCodes = CourseCodes.StartFinishCodesOf(controlPoints);
        var disabledCodes = CourseCodes.DisabledCodesOf(controlPoints);
        var dayDefault = day.DefaultDiscipline;
        var variantsByGroup = FinishEvaluator.BuildCourseVariants(
            _strategies, snapshot.CourseVariants, settingsByGroup, dayDefault, startFinishCodes, disabledCodes);

        // Per-control point values — needed only to tally «Бали».
        var pointsByCode = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var cp in controlPoints)
            if (cp.Points is { } pts)
                pointsByCode[cp.Code.Trim()] = pts;

        // Each discipline's effective settings on the day (Р-11), resolved once per discipline.
        var settingsByDiscipline = new Dictionary<DisciplineId, SettingValues>();
        SettingValues SettingsOf(IDisciplineStrategy strategy)
        {
            if (!settingsByDiscipline.TryGetValue(strategy.Id, out var values))
                settingsByDiscipline[strategy.Id] = values =
                    DisciplineSettings.Resolve(strategy, snapshot.DisciplineSettings, day.Id);
            return values;
        }
        var participants = snapshot.Participants;
        var participantById = participants.ToDictionary(p => p.Id);

        // Latest read-out per chip (the "last read-out" rule): highest Order wins on a repeated chip.
        var latestByChip = new Dictionary<string, FinishReadout>(TextKey.Comparer);
        foreach (var r in snapshot.FinishReadouts)
        {
            var key = r.ChipNumber.Trim();
            if (key.Length == 0)
                continue;
            if (!latestByChip.TryGetValue(key, out var cur) || r.Order > cur.Order)
                latestByChip[key] = r;
        }

        var results = new Dictionary<Guid, ParticipantDayResult>(links.Count);
        var teamsById = snapshot.Teams.ToDictionary(t => t.Id);
        var relayLinks = new List<ParticipantDay>();

        // (a) + (b): competitors and evaluation.
        var evaluated = new List<Evaluated>(links.Count);
        foreach (var link in links)
        {
            GroupDaySettings? gs = link.GroupId is { } gid && settingsByGroup.TryGetValue(gid, out var s) ? s : null;
            var strategy = _strategies.For(gs?.DisciplineOverride ?? dayDefault);
            // A relay runner (their team's group runs a relay, Р-22) or a runner of a relay group: evaluated by the
            // relay pass below, legs in order.
            if (RelayTeamOf(link, teamsById, settingsByGroup, dayDefault) is not null
                || strategy.Competitors == CompetitorModel.TeamWithLegs)
            {
                relayLinks.Add(link);
                continue;
            }
            var isTeam = strategy.Competitors == CompetitorModel.Team;

            var chip = link.Chip.Trim();
            if (chip.Length == 0 || !latestByChip.TryGetValue(chip, out var readout))
            {
                // No read-out for this member's chip — but a manual override still shows a status. An "OK"
                // override is meaningless without a result (OK is the all-clear for someone who ran), so it
                // resolves to blank — matching how SetParticipantDayResultStatusAsync normalizes it.
                var noReadOverride = link.ResultStatusOverride == FinishStatus.Ok ? null : link.ResultStatusOverride;
                // No read-out ⇒ nothing to compute, so "auto" resolves to blank (FinishStatus.None).
                results[link.Id] = new ParticipantDayResult(
                    null, null, noReadOverride ?? FinishStatus.None, noReadOverride, FinishStatus.None,
                    null, null, null, HasReadout: false);
                evaluated.Add(new Evaluated(link, strategy, gs, FinishStatusResult.Of(FinishStatus.None),
                    HasReadout: false, Elapsed: null, PunchedAllowed: null));
                continue;
            }

            var evaluation = FinishEvaluator.Evaluate(
                _strategies, readout, link, settingsByGroup, startFinishCodes, disabledCodes, dayDefault, variantsByGroup,
                SettingsOf);
            var (finish, resolvedStart) = evaluation;
            var computed = finish.Status;
            var status = link.ResultStatusOverride ?? computed;

            // Did this runner actually go out on course? A start box, a finish box, or at least one control
            // punch all say yes; only a wholly empty read-out says no. The start/finish marker codes are
            // dropped from the punch list so a chip carrying nothing but those isn't mistaken for a КП.
            var wasOnCourse = readout.StartTime is not null
                || readout.FinishTime is not null
                || CourseCodes.SplitCodes(readout.Punches).Any(c => !startFinishCodes.Contains(c));

            var finishBeforeStart = evaluation.FinishBeforeStart(readout);

            // «Віднятий час на перегонах» are not counted.
            var resultTime = status == FinishStatus.Ok && !finishBeforeStart && resolvedStart is { } rs && readout.FinishTime is { } f
                ? evaluation.Neutral.Apply(f - rs)
                : (TimeSpan?)null;

            Dictionary<string, List<DateTimeOffset?>>? punchedAllowed = null;
            int? score = null;
            int? scoreGross = null, scorePenalty = null;
            if (strategy.UsesControlPointPoints)
            {
                var detail = ScoreDetail(strategy, readout, gs, startFinishCodes, disabledCodes, pointsByCode, resolvedStart);
                // Fold in the judge's points correction («бонус»): the personal score is the computed net
                // plus this member's own bonus. For a teamed runner the team pass replaces this Score with
                // the team net (which folds in the team-min bonus instead).
                score = detail.Net + (link.Bonus ?? 0);
                punchedAllowed = detail.Punched;
                // What the over-time penalty actually took off (a net clamped at 0 still adds up) — for the «Бали»
                // tooltip and the protocol's «10 − 3» formula.
                if (detail.Gross - detail.Net is var penalty and > 0)
                    (scoreGross, scorePenalty) = (detail.Gross, penalty);
            }

            results[link.Id] = new ParticipantDayResult(
                readout.StartTime, readout.FinishTime, status, link.ResultStatusOverride, computed, resultTime, Place: null, score, HasReadout: true)
            {
                // Personal breakdown (the controls this chip scored). For a teamed runner the team pass
                // replaces this with the team's common controls so the tooltip matches the team Бали.
                ScoreBreakdown = punchedAllowed is { } pa ? CourseCodes.ScoreLines(new HashSet<string>(pa.Keys, StringComparer.OrdinalIgnoreCase), pointsByCode) : [],
                ScoreGross = scoreGross,
                ScorePenalty = scorePenalty,
                Bonus = link.Bonus,
                WasOnCourse = wasOnCourse,
                // Personal-discipline поза конкурсом ⇒ marked «П/К», never placed (and left out of the ranking
                // so it doesn't shift the others). Team поза конкурсом is the team pass's job.
                OutOfCompetition = !isTeam && link.OutOfCompetition,
                AdjustedTime = resultTime,
                Missed = finish.Missed,
                Neutral = evaluation.Neutral,
                UnrankedReason = finishBeforeStart && status == FinishStatus.Ok ? ParticipantDayResult.FinishBeforeStartReason : null
            };

            // The elapsed time (finish − start) feeds a team's over-time penalty (max member time) and
            // tie-break (last finisher).
            var elapsed = resolvedStart is { } rs2 && readout.FinishTime is { } f2 ? f2 - rs2 : (TimeSpan?)null;
            evaluated.Add(new Evaluated(link, strategy, gs, finish, HasReadout: true, elapsed, punchedAllowed, readout));
        }

        // (c) Adjust: the discipline may correct an OK result's time (Р-6). Built-ins leave it unchanged, in
        // which case AdjustedTime stays exactly ResultTime. Either way the time keeps its full precision — only the
        // shown text drops the fraction (ShownTime).
        var dayDate = DayDate(day, snapshot.FinishReadouts);
        var groupNames = snapshot.Groups.ToDictionary(g => g.Id, g => g.Name);
        string GroupNameOf(Guid? groupId) =>
            groupId is { } g && groupNames.TryGetValue(g, out var name) ? name : string.Empty;

        // Relay (b)+(c): every team's legs in order, adjusted per leg.
        var views = new ParticipantViews(snapshot);
        var relayInput = new RelayInputs(day, snapshot, settingsByGroup, variantsByGroup, startFinishCodes, disabledCodes,
            latestByChip, SettingsOf, views, dayDate, GroupNameOf);
        var teams = relayLinks.Count > 0 || snapshot.Teams.Count > 0
            ? EvaluateRelay(relayInput, relayLinks, results)
            : [];
        foreach (var e in evaluated)
        {
            var result = results[e.Link.Id];
            if (result.Status != FinishStatus.Ok || result.ResultTime is not { } time)
                continue;

            var row = new ResultRow
            {
                Id = e.Link.Id,
                Participant = views.For(e.Link.ParticipantId),
                Status = result.Status,
                Time = time,
                AdjustedTime = time,
                Score = result.Score,
                OutOfCompetition = result.OutOfCompetition,
                Punches = CourseCodes.SplitCodes(e.Readout?.Punches).Where(c => !startFinishCodes.Contains(c)).ToList(),
                // Р-10: a judge's status override is final — the discipline sees no missed controls to penalise.
                Missed = result.Override is null ? result.Missed : []
            };
            var adjusted = e.Strategy.AdjustTime(new AdjustContext
            {
                Participant = row.Participant,
                Time = time,
                Date = dayDate,
                Group = GroupNameOf(e.Link.GroupId),
                Row = row,
                Settings = SettingsOf(e.Strategy)
            });

            var changed = adjusted != time;
            if (!changed && row.Values.Count == 0 && row.UnrankedReason is null)
                continue;
            results[e.Link.Id] = result with
            {
                AdjustedTime = changed ? adjusted : time,
                Extra = row.Values.Count > 0 ? new Dictionary<string, object?>(row.Values) : result.Extra,
                UnrankedReason = QualifiedReason(e.Strategy, row.UnrankedReason)
            };
        }

        // (d) Rank: per group, by the group's discipline. An individual discipline gets its OK, in-competition
        // results; a team discipline gets every member (the team pass decides who is placed).
        var byGroup = new Dictionary<Guid, (Guid? GroupId, IDisciplineStrategy Strategy, GroupDaySettings? Settings,
            List<RankEntry> Entries, List<TeamMemberEntry> Members)>();
        var participantsByLink = new Dictionary<Guid, ParticipantView>();
        foreach (var e in evaluated)
        {
            var key = e.Link.GroupId ?? Guid.Empty;
            if (!byGroup.TryGetValue(key, out var bucket))
                byGroup[key] = bucket = (e.Link.GroupId, e.Strategy, e.Settings, [], []);
            participantsByLink[e.Link.Id] = views.For(e.Link.ParticipantId);

            var link = e.Link;
            var result = results[link.Id];
            if (e.Strategy.Competitors == CompetitorModel.Team)
            {
                // The runner's team of the day (a rogaine team is a Team like a relay one, without legs).
                var teamId = link.TeamId is { } tid && teamsById.ContainsKey(tid) ? tid : (Guid?)null;
                // A member with no read-out makes their team incomplete — the team earns no place until every
                // IN-COMPETITION member has finished. A поза конкурсом member who never read out does NOT drop
                // the team (the team pass excludes them from the OK check).
                bucket.Members.Add(e.HasReadout
                    ? new TeamMemberEntry(
                        link.Id, link.GroupId, teamId, link.OutOfCompetition,
                        result.Status == FinishStatus.Ok && !result.FinishBeforeStart, e.PunchedAllowed ?? new(StringComparer.OrdinalIgnoreCase), e.Elapsed, e.Settings, link.Bonus)
                    : TeamMemberEntry.Incomplete(link.Id, link.GroupId, teamId, link.OutOfCompetition, link.Bonus));
            }
            // Only OK results are placed; a non-positive result time can't be ranked by time. A поза
            // конкурсом runner is NOT placed and does NOT occupy a position — they are left out of the
            // ranking entirely so the in-competition runners are placed as if they were absent.
            else if (e.HasReadout && result.Status == FinishStatus.Ok && !link.OutOfCompetition
                     && result.UnrankedReason is null)
                bucket.Entries.Add(new RankEntry(link.Id, result.Score is not null, result.Score ?? 0,
                    result.AdjustedTime is { } t && t > TimeSpan.Zero ? t : TimeSpan.MaxValue));
        }

        foreach (var (_, bucket) in byGroup)
            bucket.Strategy.Rank(new GroupRankingContext
            {
                GroupId = bucket.GroupId,
                GroupName = GroupNameOf(bucket.GroupId),
                DisciplineSettings = SettingsOf(bucket.Strategy),
                Participants = participantsByLink,
                Settings = bucket.Settings,
                Entries = bucket.Entries,
                TeamMembers = bucket.Members,
                PointsByCode = pointsByCode,
                Results = results
            });
        var rankings = new CombinedRankings(snapshot, dayDefault, _strategies);
        foreach (var ranking in rankings.All)
        {
            // The same pass over every team of the ranking, on a copy: only the places are taken from it.
            var buckets = ranking.Info.GroupIds.Select(g => byGroup.GetValueOrDefault(g)).Where(b => b.Members is not null).ToList();
            if (buckets.Count == 0)
                continue;
            var members = buckets.SelectMany(b => b.Members).Select(m => m with { GroupId = ranking.Info.Key.Id }).ToList();
            var scratch = members.ToDictionary(m => m.LinkId, m => results[m.LinkId] with { Place = null });
            buckets[0].Strategy.Rank(new GroupRankingContext
            {
                GroupId = ranking.Info.Key.Id,
                GroupName = ranking.Info.Name,
                DisciplineSettings = SettingsOf(buckets[0].Strategy),
                Participants = participantsByLink,
                Settings = buckets[0].Settings,
                TeamMembers = members,
                PointsByCode = pointsByCode,
                Results = scratch
            });
            foreach (var (id, result) in scratch)
                ranking.Places[id] = result.Place;
        }
        rankings.Apply(links, results);
        AssignTimeDecimals(evaluated, results, rankings);
        if (teams.Count > 0)
        {
            foreach (var link in relayLinks)
                participantsByLink[link.Id] = views.For(link.ParticipantId);
            RankRelay(relayInput, teams, results, participantsByLink);
        }

        // (e) Points pass: award «Очки» from each group's effective points rule (its override, else the
        // competition default), keyed off the place/time/score just computed. A rule this catalogue does not know
        // (made by another instance) is taken from the competition's own copy, so every instance scores the same.
        var pointsApp = app with { PointsRules = PointsRuleCopies.WithCopies(app.PointsRules, snapshot.Info?.PointsRulesJson) };
        AwardPoints(links, settingsByGroup, dayDefault, snapshot.Info, pointsApp, results, GroupNameOf, SettingsOf, views.For, rankings);
        AwardRelayPoints(relayInput, pointsApp, teams, results);

        // Ranks pass: award «виконаний розряд» (Додаток 90) per group from its rank level, the course rank
        // (sum of the placed runners' current-rank points) and each result against the leader's; a relay gives only
        // «МСУ» to its first teams.
        AwardRanks(links, settingsByGroup, participantById, dayDefault, dayDate, app, results, rankCalcs, rankings);
        AwardRelayMasters(settingsByGroup, app, teams, results, participantById);

        if (teamResults is not null)
            foreach (var (id, team) in teams)
                teamResults[id] = team;
        return results;
    }

    // A plugin's unranked reason is one of its own string keys; qualify it with the plugin id so the protocol can
    // show it through the plugin's strings («K не визначено», Р-48).
    private static string? QualifiedReason(IDisciplineStrategy strategy, string? reason) =>
        reason is null || strategy.PluginId is not { } pluginId ? reason : PluginStrings.Key(pluginId, reason);

    // A result showing the same second (and score) as a differently placed one in its group gets the tenths that
    // tell them apart (ShownTime). Relay runners are not here — their team carries it (RankRelay).
    private static void AssignTimeDecimals(
        IReadOnlyList<Evaluated> evaluated, Dictionary<Guid, ParticipantDayResult> results, CombinedRankings rankings)
    {
        foreach (var group in evaluated.GroupBy(e => e.Link.GroupId))
        {
            var decimals = ShownTime.Decimals(group.Select(e => (Id: e.Link.Id, Result: results[e.Link.Id])),
                x => x.Id, x => x.Result.Status == FinishStatus.Ok ? x.Result.RankingTime : null,
                x => x.Result.Place, x => x.Result.Score);
            foreach (var (id, d) in decimals)
                results[id] = results[id] with { TimeDecimals = d };
        }
        foreach (var ranking in rankings.All)
        {
            var decimals = ShownTime.Decimals(ranking.Places.Select(p => (Id: p.Key, Place: p.Value, Result: results[p.Key])),
                x => x.Id, x => x.Result.Status == FinishStatus.Ok ? x.Result.RankingTime : null, x => x.Place, x => x.Result.Score);
            foreach (var (id, d) in decimals)
                if (d > results[id].TimeDecimals)
                    results[id] = results[id] with { TimeDecimals = d };
        }
    }

    // Р-46: the day's date, else the date of the earliest finish read-out, else today.
    private static DateOnly DayDate(EventDay day, IReadOnlyList<FinishReadout> readouts)
    {
        if (day.Date is { } date)
            return DateOnly.FromDateTime(date.Date);
        var earliest = readouts.Where(r => r.FinishTime is not null).Select(r => r.FinishTime!.Value).DefaultIfEmpty().Min();
        return earliest != default ? DateOnly.FromDateTime(earliest.Date) : DateOnly.FromDateTime(DateTime.Today);
    }

    /// <summary>
    /// The personal «Бали» for a read-out on a point-scoring day (the scored splits tally over the group's
    /// allowed controls, after the over-time penalty), the points collected before that penalty (<c>Gross</c>), and
    /// the allowed controls the chip punched with the times of every punch, used by the team tally (<see cref="TeamControls"/>).
    /// </summary>
    internal static (int Net, int Gross, Dictionary<string, List<DateTimeOffset?>> Punched) ScoreDetail(
        IDisciplineStrategy strategy,
        FinishReadout readout,
        GroupDaySettings? gs,
        IReadOnlySet<string> startFinishCodes,
        IReadOnlySet<string> disabledCodes,
        IReadOnlyDictionary<string, int> pointsByCode,
        DateTimeOffset? resolvedStart)
    {
        var expected = CourseCodes.CourseControls(gs?.CourseOrder, startFinishCodes, disabledCodes);
        var punches = CourseCodes.DecodePunchTimes(readout.PunchTimes)
            .Where(p => !startFinishCodes.Contains(p.ControlCode.Trim()))
            .ToList();
        var context = new SplitsContext
        {
            ExpectedControls = expected,
            Punches = punches,
            PointsByCode = pointsByCode,
            // The resolved start — the same start the finish evaluation uses — so the over-time penalty
            // measures real elapsed.
            StartTime = resolvedStart,
            FinishTime = readout.FinishTime,
            TimeLimit = gs?.TimeLimitSeconds is { } secs ? TimeSpan.FromSeconds(secs) : null,
            PenaltyPerMinute = gs?.PenaltyPerMinute
        };
        var view = strategy.BuildSplits(context);

        return (view.TotalPoints, view.GrossPoints, TeamControls.PunchesOf(punches, expected));
    }

    /// <summary>
    /// Awards «Очки» (ranking points) for every member, per group, from the group's effective points rule
    /// (its per-day override, else the competition default). A group with no effective rule, a group whose
    /// discipline is unknown (Р-2), and any non-rankable member are left blank.
    ///
    /// A <see cref="PointsRuleKind.Table"/> rule keys off the member's place; a formula rule additionally
    /// references the group leader's time/score (the placed runner whose place is 1) and the group counts
    /// (registered / started / finished). The formula uses the adjusted time (Р-9).
    /// </summary>
    private void AwardPoints(
        IReadOnlyList<ParticipantDay> links,
        IReadOnlyDictionary<Guid, GroupDaySettings> settingsByGroup,
        DisciplineId dayDefault,
        CompetitionInfo? info,
        DayResultsAppData app,
        Dictionary<Guid, ParticipantDayResult> results,
        Func<Guid?, string> groupNameOf,
        Func<IDisciplineStrategy, SettingValues> settingsOf,
        Func<Guid, ParticipantView> participantOf,
        CombinedRankings rankings)
    {
        var ruleById = app.PointsRules.ToDictionary(r => r.Id);

        // The members of each group, paired with their computed result, so points can be ranked per group.
        var membersByGroup = new Dictionary<Guid, List<(Guid LinkId, ParticipantDayResult Result)>>();
        var participantByLink = new Dictionary<Guid, Guid>();
        foreach (var link in links)
        {
            participantByLink[link.Id] = link.ParticipantId;
            if (link.GroupId is not { } gid || !results.TryGetValue(link.Id, out var result))
                continue;
            if (!membersByGroup.TryGetValue(gid, out var list))
                membersByGroup[gid] = list = [];
            list.Add((link.Id, result));
        }

        foreach (var (groupId, members) in membersByGroup)
        {
            // Effective rule: the group's override, else the competition default. A group override of
            // Guid.Empty is an explicit "no points" choice — score nothing, never fall back to the default.
            // Unknown ids likewise award nothing.
            settingsByGroup.TryGetValue(groupId, out var gs);
            var pointsStrategy = _strategies.For(gs?.DisciplineOverride ?? dayDefault);
            // A relay scores the team's place instead (AwardRelayPoints, Р-37).
            if (pointsStrategy.IsUnknown || pointsStrategy.Competitors == CompetitorModel.TeamWithLegs)
                continue;
            // A discipline that awards «Очки» itself (API 6) ignores the group's rule and scores without one.
            var ownPoints = pointsStrategy.AwardsOwnPoints;
            var rule = GroupPointsRule.RuleOf(gs, info, ruleById);
            if (!ownPoints && rule is null)
                continue;

            // Group context the formula references: the leader (place 1) time/score and the three group
            // counts — N (everyone registered in the group), N_с (those who actually ran, i.e. whose chip
            // read-out shows a start box, a finish box or at least one control punch) and N_ф (those who
            // finished with a valid result: status OK). N_с deliberately does NOT key off ActualStart: on a
            // mass or assigned start there is no start punch at all, which would leave it at 0 for the whole
            // group. NONE of the three counts a поза конкурсом runner. A table rule keys off place only.
            // A group whose teams are ranked with others' («Заліки») is scored in that whole ranking: its places, its
            // leader, its counts.
            var ranking = rankings.PointsRankingOf(groupId);
            var field = ranking?.MembersOf(results) ?? members;
            var inCompetition = field.Where(m => !m.Result.OutOfCompetition).ToList();
            var placed = field.Where(m => m.Result.Place is not null).ToList();
            var groupSize = inCompetition.Count;
            var startedCount = inCompetition.Count(m => m.Result.WasOnCourse);
            var finishedCount = inCompetition.Count(m => m.Result.Status == FinishStatus.Ok);
            var leader = placed.FirstOrDefault(m => m.Result.Place == 1).Result;
            var leaderTime = (leader?.AdjustedTime ?? leader?.ResultTime)?.TotalSeconds;
            var leaderScore = leader?.Score;

            foreach (var (linkId, ownResult) in members)
            {
                var result = ranking is null ? ownResult : ownResult with { Place = ranking.Places.GetValueOrDefault(linkId) };
                // Only a clean, in-competition finish earns points.
                if (result.Status != FinishStatus.Ok || result.OutOfCompetition || result.UnrankedReason is not null)
                    continue;

                if (ownPoints)
                {
                    var own = pointsStrategy.OwnPoints(new PointsContext
                    {
                        Group = groupNameOf(groupId),
                        Row = new ResultRow(new Dictionary<string, object?>(result.Extra))
                        {
                            Id = linkId,
                            Participant = participantByLink.TryGetValue(linkId, out var pid) ? participantOf(pid) : null,
                            Status = result.Status,
                            Time = result.ResultTime,
                            AdjustedTime = result.AdjustedTime ?? result.ResultTime,
                            Score = result.Score,
                            Place = result.Place,
                            OutOfCompetition = result.OutOfCompetition
                        },
                        GroupSize = groupSize,
                        StartedCount = startedCount,
                        FinishedCount = finishedCount,
                        LeaderTime = leader?.AdjustedTime ?? leader?.ResultTime,
                        LeaderScore = leaderScore,
                        Settings = settingsOf(pointsStrategy)
                    });
                    if (own is { } value)
                        results[linkId] = results[linkId] with { Points = PointsTable.Normalize(value) };
                    continue;
                }

                var input = new PointsRuleInput(
                    Place: result.Place,
                    ResultTimeSeconds: (result.AdjustedTime ?? result.ResultTime)?.TotalSeconds,
                    Score: result.Score,
                    LeaderTimeSeconds: leaderTime,
                    LeaderScore: leaderScore,
                    GroupSize: groupSize,
                    StartedCount: startedCount,
                    FinishedCount: finishedCount);
                var points = PointsRuleEvaluator.Evaluate(rule!, input);
                if (points is not null)
                    results[linkId] = results[linkId] with { Points = points };
            }
        }
    }

    /// <summary>
    /// Awards «виконаний розряд» (Додаток 90) for every member, per group. A group whose level is
    /// <see cref="GroupRankLevel.None"/> — or whose discipline does not award ranks (Р-7), or a relay (its «МСУ» is
    /// <c>AwardRelayMasters</c>) — awards nothing. Only the group's placed runners (OK, not «поза конкурсом») count:
    /// fewer of them than the minimum ⇒ no ranks; the course rank is the sum of the current-rank points of the first N
    /// of them by place (a blank rank counts as «б/р», in a junior group «б/р ю»). The top <c>MasterCount</c> places get
    /// «МСУ» (adult groups, only with enough regions among the placed runners); the rest are awarded from the editable
    /// qualification table by their (actual) result against the norm the leader's result gives.
    /// </summary>
    private void AwardRanks(
        IReadOnlyList<ParticipantDay> links,
        IReadOnlyDictionary<Guid, GroupDaySettings> settingsByGroup,
        IReadOnlyDictionary<Guid, Participant> participantById,
        DisciplineId dayDefault,
        DateOnly dayDate,
        DayResultsAppData app,
        Dictionary<Guid, ParticipantDayResult> results,
        Dictionary<Guid, GroupRankCalculation>? rankCalcs,
        CombinedRankings rankings)
    {
        if (!app.HasRankData || !settingsByGroup.Values.Any(s => s.RankLevel != GroupRankLevel.None))
            return;

        var rows = app.RankQualification;
        var conditions = app.RankConditions;

        // Matched by TextKey so a participant's rank still finds the seeded rank when the two use look-alike
        // letters (the Roman numerals I/II/III are Latin in the seed but often arrive as Cyrillic «І» from a
        // UOF/XML import — visually identical, different code points — which otherwise scores 0).
        var pointsByRankName = new Dictionary<string, double>(TextKey.Comparer);
        foreach (var r in app.Ranks)
            pointsByRankName[r.Name] = r.Points;
        // Summed as decimals: ten «б/р» of 0,3 make exactly 3 (a double sum is 2.999…, which floors to the row «2»).
        decimal PointsOf(string rankName) =>
            pointsByRankName.TryGetValue(rankName, out var points) ? (decimal)points : 0m;
        var blankAdult = PointsOf(RankQualificationEvaluator.NoRank);
        var blankJunior = PointsOf(RankQualificationEvaluator.NoRankJunior);

        Participant? PersonOf(ParticipantDay link) =>
            participantById.TryGetValue(link.ParticipantId, out var person) ? person : null;

        var membersByGroup = new Dictionary<Guid, List<(ParticipantDay Link, ParticipantDayResult Result)>>();
        foreach (var link in links)
        {
            // A relay runner is ranked with their team (AwardRelayMasters), never in their own group's list.
            if (link.GroupId is not { } gid || !results.TryGetValue(link.Id, out var result) || result.Team is not null)
                continue;
            if (!membersByGroup.TryGetValue(gid, out var list))
                membersByGroup[gid] = list = [];
            list.Add((link, result));
        }

        // A group ranked together with other groups' teams («Заліки») awards its ranks over the whole ranking, by its own
        // «Рівень розрядів» and «МС (к-сть)»; an additional ranking awards none.
        var linkById = links.ToDictionary(l => l.Id);
        foreach (var ranking in rankings.All)
            if (ranking.Info.Key.GroupId is { } gid)
                membersByGroup[gid] = ranking.MembersOf(results).Select(m => (linkById[m.LinkId], m.Result)).ToList();

        // A runner placed in several rankings keeps the highest rank; each other ranking remembers the one earned there.
        void Give(Guid groupId, ParticipantDay link, string rank)
        {
            var result = results[link.Id];
            results[link.Id] = result with
            {
                AwardedRank = RankQualificationEvaluator.Higher(result.AwardedRank, rank),
                ExtraPlaces = link.GroupId == groupId
                    ? result.ExtraPlaces
                    : result.ExtraPlaces.Select(p => p.Key.GroupId == groupId ? p with { AwardedRank = rank } : p).ToList()
            };
        }

        foreach (var (groupId, members) in membersByGroup)
        {
            if (!settingsByGroup.TryGetValue(groupId, out var gs) || gs.RankLevel == GroupRankLevel.None)
                continue;
            var strategy = _strategies.For(gs.DisciplineOverride ?? dayDefault);
            // Р-38: never a rank for a relay, whatever a plugin says.
            if (!strategy.AwardsRanks || strategy.Competitors == CompetitorModel.TeamWithLegs)
                continue;
            var level = gs.RankLevel;

            // Only a placed result counts — «не більше 12 і не менше трьох … спортсменів, які показали кращі
            // результати» (Додаток 90, умови п. 7): a non-starter, a DNF or a runner «поза конкурсом» neither adds to
            // the course rank nor makes up the three.
            var placed = members
                .Where(m => m.Result.Place is not null && m.Result.Status == FinishStatus.Ok && !m.Result.OutOfCompetition)
                .OrderBy(m => m.Result.Place)
                .ToList();
            if (placed.Count < conditions.MinParticipants)
                continue;

            // Course rank: the CURRENT-rank points of the first N placed runners; a blank rank is «без розряду» of
            // the group's level.
            var blank = level == GroupRankLevel.Junior ? blankJunior : blankAdult;
            var rank = (int)decimal.Floor(placed
                .Take(conditions.CountForRank)
                .Sum(m => PersonOf(m.Link)?.Rank is { } name && !string.IsNullOrWhiteSpace(name) ? PointsOf(name) : blank));

            // Results as whole numbers — a time in whole seconds, as the protocol shows it — against the leader's.
            var pointsBased = strategy.UsesControlPointPoints;
            int? ValueOf(ParticipantDayResult r) => pointsBased ? r.Score : WholeSeconds(r.ResultTime);
            var leaderValue = ValueOf(placed[0].Result);

            // A «юнак» of an adult group may still earn «III-ю» (by birth year, in the day's year).
            bool JuniorOf(ParticipantDay link) =>
                level == GroupRankLevel.Adult &&
                RankQualificationEvaluator.IsJunior(PersonOf(link)?.BirthDate?.Year, dayDate.Year);

            // «МСУ» (adult groups): the top MasterCount places, only when the placed runners represent enough
            // regions — «не менше восьми областей», in a team event (rogaine) «не менше шести» (умови, п. 2). Too few
            // never stops the other ranks.
            var minRegions = strategy.Competitors == CompetitorModel.Team
                ? conditions.MinRegionsMasterRelay
                : conditions.MinRegionsMaster;
            var masterCount = level == GroupRankLevel.Adult ? gs.MasterCount ?? 0 : 0;
            if (masterCount > 0 && placed
                    .Select(m => PersonOf(m.Link)?.RegionId)
                    .Where(region => region is not null)
                    .Distinct()
                    .Count() < minRegions)
                masterCount = 0;

            // The derivation line for the protocol: the applicable bracket's attainable ranks (highest first),
            // each with its % threshold and the norm it gives against the leader's result.
            if (rankCalcs is not null && leaderValue is > 0 &&
                RankQualificationEvaluator.ApplicableRow(rows, rank, level) is { } bracket)
            {
                var attainable = RankQualificationEvaluator.AttainableRanks(
                    bracket, level, pointsBased, junior: placed.Any(m => JuniorOf(m.Link)));
                if (attainable.Count > 0)
                {
                    var entries = attainable
                        .Select(a =>
                        {
                            var norm = RankQualificationEvaluator.Norm(leaderValue.Value, a.Percent, pointsBased);
                            return new RankCalculationEntry(a.Name, a.Percent,
                                CutoffTimeSeconds: pointsBased ? null : norm,
                                CutoffScore: pointsBased ? norm : null);
                        })
                        .ToList();
                    rankCalcs[groupId] = new GroupRankCalculation(
                        CourseClass: attainable[0].Name, Rank: rank, Entries: entries);
                }
            }

            foreach (var (link, result) in placed)
            {
                // Master sporta: the top-N placed runners (adult groups only).
                if (masterCount > 0 && result.Place <= masterCount)
                {
                    Give(groupId, link, RankQualificationEvaluator.Master);
                    continue;
                }

                // The rest: the qualification table, the result against the norm of each attainable rank.
                if (leaderValue is not { } lead || ValueOf(result) is not { } value)
                    continue;
                var awarded = RankQualificationEvaluator.Award(rows, rank, level, pointsBased, value, lead, JuniorOf(link));
                if (awarded is not null)
                    Give(groupId, link, awarded);
            }
        }
    }

    // A result time as the protocol shows it: whole seconds, the fraction dropped (ShownTime).
    private static int? WholeSeconds(TimeSpan? time) =>
        time is { } t ? (int)Math.Floor(t.TotalSeconds) : null;
}
