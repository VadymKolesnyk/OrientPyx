using System.Collections.Generic;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// Builds the flat (non-banded) column set for the day-mode participants table so it can reuse
/// <see cref="SheetTable"/> without the roster's per-day banding. Every column is a single-column
/// <see cref="SheetBand.BandKind.Identity"/> band, giving a plain one-tier header. Cells bind
/// directly on <see cref="ParticipantDayRowViewModel"/> (each row already represents one day).
/// </summary>
public sealed class DayColumnBuilder
{
    // The tint of a plugin result cell the plugin flags (ResultColumnDef.Problem) — the duplicate-chip red.
    private static readonly Avalonia.Media.ISolidColorBrush ProblemBrush =
        new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x55, 0xDC, 0x26, 0x26));

    /// <summary>
    /// The amber tint of a chip cell whose SportIdent card model cannot hold the group's course (see
    /// <see cref="SiCard"/>). Amber, not red: the chip text itself turns red for a non-rental number, and
    /// the two must stay readable together. Shared with the roster's chip columns.
    /// </summary>
    public static readonly Avalonia.Media.ISolidColorBrush ChipCapacityBrush =
        new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x66, 0xF5, 0x9E, 0x0B));

    /// <summary>
    /// The amber tint of a group cell of a participant who runs the day with no group on it («без групи») — the
    /// same amber as «Кількість карт»'s «(без групи)» row. Shared with the roster's group columns (through
    /// <see cref="Behaviors.GroupCellHighlight"/>).
    /// </summary>
    public static readonly Avalonia.Media.ISolidColorBrush NoGroupBrush =
        new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x55, 0xF5, 0x9E, 0x0B));

    /// <summary>
    /// The green tint of the roster's «Номер» cell once the participant has been through registration
    /// («Мандатку пройдено», <see cref="ParticipantRosterRowViewModel.CheckedIn"/>).
    /// </summary>
    public static readonly Avalonia.Media.ISolidColorBrush CheckedInBrush =
        new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(0x66, 0x22, 0xC5, 0x5E));

    private readonly ILocalizationService _loc;

    public DayColumnBuilder(ILocalizationService localization)
    {
        _loc = localization;
    }

    /// <summary>
    /// Builds the day-grid bands. The team columns («Команда», «Номер команди») are included when the day has teams
    /// (<paramref name="showTeam"/> — rogaine or relay), the leg ones on a relay day (<paramref name="showRelay"/>);
    /// rebuild when the discipline changes.
    /// Existing <paramref name="previous"/> bands carry user-set widths forward.
    /// </summary>
    public IReadOnlyList<SheetBand> Build(
        bool showTeam,
        bool showScore,
        IReadOnlyList<EntryFeeDiscount> discounts,
        bool raisedFeeEnabled,
        bool paymentPerDay,
        IReadOnlyList<SheetBand>? previous,
        IReadOnlyList<ResultColumnDef>? resultColumns = null,
        IReadOnlyList<BusinessLogic.Models.CustomField>? customFields = null,
        bool showRelay = false,
        bool showRankings = false)
    {
        var bands = new List<SheetBand>();

        var numberBand = Identity(SheetCellKind.IdentityText, "Participants.Col.Number", nameof(ParticipantDayRowViewModel.Number), fixedWidth: 70);
        numberBand.Columns[0].ShowCount = true; // the status bar renders the row count under «Номер»
        numberBand.Columns[0].UniqueValues = true; // numbers are unique per competition: the fill handle counts on
        bands.Add(numberBand);
        // Relay day (Р-23): the leg number «100.2» right beside the runner's own «Номер» — the two are different
        // numbers. Read-only (it follows the team's number and the leg), searchable and filterable (Р-24).
        if (showRelay)
            bands.Add(RelayBand(RosterField.Relay, "Participants.Col.RelayBib"));
        bands.Add(Identity(SheetCellKind.IdentityText, "Participants.Col.FullName", nameof(ParticipantDayRowViewModel.FullName), fixedWidth: 220));
        // Rank: a combo bound on the row (RankOptions/SelectedRank); sorted by the selected label.
        bands.Add(Identity(SheetCellKind.RowRank, "Participants.Col.Rank", path: string.Empty,
            sortPath: $"{nameof(ParticipantDayRowViewModel.SelectedRank)}.{nameof(RankOption.Label)}"));
        bands.Add(Identity(SheetCellKind.IdentityText, "Participants.Col.Coach", nameof(ParticipantDayRowViewModel.Coach)));
        bands.Add(Identity(SheetCellKind.BirthDate, "Participants.Col.BirthDate", nameof(ParticipantDayRowViewModel.BirthDate), fixedWidth: 160));

        // Region / Club (competition-level combos bound on the row), sorted by their labels.
        bands.Add(Identity(SheetCellKind.RowRegion, "Participants.Col.Region", path: string.Empty,
            sortPath: $"{nameof(ParticipantDayRowViewModel.SelectedRegion)}.{nameof(RegionOption.Label)}"));
        bands.Add(Identity(SheetCellKind.RowClub, "Participants.Col.Club", path: string.Empty,
            sortPath: $"{nameof(ParticipantDayRowViewModel.SelectedClub)}.{nameof(ClubOption.Label)}"));
        bands.Add(Identity(SheetCellKind.RowDussh, "Participants.Col.Dussh", path: string.Empty,
            sortPath: $"{nameof(ParticipantDayRowViewModel.SelectedDussh)}.{nameof(DusshOption.Label)}"));

        // Competition-level text + boolean participant fields.
        bands.Add(Identity(SheetCellKind.IdentityText, "Participants.Col.Representative", nameof(ParticipantDayRowViewModel.Representative)));
        bands.Add(Identity(SheetCellKind.IdentityText, "Participants.Col.FsouCode", nameof(ParticipantDayRowViewModel.FsouCode)));
        bands.Add(Identity(SheetCellKind.IdentityBool, "Participants.Col.IsFsouMember", nameof(ParticipantDayRowViewModel.IsFsouMember), fixedWidth: 110));
        // In per-day payment mode the cell edits THIS day's payment; otherwise the one competition-level
        // value. Either way it is compared against PaymentBase, which follows the same mode.
        var paymentPath = paymentPerDay
            ? nameof(ParticipantDayRowViewModel.DayPayment)
            : nameof(ParticipantDayRowViewModel.Payment);
        var paymentBand = Identity(SheetCellKind.PaymentText, "Participants.Col.Payment", paymentPath);
        ConfigurePaymentColumn(paymentBand.Columns[0], nameof(ParticipantDayRowViewModel.PaymentStatusKey), paymentPath);
        paymentBand.Columns[0].SummaryOwedPath = nameof(ParticipantDayRowViewModel.PaymentBase);
        bands.Add(paymentBand);
        bands.Add(Identity(SheetCellKind.IdentityText, "Participants.Col.Note", nameof(ParticipantDayRowViewModel.Note), fixedWidth: 180));

        // This day's group (combo bound directly on the row) and chip (free text, unique per day).
        // Sorted and filtered by the shown text, so «без групи» (amber) is a value of its own in the filter. Red: a relay
        // leg number «за номером етапу» without a course the results can use.
        var groupBand = Identity(SheetCellKind.RowGroup, "Participants.Col.Group", path: string.Empty,
            sortPath: nameof(ParticipantDayRowViewModel.GroupLabel));
        groupBand.Columns[0].CellBackgroundBrushPath = nameof(ParticipantDayRowViewModel.GroupTint);
        groupBand.Columns[0].CellBackgroundBrushConverter = Behaviors.GroupCellHighlight.Instance;
        groupBand.Columns[0].CellBackgroundTooltipPath = nameof(ParticipantDayRowViewModel.GroupTooltip);
        bands.Add(groupBand);
        // A day with teams: «Команда» (the team's name), «Номер команди» (the team's own number — a change is asked) and,
        // in a relay, «Етап» (a teammate's leg swaps the two) — edited here as well as on «Команди».
        if (showTeam || showRelay)
        {
            bands.Add(RelayBand(RosterField.RelayTeam, "Participants.Col.RelayTeamName"));
            bands.Add(RelayBand(RosterField.RelayTeamNumber, "Participants.Col.RelayTeam"));
        }
        if (showRelay)
            bands.Add(RelayBand(RosterField.RelayLeg, "Participants.Col.RelayLeg"));
        var chipBand = Identity(SheetCellKind.ChipText, "Participants.Col.Chip", nameof(ParticipantDayRowViewModel.Chip));
        chipBand.Columns[0].UniqueValues = true; // a chip is one runner's per day: the fill handle counts on
        // Right-click offers the rental toggle; the filter's «За станом» — орендний / не орендний / без чіпа.
        ConfigureRentalChipColumn(chipBand.Columns[0]);
        // Amber-tint a chip whose SportIdent model holds fewer punches than the group's course has controls;
        // the tooltip names the model, its capacity and the course length.
        chipBand.Columns[0].CellBackgroundPath = nameof(ParticipantDayRowViewModel.ChipTooSmall);
        chipBand.Columns[0].CellBackgroundBrush = ChipCapacityBrush;
        chipBand.Columns[0].CellBackgroundTooltipPath = nameof(ParticipantDayRowViewModel.ChipCapacityTooltip);
        bands.Add(chipBand);
        // This day's start time (HH:mm text) and out-of-competition flag.
        bands.Add(Identity(SheetCellKind.StartTimeText, "Participants.Col.StartTime", nameof(ParticipantDayRowViewModel.StartTimeText), fixedWidth: 100,
            sortPath: nameof(ParticipantDayRowViewModel.StartTime)));
        bands.Add(Identity(SheetCellKind.IdentityBool, "Participants.Col.OutOfCompetition", nameof(ParticipantDayRowViewModel.OutOfCompetition), fixedWidth: 64));

        // The competition's additional participant fields (Р-13), one column each.
        CustomFieldColumns.Append(bands, customFields, _loc);

        // Result columns (computed from the finish read-outs). Actual start / finish / result time / place
        // are read-only; status is an editable override. «Бали» (score) only on a point-scoring day.
        bands.Add(Identity(SheetCellKind.RowResultText, "Participants.Col.ActualStart", nameof(ParticipantDayRowViewModel.ActualStartText), fixedWidth: 100));
        bands.Add(Identity(SheetCellKind.RowResultText, "Participants.Col.Finish", nameof(ParticipantDayRowViewModel.FinishText), fixedWidth: 100));
        var statusBand = Identity(SheetCellKind.RowStatus, "Participants.Col.ResultStatus", path: string.Empty,
            sortPath: $"{nameof(ParticipantDayRowViewModel.SelectedStatus)}.{nameof(FinishStatusOption.Label)}", fixedWidth: 90);
        // Filter on the effective status text the cell actually shows (the short code — OK/MP/…, blank when
        // none), not the dropdown's "auto" label, so filtering matches what's on screen and an "is empty"
        // filter catches an on-course runner (no computed status yet). Used by the dashboard "На дистанції"
        // drill-in (no finish + no actual start + no status).
        statusBand.Columns[0].FilterPath = nameof(ParticipantDayRowViewModel.ResultStatusText);
        bands.Add(statusBand);
        bands.Add(Identity(SheetCellKind.RowResultText, "Participants.Col.Result", nameof(ParticipantDayRowViewModel.ResultText_), fixedWidth: 100));
        bands.Add(Identity(SheetCellKind.RowResultText, "Participants.Col.Place", nameof(ParticipantDayRowViewModel.PlaceText),
            sortPath: nameof(ParticipantDayRowViewModel.PlaceSort), fixedWidth: 70));
        // «Інші заліки»: the team's places besides its own group's, on a day that ranks teams together.
        if (showRankings)
            bands.Add(Identity(SheetCellKind.RowResultText, "ResultColumn.RankingPlaces",
                nameof(ParticipantDayRowViewModel.OtherRankingsText), fixedWidth: 170));
        if (showScore)
        {
            // Editable points correction («Бонус») sits before the computed «Бали», so the cause reads left
            // of the effect. A signed-integer cell with fill-down paste straight to the row's BonusText.
            var bonusBand = Identity(SheetCellKind.RowBonus, "Participants.Col.Bonus", nameof(ParticipantDayRowViewModel.BonusText),
                sortPath: nameof(ParticipantDayRowViewModel.BonusSort), fixedWidth: 80);
            bands.Add(bonusBand);

            var scoreBand = Identity(SheetCellKind.RowResultText, "Participants.Col.Score", nameof(ParticipantDayRowViewModel.ScoreText),
                sortPath: nameof(ParticipantDayRowViewModel.ScoreSort), fixedWidth: 70);
            scoreBand.Columns[0].ToolTipPath = nameof(ParticipantDayRowViewModel.ScoreTooltip);
            bands.Add(scoreBand);
        }

        // A plugin discipline's own result columns, read-only, values from the result's Extra. The header is
        // already a localization key (the plugin's strings are registered under its id).
        foreach (var column in resultColumns ?? [])
        {
            var band = Identity(SheetCellKind.RowResultText, column.Label,
                $"{nameof(ParticipantDayRowViewModel.ResultExtras)}[{column.Key}]");
            band.Columns[0].Key = "result:" + column.Key;
            if (column.Problem is not null)
            {
                // A value the plugin flags (e.g. a coefficient it could not determine, Р-48) is tinted red.
                band.Columns[0].CellBackgroundPath = $"{nameof(ParticipantDayRowViewModel.ResultProblems)}[{column.Key}]";
                band.Columns[0].CellBackgroundBrush = ProblemBrush;
            }
            bands.Add(band);
        }

        // Ranking points («Очки»), computed from the group's effective points rule — shown on every day
        // (any discipline can have a rule assigned), read-only. Blank when no rule applies / not rankable.
        bands.Add(Identity(SheetCellKind.RowResultText, "Participants.Col.Points", nameof(ParticipantDayRowViewModel.PointsText),
            sortPath: nameof(ParticipantDayRowViewModel.PointsSort), fixedWidth: 70));

        // Awarded sports rank («Виконаний розряд», Додаток 90), computed per group from its rank level and
        // the qualification table — read-only. Blank when the group awards no ranks / not rankable.
        bands.Add(Identity(SheetCellKind.RowResultText, "Participants.Col.AwardedRank", nameof(ParticipantDayRowViewModel.AwardedRankText), fixedWidth: 120));

        // Entry-fee tail: raised-fee flag (when enabled), one column per discount, then the total. The day
        // grid shows exactly one day, so its flag column is the right editor in BOTH payment modes — the
        // row hands the edit to whichever level is in force (paymentPerDay: false keeps the column here).
        // The total column shows only this day's share of the fee (singleDay).
        EntryFeeColumns.Append(bands, _loc, discounts, raisedFeeEnabled, paymentPerDay: false, singleDay: true);

        // Trailing delete action. A PickerLabel + stable Key make it hideable from the columns picker.
        var actions = new SheetColumn(SheetCellKind.Actions)
        {
            Width = 48,
            WidthCapped = true,
            MinWidth = 48,
            Key = "actions",
            PickerLabel = _loc.Get("Participants.Col.Actions"),
        };
        bands.Add(new SheetBand(SheetBand.BandKind.Identity, [actions]) { Header = string.Empty });

        CarryWidths(previous, bands);
        return bands;
    }

    /// <summary>
    /// Points the payment column's filter at the row's payment-status token and enables the "by status"
    /// filter mode (empty / over / under / equal / not-a-number). Sort stays on the raw payment text.
    /// The status bar sums the (numeric) payment text via <paramref name="paymentPath"/> and shows a
    /// paid/owed breakdown tooltip against the per-row total fee (<see cref="ParticipantRosterRowViewModel.TotalEntryFee"/>).
    /// Shared by the day grid and the roster.
    /// </summary>
    internal static void ConfigurePaymentColumn(SheetColumn col, string statusKeyPath, string paymentPath)
    {
        col.FilterPath = statusKeyPath;
        col.StatusFilter = true;
        col.SummaryPath = paymentPath;
        // Filter is by status token, but copy must yield the actual payment amount, not "Equal"/"Empty".
        col.CopyPath = paymentPath;
        // Both row VMs expose the numeric computed total fee used for the still-owed tooltip line.
        col.SummaryOwedPath = nameof(ParticipantRosterRowViewModel.TotalEntryFee);
    }

    /// <summary>
    /// Marks a chip column: the right-click rental toggle and the filter's «За станом» mode — «Орендний» /
    /// «Не орендний» / «Без чіпа» by the table's rental-chip database (<see cref="RentalChipStatus"/>), the by-values
    /// and by-condition modes staying on the chip numbers. <paramref name="chipsPath"/> lists the chips to judge
    /// when the cell's own value is not enough (the roster: the member days' chips, none on a day not run).
    /// Shared by the day grid and the roster.
    /// </summary>
    internal static void ConfigureRentalChipColumn(SheetColumn col, string? chipsPath = null)
    {
        col.RentalChipColumn = true;
        col.StatusFilter = true;
        col.RentalStatusFilter = true;
        col.StatusOptions = RentalChipStatus.FilterOptions;
        col.StatusPath = chipsPath ?? string.Empty;
    }

    // A relay column of the day grid, bound to the row's Relay.<path> (see RelayColumns). Keyed off the header key, as
    // the relay columns always were, so a saved view (hidden / order / width) still applies.
    private SheetBand RelayBand(RosterField field, string headerKey)
    {
        var header = _loc.Get(headerKey);
        var column = RelayColumns.Column(field, header, $"id:{headerKey}", header,
            nameof(ParticipantDayRowViewModel.Relay) + ".", dayPrefix: null, RelayColumns.Width(field));
        return new SheetBand(SheetBand.BandKind.Identity, [column]) { Header = header };
    }

    private SheetBand Identity(SheetCellKind kind, string headerKey, string path, double? fixedWidth = null, string? sortPath = null)
    {
        var header = _loc.Get(headerKey);
        var col = new SheetColumn(kind)
        {
            Header = header,
            ShortHeader = ShortHeaders.For(headerKey, _loc),
            IdentityPath = path,
            SortPath = sortPath ?? path,
            // Key off the header KEY (stable across languages) so a hidden column survives a language
            // change; the picker shows the localized header.
            Key = $"id:{headerKey}",
            PickerLabel = header,
            // Plain editable text columns (number, name, chip, payment, start time, bonus, …) and the bool
            // flags support fill-down paste straight to their bound property (one clipboard line per row,
            // like the roster — see RosterColumnBuilder). Combos / dates keep single-cell paste. The chip
            // goes through the row's own confirm-reassign callback on every write, so a pasted column is
            // resolved row by row exactly like typed values.
            PastePath = kind is SheetCellKind.IdentityText or SheetCellKind.PaymentText or SheetCellKind.ChipText
                or SheetCellKind.StartTimeText or SheetCellKind.RowBonus or SheetCellKind.IdentityBool
                or SheetCellKind.BirthDate ? path : null,
            CheckPaste = kind is SheetCellKind.IdentityBool,
        };
        if (fixedWidth is { } w)
        {
            col.Width = w;
            col.WidthCapped = true;
        }
        ConfigureComboPaste(col);
        return new SheetBand(SheetBand.BandKind.Identity, [col]) { Header = col.Header };
    }

    // For the row-bound combo columns (group/region/club/ДЮСШ/rank/status), set the combo-paste
    // descriptor so a paste resolves to an option by exact label match and only then changes the
    // selection — mirroring the items/selected paths RosterCellFactory binds these cells to. Every
    // option type exposes a Label property. Other kinds get no descriptor (paste stays as before).
    internal static void ConfigureComboPaste(SheetColumn col)
    {
        const string label = nameof(GroupOption.Label);
        (string Items, string Selected)? paths = col.Kind switch
        {
            // Through BulkGroup: the page gathers a paste's relay runners and asks once (Р-22).
            SheetCellKind.RowGroup => (nameof(ParticipantDayRowViewModel.GroupOptions), nameof(ParticipantDayRowViewModel.BulkGroup)),
            SheetCellKind.RowRegion => (nameof(ParticipantDayRowViewModel.RegionOptions), nameof(ParticipantDayRowViewModel.SelectedRegion)),
            SheetCellKind.RowClub => (nameof(ParticipantDayRowViewModel.ClubOptions), nameof(ParticipantDayRowViewModel.SelectedClub)),
            SheetCellKind.RowDussh => (nameof(ParticipantDayRowViewModel.DusshOptions), nameof(ParticipantDayRowViewModel.SelectedDussh)),
            SheetCellKind.RowRank => (nameof(ParticipantDayRowViewModel.RankOptions), nameof(ParticipantDayRowViewModel.SelectedRank)),
            SheetCellKind.RowStatus => (nameof(ParticipantDayRowViewModel.StatusOptions), nameof(ParticipantDayRowViewModel.SelectedStatus)),
            _ => null
        };
        if (paths is { } p)
        {
            col.ComboItemsPath = p.Items;
            col.ComboSelectedPath = p.Selected;
            col.ComboLabelPath = label;
        }
        // Delete / Backspace over a selection clear the group to «без групи»: the runner stays on the day.
        if (col.Kind == SheetCellKind.RowGroup)
        {
            col.CanClear = row => row is ParticipantDayRowViewModel { CanClearGroup: true };
            col.Clear = row => (row as ParticipantDayRowViewModel)?.ClearGroup();
        }
    }

    // Carry widths forward by flat index where the kind lines up (best effort across rebuilds).
    private static void CarryWidths(IReadOnlyList<SheetBand>? previous, List<SheetBand> next)
    {
        if (previous is null)
            return;
        var oldCols = Flatten(previous);
        var newCols = Flatten(next);
        var count = oldCols.Count < newCols.Count ? oldCols.Count : newCols.Count;
        for (var i = 0; i < count; i++)
            if (oldCols[i].Kind == newCols[i].Kind)
                newCols[i].Width = oldCols[i].Width;
    }

    private static List<SheetColumn> Flatten(IReadOnlyList<SheetBand> bands)
    {
        var list = new List<SheetColumn>();
        foreach (var band in bands)
            list.AddRange(band.Columns);
        return list;
    }
}
