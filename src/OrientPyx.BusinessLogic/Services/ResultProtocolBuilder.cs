using System.Globalization;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Default <see cref="IResultProtocolBuilder"/>. Resolves the header (the caller has already folded the
/// competition fallbacks into the settings), picks the visible columns in the configured order, formats one
/// cell per column per row, and orders each group's rows (placed finishers first by ascending place, then the
/// unplaced rest by name). The result formatting mirrors the on-screen result columns: an OK run shows its
/// result time, anything else shows the status code (DNS / MP / …).
/// </summary>
public sealed class ResultProtocolBuilder : IResultProtocolBuilder
{
    /// <summary>
    /// True when a runner of the day has a score («Бали» — вибір за часом, рогейн). Without one the protocol leaves the
    /// «Бали» column out whatever the template says; the page's preview and column list mirror it.
    /// </summary>
    public static bool HasScores(ResultProtocolData data) =>
        data.Groups.Any(g => g.Rows.Any(r => r.Result.Score is not null));

    public ResultProtocolDocument Build(ResultProtocolData data, ResultProtocolSettings settings, ProtocolLabels labels)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(labels);

        // The visible columns in the configured order — drives both the header row and each cell row. An extra
        // column (plugin / additional field, §10.2) the day does not have is skipped, not an error.
        var extras = data.ExtraColumns.ToDictionary(e => e.Key, StringComparer.Ordinal);
        var columns = settings.Columns
            .Where(c => c.Visible)
            .Select(c => c.Column != ProtocolColumn.Extra
                ? new Col(c.Column, null)
                : c.Key is { } key && extras.TryGetValue(key, out var extra) ? new Col(ProtocolColumn.Extra, extra) : (Col?)null)
            .OfType<Col>()
            .ToList();
        // «Бали» only means something for a scored format (вибір за часом, рогейн): a day where no runner has a score
        // leaves the column out, whatever the template says — it would be an empty column in every set-course protocol.
        if (!HasScores(data))
            columns.RemoveAll(c => c.Column == ProtocolColumn.Score);
        // Always have at least the name column, so a stripped-empty config still produces a usable table.
        if (columns.Count == 0)
            columns.Add(new Col(ProtocolColumn.FullName, null));

        var headers = columns
            .Select(c => c.Extra is { } e ? labels.Translate?.Invoke(e.LabelKey) ?? e.LabelKey
                : labels.ColumnHeaders.TryGetValue(c.Column, out var h) ? h : c.Column.ToString())
            .ToList();

        // Parallel short captions — the renderer falls back to these for a column too narrow for the full one.
        // Blank when no abbreviation is configured (the renderer then keeps the full caption).
        var shortHeaders = columns
            .Select(c => c.Extra is null && labels.ColumnHeadersShort is { } s && s.TryGetValue(c.Column, out var h) ? h : string.Empty)
            .ToList();

        // Per-column body-wrap flags (parallel to the columns) — free-text columns may wrap; short-code columns
        // stay on one line. See ColumnBodyWraps.
        var bodyWrap = columns.Select(c => c.Extra is { } e ? !e.IsNumeric : ColumnBodyWraps(c.Column)).ToList();

        // Per-column shrink priority (parallel to the columns) — drives which columns give up width first when the
        // table is too wide for the page. See ShrinkPriority.
        var shrinkPriority = columns.Select(c => c.Extra is { } e ? (e.IsNumeric ? 1 : 3) : ShrinkPriority(c.Column)).ToList();

        var sections = new List<ResultProtocolSection>(data.Sections.Count);
        foreach (var group in data.Sections.OrderBy(g => g.Order))
        {
            // Skip empty groups — a group with no participants produces no useful section on the sheet.
            if (group.Rows.Count == 0 && group.RelayTeams is not { Count: > 0 })
                continue;

            // The group leader's clean time — the reference the «Відставання» column is measured against.
            var leader = LeaderTime(group.Rows);

            var rows = group.RelayTeams is { } relayTeams
                ? BuildRelayRows(relayTeams, group.Rows, columns, labels)
                : group.IsTeam
                    ? BuildTeamRows(group.Rows, columns, leader)
                    : BuildPersonalRows(group.Rows, columns, leader, labels);

            sections.Add(new ResultProtocolSection
            {
                GroupName = group.Name,
                DistanceText = group.DistanceKm is { } km
                    ? $"{labels.DistanceLabel}: {km.ToString("0.000", CultureInfo.InvariantCulture)} км"
                    : string.Empty,
                ClimbText = group.ClimbMeters is { } climb && labels.ClimbFormat.Length > 0
                    ? string.Format(CultureInfo.InvariantCulture, labels.ClimbFormat, climb)
                    : string.Empty,
                ControlCountText = group.ControlCount is { } cc ? $"{cc} {labels.ControlCountLabel}" : string.Empty,
                TimeLimitText = group.TimeLimitSeconds is { } secs and > 0
                    ? $"{labels.TimeLimitLabel}: {FormatTimeLimit(secs)}"
                    : string.Empty,
                // The legs whose time the results leave out — the reader must see why a time is shorter.
                NeutralLegsText = group.NeutralLegs.Count > 0 && labels.NeutralLegsLabel.Length > 0
                    ? $"{labels.NeutralLegsLabel}: " + string.Join(", ",
                        group.NeutralLegs.Select(l => NeutralLegList.Describe(l, labels.StartMark, labels.FinishMark, labels.NeutralLimitFormat)))
                    : string.Empty,
                CourseSetterText = FormatCourseSetter(
                    labels.CourseSetterLabel, group.CourseSetter, group.CourseSetterCategory),
                // The rank-derivation line is shown only when the group awards a rank AND the «виконаний розряд»
                // column is in the visible set — so it explains a column the reader can actually see.
                RankCalculationText = columns.Any(c => c.Column == ProtocolColumn.AwardedRank)
                    ? FormatRankCalculation(group.RankCalculation, labels)
                    : string.Empty,
                Rows = rows,
                // Another discipline's plugin columns («K», «T·K» of a weighted relay) stay out of this group's table.
                HiddenColumns = columns
                    .Select((c, i) => (c, i))
                    .Where(x => x.c.Extra is { } e && !group.Shows(e))
                    .Select(x => x.i)
                    .ToList()
            });
        }

        var title = settings.Title.Trim().Length > 0 ? settings.Title.Trim() : labels.DefaultTitle;

        return new ResultProtocolDocument
        {
            Orientation = settings.Orientation,
            TableBorders = settings.TableBorders,
            CompetitionName = settings.CompetitionName.Trim(),
            Title = title,
            Subtitle = settings.Subtitle.Trim(),
            Venue = settings.Venue.Trim(),
            DateText = settings.DateText.Trim(),
            CompetitionType = settings.CompetitionType.Trim(),
            ColumnHeaders = headers,
            ColumnHeadersShort = shortHeaders,
            ColumnBodyWrap = bodyWrap,
            ColumnShrinkPriority = shrinkPriority,
            Sections = sections,
            Officials = ProtocolOfficialsFactory.Build(
                data.Officials, labels.ChiefJudgeLabel, labels.ChiefSecretaryLabel, labels.JuryLabel),
            // The page footer is opt-out: a null Footer makes the renderer skip the колонтитул entirely.
            Footer = settings.PageFooter
                ? ProtocolFooterFactory.Build(
                    labels.FooterSoftwareName, labels.FooterGeneratedLabel, labels.FooterPageLabel)
                : null
        };
    }

    // Whether a column's BODY text may wrap onto several lines. Free-text columns (name, club, region, sports
    // school, coach) hold arbitrary-length values, so they wrap — sized to the typical content with long
    // outliers wrapping. The short-code columns (№ з/п, number, birth date, rank, result, place, score) hold
    // fixed short tokens that must stay on one line, so they never wrap.
    private static bool ColumnBodyWraps(ProtocolColumn column) => column switch
    {
        ProtocolColumn.FullName => true,
        ProtocolColumn.Club => true,
        ProtocolColumn.Region => true,
        ProtocolColumn.Dussh => true,
        ProtocolColumn.Coach => true,
        _ => false
    };

    // How willingly a column gives up width when the table is too wide for the page (see
    // ResultProtocolDocument.ColumnShrinkPriority): 1 = never narrowed (protected); 2/3/4 = may shrink, ever more
    // willingly (4 first and furthest), but never below a content-derived floor. Tuned to keep the spine of the
    // sheet (№/name/result/place/points/birth-date) readable while the secondary identity columns
    // (ДЮСШ, тренер, клуб, регіон) give way under pressure.
    private static int ShrinkPriority(ProtocolColumn column) => column switch
    {
        ProtocolColumn.BirthDate => 1,
        ProtocolColumn.Result => 1,
        ProtocolColumn.Place => 1,
        ProtocolColumn.Points => 1,
        ProtocolColumn.Gap => 1,
        ProtocolColumn.Sequence => 2,
        ProtocolColumn.Number => 2,
        ProtocolColumn.FullName => 2,
        ProtocolColumn.Rank => 2,
        ProtocolColumn.AwardedRank => 2,
        ProtocolColumn.Cumulative => 1,
        ProtocolColumn.Score => 2,
        ProtocolColumn.Club => 3,
        ProtocolColumn.Region => 3,
        ProtocolColumn.Dussh => 4,
        ProtocolColumn.Coach => 4,
        _ => 1
    };

    // The rank-derivation line: "Клас дистанції: КМС ; Ранг змагань: 790 балів ; КМСУ 120% 00:24:08 ; I 135%
    // 00:27:09 …" — the course class, the computed course rank, then one segment per attainable rank with its
    // qualifying % and the cut-off it implies (a time for a time discipline, a score for a point-scoring one).
    // Blank when the group has no calc (awards no rank).
    private static string FormatRankCalculation(GroupRankCalculation? calc, ProtocolLabels labels)
    {
        if (calc is null || calc.Entries.Count == 0)
            return string.Empty;

        var parts = new List<string>(calc.Entries.Count + 2);
        if (labels.CourseClassLabel.Length > 0 && calc.CourseClass.Length > 0)
            parts.Add($"{labels.CourseClassLabel}: {calc.CourseClass}");
        var unit = labels.RankPointsUnitLabel.Length > 0 ? $" {labels.RankPointsUnitLabel}" : string.Empty;
        parts.Add($"{labels.CompetitionRankLabel}: {calc.Rank.ToString(CultureInfo.InvariantCulture)}{unit}");

        foreach (var e in calc.Entries)
        {
            var cutoff = e.CutoffTimeSeconds is { } secs
                ? FormatCutoffTime(secs)
                : e.CutoffScore is { } score ? score.ToString(CultureInfo.InvariantCulture) : string.Empty;
            var seg = $"{e.RankName} {e.Percent.ToString(CultureInfo.InvariantCulture)}%";
            if (cutoff.Length > 0)
                seg += $" {cutoff}";
            parts.Add(seg);
        }

        return string.Join(" ; ", parts);
    }

    // A rank cut-off time as "hh:mm:ss" (the time a result must not exceed to earn the rank), matching the
    // printed sheet's two-digit-hour form (e.g. "00:24:08").
    private static string FormatCutoffTime(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    // "Начальник дистанції: Рачук Тарас" (with " (категорія)" appended when a category is given), or blank
    // when no course-setter is configured for the group.
    private static string FormatCourseSetter(string label, string name, string category)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (trimmed.Length == 0)
            return string.Empty;
        var cat = (category ?? string.Empty).Trim();
        var who = cat.Length > 0 ? $"{trimmed} ({cat})" : trimmed;
        return label.Length > 0 ? $"{label}: {who}" : who;
    }

    // The group leader's result time: the fastest clean, placed result in the group. Null when nobody is
    // placed yet or the discipline carries no time (a point-scoring day) — then no gap is shown at all.
    private static TimeSpan? LeaderTime(IReadOnlyList<ResultProtocolRow> rows) =>
        rows.Where(r => r.Result.Place is not null && r.Result.RankingTime is not null)
            .Select(r => r.Result.RankingTime)
            .DefaultIfEmpty(null)
            .Min();

    // A personal (non-team) section: placed finishers first by ascending place, then everyone else by name
    // (the classic protocol order), each as one numbered participant row.
    private static List<ResultProtocolBodyRow> BuildPersonalRows(
        IReadOnlyList<ResultProtocolRow> rows, IReadOnlyList<Col> columns, TimeSpan? leader, ProtocolLabels labels)
    {
        var ordered = rows
            .OrderBy(r => r.Result.Place is { } p ? p : int.MaxValue)
            .ThenBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var body = new List<ResultProtocolBodyRow>(ordered.Count);
        var seq = 0;
        foreach (var row in ordered)
        {
            seq++;
            body.Add(new ResultProtocolBodyRow(columns
                .Select(c => c.Column == ProtocolColumn.FullName ? NameWithNote(row, labels) : Cell(c, row, seq, leader))
                .ToList()));
        }
        return body;
    }

    // A teamed (rogaine) section: group members by team, order teams by their place (then score desc, then
    // team name), and emit a bold team-caption row (carrying the team place/score) above each team's member
    // rows. Teamless runners (поза конкурсом) are listed last, each as their own caption-less row.
    private static List<ResultProtocolBodyRow> BuildTeamRows(
        IReadOnlyList<ResultProtocolRow> rows, IReadOnlyList<Col> columns, TimeSpan? leader)
    {
        var body = new List<ResultProtocolBodyRow>();

        // Teamed rows grouped by their team of the day; teamless rows handled separately at the end.
        var teams = rows
            .Where(r => r.TeamId is not null)
            .GroupBy(r => r.TeamId!.Value)
            .Select(g => (Name: g.First().Team, Rows: g.ToList()))
            .OrderBy(g => g.Rows.Min(r => r.Result.Place) is { } p ? p : int.MaxValue)
            .ThenByDescending(g => g.Rows.Max(r => r.Result.Score) ?? 0)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var teamSeq = 0;
        foreach (var team in teams)
        {
            teamSeq++;
            // The team place/score is stamped on every member. The team's time is its slowest in-competition member's —
            // what the team is ranked by — so the caption takes that member, not whoever happens to be listed first.
            // The caption row shows the team name (in the name column), its place, score, time and the sequence no.
            var lead = team.Rows
                .Where(r => r.Result.ResultTime is not null && !r.Result.OutOfCompetition)
                .MaxBy(r => r.Result.ResultTime) ?? team.Rows[0];
            body.Add(new ResultProtocolBodyRow(
                columns.Select(c => TeamCell(c, lead, team.Name, teamSeq, leader)).ToList(),
                IsTeamHeader: true,
                TeamName: team.Name));

            // Members under the team, by name — each as a plain row with no per-person place (the team has it).
            foreach (var member in team.Rows.OrderBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase))
                body.Add(new ResultProtocolBodyRow(columns.Select(c => MemberCell(c, member, leader)).ToList()));
        }

        // Teamless runners (поза конкурсом): one row each, after the teams, by name.
        foreach (var row in rows.Where(r => r.TeamId is null)
                     .OrderBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase))
            body.Add(new ResultProtocolBodyRow(columns.Select(c => MemberCell(c, row, leader)).ToList()));

        return body;
    }

    // A relay section (Р-23, §8.4): teams in standing order (TeamOrder — placed, finished, still running by
    // legs done, then the rest), each as a bold team row (place, team number, name, club/region, team time or
    // status, points) followed by its leg rows (100.1, runner, leg time, cumulative). Runners of the group who are
    // on no team (Р-22 «без команди») are listed last.
    private static List<ResultProtocolBodyRow> BuildRelayRows(
        IReadOnlyList<RelayProtocolTeam> teams, IReadOnlyList<ResultProtocolRow> rows,
        IReadOnlyList<Col> columns, ProtocolLabels labels)
    {
        var leader = teams
            .Where(t => t.Result is { Place: not null, Time: not null })
            .Select(t => t.Result!.Time)
            .DefaultIfEmpty(null)
            .Min();

        var body = new List<ResultProtocolBodyRow>();
        var seq = 0;
        foreach (var team in TeamOrder.Sort(teams, t => t.Result, t => t.Number))
        {
            seq++;
            body.Add(new ResultProtocolBodyRow(
                columns.Select(c => RelayTeamCell(c, team, seq, leader)).ToList(),
                IsTeamHeader: true,
                TeamName: team.Name));
            foreach (var leg in team.Legs.OrderBy(l => l.Leg))
                body.Add(new ResultProtocolBodyRow(
                    columns.Select(c => RelayLegCell(c, team, leg, labels)).ToList(),
                    IsSubRow: true));
        }

        foreach (var row in rows.Where(r => r.Result.Team is null)
                     .OrderBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase))
            body.Add(new ResultProtocolBodyRow(columns.Select(c => MemberCell(c, row, null)).ToList()));

        return body;
    }

    private static string RelayTeamCell(Col column, RelayProtocolTeam team, int seq, TimeSpan? leader)
    {
        var r = team.Result;
        return column.Column switch
        {
            ProtocolColumn.Sequence => seq.ToString(CultureInfo.InvariantCulture),
            ProtocolColumn.Number => TeamNumbers.Text(team.Number),
            ProtocolColumn.FullName => team.Name.Length > 0 ? team.Name : TeamNumbers.Text(team.Number),
            ProtocolColumn.Club => team.ClubName,
            ProtocolColumn.Region => team.RegionName,
            ProtocolColumn.Result => r is null ? string.Empty
                : r.Status == FinishStatus.Ok ? ShownTime.Result(r.Time, r.TimeDecimals) : ShortCode(r.Status),
            ProtocolColumn.Place => r?.Place is { } p ? p.ToString(CultureInfo.InvariantCulture)
                : r is { OutOfCompetition: true } ? ParticipantDayResult.OutOfCompetitionMark
                : string.Empty,
            ProtocolColumn.Points => r?.Points is { } pts ? PointsTable.Format(pts) : string.Empty,
            ProtocolColumn.Gap => r is { Place: not null, Time: { } t } && leader is { } lead
                ? ShownTime.ResultGap(t, lead, r.TimeDecimals)
                : string.Empty,
            _ => string.Empty
        };
    }

    private static string RelayLegCell(
        Col column, RelayProtocolTeam team, RelayProtocolLeg leg, ProtocolLabels labels)
    {
        var runner = leg.Runner;
        var result = runner?.Result.Leg ?? team.Result?.Legs.FirstOrDefault(l => l.Leg == leg.Leg);
        switch (column.Column)
        {
            case ProtocolColumn.Number:
                return TeamNumbers.Bib(team.Number, leg.Leg);
            case ProtocolColumn.FullName:
                if (runner is null)
                    return labels.RelayVacantLeg;
                // «ПІБ (дистанція B, перезапуск)» — the leg's course (Р-44) and its restart (Р-29).
                var marks = new List<string>(2);
                if (result?.ShownCourseCode is { Length: > 0 } course && labels.RelayCourseMark.Length > 0)
                    marks.Add(string.Format(CultureInfo.CurrentCulture, labels.RelayCourseMark, course));
                else if (result is { CourseUnassigned: true } && labels.RelayNoCourseMark.Length > 0)
                    marks.Add(labels.RelayNoCourseMark);
                if (result is { Restarted: true } && labels.RelayRestartMark.Length > 0)
                    marks.Add(labels.RelayRestartMark);
                if (UnrankedNote(runner.Result, labels) is { } note)
                    marks.Add(note);
                return marks.Count > 0 ? $"{runner.FullName} ({string.Join(", ", marks)})" : runner.FullName;
            case ProtocolColumn.Result:
                if (result is null || runner is null)
                    return string.Empty;
                return result.Status == FinishStatus.Ok
                    ? TimeFormat.Result(result.AdjustedTime ?? result.LegTime)
                    : ShortCode(result.Status);
            case ProtocolColumn.Cumulative:
                return result?.Cumulative is { } cum ? TimeFormat.Result(cum) : string.Empty;
            case ProtocolColumn.Sequence:
            case ProtocolColumn.Place:
            case ProtocolColumn.Score:
            case ProtocolColumn.Points:
            case ProtocolColumn.Gap:
            case ProtocolColumn.AwardedRank:
                return string.Empty;
            default:
                return runner is null ? string.Empty : Cell(column, runner, 0, null);
        }
    }

    // A team caption row's cell: the team name in the name column, the team place/score/result in theirs,
    // the team sequence in the №-column; the per-person columns (birth, club, coach…) are blank on the caption.
    private static string TeamCell(
        Col column, ResultProtocolRow lead, string teamName, int teamSeq, TimeSpan? leader) => column.Column switch
    {
        ProtocolColumn.Sequence => teamSeq.ToString(CultureInfo.InvariantCulture),
        ProtocolColumn.FullName => teamName,
        ProtocolColumn.Result => ResultCell(lead.Result),
        ProtocolColumn.Place => lead.Result.Place is { } p ? p.ToString(CultureInfo.InvariantCulture) : string.Empty,
        ProtocolColumn.Score => ScoreFormula.Format(lead.Result),
        ProtocolColumn.Points => lead.Result.Points is { } pts ? PointsTable.Format(pts) : string.Empty,
        ProtocolColumn.Gap => GapCell(lead.Result, leader),
        // The team's own group and its other places («Заліки»).
        ProtocolColumn.Extra when column.Extra is { IsRanking: true } ranking => lead.Extra(ranking),
        _ => string.Empty
    };

    // A team member's cell: the per-person identity columns, but no place/score/sequence (those belong to the
    // team caption above). The member still shows their own result time/status for reference.
    private static string MemberCell(Col column, ResultProtocolRow row, TimeSpan? leader) => column.Column switch
    {
        ProtocolColumn.Sequence => string.Empty,
        ProtocolColumn.Place => string.Empty,
        ProtocolColumn.Score => string.Empty,
        ProtocolColumn.Points => string.Empty,
        // The gap belongs to the team caption above, like the place/score it is derived from.
        ProtocolColumn.Gap => string.Empty,
        ProtocolColumn.Extra when column.Extra is { IsRanking: true } => string.Empty,
        _ => Cell(column, row, 0, leader)
    };

    private static string Cell(
        Col column, ResultProtocolRow row, int sequence, TimeSpan? leader) => column.Column switch
    {
        ProtocolColumn.Sequence => sequence.ToString(CultureInfo.InvariantCulture),
        ProtocolColumn.Number => row.Number,
        ProtocolColumn.FullName => row.FullName,
        ProtocolColumn.BirthDate => row.BirthDate is { } d ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : string.Empty,
        ProtocolColumn.Club => row.ClubName,
        ProtocolColumn.Region => row.RegionName,
        ProtocolColumn.Dussh => row.DusshName,
        ProtocolColumn.Coach => row.Coach,
        ProtocolColumn.Rank => row.Rank,
        ProtocolColumn.Result => ResultCell(row.Result),
        ProtocolColumn.Place => PlaceCell(row.Result),
        // «9 (10 − 3 + 2)» when an over-time penalty or a «Бонус» changed the total, a plain number otherwise.
        ProtocolColumn.Score => ScoreFormula.Format(row.Result),
        ProtocolColumn.Points => row.Result.Points is { } pts ? PointsTable.Format(pts) : string.Empty,
        ProtocolColumn.AwardedRank => row.Result.AwardedRank ?? string.Empty,
        ProtocolColumn.Gap => GapCell(row.Result, leader),
        ProtocolColumn.Extra => column.Extra is { } extra ? row.Extra(extra) : string.Empty,
        _ => string.Empty
    };

    // A resolved protocol column: a built-in one, or an extra column the day has (§10.2).
    private readonly record struct Col(ProtocolColumn Column, ExtraResultColumn? Extra);

    // The note a discipline rule left on an OK result it withheld from ranking (Р-48: «K не визначено»); null when
    // there is none. A relay runner without a team is listed apart and needs no note.
    private static string? UnrankedNote(ParticipantDayResult result, ProtocolLabels labels) =>
        result.UnrankedReason is { } reason && reason != Results.DayResultsCalculator.RelayNoTeamReason
            ? labels.Translate?.Invoke(reason) ?? reason
            : null;

    // The runner's name with the unranked note after it («Іваненко Іван (K не визначено)»).
    private static string NameWithNote(ResultProtocolRow row, ProtocolLabels labels) =>
        UnrankedNote(row.Result, labels) is { } note ? $"{row.FullName} ({note})" : row.FullName;

    // The «Відставання» column: the loss to the group leader as "+h:mm:ss" — the difference of the two times as
    // they are shown (ShownTime.Gap) — only for a placed result shown behind the leader's. The leader themselves,
    // an unplaced run (DNS/MP/поза конкурсом) and a point-scoring day with no times all show nothing — the same
    // loss-to-leader convention the finish read-out and the monitor screens use.
    private static string GapCell(ParticipantDayResult r, TimeSpan? leader) =>
        r.Place is not null && leader is { } lead && r.RankingTime is { } rt
            ? ShownTime.ResultGap(rt, lead, r.TimeDecimals)
            : string.Empty;

    // The place column: the 1-based rank, «П/К» for a personal-discipline out-of-competition runner (not
    // placed but still listed), blank otherwise.
    private static string PlaceCell(ParticipantDayResult r) =>
        r.Place is { } p ? p.ToString(CultureInfo.InvariantCulture)
        : r.OutOfCompetition ? ParticipantDayResult.OutOfCompetitionMark
        : string.Empty;

    // An OK run shows its result time ("h:mm:ss", with the tenths that break a tie of seconds — ShownTime); any
    // other status shows the standard short code (DNS / MP / …); a blank status (no read-out, no override) shows nothing.
    private static string ResultCell(ParticipantDayResult r)
    {
        if (r.Status == FinishStatus.Ok)
            return ShownTime.Result(r.RankingTime, r.TimeDecimals);
        return ShortCode(r.Status);
    }

    // The standard language-neutral competition status code (mirrors FinishStatusOptions.ShortCode in the
    // Presentation layer; duplicated here to keep BusinessLogic free of a UI dependency).
    private static string ShortCode(FinishStatus status) => status switch
    {
        FinishStatus.Ok => "OK",
        FinishStatus.Mp => "MP",
        FinishStatus.Ovt => "OVT",
        FinishStatus.Dnf => "DNF",
        FinishStatus.Dns => "DNS",
        FinishStatus.Dsq => "DSQ",
        _ => string.Empty
    };

    // Time limit as "H:mm:ss" (e.g. 24:00:00 for a 24-hour control time).
    private static string FormatTimeLimit(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
    }
}
