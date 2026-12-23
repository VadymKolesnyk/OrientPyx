using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using OrientPyx.Localization;
using OrientPyx.Presentation.Converters;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// A small fluent builder that turns a page's flat column list into the <see cref="SheetBand"/>
/// model <see cref="SheetTable"/> renders. Every column becomes a single-column
/// <see cref="SheetBand.BandKind.Identity"/> band (a plain one-tier header), with its cell built by
/// a <see cref="SheetCellKind.Custom"/> <see cref="SheetColumn.CellBuilder"/>.
///
/// This is the reusable replacement for the old per-page <c>SheetDataGrid</c> column XAML: pages used
/// to declare DataGridTemplateColumns; now they call <c>Text(...)</c>/<c>Combo(...)</c>/<c>Date(...)</c>
/// etc. in code-behind and hand the resulting bands to the table via its <c>Bands</c> property.
/// Headers are resolved (localized) here, so a language change is handled by rebuilding.
/// </summary>
public sealed class SheetColumnBuilder
{
    private static readonly BoolToOpacityConverter DimConverter = new();

    private readonly ILocalizationService _loc;
    private readonly List<SheetBand> _bands = [];

    public SheetColumnBuilder(ILocalizationService localization)
    {
        _loc = localization;
    }

    /// <summary>The numeric input mask a text cell enforces while typing.</summary>
    public enum NumericMask { None, Digits, Integer, Decimal, Time }

    /// <summary>The accumulated bands, ready to assign to <see cref="SheetTable.Bands"/>.</summary>
    public IReadOnlyList<SheetBand> Bands => _bands;

    /// <summary>
    /// Binds a cell's per-row day lock. Most tables lock as a whole (the table's own <c>IsLocked</c>,
    /// set from the page's day), but a table whose ROWS are days — the competition-days grid — has one
    /// lock state per row, so the cell reads the day number off the row itself. A zero means "open".
    /// </summary>
    private static Control WithRowLock(LazyEditCell cell, string? lockedDayPath)
    {
        if (lockedDayPath is not null)
            cell[!LazyEditCell.LockedDayNumberProperty] = new Binding(lockedDayPath);
        return cell;
    }

    // ── Display / editable text
    /// <summary>
    /// A text column: a read-only <see cref="TextBlock"/> in normal state, a <see cref="TextBox"/>
    /// once the cell enters edit. Pass <paramref name="editPath"/> = null for a read-only column; such a column may
    /// show a hover tooltip bound to <paramref name="toolTipPath"/> (a null value shows none).
    /// </summary>
    public SheetColumnBuilder Text(
        string headerKey,
        string displayPath,
        string? editPath = null,
        double? width = null,
        double minWidth = SheetColumn.SortHandleMinWidth,
        string? sortPath = null,
        NumericMask mask = NumericMask.None,
        string? enabledPath = null,
        string? opacityPath = null,
        string? placeholder = "—",
        string? placeholderPath = null,
        RentalChipRegistry? rentalChips = null,
        string? lockedDayPath = null,
        bool commitOnLostFocus = false,
        string? toolTipPath = null)
    {
        var column = NewColumn(headerKey, width, minWidth, sortPath ?? displayPath);
        // An editable text column supports fill-down paste straight to its bound property.
        column.PastePath = editPath;
        column.EnabledPath = enabledPath;
        column.CellBuilder = () =>
        {
            // A read-only column is a plain label; an editable one is a LazyTextCell — it shows the
            // value as text and turns into a flat in-cell TextBox on click/keystroke, the same "display
            // as text, edit on click" behaviour every sheet cell now shares.
            if (editPath is null)
                return ReadOnlyText(displayPath, opacityPath, toolTipPath);

            return WithRowLock(new LazyTextCell(displayPath, editPath, new SheetTextOptions
            {
                Mask = mask,
                Placeholder = placeholder,
                PlaceholderPath = placeholderPath,
                EnabledPath = enabledPath,
                OpacityPath = opacityPath,
                RentalChips = rentalChips,
                // The value lands once, when the edit ends (a typed «12» is never seen as «1» on the way).
                CommitOnLostFocus = commitOnLostFocus,
            }), lockedDayPath);
        };
        return Add(column, headerKey);
    }

    // ── ComboBox
    /// <summary>
    /// A combo column bound to <paramref name="itemsPath"/>/<paramref name="selectedPath"/> on the
    /// row, rendering each item's <paramref name="labelPath"/>.
    /// </summary>
    public SheetColumnBuilder Combo(
        string headerKey,
        string itemsPath,
        string selectedPath,
        string labelPath,
        double? width = null,
        double minWidth = SheetColumn.SortHandleMinWidth,
        string? sortPath = null,
        string? lockedDayPath = null,
        string? enabledPath = null)
    {
        // Sorted and filtered by the selected option's visible label (the text the user sees) unless the page
        // passes a better key (e.g. an enum value). Never left without a sort path: that made every such combo
        // share one column Key, so a filter, a hidden column or the filter popup's anchor hit all of them at once.
        var labelValuePath = $"{selectedPath}.{labelPath}";
        var column = NewColumn(headerKey, width, minWidth, sortPath ?? labelValuePath);
        column.FilterPath = labelValuePath;
        // Combo paste: a pasted value (single or fill-down) resolves to an option by exact label match
        // and only then sets the selection — see SheetColumn.IsComboPaste / SheetTable's paste flow.
        column.ComboItemsPath = itemsPath;
        column.ComboSelectedPath = selectedPath;
        column.ComboLabelPath = labelPath;
        column.EnabledPath = enabledPath;
        // A LazyComboCell: shows the selected option's label and builds the real SearchableComboBox only
        // when the cell is entered. Keeps virtualized rows light on pages with a combo per row.
        column.CellBuilder = () => WithRowLock(new LazyComboCell(
            () => new SearchableComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                SearchWatermark = _loc.Get("Common.Search"),
                TextSelector = item => item?.GetType().GetProperty(labelPath)?.GetValue(item) as string
                    ?? item?.ToString() ?? string.Empty,
                ItemTemplate = new FuncDataTemplate<object>((_, _) =>
                    new TextBlock { [!TextBlock.TextProperty] = new Binding(labelPath) }),
                [!ItemsControl.ItemsSourceProperty] = new Binding(itemsPath),
                [!SelectingItemsControl.SelectedItemProperty] =
                    new Binding(selectedPath) { Mode = BindingMode.TwoWay }
            },
            $"{selectedPath}.{labelPath}",
            selectedPath: selectedPath), lockedDayPath);
        // A per-row enabled flag: a disabled lazy cell never opens its editor (LazyEditCell honours IsEnabled).
        if (enabledPath is not null)
        {
            var build = column.CellBuilder;
            column.CellBuilder = () =>
            {
                var cell = build();
                cell[!Avalonia.Input.InputElement.IsEnabledProperty] = new Binding(enabledPath);
                return cell;
            };
        }
        return Add(column, headerKey);
    }

    // ── CalendarDatePicker (DateTimeOffset)
    /// <summary>
    /// A date column bound to a <c>DateTimeOffset?</c> property via the app's DateTimeOffset↔DateTime
    /// converter, formatted dd.MM.yyyy.
    /// </summary>
    public SheetColumnBuilder Date(
        string headerKey,
        string path,
        double? width = 160,
        double minWidth = SheetColumn.SortHandleMinWidth,
        string? placeholderKey = "Common.DatePlaceholder",
        string? lockedDayPath = null)
    {
        var column = NewColumn(headerKey, width, minWidth, path);
        var placeholder = placeholderKey is not null ? _loc.Get(placeholderKey) : null;
        column.CellBuilder = () => WithRowLock(new LazyDateCell(path, placeholder), lockedDayPath);
        return Add(column, headerKey);
    }

    // ── Fully custom cell
    /// <summary>A column whose cell is built entirely by the caller (e.g. a multi-button action cell).</summary>
    public SheetColumnBuilder Custom(
        string headerKey,
        Func<Control> cellBuilder,
        double? width = null,
        double minWidth = SheetColumn.SortHandleMinWidth,
        string? sortPath = null)
    {
        var column = NewColumn(headerKey, width, minWidth, sortPath ?? string.Empty);
        column.CellBuilder = cellBuilder;
        // Custom columns share Kind=Custom and (usually) have no sortPath, so the derived key would
        // collide across all of them on a page. The headerKey is a stable, language-independent id, so
        // fold it into the key — this keeps per-column width/hidden persistence distinct (LayoutKey pages).
        column.Key = $"Custom:{headerKey}:{sortPath ?? string.Empty}";
        return Add(column, headerKey);
    }

    // ── CheckBox (bool)
    /// <summary>
    /// A boolean column rendered as a centred <see cref="CheckBox"/> two-way bound to <paramref name="path"/>
    /// on the row. Sorts and filters on the same bool. Use for opt-in flags edited inline (e.g. a КП's
    /// "проблемний" toggle).
    /// </summary>
    public SheetColumnBuilder Check(
        string headerKey,
        string path,
        double? width = 90,
        double minWidth = SheetColumn.SortHandleMinWidth,
        string? enabledPath = null)
    {
        var column = NewColumn(headerKey, width, minWidth, path);
        // Ctrl+V on the box writes the pasted flag(s) to the same bool (fill-down for several lines).
        column.PastePath = path;
        column.CheckPaste = true;
        column.EnabledPath = enabledPath;
        column.CellBuilder = () =>
        {
            var box = new CheckBox
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                [!ToggleButton.IsCheckedProperty] = new Binding(path) { Mode = BindingMode.TwoWay }
            };
            // A checkbox toggles on a single click without ever going through LazyEditCell, so the
            // table's lock has to reach it directly.
            SheetLock.DisableWhenLocked(box);
            if (enabledPath is null)
                return box;
            // A per-row enabled flag on a wrapper, so it never fights the lock's own value on the box.
            return new Panel { Children = { box }, [!Avalonia.Input.InputElement.IsEnabledProperty] = new Binding(enabledPath) };
        };
        return Add(column, headerKey);
    }

    // ── Trailing delete action
    /// <summary>
    /// The trailing single-icon delete column. Clicking invokes <paramref name="onDelete"/> with the
    /// row; the table's keyboard Delete is wired separately via <c>DeleteCommand</c>/<c>DeleteRequested</c>.
    /// </summary>
    public SheetColumnBuilder DeleteAction(Action<object> onDelete, string tooltipKey)
    {
        var column = new SheetColumn(SheetCellKind.Custom)
        {
            Header = string.Empty,
            Width = 48,
            WidthCapped = true,
            MinWidth = 48,
            // Its own key: the derived one («Custom:::0») is the same as any other unsortable column's.
            Key = "Action:Delete",
        };
        column.CellBuilder = () => DeleteButton(onDelete, tooltipKey);
        _bands.Add(new SheetBand(SheetBand.BandKind.Identity, [column]) { Header = string.Empty });
        return this;
    }

    // ── Helpers
    private SheetColumn NewColumn(string headerKey, double? width, double minWidth, string sortPath)
    {
        var header = _loc.Get(headerKey);
        var column = new SheetColumn(SheetCellKind.Custom)
        {
            Header = header,
            ShortHeader = ShortHeaders.For(headerKey, _loc),
            // The columns picker and the filter menu both key off PickerLabel; flat pages get it from
            // the header so every data column is hideable and filterable (the roster builder sets its own).
            PickerLabel = header,
            SortPath = sortPath,
            // Every column may be squeezed down to the sort-handle floor regardless of any larger
            // per-column minWidth hint — so the sort button stays reachable on every column. The
            // passed minWidth only raises the floor when it is itself below the shared minimum.
            MinWidth = Math.Min(minWidth, SheetColumn.SortHandleMinWidth),
        };
        if (width is { } w)
        {
            column.Width = w;
            column.WidthCapped = true;
        }
        return column;
    }

    private SheetColumnBuilder Add(SheetColumn column, string headerKey)
    {
        column.HeaderKey = headerKey;
        // Two columns on one key would share a filter, a hidden flag, a saved width and the filter popup's
        // anchor. Fold the header key (stable, language-independent) into the later one.
        if (_bands.Exists(b => b.Columns.Any(c => c.Key == column.Key)))
            column.Key = $"{column.Key}:{headerKey}";
        _bands.Add(new SheetBand(SheetBand.BandKind.Identity, [column]) { Header = column.Header });
        return this;
    }

    /// <summary>
    /// Replaces the header of the column just added with ready-made text — for headers that are not a
    /// plain key (e.g. a per-day header formatted with the day number). Fluent, like <see cref="CellTint"/>.
    /// </summary>
    public SheetColumnBuilder HeaderText(string text)
    {
        var column = _bands[^1].Columns[^1];
        column.Header = text;
        column.ShortHeader = null;
        column.PickerLabel = text;
        _bands[^1].Header = text;
        return this;
    }

    /// <summary>
    /// Leaves the column just added out of the table's search box (see <see cref="SheetColumn.Searchable"/>) — for a
    /// running sequence number that would otherwise match almost any typed number. Fluent.
    /// </summary>
    public SheetColumnBuilder NotSearchable()
    {
        _bands[^1].Columns[^1].Searchable = false;
        return this;
    }

    /// <summary>
    /// Marks the column just added as holding values that may not repeat (see <see cref="SheetColumn.UniqueValues"/>): the
    /// fill handle continues a series there instead of copying. Fluent.
    /// </summary>
    public SheetColumnBuilder Unique()
    {
        _bands[^1].Columns[^1].UniqueValues = true;
        return this;
    }

    /// <summary>
    /// Sums the column just added in the table's status bar: <paramref name="path"/> is the numeric row property
    /// (an indexed path such as <c>Counts[0]</c> works) totalled over the displayed rows. Fluent — chain it right
    /// after the column. See <see cref="SheetColumn.SummaryPath"/>.
    /// </summary>
    public SheetColumnBuilder Summary(string path)
    {
        _bands[^1].Columns[^1].SummaryPath = path;
        return this;
    }

    /// <summary>
    /// Tints the whole cell of the column just added: when the row's <paramref name="flagPath"/> bool reads
    /// true the cell is painted <paramref name="brush"/> (else transparent), optionally with a tooltip from
    /// <paramref name="tooltipPath"/>. Fluent — chain it right after the column it decorates (e.g. after a
    /// Custom chip column to flag a rental chip due for collection). See <see cref="SheetColumn.CellBackgroundPath"/>.
    /// </summary>
    public SheetColumnBuilder CellTint(string flagPath, Avalonia.Media.IBrush brush, string? tooltipPath = null)
    {
        var column = _bands[^1].Columns[^1];
        column.CellBackgroundPath = flagPath;
        column.CellBackgroundBrush = brush;
        column.CellBackgroundTooltipPath = tooltipPath;
        return this;
    }

    /// <summary>
    /// Tints the whole cell of the column just added with a brush the row chooses: <paramref name="brushPath"/>
    /// is an <see cref="Avalonia.Media.IBrush"/> (or null ⇒ no tint) property on the bound row, optionally with
    /// a tooltip from <paramref name="tooltipPath"/>. Use when the cell needs more than one colour (e.g. the
    /// finish-read «Id» cell: red for a missing punch, yellow for any other bad status). Fluent — chain it
    /// right after the column it decorates. See <see cref="SheetColumn.CellBackgroundBrushPath"/>.
    /// </summary>
    public SheetColumnBuilder CellTintByBrush(
        string brushPath,
        Avalonia.Data.Converters.IValueConverter? brushConverter = null,
        string? tooltipPath = null)
    {
        var column = _bands[^1].Columns[^1];
        column.CellBackgroundBrushPath = brushPath;
        column.CellBackgroundBrushConverter = brushConverter;
        column.CellBackgroundTooltipPath = tooltipPath;
        return this;
    }

    private static Control ReadOnlyText(string displayPath, string? opacityPath, string? toolTipPath = null)
    {
        var block = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(10, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            [!TextBlock.TextProperty] = new Binding(displayPath)
        };
        if (opacityPath is not null)
            block[!Visual.OpacityProperty] = new Binding(opacityPath) { Converter = DimConverter };
        if (toolTipPath is not null)
        {
            // Stretched with a transparent fill, so the tooltip fires anywhere in the cell, not only over the glyphs.
            block.HorizontalAlignment = HorizontalAlignment.Stretch;
            block.Background = Brushes.Transparent;
            block[!ToolTip.TipProperty] = new Binding(toolTipPath);
        }
        return block;
    }

    private Button DeleteButton(Action<object> onDelete, string tooltipKey)
    {
        var button = new Button
        {
            Classes = { "danger", "small" },
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Content = new PathIcon
            {
                Data = Geometry.Parse("M6,7 h12 M9,7 v-2 h6 v2 M8,7 l1,13 h6 l1,-13"),
                Width = 14,
                Height = 14
            },
            [ToolTip.TipProperty] = _loc.Get(tooltipKey)
        };

        // Deleting a row is a write like any other; on a closed day the button is hidden rather than
        // greyed, so the action column doesn't sit there full of dead buttons.
        SheetLock.HideWhenLocked(button);
        // Rows may opt out of deletion by exposing a CanDelete = false property (e.g. the seeded
        // FSOU-member discount). Rows without the property leave the button visible (binding to a
        // missing property keeps the default), so every other table is unaffected.
        button[!Visual.IsVisibleProperty] = new Binding("CanDelete") { FallbackValue = true };
        button.Click += (_, _) =>
        {
            if (button.DataContext is { } row)
                onDelete(row);
        };
        return button;
    }
}
