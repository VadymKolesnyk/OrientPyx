using System.Globalization;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Lays a computed team standing out as one of its two documents (docs/team-standings-plan.md, stage 4):
/// <list type="bullet">
/// <item>«Підсумковий протокол загальнокомандних результатів» (<see cref="BuildSummary"/>, a
/// <see cref="ResultProtocolDocument"/>) — № | Команда | a column per day | Очки | Місце;</item>
/// <item>«Командний (списочний) протокол» (<see cref="BuildList"/>, a <see cref="SummaryProtocolDocument"/> — the header of
/// the «по сумі днів» protocol) — a section per team («1. м.Київ 1»): № | Прізвище, ім'я | Рік | a band per day («День 1
/// (7 травня)» over Гр. | М | Очки) | Сума, its members, then its bold «Разом» row of day sums. A relay / team-rogaine
/// result shows on its runners' rows (the team's place, an equal share of its points); points that do not count for the
/// team carry «*», explained under the table.</item>
/// </list>
/// Pure: no UI, no files, no localization (the captions come in <see cref="TeamStandingsLabels"/>).
/// </summary>
public static class TeamStandingsDocumentBuilder
{
    /// <summary>A member's points (a day's, or the member's sum) that do not count for the team: a dash.</summary>
    public const string NotCounted = "-";

    /// <summary>The «Підсумковий протокол»: a row per team.</summary>
    public static ResultProtocolDocument BuildSummary(
        TeamStanding standing,
        TeamStandingResult result,
        TeamStandingsHeader header,
        ProtocolOfficialsData officials,
        TeamStandingsLabels labels)
    {
        var columns = new List<string> { labels.ColSequence, labels.ColTeam };
        columns.AddRange(result.Days.Select(d => DayCaption(d, labels)));
        columns.Add(labels.ColPoints);
        columns.Add(labels.ColPlace);

        var rows = result.Teams.Select((team, i) =>
        {
            var cells = new List<string> { (i + 1).ToString(CultureInfo.InvariantCulture), team.Name };
            cells.AddRange(team.DayTotals.Select(Points));
            cells.Add(Points(team.Total));
            cells.Add(TeamPlace(team));
            return new ResultProtocolBodyRow(cells);
        }).ToList();

        return new ResultProtocolDocument
        {
            Orientation = standing.Orientation,
            TableBorders = standing.TableBorders,
            Subtitle = header.Subtitle,
            CompetitionName = header.CompetitionName,
            Title = header.Title.Length > 0 ? header.Title : labels.SummaryTitle,
            DateText = header.DateText,
            CompetitionType = header.CompetitionType,
            Venue = header.Venue,
            // The standing's name under the title («КЧУ (дорослі, юніори)»).
            FilterSummary = standing.Name.Trim(),
            ColumnHeaders = columns,
            ColumnBodyWrap = columns.Select((_, i) => i == 1).ToList(),
            ColumnShrinkPriority = columns.Select((_, i) => i == 1 ? 3 : 1).ToList(),
            Sections = [new ResultProtocolSection { Rows = rows }],
            Officials = ProtocolOfficialsFactory.Build(officials, labels.ChiefJudge, labels.ChiefSecretary, labels.Jury),
            Footer = Footer(standing, labels)
        };
    }

    /// <summary>The «Командний (списочний) протокол»: a section per team with its members.</summary>
    public static SummaryProtocolDocument BuildList(
        TeamStanding standing,
        TeamStandingResult result,
        TeamStandingsHeader header,
        ProtocolOfficialsData officials,
        TeamStandingsLabels labels)
    {
        var leading = new List<SummaryColumnSpec>
        {
            new("Number", labels.ColSequence, BodyWraps: false),
            new("FullName", labels.ColMember, BodyWraps: true),
            new("Year", labels.ColYear, BodyWraps: false),
        };
        var bands = result.Days
            .Select(d => new SummaryDayBand(BandCaption(d, labels), [labels.SubGroup, labels.SubPlace, labels.SubPoints]))
            .ToList();
        var leaf = leading.Count + bands.Count * 3 + 1;
        var wrap = Enumerable.Range(0, leaf).Select(i => i == 1).ToList();
        var shrink = Enumerable.Range(0, leaf).Select(i => i == 1 ? 1 : 2).ToList();

        var sections = new List<SummaryProtocolSection>();
        foreach (var team in result.Teams)
        {
            var rows = new List<IReadOnlyList<string>>();
            for (var m = 0; m < team.Members.Count; m++)
            {
                var member = team.Members[m];
                var cells = new List<string>
                {
                    (m + 1).ToString(CultureInfo.InvariantCulture),
                    member.FullName,
                    member.BirthYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                };
                foreach (var day in member.Days)
                {
                    cells.Add(day?.Group ?? string.Empty);
                    cells.Add(day is null ? string.Empty : PlaceText(day.Place, day.Status, day.OutOfCompetition));
                    // Counted points; a dash for a run whose points the team does not get (or that gave none).
                    cells.Add(day is null ? string.Empty : day is { Counted: true, Points: { } p } ? Points(p) : NotCounted);
                }
                var counted = member.CountedPoints;
                cells.Add(counted > 0 ? Points(counted) : NotCounted);
                rows.Add(cells);
            }

            // «Разом»: the team's day sums and total, bold.
            var total = new List<string> { string.Empty, labels.TeamTotal, string.Empty };
            foreach (var sum in team.DayTotals)
                total.AddRange([string.Empty, string.Empty, Points(sum)]);
            total.Add(Points(team.Total));
            rows.Add(total);

            sections.Add(new SummaryProtocolSection
            {
                // «1. м.Київ 1»; «Одеська (П/К)» out of competition; the name alone without a counted point.
                GroupName = team.Place is { } place ? $"{place}. {team.Name}"
                    : team.OutOfCompetition ? $"{team.Name} ({ParticipantDayResult.OutOfCompetitionMark})"
                    : team.Name,
                Rows = rows,
                BoldRows = [rows.Count - 1],
            });
        }

        return new SummaryProtocolDocument
        {
            Orientation = standing.Orientation,
            TableBorders = standing.TableBorders,
            Subtitle = header.Subtitle,
            CompetitionName = header.CompetitionName,
            Title = header.Title.Length > 0 ? header.Title : labels.ListTitle,
            DateText = header.DateText,
            CompetitionType = header.CompetitionType,
            Venue = header.Venue,
            FilterSummary = standing.Name.Trim(),
            LeadingColumns = leading,
            NameColumnIndex = 1,
            DayBands = bands,
            TotalColumnHeader = labels.ColTotal,
            ColumnBodyWrap = wrap,
            ColumnShrinkPriority = shrink,
            Sections = sections,
            KeepSectionsTogether = true,
            Officials = ProtocolOfficialsFactory.Build(officials, labels.ChiefJudge, labels.ChiefSecretary, labels.Jury),
            Footer = Footer(standing, labels)
        };
    }

    /// <summary>A day's column caption: its date «03.07», else «День N».</summary>
    public static string DayCaption(TeamStandingColumnDay day, TeamStandingsLabels labels) =>
        day.Date is { } date
            ? date.ToString("dd.MM", CultureInfo.InvariantCulture)
            : string.Format(CultureInfo.CurrentCulture, labels.Day, day.Number);

    /// <summary>A day's band caption, as the «по сумі днів» protocol has it: «День 1 (7 травня)», else «День 1».</summary>
    public static string BandCaption(TeamStandingColumnDay day, TeamStandingsLabels labels) =>
        day.Date is { } date
            ? string.Format(CultureInfo.CurrentCulture, labels.DayBand, day.Number, SummaryProtocolBuilder.FormatBandDate(date))
            : string.Format(CultureInfo.CurrentCulture, labels.Day, day.Number);

    /// <summary>Points as the standings print them: two decimals.</summary>
    public static string Points(decimal value) => PointsTable.Format(value);

    // The place, «П/К» for a team out of competition, nothing for a team without a counted point.
    private static string TeamPlace(TeamStandingTeam team) =>
        team.Place?.ToString(CultureInfo.InvariantCulture)
        ?? (team.OutOfCompetition ? ParticipantDayResult.OutOfCompetitionMark : string.Empty);

    private static ProtocolFooter? Footer(TeamStanding standing, TeamStandingsLabels labels) =>
        standing.PageFooter
            ? ProtocolFooterFactory.Build(labels.FooterSoftwareName, labels.FooterGeneratedLabel, labels.FooterPageLabel)
            : null;

    // A place, «П/К» out of competition, else the status code (DNS, MP…); nothing for a runner not read out.
    private static string PlaceText(int? place, FinishStatus status, bool outOfCompetition) =>
        place is { } p ? p.ToString(CultureInfo.InvariantCulture)
        : outOfCompetition && status == FinishStatus.Ok ? ParticipantDayResult.OutOfCompetitionMark
        : PluginReportDocumentBuilder.Format(status);
}
