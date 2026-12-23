using System.Collections.Generic;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// Turns the roster's day set + field blocks into the flat leaf-column list and the top-level band
/// grouping the table renders. Replaces the per-day column building that used to live in
/// <c>ParticipantsView.axaml.cs</c>. Headers are resolved (localized) here, so a language change is
/// handled by rebuilding.
/// </summary>
public sealed class RosterColumnBuilder
{
    private readonly ILocalizationService _loc;

    public RosterColumnBuilder(ILocalizationService localization)
    {
        _loc = localization;
    }

    /// <summary>The fixed identity bands, in order, each a single column spanning both tiers. Number
    /// leads, then the merged ПІБ (full name) column.</summary>
    private static readonly (SheetCellKind Kind, string HeaderKey, string Path, double? FixedWidth)[] Identity =
    [
        (SheetCellKind.IdentityText, "Participants.Col.Number",    nameof(ParticipantRosterRowViewModel.Number),    70),
        (SheetCellKind.IdentityText, "Participants.Col.FullName",  nameof(ParticipantRosterRowViewModel.FullName),  220),
        (SheetCellKind.RowRank,      "Participants.Col.Rank",
            $"{nameof(ParticipantRosterRowViewModel.SelectedRank)}.{nameof(RankOption.Label)}", 110),
        (SheetCellKind.IdentityText, "Participants.Col.Coach",     nameof(ParticipantRosterRowViewModel.Coach),     130),
        (SheetCellKind.BirthDate,    "Participants.Col.BirthDate", nameof(ParticipantRosterRowViewModel.BirthDate), 130),
        // Region / Club (competition-level combos on the row). The path is the sort key (the combo
        // binds its own *Options/Selected* properties — RowRegion/RowClub ignore IdentityPath).
        (SheetCellKind.RowRegion,    "Participants.Col.Region",
            $"{nameof(ParticipantRosterRowViewModel.SelectedRegion)}.{nameof(RegionOption.Label)}", 150),
        (SheetCellKind.RowClub,      "Participants.Col.Club",
            $"{nameof(ParticipantRosterRowViewModel.SelectedClub)}.{nameof(ClubOption.Label)}", 150),
        (SheetCellKind.RowDussh,     "Participants.Col.Dussh",
            $"{nameof(ParticipantRosterRowViewModel.SelectedDussh)}.{nameof(DusshOption.Label)}", 150),
        // Competition-level text + boolean participant fields.
        (SheetCellKind.IdentityText, "Participants.Col.Representative", nameof(ParticipantRosterRowViewModel.Representative), 140),
        (SheetCellKind.IdentityText, "Participants.Col.FsouCode",      nameof(ParticipantRosterRowViewModel.FsouCode),      120),
        (SheetCellKind.IdentityBool, "Participants.Col.IsFsouMember",  nameof(ParticipantRosterRowViewModel.IsFsouMember),  110),
        (SheetCellKind.PaymentText,  "Participants.Col.Payment",       nameof(ParticipantRosterRowViewModel.Payment),       120),
        (SheetCellKind.IdentityText, "Participants.Col.Note",          nameof(ParticipantRosterRowViewModel.Note),          180),
    ];

    /// <summary>
    /// Builds the bands (and, via them, the flat column list) for the given days and blocks. Existing
    /// <paramref name="previous"/> columns are reused by identity to preserve user-set widths across
    /// rebuilds (collapse/expand, language change) where the column still exists.
    /// </summary>
    public IReadOnlyList<SheetBand> Build(
        IReadOnlyList<EventDay> days,
        IReadOnlyList<RosterFieldBlockViewModel> blocks,
        IReadOnlyList<EntryFeeDiscount> discounts,
        bool raisedFeeEnabled,
        bool showScore,
        bool paymentPerDay,
        IReadOnlyList<SheetBand>? previous,
        IReadOnlyList<BusinessLogic.Models.CustomField>? customFields = null)
    {
        var bands = new List<SheetBand>(Identity.Length + blocks.Count + 2);

        // Identity columns (a team is a team of the day — the «Команда» blocks below, rogaine and relay alike).
        var identity = Identity;

        // Per-day payment mode replaces the single competition-level «Оплата» identity column with a
        // collapsible per-day block (built below, like «Чіпи»), so drop it from the identity set here.
        if (paymentPerDay)
            identity = identity.Where(c => c.Kind != SheetCellKind.PaymentText).ToArray();

        // Identity: one single-column band each, spanning both header tiers.
        foreach (var (kind, headerKey, path, fixedWidth) in identity)
        {
            var col = new SheetColumn(kind)
            {
                Header = _loc.Get(headerKey),
                ShortHeader = ShortHeaders.For(headerKey, _loc),
                IdentityPath = path,
                SortPath = path,
                // A stable key (the header KEY, not its localized text) so a hidden column survives a
                // language change; the picker shows the localized header.
                Key = $"id:{headerKey}",
                PickerLabel = _loc.Get(headerKey),
                // Plain editable text columns (number, name, coach, payment, …) and the bool flags support
                // fill-down paste straight to their bound property (the birth date as dd.MM.yyyy). Combos keep
                // single-cell paste.
                PastePath = kind is SheetCellKind.IdentityText or SheetCellKind.PaymentText
                    or SheetCellKind.IdentityBool or SheetCellKind.RaisedFeeFlag or SheetCellKind.BirthDate ? path : null,
                CheckPaste = kind is SheetCellKind.IdentityBool or SheetCellKind.RaisedFeeFlag,
            };
            if (fixedWidth is { } w)
            {
                col.Width = w;
                col.WidthCapped = true; // explicit width is never auto-capped
            }
            // The status bar shows the row count under «Номер» (the leading column). The same cell turns
            // green once the participant has checked in («Мандатку пройдено»), toggled with F8 / the cell menu.
            if (headerKey == "Participants.Col.Number")
            {
                col.ShowCount = true;
                col.UniqueValues = true; // unique per competition: the fill handle counts on, never copies
                col.CellBackgroundPath = nameof(ParticipantRosterRowViewModel.CheckedIn);
                col.CellBackgroundBrush = DayColumnBuilder.CheckedInBrush;
                // Filter «За станом»: «Мандатку пройдено» / «Не пройдено» — like the payment column's status
                // mode, but on its own token path so by-values / by-condition still work on the numbers.
                col.StatusFilter = true;
                col.StatusPath = nameof(ParticipantRosterRowViewModel.CheckedInKey);
                col.StatusOptions = CheckedInStatus.FilterOptions;
            }
            // The payment column tints by status, offers the "by status" filter mode, and is summed in
            // the status bar.
            if (kind == SheetCellKind.PaymentText)
                DayColumnBuilder.ConfigurePaymentColumn(col, nameof(ParticipantRosterRowViewModel.PaymentStatusKey),
                    nameof(ParticipantRosterRowViewModel.Payment));
            // Row-level combos (rank/region/club/ДЮСШ) resolve a paste to an option by exact label match.
            DayColumnBuilder.ConfigureComboPaste(col);
            bands.Add(new SheetBand(SheetBand.BandKind.Identity, [col]) { Header = col.Header });
        }

        // Teams: the relay leg number «100.2» (Р-23, read-only) right beside the runner's own «Номер» — they are
        // different numbers — and «Команда» / «Номер команди» (every day with teams, rogaine too) / «Етап» (relay days)
        // after the identity columns. Only the days in a block's DayIds get columns; none ⇒ no column at all.
        if (blocks.FirstOrDefault(b => b.Field == RosterField.Relay) is { } bibBlock
            && BuildRelayBand(days, bibBlock) is { } bibBand)
            bands.Insert(Math.Min(1, bands.Count), bibBand);
        foreach (var block in blocks.Where(b => b.Field is RosterField.RelayTeam or RosterField.RelayTeamNumber or RosterField.RelayLeg))
            if (BuildRelayBand(days, block) is { } relayBand)
                bands.Add(relayBand);

        // The competition's additional participant fields (Р-13), after the identity columns.
        CustomFieldColumns.Append(bands, customFields, _loc);

        // With a single day there is nothing to group: a "block" would be one "День 1" column under a
        // band label with a pointless collapse toggle. Render each field as a plain identity column
        // instead — single-tier header (the block label), per-day leaf cell on day 0, fully editable.
        var singleDay = days.Count == 1;

        // Field blocks: collapsed ⇒ one merged column; expanded ⇒ one column per day.
        foreach (var block in blocks)
        {
            // Built with the identity columns above.
            if (RelayColumns.IsRelay(block.Field))
                continue;
            // The «Бали» (score) and editable «Бонус» blocks only appear on point-scoring days.
            if (block.Field is RosterField.Score or RosterField.Bonus && !showScore)
                continue;
            // «Інші заліки» only while some day ranks teams of several groups together.
            if (block.Field == RosterField.OtherRankings && block.DayIds is not { Count: > 0 })
                continue;
            // «Оплата» is a per-day block only while the competition charges per day; otherwise it is the
            // identity column kept above.
            if (block.Field == RosterField.Payment && !paymentPerDay)
                continue;
            // Same for the raised-fee flag: per day only while the competition charges per day, and only
            // while the raised fee is enabled at all (otherwise there is nothing to flag).
            if (block.Field == RosterField.RaisedFee && (!paymentPerDay || !raisedFeeEnabled))
                continue;

            var cols = new List<SheetColumn>();
            var fieldWidth = ResultWidth(block.Field);
            var blockLabel = _loc.Get(block.LabelKey);
            var isChips = block.Field == RosterField.Chips;

            if (singleDay)
            {
                // One plain column for this field, bound to the only day (index 0). No band, no toggle.
                var col = new SheetColumn(LeafKind(block.Field))
                {
                    Header = blockLabel,
                    ShortHeader = ShortHeaders.For(block.LabelKey, _loc),
                    DayIndex = 0,
                    // Result-text leaves carry the day-cell property to bind under Days[0].; other leaves ignore it.
                    IdentityPath = ResultTextPath(block.Field),
                    Width = fieldWidth,
                    WidthCapped = true,
                    SortPath = LeafSortPath(block.Field, 0),
                    CopyPath = LeafCopyPath(block.Field, 0),
                    // Key by the field only (no day suffix) so a hidden field survives a rebuild and lines
                    // up with the multi-day "block:<field>" merged key for the hidden-set carry-over.
                    Key = $"block:{block.Field}",
                    PickerLabel = blockLabel,
                    PastePath = LeafPastePath(block.Field, 0),
                    CheckPaste = IsFlagField(block.Field),
                    EnabledPath = LeafEnabledPath(block.Field, 0),
                    RentalChipColumn = isChips,
                    // A chip is one runner's: the fill handle counts on, never copies (as on the per-day leaves).
                    UniqueValues = isChips,
                    ToolTipPath = ResultTooltipPath(block.Field),
                };
                if (isChips)
                {
                    ConfigureChipCapacityTint(col, 0);
                    DayColumnBuilder.ConfigureRentalChipColumn(col, ChipsOfDay(0));
                }
                if (block.Field == RosterField.Groups)
                    ConfigureNoGroupTint(col, 0);
                // Single-day group/status cell binds under Days[0]. too — wire combo-paste the same way.
                ConfigureDayComboPaste(col, block.Field, 0);
                ConfigureDayPaymentColumn(col, block.Field, 0);
                bands.Add(new SheetBand(SheetBand.BandKind.Identity, [col]) { Header = blockLabel });
                continue;
            }
            if (block.IsCollapsed)
            {
                cols.Add(new SheetColumn(MergedKind(block.Field))
                {
                    Header = string.Empty,
                    ShortHeader = ShortHeaders.For(block.LabelKey, _loc),
                    // Merged read-only result cells carry the row's merged-value property to bind.
                    IdentityPath = CollapsedResultPath(block.Field),
                    Width = fieldWidth,
                    WidthCapped = true,
                    // A collapsed block is one sortable column: sort by the row's merged aggregate.
                    SortPath = CollapsedSortPath(block.Field),
                    // Copy reads the merged display value for off-screen rows (the group sort key isn't
                    // the displayed label). On-screen rows copy their rendered cell, so the "різні" /
                    // "<group> (n днів)" states are exact there; off-screen falls back to this value.
                    CopyPath = CollapsedCopyPath(block.Field),
                    // A merged cell takes a paste / the fill handle through the row's merged setter, which writes every
                    // member day — a «різні» cell included (the fill overwrites it, by the user's choice); a flag pastes
                    // onto the row's merged bool. Not while a member day is closed (the setter would refuse it anyway).
                    PastePath = MergedPastePath(block.Field),
                    CheckPaste = IsFlagField(block.Field),
                    EnabledPath = MergedWritablePath(block.Field),
                    // A «різні» source cell holds no one value: the fill takes nothing from it.
                    MixedPath = MergedMixedPath(block.Field),
                    // The merged chip is still one runner's: a series, never a copy.
                    UniqueValues = isChips,
                    // Filter by the merged DISPLAY value, not the sort key. Without this, FilterPath falls
                    // back to SortPath — and a sort key like CollapsedGroupSortKey packs a tier + index
                    // (with a control-char separator) after the label, so the filter's value list showed
                    // garbage like "Ж14␛00000" instead of the group name the user sees.
                    FilterPath = CollapsedFilterPath(block.Field),
                    // Key by the field only (not collapse state / day) so hiding the block survives a
                    // collapse/expand toggle. The merged column hidden ⇒ all its day columns hidden.
                    Key = $"block:{block.Field}",
                    PickerLabel = blockLabel,
                    // The chip block's right-click menu offers the rental toggle (a collapsed all-days
                    // edit, like an expanded one, is still a chip value).
                    RentalChipColumn = isChips,
                });
                if (block.Field == RosterField.Groups)
                {
                    ConfigureGroupClear(cols[0], dayIndex: null);
                    ConfigureMergedGroupPaste(cols[0]);
                }
                else if (ParticipantRosterRowViewModel.IsClearableMerged(block.Field))
                    ConfigureMergedClear(cols[0], block.Field);
                // The merged chip cell flags a card too small for ANY member day's course.
                if (isChips)
                {
                    ConfigureChipCapacityTint(cols[0], dayIndex: null);
                    // «За станом» judges every member day's chip: a participant with a rental chip on one day and
                    // their own on another shows under both «Орендний» and «Не орендний».
                    DayColumnBuilder.ConfigureRentalChipColumn(cols[0], nameof(ParticipantRosterRowViewModel.MemberChips));
                }
                if (block.Field == RosterField.Groups)
                    ConfigureNoGroupTint(cols[0], dayIndex: null);
                if (block.Field == RosterField.Payment)
                {
                    // The merged cell shows one value for the whole competition, so it tints (and sums) by
                    // the row's aggregates rather than any single day's.
                    var merged = cols[0];
                    merged.PaymentStatusPath = nameof(ParticipantRosterRowViewModel.CollapsedPaymentStatus);
                    merged.SummaryPath = nameof(ParticipantRosterRowViewModel.TotalPaid);
                    merged.SummaryOwedPath = nameof(ParticipantRosterRowViewModel.TotalEntryFee);
                }
            }
            else
            {
                for (var i = 0; i < days.Count; i++)
                {
                    var leaf = new SheetColumn(LeafKind(block.Field))
                    {
                        Header = $"{_loc.Get("Header.Day")} {days[i].Number}",
                        DayIndex = i,
                        IdentityPath = ResultTextPath(block.Field),
                        Width = fieldWidth,
                        WidthCapped = true,
                        SortPath = LeafSortPath(block.Field, i),
                        CopyPath = LeafCopyPath(block.Field, i),
                        Key = $"block:{block.Field}:day{days[i].Number}",
                        PickerLabel = $"{blockLabel} — {_loc.Get("Header.Day")} {days[i].Number}",
                        // Per-day text leaves (chip / start time) and flags (out of competition / raised fee)
                        // support fill-down paste straight to the day cell's bound property; group leaves do not.
                        PastePath = LeafPastePath(block.Field, i),
                        CheckPaste = IsFlagField(block.Field),
                        EnabledPath = LeafEnabledPath(block.Field, i),
                        // Per-day chip cells get the rental toggle in their right-click menu.
                        RentalChipColumn = isChips,
                        // A chip is one runner's per day: the fill handle counts on, never copies.
                        UniqueValues = isChips,
                        ToolTipPath = ResultTooltipPath(block.Field),
                    };
                    if (isChips)
                    {
                        ConfigureChipCapacityTint(leaf, i);
                        DayColumnBuilder.ConfigureRentalChipColumn(leaf, ChipsOfDay(i));
                    }
                    if (block.Field == RosterField.Groups)
                        ConfigureNoGroupTint(leaf, i);
                    // Per-day combo leaves (group / status) resolve a paste to an option on that day by
                    // exact label match — bound under Days[i]. like the cell factory binds them.
                    ConfigureDayComboPaste(leaf, block.Field, i);
                    ConfigureDayPaymentColumn(leaf, block.Field, i);
                    cols.Add(leaf);
                }
            }

            bands.Add(new SheetBand(SheetBand.BandKind.FieldBlock, cols)
            {
                Header = _loc.Get(block.LabelKey),
                Block = block,
            });
        }

        // «Разом сплачено»: what the per-day payments add up to, read-only, next to the fee total so the
        // two are read together. Only in per-day mode — otherwise the single «Оплата» column IS the total.
        if (paymentPerDay)
        {
            var paidHeader = _loc.Get("Participants.Col.TotalPaid");
            var paid = new SheetColumn(SheetCellKind.RowResultText)
            {
                Header = paidHeader,
                // A row-level read-only label: RowResultText binds on the row (ResultText would bind Days[-1]. and show nothing).
                IdentityPath = nameof(ParticipantRosterRowViewModel.FormattedTotalPaid),
                SortPath = nameof(ParticipantRosterRowViewModel.TotalPaid),
                SummaryPath = nameof(ParticipantRosterRowViewModel.TotalPaid),
                SummaryOwedPath = nameof(ParticipantRosterRowViewModel.TotalEntryFee),
                Width = 110,
                WidthCapped = true,
                Key = "id:Participants.Col.TotalPaid",
                PickerLabel = paidHeader,
            };
            bands.Add(new SheetBand(SheetBand.BandKind.Identity, [paid]) { Header = paidHeader });
        }

        // Entry-fee tail: raised-fee flag (when enabled), one column per discount, then the total.
        // In per-day payment mode the flag is a per-day block above, not this competition-level column.
        EntryFeeColumns.Append(bands, _loc, discounts, raisedFeeEnabled, paymentPerDay);

        // Trailing actions column (delete), its own single-column band. A PickerLabel + stable Key make
        // it hideable from the columns picker like any other column.
        var actions = new SheetColumn(SheetCellKind.Actions)
        {
            Width = 48,
            WidthCapped = true,
            MinWidth = 48,
            Key = "actions",
            PickerLabel = _loc.Get("Participants.Col.Actions"),
        };
        bands.Add(new SheetBand(SheetBand.BandKind.Identity, [actions]) { Header = string.Empty });

        // Carry user-set widths forward where a column at the same position/kind still exists.
        CarryWidths(previous, bands);
        return bands;
    }

    // A relay field's band over the relay days: one plain column when a single day runs a relay (the usual case — no
    // block toggle for one column), else a block with a column per relay day whose merged cell lists them read-only.
    // Null when no day runs a relay.
    private SheetBand? BuildRelayBand(IReadOnlyList<EventDay> days, RosterFieldBlockViewModel block)
    {
        var relayDays = block.DayIds ?? [];
        var span = Enumerable.Range(0, days.Count).Where(i => relayDays.Contains(days[i].Id)).ToList();
        if (span.Count == 0)
            return null;

        var label = _loc.Get(block.LabelKey);
        string DayLabel(int i) => $"{_loc.Get("Header.Day")} {days[i].Number}";
        if (span.Count == 1)
        {
            var i = span[0];
            var header = days.Count == 1 ? label : $"{label} — {DayLabel(i)}";
            // Wide enough for its header with the sort handle («Номер етапу — День 2»).
            var single = RelayLeaf(block.Field, i, header, $"block:{block.Field}", header,
                RelayColumns.Width(block.Field) + (days.Count == 1 ? 0 : 60));
            return new SheetBand(SheetBand.BandKind.Identity, [single]) { Header = header };
        }

        var cols = new List<SheetColumn>();
        if (block.IsCollapsed)
        {
            var merged = block.Field switch
            {
                RosterField.RelayTeam => nameof(ParticipantRosterRowViewModel.CollapsedRelayTeam),
                RosterField.RelayTeamNumber => nameof(ParticipantRosterRowViewModel.CollapsedRelayTeamNumber),
                RosterField.RelayLeg => nameof(ParticipantRosterRowViewModel.CollapsedRelayLeg),
                _ => nameof(ParticipantRosterRowViewModel.CollapsedRelayBib),
            };
            cols.Add(new SheetColumn(SheetCellKind.CollapsedResultText)
            {
                Header = string.Empty,
                IdentityPath = merged,
                SortPath = merged,
                Width = 160,
                WidthCapped = true,
                Key = $"block:{block.Field}",
                PickerLabel = label,
            });
        }
        else
        {
            foreach (var i in span)
                cols.Add(RelayLeaf(block.Field, i, DayLabel(i), $"block:{block.Field}:day{days[i].Number}", $"{label} — {DayLabel(i)}",
                    Math.Max(100, RelayColumns.Width(block.Field))));
        }
        return new SheetBand(SheetBand.BandKind.FieldBlock, cols) { Header = label, Block = block };
    }

    // One relay day's column of a relay field, bound to that day's cell (see RelayColumns).
    private static SheetColumn RelayLeaf(RosterField field, int dayIndex, string header, string key, string pickerLabel, double width)
    {
        var day = $"Days[{dayIndex}].";
        var column = RelayColumns.Column(field, header, key, pickerLabel,
            day + nameof(RosterDayCellViewModel.Relay) + ".", day, width);
        column.DayIndex = dayIndex;
        return column;
    }

    // Points a per-day «Оплата» leaf at its own day cell's status, so each day column tints against that
    // day's fee share instead of every column sharing the row's status. Other fields get no descriptor.
    private static void ConfigureDayPaymentColumn(SheetColumn col, RosterField field, int dayIndex)
    {
        if (field != RosterField.Payment)
            return;

        var prefix = $"Days[{dayIndex}].";
        col.PaymentStatusPath = $"{prefix}{nameof(RosterDayCellViewModel.PaymentStatus)}";
        col.FilterPath = $"{prefix}{nameof(RosterDayCellViewModel.PaymentStatusKey)}";
        col.StatusFilter = true;
        var value = $"{prefix}{nameof(RosterDayCellViewModel.Payment)}";
        col.CopyPath = value;
        col.SummaryPath = value;
        col.SummaryOwedPath = $"{prefix}{nameof(RosterDayCellViewModel.DayEntryFee)}";
    }

    // Delete / Backspace over a selection clear a group cell to «без групи»: the runner stays on the day (every day of the
    // merged cell). The list's own «(none)» is «не бере участі», which takes them off it, so the paste writers are not used.
    private static void ConfigureGroupClear(SheetColumn col, int? dayIndex)
    {
        col.CanClear = row => row is ParticipantRosterRowViewModel r && (dayIndex is { } i
            ? i < r.Days.Count && r.Days[i].CanClearGroup
            : r.CanClearGroups);
        col.Clear = row =>
        {
            if (row is not ParticipantRosterRowViewModel r)
                return;
            if (dayIndex is not { } i)
                r.ClearGroups();
            else if (i < r.Days.Count)
                r.Days[i].ClearGroup();
        };
    }

    // Delete / Backspace over a selection empty a merged per-day cell (chip, payment, start time, «бонус», the two flags) on
    // every member day — the cell itself shows one value or «різні», so it is cleared whole, like the merged group. A
    // closed member day keeps the whole cell (the merged editors are shut then too).
    private static void ConfigureMergedClear(SheetColumn col, RosterField field)
    {
        col.CanClear = row => row is ParticipantRosterRowViewModel r && r.CanClearMerged(field);
        col.Clear = row => (row as ParticipantRosterRowViewModel)?.ClearMerged(field);
    }

    // The merged group cell takes a paste / the fill handle like its combo: an option of the first day's list matched by
    // label, written to every day through CollapsedGroupValue (SetGroupForAllDays — a day without that group keeps its own).
    private static void ConfigureMergedGroupPaste(SheetColumn col)
    {
        col.ComboItemsPath = $"Days[0].{nameof(RosterDayCellViewModel.GroupOptions)}";
        col.ComboSelectedPath = nameof(ParticipantRosterRowViewModel.CollapsedGroupValue);
        col.ComboLabelPath = nameof(GroupOption.Label);
    }

    // The row's merged value a collapsed block's cell pastes onto (its setter writes every member day); null = none (the
    // read-only result blocks, and the group — a combo, see ConfigureMergedGroupPaste).
    private static string? MergedPastePath(RosterField field) => field switch
    {
        RosterField.Chips => nameof(ParticipantRosterRowViewModel.CollapsedChipValue),
        RosterField.Payment => nameof(ParticipantRosterRowViewModel.CollapsedPaymentValue),
        RosterField.StartTimes => nameof(ParticipantRosterRowViewModel.CollapsedStartTimeText),
        RosterField.Bonus => nameof(ParticipantRosterRowViewModel.CollapsedBonusValue),
        RosterField.OutOfCompetition => nameof(ParticipantRosterRowViewModel.CollapsedOutOfCompetition),
        RosterField.RaisedFee => nameof(ParticipantRosterRowViewModel.CollapsedRaisedFee),
        _ => null,
    };

    // When a merged cell takes a write at all: no closed day among those it writes (and, member-scoped, a day the
    // participant runs). «різні» does not stop it — a paste / fill overwrites every day.
    private static string? MergedWritablePath(RosterField field) => field == RosterField.Groups
        ? nameof(ParticipantRosterRowViewModel.GroupMergedWritable)
        : MergedPastePath(field) is null ? null : nameof(ParticipantRosterRowViewModel.MemberMergedWritable);

    // The row's "the days differ" flag for a merged cell (its «різні» / the group's partial-days summary).
    private static string? MergedMixedPath(RosterField field) => field switch
    {
        RosterField.Groups => nameof(ParticipantRosterRowViewModel.GroupValuesDiffer),
        RosterField.Chips => nameof(ParticipantRosterRowViewModel.ChipValuesDiffer),
        RosterField.Payment => nameof(ParticipantRosterRowViewModel.PaymentValuesDiffer),
        RosterField.StartTimes => nameof(ParticipantRosterRowViewModel.StartTimeValuesDiffer),
        RosterField.Bonus => nameof(ParticipantRosterRowViewModel.BonusValuesDiffer),
        RosterField.OutOfCompetition => nameof(ParticipantRosterRowViewModel.OutOfCompetitionValuesDiffer),
        RosterField.RaisedFee => nameof(ParticipantRosterRowViewModel.RaisedFeeValuesDiffer),
        _ => null,
    };

    // A per-day value leaf is editable only on a day the participant runs and that is open: clearing a selection leaves
    // the others alone (their editors are disabled; a write there would not be saved).
    private static string? LeafEnabledPath(RosterField field, int i) => LeafPastePath(field, i) is null
        ? null
        : $"Days[{i}].{nameof(RosterDayCellViewModel.CanEditMemberFields)}";

    private static SheetCellKind LeafKind(RosterField field) => field switch
    {
        RosterField.Groups => SheetCellKind.Group,
        RosterField.Chips => SheetCellKind.Chip,
        RosterField.Payment => SheetCellKind.DayPayment,
        RosterField.RaisedFee => SheetCellKind.DayRaisedFee,
        RosterField.StartTimes => SheetCellKind.StartTime,
        RosterField.OutOfCompetition => SheetCellKind.OutOfCompetition,
        // Result blocks: the status one is an editable combo, «бонус» an editable signed-integer cell, the
        // rest read-only text. The leaf's IdentityPath carries the day-cell property the factory binds to.
        RosterField.ResultStatus => SheetCellKind.Status,
        RosterField.Bonus => SheetCellKind.Bonus,
        _ => SheetCellKind.ResultText,
    };

    // Wire combo-paste for a per-day combo leaf (group / status), bound under Days[i]. like the cell
    // factory binds it. A paste resolves to an option on that day by exact label match (both option
    // types expose Label); other per-day leaves (chip/start-time/out-of-competition/read-only result)
    // get no descriptor and keep their existing paste behaviour.
    private static void ConfigureDayComboPaste(SheetColumn col, RosterField field, int dayIndex)
    {
        var prefix = $"Days[{dayIndex}].";
        switch (field)
        {
            case RosterField.Groups:
                col.ComboItemsPath = $"{prefix}{nameof(RosterDayCellViewModel.GroupOptions)}";
                // Through BulkGroup: the page gathers a paste's relay runners and asks once (Р-22).
                col.ComboSelectedPath = $"{prefix}{nameof(RosterDayCellViewModel.BulkGroup)}";
                col.ComboLabelPath = nameof(GroupOption.Label);
                ConfigureGroupClear(col, dayIndex);
                break;
            case RosterField.ResultStatus:
                col.ComboItemsPath = $"{prefix}{nameof(RosterDayCellViewModel.StatusOptions)}";
                col.ComboSelectedPath = $"{prefix}{nameof(RosterDayCellViewModel.SelectedStatus)}";
                col.ComboLabelPath = nameof(GroupOption.Label);
                // Clearing a selection sets «автоматично» only where the dropdown is open (a day run, not closed).
                col.EnabledPath = $"{prefix}{nameof(RosterDayCellViewModel.CanEditStatus)}";
                break;
        }
    }

    // The read-only result-text property on RosterDayCellViewModel for a given result field. (The status
    // block uses the Status leaf kind, which binds StatusOptions/SelectedStatus directly, not a path.)
    private static string ResultTextPath(RosterField field) => field switch
    {
        RosterField.ActualStart => nameof(RosterDayCellViewModel.ActualStartText),
        RosterField.Finish => nameof(RosterDayCellViewModel.FinishText),
        RosterField.Result => nameof(RosterDayCellViewModel.ResultText_),
        RosterField.Place => nameof(RosterDayCellViewModel.PlaceText),
        RosterField.OtherRankings => nameof(RosterDayCellViewModel.OtherRankingsText),
        RosterField.Score => nameof(RosterDayCellViewModel.ScoreText),
        RosterField.Points => nameof(RosterDayCellViewModel.PointsText),
        RosterField.AwardedRank => nameof(RosterDayCellViewModel.AwardedRankText),
        RosterField.Bonus => nameof(RosterDayCellViewModel.BonusText),
        RosterField.Payment => nameof(RosterDayCellViewModel.Payment),
        _ => string.Empty,
    };

    // The per-day-cell property carrying the hover tooltip for a result leaf (only «Бали» has one — the
    // per-control score breakdown). Bound under Days[i]. by the cell factory. Empty ⇒ no tooltip.
    private static string ResultTooltipPath(RosterField field) => field == RosterField.Score
        ? nameof(RosterDayCellViewModel.ScoreTooltip)
        : string.Empty;

    // Column width per field: the editable per-day fields keep the original 110; result fields are sized
    // to their content (times wider, place/score narrow).
    private static double ResultWidth(RosterField field) => field switch
    {
        RosterField.ActualStart or RosterField.Finish or RosterField.Result => 100.0,
        RosterField.ResultStatus => 90.0,
        RosterField.Place or RosterField.Score or RosterField.Points => 70.0,
        RosterField.AwardedRank => 120.0,
        RosterField.OtherRankings => 170.0,
        RosterField.Bonus => 80.0,
        RosterField.Payment => 100.0,
        RosterField.RaisedFee => 120.0,
        _ => 110.0, // groups / chips / start times / out-of-competition
    };

    private static SheetCellKind MergedKind(RosterField field) => field switch
    {
        RosterField.Groups => SheetCellKind.CollapsedGroup,
        RosterField.Chips => SheetCellKind.CollapsedChip,
        RosterField.Payment => SheetCellKind.CollapsedPayment,
        RosterField.RaisedFee => SheetCellKind.CollapsedRaisedFee,
        RosterField.StartTimes => SheetCellKind.CollapsedStartTime,
        RosterField.Bonus => SheetCellKind.CollapsedBonus,
        RosterField.OutOfCompetition => SheetCellKind.CollapsedOutOfCompetition,
        RosterField.ResultStatus => SheetCellKind.CollapsedStatus,
        _ => SheetCellKind.CollapsedResultText,
    };

    // The row property a collapsed (merged) read-only result cell binds its label to (shared value or "різні").
    private static string CollapsedResultPath(RosterField field) => field switch
    {
        RosterField.ActualStart => nameof(ParticipantRosterRowViewModel.CollapsedActualStart),
        RosterField.Finish => nameof(ParticipantRosterRowViewModel.CollapsedFinish),
        RosterField.ResultStatus => nameof(ParticipantRosterRowViewModel.CollapsedResultStatus),
        RosterField.Result => nameof(ParticipantRosterRowViewModel.CollapsedResult),
        RosterField.Place => nameof(ParticipantRosterRowViewModel.CollapsedPlace),
        RosterField.OtherRankings => nameof(ParticipantRosterRowViewModel.CollapsedOtherRankings),
        RosterField.Score => nameof(ParticipantRosterRowViewModel.CollapsedScore),
        RosterField.Points => nameof(ParticipantRosterRowViewModel.CollapsedPoints),
        RosterField.AwardedRank => nameof(ParticipantRosterRowViewModel.CollapsedAwardedRank),
        RosterField.Bonus => nameof(ParticipantRosterRowViewModel.CollapsedBonus),
        _ => string.Empty,
    };

    private static string CollapsedSortPath(RosterField field) => field switch
    {
        RosterField.Groups => nameof(ParticipantRosterRowViewModel.CollapsedGroupSortKey),
        RosterField.Chips => nameof(ParticipantRosterRowViewModel.CollapsedChipValue),
        // The merged payment column sorts by what the participant has actually paid across the days.
        RosterField.Payment => nameof(ParticipantRosterRowViewModel.TotalPaid),
        RosterField.StartTimes => nameof(ParticipantRosterRowViewModel.CollapsedStartTimeText),
        RosterField.OutOfCompetition => nameof(ParticipantRosterRowViewModel.CollapsedOutOfCompetition),
        RosterField.RaisedFee => nameof(ParticipantRosterRowViewModel.CollapsedRaisedFee),
        // Result blocks: sort the collapsed column by its merged display value.
        _ => CollapsedResultPath(field),
    };

    // The merged display value COPY reads for an off-screen collapsed cell. For groups this is the
    // shared value's text (the all-days-same case, «без групи» included); chips/start-times already display their value;
    // out-of-competition is the bool (copied as a flag mark); result blocks copy their merged value.
    private static string CollapsedCopyPath(RosterField field) => field switch
    {
        RosterField.Groups => nameof(ParticipantRosterRowViewModel.CollapsedGroupLabel),
        RosterField.Chips => nameof(ParticipantRosterRowViewModel.CollapsedChipValue),
        RosterField.Payment => nameof(ParticipantRosterRowViewModel.CollapsedPaymentValue),
        RosterField.StartTimes => nameof(ParticipantRosterRowViewModel.CollapsedStartTimeText),
        RosterField.OutOfCompetition => nameof(ParticipantRosterRowViewModel.CollapsedOutOfCompetition),
        RosterField.RaisedFee => nameof(ParticipantRosterRowViewModel.CollapsedRaisedFee),
        _ => CollapsedResultPath(field),
    };

    // The value the collapsed column FILTERS by. Same as the copy value for most fields, but groups use a
    // dedicated plain-label property — CollapsedCopyPath's "CollapsedGroupLabel" is empty unless every
    // day shares one group, so it would drop single/"різні" rows from the filter; CollapsedGroupFilterText
    // returns the first real group's name in every state. Never the sort key (which packs a control-char
    // separator + tier/index and shows as "Ж14␛00000").
    private static string CollapsedFilterPath(RosterField field) => field switch
    {
        RosterField.Groups => nameof(ParticipantRosterRowViewModel.CollapsedGroupFilterText),
        _ => CollapsedCopyPath(field),
    };

    // The two-way property a per-day leaf cell edits, for fill-down paste: the plain text fields (chip,
    // start time, …) and the two flags (pasted as TRUE/FALSE-style values); group is a combo.
    // Amber-tints a chip cell whose SportIdent card model cannot hold the course of the day's group (see
    // SiCard / GroupOption.ControlCount), with the reason as the tooltip. A per-day cell reads its own day's
    // flag under Days[i].; the merged all-days cell reads the row's aggregate (any member day).
    private static void ConfigureChipCapacityTint(SheetColumn column, int? dayIndex)
    {
        var prefix = dayIndex is { } i ? $"Days[{i}]." : string.Empty;
        column.CellBackgroundPath = prefix + nameof(RosterDayCellViewModel.ChipTooSmall);
        column.CellBackgroundTooltipPath = prefix + nameof(RosterDayCellViewModel.ChipCapacityTooltip);
        column.CellBackgroundBrush = DayColumnBuilder.ChipCapacityBrush;
    }

    // The chips a per-day chip leaf's «За станом» judges: the day's chip, none on a day the participant does not run
    // (so «Без чіпа» lists only the day's runners still without one).
    private static string ChipsOfDay(int dayIndex) => $"Days[{dayIndex}].{nameof(RosterDayCellViewModel.MemberChips)}";

    // Tints a group cell amber for a participant who runs the day with no group on it («без групи»), red for a relay
    // leg number «за номером етапу» without a course the results can use, with a tooltip saying what to do. A per-day
    // cell reads its own day under Days[i].; the merged all-days cell the row's aggregate (the days named in the tooltip).
    private static void ConfigureNoGroupTint(SheetColumn column, int? dayIndex)
    {
        if (dayIndex is { } i)
        {
            column.CellBackgroundBrushPath = $"Days[{i}].{nameof(RosterDayCellViewModel.GroupTint)}";
            column.CellBackgroundTooltipPath = $"Days[{i}].{nameof(RosterDayCellViewModel.GroupTooltip)}";
        }
        else
        {
            column.CellBackgroundBrushPath = nameof(ParticipantRosterRowViewModel.CollapsedGroupTint);
            column.CellBackgroundTooltipPath = nameof(ParticipantRosterRowViewModel.CollapsedGroupTooltip);
        }
        column.CellBackgroundBrushConverter = Behaviors.GroupCellHighlight.Instance;
    }

    private static string? LeafPastePath(RosterField field, int i) => field switch
    {
        RosterField.Chips => $"Days[{i}].{nameof(RosterDayCellViewModel.Chip)}",
        RosterField.Payment => $"Days[{i}].{nameof(RosterDayCellViewModel.Payment)}",
        // The editable text (the paste writers set strings; StartTime itself is a TimeSpan?).
        RosterField.StartTimes => $"Days[{i}].{nameof(RosterDayCellViewModel.StartTimeText)}",
        RosterField.Bonus => $"Days[{i}].{nameof(RosterDayCellViewModel.BonusText)}",
        RosterField.OutOfCompetition => $"Days[{i}].{nameof(RosterDayCellViewModel.OutOfCompetition)}",
        RosterField.RaisedFee => $"Days[{i}].{nameof(RosterDayCellViewModel.PaysRaisedFee)}",
        _ => null,
    };

    /// <summary>The two checkbox blocks — their paste reads flags, not text.</summary>
    private static bool IsFlagField(RosterField field) => field is RosterField.OutOfCompetition or RosterField.RaisedFee;

    private static string LeafSortPath(RosterField field, int i) => field switch
    {
        // The shown text, so «без групи» is a filter value of its own beside «не бере участі».
        RosterField.Groups => $"Days[{i}].{nameof(RosterDayCellViewModel.GroupLabel)}",
        RosterField.Chips => $"Days[{i}].{nameof(RosterDayCellViewModel.Chip)}",
        RosterField.Payment => $"Days[{i}].{nameof(RosterDayCellViewModel.Payment)}",
        RosterField.StartTimes => $"Days[{i}].{nameof(RosterDayCellViewModel.StartTime)}",
        RosterField.OutOfCompetition => $"Days[{i}].{nameof(RosterDayCellViewModel.OutOfCompetition)}",
        RosterField.RaisedFee => $"Days[{i}].{nameof(RosterDayCellViewModel.PaysRaisedFee)}",
        // Result blocks sort by the cell's display text (status sorts by the selected option's label).
        RosterField.ResultStatus => $"Days[{i}].{nameof(RosterDayCellViewModel.SelectedStatus)}.{nameof(FinishStatusOption.Label)}",
        _ => $"Days[{i}].{ResultTextPath(field)}",
    };

    // What copy reads for an off-screen per-day leaf where the sort value is not what the cell shows: the status sorts
    // by the dropdown's label («(OK — автоматично)»), the cell shows the status itself (OK / MP / …, blank before the
    // finish) — as the day grid copies it. Empty = the default (the filter value).
    private static string LeafCopyPath(RosterField field, int i) => field switch
    {
        RosterField.ResultStatus => $"Days[{i}].{nameof(RosterDayCellViewModel.ResultStatusText)}",
        _ => string.Empty,
    };

    // Preserve widths the user dragged: match old→new columns by their flat index where the kind
    // lines up. A best-effort heuristic; on shape change (collapse/expand) mismatches just re-auto-size.
    private static void CarryWidths(IReadOnlyList<SheetBand>? previous, List<SheetBand> next)
    {
        if (previous is null)
            return;

        var oldCols = Flatten(previous);
        var newCols = Flatten(next);
        var count = oldCols.Count < newCols.Count ? oldCols.Count : newCols.Count;
        for (var i = 0; i < count; i++)
        {
            if (oldCols[i].Kind == newCols[i].Kind)
                newCols[i].Width = oldCols[i].Width;
        }
    }

    private static List<SheetColumn> Flatten(IReadOnlyList<SheetBand> bands)
    {
        var list = new List<SheetColumn>();
        foreach (var band in bands)
            list.AddRange(band.Columns);
        return list;
    }
}
