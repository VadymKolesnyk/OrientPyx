using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// How a finish-read row's «Id» cell is highlighted, chosen from the finish status:
/// <see cref="MissingPunch"/> (red) for MP, <see cref="OtherIssue"/> (yellow) for any other non-OK
/// status, and <see cref="None"/> for a clean / no-status read.
/// </summary>
public enum StatusHighlight
{
    None,
    MissingPunch,
    OtherIssue,
}

/// <summary>
/// One read-only row in the finish-read log: the log sequence id, the chip number, and — when a
/// participant on the current day holds that chip — their number, full name and group. An unrecognised
/// chip (held by nobody on the day) shows a localized "невідомий" marker instead.
/// </summary>
public sealed class FinishReadRowViewModel : ObservableObject
{
    private FinishReadoutRow _row;
    private readonly ILocalizationService _localization;

    public FinishReadRowViewModel(FinishReadoutRow row, ILocalizationService localization)
    {
        _row = row;
        _localization = localization;
    }

    /// <summary>
    /// Replaces the wrapped read-out with a freshly-read one (same id) and re-raises every display property that
    /// changed. A row whose record is unchanged raises nothing, so a live refresh repaints only what moved — a
    /// re-ranked place, a status override made elsewhere, a resolved chip.
    /// </summary>
    public void Apply(FinishReadoutRow row)
    {
        if (_row == row)
            return;

        var before = Snapshot();
        _row = row;
        var after = Snapshot();
        foreach (var (name, value) in after)
            if (!Equals(before[name], value))
                OnPropertyChanged(name);
    }

    // Every bound property with its current value, so Apply can raise exactly the ones that changed.
    private Dictionary<string, object?> Snapshot() => new()
    {
        [nameof(Order)] = Order,
        [nameof(ChipNumber)] = ChipNumber,
        [nameof(CollectRentalChip)] = CollectRentalChip,
        [nameof(CollectRentalChipTooltip)] = CollectRentalChipTooltip,
        [nameof(StartTimeText)] = StartTimeText,
        [nameof(FinishTimeText)] = FinishTimeText,
        [nameof(ElapsedText)] = ElapsedText,
        [nameof(ElapsedTooltip)] = ElapsedTooltip,
        [nameof(IsKnown)] = IsKnown,
        [nameof(IsUnknown)] = IsUnknown,
        [nameof(IsRowAlert)] = IsRowAlert,
        [nameof(CanSwapChips)] = CanSwapChips,
        [nameof(ParticipantNumber)] = ParticipantNumber,
        [nameof(FullName)] = FullName,
        [nameof(GroupName)] = GroupName,
        [nameof(TeamName)] = TeamName,
        [nameof(StartTimeTooltip)] = StartTimeTooltip,
        [nameof(ScoreText)] = ScoreText,
        [nameof(ScoreTooltip)] = ScoreTooltip,
        [nameof(ScoreSort)] = ScoreSort,
        [nameof(PlaceText)] = PlaceText,
        [nameof(PlaceMedal)] = PlaceMedal,
        [nameof(PlaceTooltip)] = PlaceTooltip,
        [nameof(GapText)] = GapText,
        [nameof(StatusText)] = StatusText,
        [nameof(StatusDetail)] = StatusDetail,
        [nameof(StatusIsBad)] = StatusIsBad,
        [nameof(Highlight)] = Highlight,
        [nameof(StatusHighlightTooltip)] = StatusHighlightTooltip,
        [nameof(StatusIsManual)] = StatusIsManual,
        [nameof(StatusIsManualOk)] = StatusIsManualOk,
    };

    /// <summary>Stable identity for the grid (the readout's entity id).</summary>
    public Guid Id => _row.Id;

    /// <summary>The per-day log sequence number, shown as the "Id" column.</summary>
    public int Order => _row.Order;

    public string ChipNumber => _row.ChipNumber;

    /// <summary>
    /// True when this row's chip is a rental chip the runner should hand back now — it's the last day
    /// they use it. Drives the chip cell's "collect the rental chip" highlight + tooltip.
    /// </summary>
    public bool CollectRentalChip => _row.CollectRentalChip;

    /// <summary>Tooltip for a highlighted rental-chip cell (blank unless flagged, which suppresses the tip).</summary>
    public string CollectRentalChipTooltip =>
        _row.CollectRentalChip ? _localization.Get("FinishRead.Chip.CollectRental") : string.Empty;

    /// <summary>
    /// Start time as "HH:mm:ss" in local time, or blank when none is known. For a recognised chip this is
    /// the resolved start used for evaluation (chip read-out start, else the assigned start); for an
    /// unrecognised chip — which has no resolved start — it falls back to the raw start the readout file
    /// carried, so an unknown chip still shows the start it was read with.
    /// </summary>
    public string StartTimeText => (_row.ResolvedStartTime ?? _row.StartTime) is { } t
        ? t.ToLocalTime().ToString("HH:mm:ss")
        : string.Empty;

    /// <summary>Finish time as "HH:mm:ss" in local time, or blank when the readout carried none.</summary>
    public string FinishTimeText =>
        _row.FinishTime is { } t ? t.ToLocalTime().ToString("HH:mm:ss") : string.Empty;

    /// <summary>Result (finish − start) as "H:mm:ss" (with the tenths that break a tie of seconds with another
    /// place), or blank when either time is unknown.</summary>
    public string ElapsedText => _row.FinishBeforeStart
        ? _localization.Get(ParticipantDayResult.FinishBeforeStartReason)
        : ShownTime.Result(_row.Elapsed, _row.TimeDecimals);

    /// <summary>What the group's «віднятий час на перегонах» took off this read-out (already out of the result).</summary>
    public NeutralDeduction Neutral => _row.Neutral;

    /// <summary>
    /// Hover text of the result cell when «віднятий час на перегонах» took time off: the time on the course, the time taken off with
    /// its stretches, the result. Null — no tooltip — otherwise.
    /// </summary>
    public string? ElapsedTooltip
    {
        get
        {
            if (_row.FinishBeforeStart)
                return FinishBeforeStartHint;
            var clock = ClockOffsetTexts.Applied(_row.ClockOffsets, _localization);
            if (!_row.Neutral.Any || _row.Elapsed is not { } elapsed)
                return clock;
            var start = _localization.Get("NeutralLegs.StartMark");
            var finish = _localization.Get("NeutralLegs.FinishMark");
            var legs = string.Join(", ", _row.Neutral.Legs.Select(l => NeutralLegList.Describe(l, start, finish)));
            var lines = new List<string>
            {
                string.Format(_localization.Get("FinishRead.Neutral.Tooltip.Raw"),
                    ShownTime.Result(elapsed + _row.Neutral.Total, _row.TimeDecimals)),
                string.Format(_localization.Get("FinishRead.Neutral.Tooltip.Taken"), ShownTime.Span(_row.Neutral.Total), legs),
                string.Format(_localization.Get("FinishRead.Neutral.Tooltip.Result"), ElapsedText)
            };
            if (clock is not null)
                lines.Add(clock);
            return string.Join('\n', lines);
        }
    }

    /// <summary>The day's station clock offsets that moved this read-out's times.</summary>
    public IReadOnlyList<ClockOffsetEntry> ClockOffsets => _row.ClockOffsets;

    public bool IsKnown => _row.IsKnown;

    /// <summary>True for an unrecognised chip — drives the row's red highlight.</summary>
    public bool IsUnknown => !_row.IsKnown;

    /// <summary>The whole row is highlighted: an unknown chip, or a run that finished before it started.</summary>
    /// <summary>Relay: the exchange of chips with the previous leg offered in «Дії»; null = no button.</summary>
    public RelayChipSwap? ChipSwap => _row.ChipSwap;

    public bool CanSwapChips => _row.ChipSwap is not null;

    public bool IsRowAlert => IsUnknown || _row.FinishBeforeStart;

    // What to check: the start time, or in a relay (leg 2 and on) the chips of the two legs.
    private string FinishBeforeStartHint => _localization.Get(_row.RelayLeg is > 1
        ? "FinishRead.FinishBeforeStart.RelayHint"
        : "FinishRead.FinishBeforeStart.Hint");

    /// <summary>Participant bib number when known; otherwise blank.</summary>
    public string ParticipantNumber => _row.ParticipantNumber;

    /// <summary>Full name when known; otherwise the localized "unknown chip" marker.</summary>
    public string FullName => _row.IsKnown ? _row.FullName : _localization.Get("FinishRead.Unknown");

    /// <summary>Group when known; otherwise blank. A relay leg adds its named course — «Ч21 · B» (Р-44); the team
    /// is a column of its own (<see cref="TeamName"/>) and the team/leg number is the «Номер» «100.2».</summary>
    public string GroupName => _row.RelayCourseCode is { Length: > 0 } course
        ? _row.GroupName + " · " + course
        : _row.GroupName;

    /// <summary>Relay: the runner's team name («Команда» column, shown on a day with relay teams); blank otherwise.</summary>
    public string TeamName => _row.RelayTeamName;

    /// <summary>Hover text of the start cell: the leg started from the group's restart (Р-29); null — no tooltip — else.</summary>
    public string? StartTimeTooltip => _row.RelayRestarted ? _localization.Get("FinishRead.Relay.RestartTooltip") : null;

    /// <summary>
    /// «Бали» for a point-scoring row: the total, and with an over-time penalty or a «Бонус» the sum spelled out from
    /// the collected points — «7 (10 − 3)» (penalty), «12 (10 + 2)» (bonus), «9 (10 − 3 + 2)» (both); a zero part is
    /// left out. Blank when the discipline doesn't score points.
    /// </summary>
    public string ScoreText =>
        _row.Score is { } score
            ? ScoreFormula.Format(score + (_row.Bonus ?? 0), _row.Penalty ?? 0, _row.Bonus ?? 0)
            : string.Empty;

    /// <summary>
    /// Hover text of the «Бали» cell: the collected points, the over-time penalty and the «Бонус» one per line (a zero
    /// one left out), then the total. Null — no tooltip — when there is neither a penalty nor a bonus to explain.
    /// </summary>
    public string? ScoreTooltip
    {
        get
        {
            if (_row.Score is not { } score)
                return null;
            var penalty = _row.Penalty ?? 0;
            var bonus = _row.Bonus ?? 0;
            if (penalty == 0 && bonus == 0)
                return null;
            var lines = new List<string> { string.Format(_localization.Get("FinishRead.Score.Tooltip.Base"), score + penalty) };
            if (penalty != 0)
                lines.Add(string.Format(_localization.Get("Participants.Score.Tooltip.Penalty"), penalty));
            if (bonus != 0)
                lines.Add(string.Format(_localization.Get("Participants.Score.Tooltip.Bonus"),
                    bonus.ToString("+0;-0", CultureInfo.InvariantCulture)));
            lines.Add(string.Format(_localization.Get("Participants.Score.Tooltip.Total"), score + bonus));
            return string.Join('\n', lines);
        }
    }

    /// <summary>The total «Бали» (with the bonus) for sorting the column; null when the row scores nothing.</summary>
    public int? ScoreSort => _row.Score is { } score ? score + (_row.Bonus ?? 0) : null;

    /// <summary>The participant's 1-based place within their group on the day; blank when no place could be
    /// assigned (unknown chip, non-OK status, out-of-competition runner).</summary>
    public string PlaceText => _row.Place is { } p ? p.ToString() : string.Empty;

    /// <summary>The medal rank of a podium place — 1/2/3 → gold/silver/bronze — or 0 for any other place
    /// (or none). Drives the place cell's highlight badge.</summary>
    public int PlaceMedal => _row.Place is 1 or 2 or 3 ? _row.Place.Value : 0;

    /// <summary>Hover for the place of a re-read chip's earlier read-out: the place is the latest read-out's (the one
    /// the results count), not this row's. Null otherwise, which shows no tooltip.</summary>
    public string? PlaceTooltip => _row.PlaceFromOrder is { } order
        ? string.Format(_localization.Get("FinishRead.Place.FromLaterReadout"), order)
        : null;

    /// <summary>Loss to the group leader as "+H:mm:ss" for a placed runner behind the leader; blank for the
    /// leader themselves, a non-placed row, or a scoring day (no result time).</summary>
    public string GapText => _row.Gap is { } g && g > TimeSpan.Zero
        ? "+" + ShownTime.Result(g, _row.TimeDecimals)
        : string.Empty;

    /// <summary>
    /// Short status code shown in the status column (OK / MP / OVT / DNF / DNS / DSQ). "OK" shows ONLY for a
    /// manual "cleared to OK" ruling — a computed (automatic) OK stays blank, since the plain result already
    /// conveys a clean finish. Blank too when there is no status (unknown chip, or a discipline that doesn't
    /// evaluate finishes yet).
    /// </summary>
    public string StatusText => _row.Status switch
    {
        FinishStatus.Ok => _row.IsManualStatus ? "OK" : string.Empty,
        FinishStatus.Mp => "MP",
        FinishStatus.Ovt => "OVT",
        FinishStatus.Dnf => "DNF",
        FinishStatus.Dns => "DNS",
        FinishStatus.Dsq => "DSQ",
        _ => string.Empty
    };

    /// <summary>
    /// Tooltip detail for the status: for MP, the localized wording of the strategy's detail — «бракує КП N»
    /// for an order-judged course, «взято КП менше за мінімум: N/M» for за вибором по кількості КП;
    /// otherwise blank.
    /// </summary>
    public string StatusDetail => _row.Status == FinishStatus.Mp && _row.StatusDetail.Length > 0
        ? FormattedDetail()
        : string.Empty;

    // The MP detail worded per the strategy's detail kind (the count format never says "wrong order",
    // since a free-choice course judges no order).
    private string FormattedDetail() => string.Format(
        _localization.Get(_row.StatusDetailKind switch
        {
            FinishDetailKind.ControlCount => "FinishRead.Status.CountDetail",
            FinishDetailKind.CourseNotAssigned => "FinishRead.Status.NoCourseDetail",
            _ => "FinishRead.Status.MpDetail"
        }),
        _row.StatusDetail);

    /// <summary>
    /// True when the row carries a non-OK status (MP / OVT / DNF / DNS / DSQ) — drives the red tint on
    /// the status cell. A missing status (<see cref="FinishStatus.None"/>) and OK both read false.
    /// </summary>
    public bool StatusIsBad => _row.Status is not (FinishStatus.None or FinishStatus.Ok);

    /// <summary>
    /// The highlight kind for the row's «Id» cell, driven by the finish status: red for a missing punch
    /// (MP), yellow for any other non-OK status (OVT / DNF / DNS / DSQ), and none for OK / no status —
    /// so a problem read is spotted at a glance at the finish desk. See <see cref="StatusHighlightTooltip"/>.
    /// </summary>
    public StatusHighlight Highlight => _row.Status switch
    {
        FinishStatus.Mp => StatusHighlight.MissingPunch,
        FinishStatus.None or FinishStatus.Ok when _row.FinishBeforeStart => StatusHighlight.OtherIssue,
        FinishStatus.None or FinishStatus.Ok => StatusHighlight.None,
        _ => StatusHighlight.OtherIssue,
    };

    /// <summary>
    /// Tooltip explaining why the «Id» cell is highlighted: the localized status name (and, for MP, the
    /// missing-control detail). Blank when the cell isn't highlighted (OK / no status), which suppresses
    /// the tooltip.
    /// </summary>
    public string StatusHighlightTooltip => _row.Status switch
    {
        FinishStatus.Mp => _row.StatusDetail.Length > 0
            ? FormattedDetail()
            : _localization.Get("FinishRead.Status.Full.Mp"),
        FinishStatus.Ovt => _localization.Get("FinishRead.Status.Full.Ovt"),
        FinishStatus.Dnf => _localization.Get("FinishRead.Status.Full.Dnf"),
        FinishStatus.Dns => _localization.Get("FinishRead.Status.Full.Dns"),
        FinishStatus.Dsq => _localization.Get("FinishRead.Status.Full.Dsq"),
        _ => _row.FinishBeforeStart ? FinishBeforeStartHint : string.Empty,
    };

    /// <summary>
    /// True when the shown status is a judge's manual override rather than the discipline's computed value —
    /// drives the status cell's bold weight so a hand-set status stands out.
    /// </summary>
    public bool StatusIsManual => _row.IsManualStatus;

    /// <summary>
    /// True when the status is a manual override to OK — drives the status cell's green colour (a manual
    /// "cleared to OK" ruling), while any other manual status stays red like the computed bad statuses.
    /// </summary>
    public bool StatusIsManualOk => _row.IsManualStatus && _row.Status == FinishStatus.Ok;
}
