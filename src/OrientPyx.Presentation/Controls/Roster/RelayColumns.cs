using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using OrientPyx.Presentation.Converters;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// The relay columns of both participant tables (Р-21…Р-23), bound to a row's <see cref="TeamCellsViewModel"/> —
/// <c>Relay.</c> on a day-grid row, <c>Days[i].Relay.</c> on a roster row: «Номер етапу» «100.2» (read-only, it follows
/// the team's number and the leg), «Команда» (the team's name, typed like a rogaine team; an unnamed team shows a
/// greyed «№101»), «Номер команди» and «Етап» (tinted amber while some leg of the team has nobody — the team runs
/// «поза конкурсом» then). The editable cells commit when the cell is left (one edit = one save, never one per
/// keystroke) and take a fill-down paste.
/// </summary>
internal static class RelayColumns
{
    private static readonly BoolToOpacityConverter DimWhenNotMember = new();

    /// <summary>The fields a relay column can show, in the roster's field terms.</summary>
    public static bool IsRelay(RosterField field) =>
        field is RosterField.Relay or RosterField.RelayTeam or RosterField.RelayTeamNumber or RosterField.RelayLeg;

    /// <summary>A comfortable width for the field's column (its header with the sort handle fits).</summary>
    public static double Width(RosterField field) => field switch
    {
        RosterField.Relay => 130,
        RosterField.RelayTeam => 170,
        RosterField.RelayTeamNumber => 155,
        _ => 80,
    };

    /// <param name="relayPrefix">The path to the row's relay cells: <c>Relay.</c> or <c>Days[i].Relay.</c>.</param>
    /// <param name="dayPrefix">The roster's day cell (<c>Days[i].</c>) whose lock / membership the cell follows; null on
    /// the day grid, where the table's own lock applies.</param>
    public static SheetColumn Column(
        RosterField field, string header, string key, string pickerLabel, string relayPrefix, string? dayPrefix, double width)
    {
        var value = relayPrefix + field switch
        {
            RosterField.Relay => nameof(TeamCellsViewModel.BibText),
            RosterField.RelayTeam => nameof(TeamCellsViewModel.TeamName),
            RosterField.RelayTeamNumber => nameof(TeamCellsViewModel.TeamText),
            _ => nameof(TeamCellsViewModel.LegText),
        };
        var sort = relayPrefix + field switch
        {
            RosterField.Relay => nameof(TeamCellsViewModel.BibSort),
            RosterField.RelayTeam => nameof(TeamCellsViewModel.TeamName),
            RosterField.RelayTeamNumber => nameof(TeamCellsViewModel.TeamSort),
            _ => nameof(TeamCellsViewModel.LegSort),
        };
        var column = new SheetColumn(SheetCellKind.Custom)
        {
            Header = header,
            PickerLabel = pickerLabel,
            Key = key,
            SortPath = sort,
            FilterPath = value,
            CopyPath = value,
            PastePath = field == RosterField.Relay ? null : value,
            // Clearing a selection leaves a cell its row disables (the leg without a team, a closed or teamless roster day).
            EnabledPath = field == RosterField.Relay ? null : EnabledPath(field, relayPrefix, dayPrefix),
            Width = width,
            WidthCapped = true,
            CellBuilder = () => Cell(field, value, relayPrefix, dayPrefix),
        };
        if (field == RosterField.RelayLeg)
        {
            column.CellBackgroundPath = relayPrefix + nameof(TeamCellsViewModel.IsIncomplete);
            column.CellBackgroundBrush = DayColumnBuilder.ChipCapacityBrush;   // the shared amber «check this» tint
            column.CellBackgroundTooltipPath = relayPrefix + nameof(TeamCellsViewModel.IncompleteTooltip);
        }
        return column;
    }

    // The leg needs a team; on the roster every cell also needs an open relay day. Null ⇒ always editable.
    private static string? EnabledPath(RosterField field, string relayPrefix, string? dayPrefix) => dayPrefix is not null
        ? dayPrefix + (field == RosterField.RelayLeg
            ? nameof(RosterDayCellViewModel.CanEditRelayLeg)
            : nameof(RosterDayCellViewModel.CanEditRelay))
        : field == RosterField.RelayLeg ? relayPrefix + nameof(TeamCellsViewModel.HasTeam) : null;

    private static Control Cell(RosterField field, string value, string relayPrefix, string? dayPrefix)
    {
        var tooltip = relayPrefix + nameof(TeamCellsViewModel.Tooltip);
        if (field == RosterField.Relay)
        {
            var label = RosterCellFactory.BuildResultLabel(value, tooltip);
            if (dayPrefix is not null)
                label[!Visual.OpacityProperty] =
                    new Binding(dayPrefix + nameof(RosterDayCellViewModel.IsMember)) { Converter = DimWhenNotMember };
            return label;
        }

        var cell = new LazyTextCell(value, value, new SheetTextOptions
        {
            Mask = field == RosterField.RelayTeam ? SheetColumnBuilder.NumericMask.None : SheetColumnBuilder.NumericMask.Digits,
            CommitOnLostFocus = true,
            PlaceholderPath = field == RosterField.RelayTeam ? relayPrefix + nameof(TeamCellsViewModel.TeamNamePlaceholder) : null,
        });
        var enabled = EnabledPath(field, relayPrefix, dayPrefix);
        if (enabled is not null)
            cell[!InputElement.IsEnabledProperty] = new Binding(enabled) { FallbackValue = true };
        cell[!ToolTip.TipProperty] = new Binding(tooltip);
        if (dayPrefix is not null)
        {
            cell[!LazyEditCell.LockedDayNumberProperty] =
                new Binding(dayPrefix + nameof(RosterDayCellViewModel.LockedDayNumber));
            cell[!Visual.OpacityProperty] =
                new Binding(dayPrefix + nameof(RosterDayCellViewModel.IsMember)) { Converter = DimWhenNotMember };
        }
        return cell;
    }
}
