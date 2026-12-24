namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// A ready-to-render split export for one day: the header text plus a section per group, each carrying its
/// discipline layout and its members' splits. Layer-neutral and already localized — the writer
/// (<c>ISplitHtmlWriter</c>, in DataAccess) only turns this into an HTML document, mirroring how the
/// result protocol's <see cref="ResultProtocolDocument"/> feeds the .docx writer.
/// </summary>
public sealed record SplitExportDocument(
    string Title,
    string Subtitle,
    string CompetitionType,
    string Venue,
    string DateText,
    IReadOnlyList<SplitExportGroup> Groups,
    SplitExportLabels Labels);

/// <summary>
/// One group's section of the split export: its name, course metadata, the layout to render, and its
/// member rows (already ordered placed-first by the builder). <see cref="Layout"/> picks the writer's
/// shape — a set-course table (per-control columns) vs a free-order per-runner passage.
/// </summary>
public sealed record SplitExportGroup(
    string Name,
    SplitsLayout Layout,
    /// <summary>Course length in km, or null when unknown.</summary>
    decimal? DistanceKm,
    /// <summary>Running control count on the course, or null when unknown.</summary>
    int? ControlCount,
    /// <summary>
    /// For a set-course group, the prescribed running controls in order (codes, no start/finish) — the
    /// table's column set. Empty for the scored layout, which lists each runner's own passage instead.
    /// </summary>
    IReadOnlyList<string> Controls,
    /// <summary>True when the group scores points (rogaine), so the writer shows the points columns.</summary>
    bool HasPoints,
    /// <summary>
    /// A relay group: the rows are legs, team by team — the writer shows each runner's team, the running team time under the
    /// leg's result (<see cref="SplitExportRow.CumulativeText"/>) and a heavy line above each team (<see cref="SplitExportRow.StartsTeam"/>).
    /// </summary>
    bool IsRelay,
    IReadOnlyList<SplitExportRow> Rows)
{
    /// <summary>The group's «віднятий час на перегонах», numbered by its course where it has one — the writer marks their columns.</summary>
    public IReadOnlyList<CourseLeg> NeutralLegs { get; init; } = [];

    /// <summary>The line beside the group name, «Віднято час на перегонах: 2→3 (32→33)»; blank for none.</summary>
    public string NeutralLegsText { get; init; } = string.Empty;
}

/// <summary>
/// One participant's split row: their identity and computed result plus the discipline-built
/// <see cref="SplitsView"/> (the passage/course already laid out). The writer reads the splits for the
/// per-control times; the result fields fill the header columns (number, name, result, place, status).
/// </summary>
public sealed record SplitExportRow(
    string Number,
    string FullName,
    string Team,
    /// <summary>Formatted result (time or «бали»), already localized; blank for a non-OK status.</summary>
    string ResultText,
    /// <summary>Formatted place ("1", "2", …) or blank when unplaced.</summary>
    string PlaceText,
    /// <summary>Status text shown for a problem result (DNF/MP/DSQ/…); blank for an OK result.</summary>
    string StatusText,
    /// <summary>True for an OK (placed/ranked) result — drives row styling.</summary>
    bool IsOk,
    /// <summary>
    /// For a scored (rogaine) OK result, the penalty/bonus detail shown under the «Бали» total in the result
    /// cell (e.g. "−3" penalty and "+2" bonus), or empty when neither applies. Lets the cell spell out how
    /// the points net out, matching the participant tables. Blank for a time result or a non-OK status.
    /// </summary>
    string ResultDetail,
    /// <summary>
    /// The «Бали» breakdown tooltip (multi-line) shown as the result cell's <c>title</c> — identical to the
    /// participants table's score tooltip (per-control points, then gross/penalty/bonus/total). Empty when
    /// there is no scored breakdown (no tooltip then).
    /// </summary>
    string ResultTooltip,
    SplitsView Splits)
{
    /// <summary>
    /// The course variant the runner ran: a scatter variant («A») or a relay leg's named course
    /// (<see cref="RelayLegResult.ShownCourseCode"/>). Empty when the group runs one course — the writer shows the
    /// «Варіант» column only when some row of the group has one.
    /// </summary>
    public string Variant { get; init; } = string.Empty;

    /// <summary>A relay leg from the 2nd on: the team's running time after this leg («Наростаючий», Σ counted leg
    /// times); empty on leg 1 (it equals the leg's own result), outside a relay and while the time is unknown.</summary>
    public string CumulativeText { get; init; } = string.Empty;

    /// <summary>The first row of a relay team after another team's rows — the writer draws a heavy line above it.</summary>
    public bool StartsTeam { get; init; }

    /// <summary>
    /// «Віднятий час на перегонах»: per row of <see cref="SplitsView.Passage"/>, what was taken off its leg when it lies in a stretch taken
    /// off the result (<see cref="NeutralLegList.PassageRows"/>), else null — the writer strikes it through (one its limit cut
    /// keeps its time, with the part taken off beside it), leaves it unranked and reads the times
    /// from the start net (<see cref="NeutralLegList.NetElapsed"/>). Empty when nothing was taken off.
    /// </summary>
    public IReadOnlyList<NeutralRow?> NeutralRows { get; init; } = [];

    /// <summary>What the removed legs took off an OK result, shown under it («−10:00»); blank otherwise.</summary>
    public string NeutralText { get; init; } = string.Empty;

    /// <summary>Its hover text, «Віднято часу: −10:00 (32→33)».</summary>
    public string NeutralTooltip { get; init; } = string.Empty;
}

/// <summary>
/// Localized labels and captions the split writer needs, gathered once by the page so the writer
/// (a different layer) stays free of <c>ILocalizationService</c>.
/// </summary>
public sealed record SplitExportLabels(
    string DefaultTitle,
    string ColumnPlace,
    string ColumnName,
    string ColumnNumber,
    string ColumnResult,
    string ColumnFinish,
    string ColumnScore,
    /// <summary>Header of the course-variant column (scatter variant / relay leg course), e.g. "Варіант".</summary>
    string ColumnVariant,
    /// <summary>Caption (hover title) of a relay leg's running team time under its result, e.g. "Наростаючий".</summary>
    string ColumnCumulative,
    string ControlPrefix,
    string DistanceLabel,
    /// <summary>Header for the scored-table per-runner "distance run by chip" column (e.g. "Дист., км").</summary>
    string ColumnDistance,
    string ControlCountLabel,
    string GeneratedLabel,
    /// <summary>«Бали» tooltip header line (e.g. "Бали по КП:").</summary>
    string ScoreTooltipHeader,
    /// <summary>Per-control tooltip line template, "{0}" = code, "{1}" = points (e.g. "КП {0}: +{1}").</summary>
    string ScoreTooltipControl,
    /// <summary>Gross-points tooltip line template, "{0}" = gross (e.g. "Зібрано: {0}").</summary>
    string ScoreTooltipGross,
    /// <summary>Penalty tooltip line template, "{0}" = penalty (e.g. "Штраф: −{0}").</summary>
    string ScoreTooltipPenalty,
    /// <summary>Bonus tooltip line template, "{0}" = signed bonus (e.g. "Бонус: {0}").</summary>
    string ScoreTooltipBonus,
    /// <summary>Total tooltip line template, "{0}" = net total (e.g. "Сума: {0}").</summary>
    string ScoreTooltipTotal,
    /// <summary>Set-course cell tooltip: loss to the leader by overall time, "{0}" = gap (e.g. "Відставання: +{0}").</summary>
    string SplitLossTotal,
    /// <summary>Set-course cell tooltip: loss on this leg, "{0}" = gap (e.g. "На перегоні: +{0}").</summary>
    string SplitLossLeg,
    /// <summary>Detail-panel heading template, "{0}" = runner name, "{1}" = control caption (e.g. "КП-3 (45)").</summary>
    string SplitDetailTitle,
    /// <summary>Detail-panel section caption for the overall (cumulative) figures.</summary>
    string SplitDetailTotal,
    /// <summary>Detail-panel section caption for this single leg's figures.</summary>
    string SplitDetailLeg,
    string SplitDetailTime,
    /// <summary>Detail-panel row caption for a place value.</summary>
    string SplitDetailPlace,
    /// <summary>Detail-panel row caption for the gap to the leader / fastest leg.</summary>
    string SplitDetailGap,
    /// <summary>Detail-panel value shown in the gap row when the runner leads (no gap).</summary>
    string SplitDetailLeader,
    /// <summary>Detail-panel close-button tooltip.</summary>
    string SplitDetailClose,
    /// <summary>Caption of a free-order group's switch that shows / hides the punches that are not on the runner's
    /// course (the greyed ones), e.g. "КП поза дистанцією". Blank ⇒ no switch.</summary>
    string ShowExtraControls = "",
    /// <summary>Caption of a group's removed legs beside its name, e.g. "Віднято час на перегонах". Blank ⇒ no line.</summary>
    string NeutralLegsLabel = "",
    /// <summary>Hover text of a removed leg's cell and column, e.g. "Час цього перегону віднято — у результат він не входить".</summary>
    string NeutralLegTip = "",
    /// <summary>Hover text of a control the team punched too far apart: {0} the gap, {1} the allowed interval.</summary>
    string TeamGapTip = "",
    /// <summary>Hover text of the time taken off under a result: "{0}" = the time, "{1}" = the stretches
    /// (e.g. "Віднято часу: −{0} ({1})").</summary>
    string NeutralTooltip = "",
    /// <summary>The start in a leg's text («С→1»).</summary>
    string StartMark = "S",
    /// <summary>The finish in a leg's text («5→Ф»).</summary>
    string FinishMark = "F",
    /// <summary>A removed leg's limit after its text: "{0}" = the time ("до {0}").</summary>
    string NeutralLimitFormat = "≤{0}",
    /// <summary>Hover text of a leg only partly taken off: "{0}" = the time that does not count.</summary>
    string NeutralPartTip = "");
