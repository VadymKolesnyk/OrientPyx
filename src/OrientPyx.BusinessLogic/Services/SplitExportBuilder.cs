using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Default <see cref="ISplitExportBuilder"/>. Resolves the header (the caller has already folded the
/// competition fallbacks into it), formats each runner's result/place/status, and orders every group's rows
/// placed finishers first (by place, then by name) with the rest after. Mirrors <see cref="ResultProtocolBuilder"/>;
/// the per-control split times come straight from each row's <see cref="SplitsView"/>, untouched here.
/// </summary>
public sealed class SplitExportBuilder : ISplitExportBuilder
{
    public SplitExportDocument Build(SplitExportData data, SplitExportHeader header, SplitExportLabels labels)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(labels);

        var groups = new List<SplitExportGroup>(data.Groups.Count);
        foreach (var g in data.Groups.OrderBy(g => g.Order))
        {
            var ordered = Order(g.Rows).ToList();
            var rows = new List<SplitExportRow>(ordered.Count);
            for (var i = 0; i < ordered.Count; i++)
            {
                var row = BuildRow(ordered[i], labels);
                // A heavy line above each relay team after the first: the team's legs read as one block.
                if (g.IsRelay && i > 0 && ordered[i].Result.Team?.TeamId != ordered[i - 1].Result.Team?.TeamId)
                    row = row with { StartsTeam = true };
                rows.Add(row);
            }

            groups.Add(new SplitExportGroup(
                g.Name, g.Layout, g.DistanceKm, g.ControlCount, g.Controls, g.HasPoints, g.IsRelay, rows)
            {
                NeutralLegs = g.NeutralLegs,
                // The legs whose time the results leave out — the reader must see why the times read net.
                NeutralLegsText = g.NeutralLegs.Count > 0 && labels.NeutralLegsLabel.Length > 0
                    ? $"{labels.NeutralLegsLabel}: " + string.Join(", ",
                        g.NeutralLegs.Select(l => NeutralLegList.Describe(l, labels.StartMark, labels.FinishMark, labels.NeutralLimitFormat)))
                    : string.Empty
            });
        }

        var title = header.Title.Trim().Length > 0 ? header.Title.Trim() : labels.DefaultTitle;

        return new SplitExportDocument(
            Title: title,
            Subtitle: header.Subtitle.Trim(),
            CompetitionType: header.CompetitionType.Trim(),
            Venue: header.Venue.Trim(),
            DateText: header.DateText.Trim(),
            Groups: groups,
            Labels: labels);
    }

    // Placed finishers first by ascending place, then the rest by name (the classic order). A relay group's runners
    // go team by team in standing order (TeamOrder), each team's legs in order; runners on no team last.
    private static IEnumerable<SplitExportDataRow> Order(IReadOnlyList<SplitExportDataRow> rows) =>
        rows.Any(r => r.Result.Team is not null)
            ? rows
                .OrderBy(r => r.Result.Team is null ? 1 : 0)
                .ThenBy(r => TeamOrder.Key(r.Result.Team))
                .ThenBy(r => TeamNumbers.SortKey(r.Result.Team?.Number))
                .ThenBy(r => r.Result.Leg?.Leg ?? 0)
                .ThenBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase)
            : rows
                .OrderBy(r => r.Result.Place is { } p ? p : int.MaxValue)
                .ThenBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase);

    private static SplitExportRow BuildRow(SplitExportDataRow row, SplitExportLabels labels)
    {
        var r = row.Result;
        var ok = r.Status == FinishStatus.Ok;

        // The result column: a score for a point format, else the result time for an OK run; blank otherwise.
        var resultText = ok
            ? (r.Score is { } s ? s.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : ShownTime.Result(r.RankingTime, r.TimeDecimals))
            : string.Empty;

        var placeText = ok && r.Place is { } p
            ? p.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : r.OutOfCompetition ? ParticipantDayResult.OutOfCompetitionMark
            : string.Empty;

        var statusText = ok ? string.Empty : ShortCode(r.Status);

        // For an OK scored result, spell the penalty/bonus under the total and carry the full breakdown
        // tooltip — both empty for a time result or a non-OK status (nothing to net out).
        var resultDetail = ok ? ScoreDetail(r) : string.Empty;
        var resultTooltip = ok ? ScoreTooltip(r, labels) : string.Empty;

        return new SplitExportRow(
            row.Number, row.FullName, row.Team, resultText, placeText, statusText, ok,
            resultDetail, resultTooltip, row.Splits)
        {
            // A relay leg names its course the way every output does (blank for a «своя на кожен етап» course coded
            // with the leg's own number); a scatter runner — the variant detected from the read-out.
            Variant = (r.Leg is { } leg ? leg.ShownCourseCode : row.Splits.VariantCode)?.Trim() ?? string.Empty,
            // «Наростаючий» from the 2nd leg on: on leg 1 it is the leg's own result.
            CumulativeText = r.Leg is { Leg: > 1, Cumulative: { } cumulative } && cumulative >= TimeSpan.Zero
                ? TimeFormat.Result(cumulative)
                : string.Empty,
            // «Віднятий час на перегонах»: the legs the result left out, marked on the passage; under an OK result, how much that was.
            NeutralRows = r.Neutral.Any ? NeutralLegList.PassageRows(row.Splits.Passage, r.Neutral) : [],
            NeutralText = ok && r.Neutral.Any ? "−" + ShownTime.Span(r.Neutral.Total) : string.Empty,
            NeutralTooltip = ok && r.Neutral.Any && labels.NeutralTooltip.Length > 0
                ? string.Format(labels.NeutralTooltip, ShownTime.Span(r.Neutral.Total), string.Join(", ",
                    r.Neutral.Legs.Select(l => NeutralLegList.Describe(l, labels.StartMark, labels.FinishMark))))
                : string.Empty
        };
    }

    // The penalty/bonus detail shown under the «Бали» total: a signed "−Y" penalty and/or "+B" bonus, joined
    // with a thin space; empty when neither applied (or the result isn't a score). Lets the cell make clear
    // the total already nets these out, the way the participant tables do.
    private static string ScoreDetail(ParticipantDayResult r)
    {
        if (r.Score is null)
            return string.Empty;
        var parts = new List<string>(2);
        if (r.ScorePenalty is { } pen && pen > 0)
            parts.Add("−" + pen.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (r.Bonus is { } bonus && bonus != 0)
            parts.Add(bonus.ToString("+0;-0", System.Globalization.CultureInfo.InvariantCulture));
        return string.Join(" ", parts);
    }

    // The «Бали» breakdown shown as the cell title — identical to the participant table's score tooltip
    // (per-control points, then gross/penalty/bonus and the net total). Empty when there is no scored
    // breakdown, so the writer emits no title attribute. Mirrors ResultText.ScoreTooltip.
    private static string ScoreTooltip(ParticipantDayResult r, SplitExportLabels labels)
    {
        if (r.Score is not { } total || r.ScoreBreakdown.Count == 0)
            return string.Empty;

        var ci = System.Globalization.CultureInfo.InvariantCulture;
        var sb = new System.Text.StringBuilder();
        sb.Append(labels.ScoreTooltipHeader);
        foreach (var line in r.ScoreBreakdown)
            sb.Append('\n').Append(string.Format(labels.ScoreTooltipControl, line.Code, line.Points));

        if (r.ScoreGross is { } gross && r.ScorePenalty is { } penalty && penalty > 0)
        {
            sb.Append('\n').Append(string.Format(labels.ScoreTooltipGross, gross));
            sb.Append('\n').Append(string.Format(labels.ScoreTooltipPenalty, penalty));
        }
        if (r.Bonus is { } bonus && bonus != 0)
            sb.Append('\n').Append(string.Format(labels.ScoreTooltipBonus, bonus.ToString("+0;-0", ci)));
        sb.Append('\n').Append(string.Format(labels.ScoreTooltipTotal, total));
        return sb.ToString();
    }

    // The standard language-neutral competition status code (mirrors ResultProtocolBuilder.ShortCode).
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
}
