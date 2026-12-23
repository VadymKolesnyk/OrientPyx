using TextSearch = OrientPyx.BusinessLogic.Services.Text.TextSearch;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Reactive;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// The app's shared editable table — a spreadsheet-style grid built imperatively from a
/// <see cref="SheetColumn"/>/<see cref="SheetBand"/> model. Every editable screen (control points,
/// groups, days, chips, and the participant roster) uses it; it replaced the Avalonia-DataGrid-based
/// <c>SheetDataGrid</c>.
///
/// Most pages build a flat one-tier header with <see cref="SheetColumnBuilder"/>. The participant
/// roster ("Мандатка") additionally uses the feature the DataGrid could not express: a true two-tier
/// (banded) header where per-day field columns sit under a spanning band label
/// (see <c>RosterColumnBuilder</c>). Rows are virtualized by an inner <see cref="ListBox"/>; the
/// header is frozen vertically and scrolls horizontally in lockstep with the body via one shared
/// outer scroller. Excel-style selection + focus-to-edit and Delete-with-confirmation are built in.
/// </summary>
public sealed partial class SheetTable : TemplatedControl
{
    // ── Bindable properties
    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<SheetTable, IEnumerable?>(nameof(ItemsSource));

    public static readonly StyledProperty<ILocalizationService?> LocalizationProperty =
        AvaloniaProperty.Register<SheetTable, ILocalizationService?>(nameof(Localization));

    public static readonly StyledProperty<IReadOnlyList<EventDay>?> DaysProperty =
        AvaloniaProperty.Register<SheetTable, IReadOnlyList<EventDay>?>(nameof(Days));

    public static readonly StyledProperty<IEnumerable<RosterFieldBlockViewModel>?> BlocksProperty =
        AvaloniaProperty.Register<SheetTable, IEnumerable<RosterFieldBlockViewModel>?>(nameof(Blocks));

    public static readonly StyledProperty<ICommand?> ToggleBlockCommandProperty =
        AvaloniaProperty.Register<SheetTable, ICommand?>(nameof(ToggleBlockCommand));

    public static readonly StyledProperty<object?> SelectedItemProperty =
        AvaloniaProperty.Register<SheetTable, object?>(nameof(SelectedItem), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<ICommand?> DeleteCommandProperty =
        AvaloniaProperty.Register<SheetTable, ICommand?>(nameof(DeleteCommand));

    /// <summary>The shared rental-chip set chip cells highlight against (bold-red when not rental).</summary>
    public static readonly StyledProperty<RentalChipRegistry?> RentalChipsProperty =
        AvaloniaProperty.Register<SheetTable, RentalChipRegistry?>(nameof(RentalChips));

    /// <summary>Command invoked (with the chip number) when a chip cell is double-clicked, to toggle it in the rental DB.</summary>
    public static readonly StyledProperty<ICommand?> ToggleRentalChipCommandProperty =
        AvaloniaProperty.Register<SheetTable, ICommand?>(nameof(ToggleRentalChipCommand));

    /// <summary>
    /// Property path to a <see cref="bool"/> on the bound row; when true, every cell's background in
    /// that row is tinted red (e.g. an unrecognised chip on the finish-read log). Null ⇒ no row tint.
    /// </summary>
    public static readonly StyledProperty<string?> RowHighlightPathProperty =
        AvaloniaProperty.Register<SheetTable, string?>(nameof(RowHighlightPath));

    /// <summary>
    /// Pre-built bands supplied by the caller. When set, the table renders these verbatim and does
    /// NOT build columns from <see cref="Days"/>/<see cref="Blocks"/> — this is how the flat day-mode
    /// table reuses the control without the roster's per-day banding.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyList<SheetBand>?> BandsProperty =
        AvaloniaProperty.Register<SheetTable, IReadOnlyList<SheetBand>?>(nameof(Bands));

    /// <summary>The competition's entry-fee discounts; drives the per-discount checkbox columns the
    /// roster auto-builds. Ignored when <see cref="Bands"/> is supplied (the day-mode table bakes the
    /// fee columns into its bands itself).</summary>
    public static readonly StyledProperty<IReadOnlyList<EntryFeeDiscount>?> DiscountsProperty =
        AvaloniaProperty.Register<SheetTable, IReadOnlyList<EntryFeeDiscount>?>(nameof(Discounts));

    /// <summary>Roster auto-build only.</summary>
    public static readonly StyledProperty<bool> RaisedFeeEnabledProperty =
        AvaloniaProperty.Register<SheetTable, bool>(nameof(RaisedFeeEnabled));

    /// <summary>Roster auto-build only: mirrors the competition's per-day payment mode, which decides
    /// whether «Оплата» is one identity column or a collapsible per-day block.</summary>
    public static readonly StyledProperty<bool> PaymentPerDayProperty =
        AvaloniaProperty.Register<SheetTable, bool>(nameof(PaymentPerDay));

    /// <summary>
    /// True when the table's day is closed for editing, which stops the table entering edit at all:
    /// no cell editor opens, Delete raises nothing, and a paste is ignored. This is the convenience
    /// half of the day lock — the guarantee lives in the business layer, which refuses the write even
    /// if some path gets here anyway. Reading, sorting, filtering and column tools stay untouched.
    /// </summary>
    public static readonly StyledProperty<bool> IsLockedProperty =
        AvaloniaProperty.Register<SheetTable, bool>(nameof(IsLocked));

    /// <summary>
    /// A live log's behaviour: when the body is scrolled to the very bottom and rows are added, it stays at the
    /// bottom so the new rows show at once (the finish read-out). Scrolled anywhere else, nothing moves.
    /// </summary>
    public static readonly StyledProperty<bool> FollowNewRowsProperty =
        AvaloniaProperty.Register<SheetTable, bool>(nameof(FollowNewRows));

    /// <summary>
    /// The row the user has just added (<see cref="ViewModels.AddedRow"/>): the table scrolls to it and focuses its first
    /// editable cell. Several tables of a page may bind the same request — the one holding the row takes it.
    /// </summary>
    public static readonly StyledProperty<ViewModels.AddedRow?> AddedRowProperty =
        AvaloniaProperty.Register<SheetTable, ViewModels.AddedRow?>(nameof(AddedRow));

    /// <summary>
    /// True while a cell of this table is being edited: from <c>BeginEdit</c> on a lazy cell until its editor retires
    /// (commit, cancel, focus moved away), and while a bare combo's dropdown the table opened is up. Set by the
    /// table itself; pages mirror it into <c>PageViewModelBase.IsEditingCell</c> (see <c>Views/Pages/SheetEditing</c>)
    /// so a live-data reload waits until the operator has left the cell.
    /// </summary>
    public static readonly StyledProperty<bool> IsEditingProperty =
        AvaloniaProperty.Register<SheetTable, bool>(nameof(IsEditing));

    /// <summary>Roster auto-build only; the competition's additional participant fields (one column each).</summary>
    public static readonly StyledProperty<IReadOnlyList<BusinessLogic.Models.CustomField>?> CustomFieldsProperty =
        AvaloniaProperty.Register<SheetTable, IReadOnlyList<BusinessLogic.Models.CustomField>?>(nameof(CustomFields));

    /// <summary>Roster auto-build only; point-scoring days.</summary>
    public static readonly StyledProperty<bool> ShowScoreProperty =
        AvaloniaProperty.Register<SheetTable, bool>(nameof(ShowScore));

    /// <summary>
    /// A stable id identifying this table's saved view in <c>views.json</c> (e.g. "participants.day").
    /// Persistence is active only when both this and <see cref="LayoutStore"/> are set; otherwise the
    /// table's column order/width/visibility stay in-memory only (the historical behaviour).
    /// </summary>
    public static readonly StyledProperty<string?> LayoutKeyProperty =
        AvaloniaProperty.Register<SheetTable, string?>(nameof(LayoutKey));

    /// <summary>Per-competition <c>views.json</c>.</summary>
    public static readonly StyledProperty<ITableLayoutStore?> LayoutStoreProperty =
        AvaloniaProperty.Register<SheetTable, ITableLayoutStore?>(nameof(LayoutStore));

    /// <summary>
    /// Page-supplied free text shown on the right of the status bar (e.g. "chips in rental: 12,
    /// unassigned: 3"). The status bar always shows the row counts and any per-column sums; this is an
    /// extra system-info line the page fills. Setting it (or any summary column existing) makes the bar
    /// visible.
    /// </summary>
    public static readonly StyledProperty<string?> StatusInfoProperty =
        AvaloniaProperty.Register<SheetTable, string?>(nameof(StatusInfo));

    public string? StatusInfo
    {
        get => GetValue(StatusInfoProperty);
        set => SetValue(StatusInfoProperty, value);
    }

    /// <summary>Keyboard delete; arg = skip-confirm.</summary>
    public event EventHandler<SheetDeleteEventArgs>? DeleteRequested;

    /// <summary>
    /// Raised when the user tries to edit a cell that a closed day holds read-only — the gesture that
    /// would normally open the editor. Nothing happening reads as the app ignoring the click, so the page
    /// answers with a modal explaining which day is closed and how to open it.
    ///
    /// Two sources feed this: a whole locked table (the per-day grids), and individual roster cells,
    /// which bubble <see cref="LazyEditCell.LockedEditAttemptedEvent"/> because the roster spans every
    /// day at once and is never locked as a whole.
    /// </summary>
    public event EventHandler<SheetLockedEditEventArgs>? LockedEditAttempted;

    /// <summary>
    /// Raised when the user picks "bulk edit this column" from a header's context menu; arg = the leaf
    /// column. The page opens its bulk-edit modal with that column preselected. Only fires for columns
    /// <see cref="CanBulkEditColumn"/> accepts (the menu item is hidden otherwise).
    /// </summary>
    public event EventHandler<SheetColumn>? BulkEditColumnRequested;

    /// <summary>
    /// Predicate the header menu consults before offering its "bulk edit this column" item, set by the
    /// page that owns which columns can be bulk-edited. Null ⇒ no column offers the item.
    /// </summary>
    public Func<SheetColumn, bool>? CanBulkEditColumn { get; set; }

    /// <summary>
    /// Raised when the user picks "bulk edit the selected values" (the cell menu / Shift+F6): the selection
    /// spans several rows of one column, and only those cells are to change. Offered for the columns
    /// <see cref="CanBulkEditColumn"/> accepts.
    /// </summary>
    public event EventHandler<SheetBulkEditSelectionEventArgs>? BulkEditSelectionRequested;

    /// <summary>
    /// The page's one row-level action (F8 and a cell-menu item): given the rows it would run over (the
    /// selected rows, see <see cref="SelectedRowItems"/>), returns the already-localized menu label, or null
    /// when the action does not apply to them (the item is hidden and F8 does nothing). Null ⇒ no action.
    /// </summary>
    public Func<IReadOnlyList<object>, string?>? RowActionLabel { get; set; }

    /// <summary>Raised when the user runs the row action (F8 / the cell menu); arg = the rows it applies to.</summary>
    public event EventHandler<IReadOnlyList<object>>? RowActionRequested;

    /// <summary>
    /// A text property of the row (e.g. «15 / 100.2 — Іваненко Іван») shown on the left of the status bar while that
    /// row is selected, bound to it so an edit shows at once. Null ⇒ nothing is shown.
    /// </summary>
    public string? SelectionCaptionPath { get; set; }

    /// <summary>
    /// The row's name in an undo step's label («Чіп — Іваненко Іван»). Null ⇒ the row's <c>FullName</c>, <c>Name</c>,
    /// <c>TeamName</c>, <c>Label</c>, <c>Code</c> or <c>Number</c>, whichever it has first.
    /// </summary>
    public Func<object, string?>? UndoRowLabel { get; set; }

    /// <summary>
    /// The «Скасувати / Повторити» items at the top of the cell menu, for the page the table is on — set once by the
    /// shell (null ⇒ no items). Static so no view has to wire it, and the table holds nothing of the page.
    /// </summary>
    public static ISheetUndoMenu? UndoMenu { get; set; }

    /// <summary>«Column — row» for the undo step a change in this cell makes.</summary>
    internal string UndoCellLabel(SheetColumn column, object? row)
    {
        var title = ColumnTitle(column);
        var name = row is null ? null : UndoRowLabel?.Invoke(row) ?? DefaultUndoRowLabel(row);
        if (string.IsNullOrWhiteSpace(name) || Localization is null)
            return title;
        return string.Format(Localization.Get("Undo.Label.Cell"), title, name.Trim());
    }

    private static string ColumnTitle(SheetColumn column)
        => string.IsNullOrEmpty(column.PickerLabel) ? column.Header : column.PickerLabel;

    private static readonly string[] UndoRowNameProperties = ["FullName", "Name", "TeamName", "Label", "Code", "Number"];

    private static string? DefaultUndoRowLabel(object row)
    {
        foreach (var name in UndoRowNameProperties)
        {
            if (row.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is { } property
                && property.GetValue(row) is { } value
                && Convert.ToString(value, System.Globalization.CultureInfo.CurrentCulture) is { Length: > 0 } text
                && !string.IsNullOrWhiteSpace(text))
                return text;
        }
        return null;
    }

    // One undo step for a paste / fill-down over several rows of the focused column.
    private IDisposable PasteGesture(int rows)
    {
        var column = FindFocusedCell()?.Column;
        if (column is null || Localization is null)
            return UndoGesture.Begin();
        return UndoGesture.Begin(rows > 1
            ? string.Format(Localization.Get("Undo.Label.Paste"), ColumnTitle(column), rows)
            : UndoCellLabel(column, _body?.SelectedItem));
    }

    /// <summary>
    /// The rows the current selection covers, in view order: every row of the multi-cell range (whatever
    /// columns it spans), else the selected row, else none. Row-level actions (F8) act on these.
    /// </summary>
    public IReadOnlyList<object> SelectedRowItems
    {
        get
        {
            if (HasRange)
            {
                var minRow = Math.Max(0, Math.Min(_anchorRow, _activeRow));
                var maxRow = Math.Min(Math.Max(_anchorRow, _activeRow), _sortedItems.Count - 1);
                var rows = new List<object>();
                for (var r = minRow; r <= maxRow; r++)
                    if (_sortedItems[r] is { } row)
                        rows.Add(row);
                return rows;
            }
            return SelectedItem is { } selected && RowIndexOf(selected) >= 0 ? [selected] : [];
        }
    }

    /// <summary>
    /// The leaf column the focused cell belongs to, or null when nothing in the table is focused. The
    /// page reads it to preselect the bulk-edit field for the cell the user was last in.
    /// </summary>
    public SheetColumn? FocusedColumn => FindFocusedCell()?.Column;

    public IEnumerable? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public ILocalizationService? Localization
    {
        get => GetValue(LocalizationProperty);
        set => SetValue(LocalizationProperty, value);
    }

    public IReadOnlyList<EventDay>? Days
    {
        get => GetValue(DaysProperty);
        set => SetValue(DaysProperty, value);
    }

    public IEnumerable<RosterFieldBlockViewModel>? Blocks
    {
        get => GetValue(BlocksProperty);
        set => SetValue(BlocksProperty, value);
    }

    public ICommand? ToggleBlockCommand
    {
        get => GetValue(ToggleBlockCommandProperty);
        set => SetValue(ToggleBlockCommandProperty, value);
    }

    public object? SelectedItem
    {
        get => GetValue(SelectedItemProperty);
        set => SetValue(SelectedItemProperty, value);
    }

    /// <summary>The confirm flow lives in the VM command.</summary>
    public ICommand? DeleteCommand
    {
        get => GetValue(DeleteCommandProperty);
        set => SetValue(DeleteCommandProperty, value);
    }

    /// <summary>When set, used instead of building from Days/Blocks.</summary>
    public IReadOnlyList<SheetBand>? Bands
    {
        get => GetValue(BandsProperty);
        set => SetValue(BandsProperty, value);
    }

    public IReadOnlyList<EntryFeeDiscount>? Discounts
    {
        get => GetValue(DiscountsProperty);
        set => SetValue(DiscountsProperty, value);
    }

    public bool RaisedFeeEnabled
    {
        get => GetValue(RaisedFeeEnabledProperty);
        set => SetValue(RaisedFeeEnabledProperty, value);
    }

    public bool PaymentPerDay
    {
        get => GetValue(PaymentPerDayProperty);
        set => SetValue(PaymentPerDayProperty, value);
    }

    public bool IsLocked
    {
        get => GetValue(IsLockedProperty);
        set => SetValue(IsLockedProperty, value);
    }

    public bool FollowNewRows
    {
        get => GetValue(FollowNewRowsProperty);
        set => SetValue(FollowNewRowsProperty, value);
    }

    public ViewModels.AddedRow? AddedRow
    {
        get => GetValue(AddedRowProperty);
        set => SetValue(AddedRowProperty, value);
    }

    /// <summary>See <see cref="IsEditingProperty"/>. Only the table sets it.</summary>
    public bool IsEditing
    {
        get => GetValue(IsEditingProperty);
        private set => SetValue(IsEditingProperty, value);
    }

    /// <summary>
    /// True while the live editor holds a value the operator changed but has not left yet (or a dropdown is open).
    /// A merely focused cell — the editor goes live on focus — reads false, so a live-data reload is held back only
    /// by typing in progress, never by the cursor simply resting on a cell.
    /// </summary>
    public bool HasUncommittedEdit => (_liveEditCell?.IsDirty ?? false) || _openCombo is { IsDropDownOpen: true };

    // The lazy cell whose editor is live right now (null while resting). Tracked by identity so a retire that
    // arrives late — a cell's retire is posted at Background priority, after the next cell's BeginEdit already
    // ran — can't clear the state the newer cell set.
    private LazyEditCell? _liveEditCell;

    /// <summary>
    /// Called by a lazy cell when its editor goes live / retires. Keeps <see cref="IsEditing"/> true while any
    /// cell edits (a bare combo opened through <see cref="OpenCombo"/> counts too).
    /// </summary>
    internal void NotifyCellEditing(LazyEditCell cell, bool editing)
    {
        if (editing)
        {
            _liveEditCell = cell;
            IsEditing = true;
            return;
        }
        if (!ReferenceEquals(_liveEditCell, cell))
            return;
        _liveEditCell = null;
        IsEditing = _openCombo is { IsDropDownOpen: true };
    }

    public IReadOnlyList<BusinessLogic.Models.CustomField>? CustomFields
    {
        get => GetValue(CustomFieldsProperty);
        set => SetValue(CustomFieldsProperty, value);
    }

    public bool ShowScore
    {
        get => GetValue(ShowScoreProperty);
        set => SetValue(ShowScoreProperty, value);
    }

    public string? LayoutKey
    {
        get => GetValue(LayoutKeyProperty);
        set => SetValue(LayoutKeyProperty, value);
    }

    public ITableLayoutStore? LayoutStore
    {
        get => GetValue(LayoutStoreProperty);
        set => SetValue(LayoutStoreProperty, value);
    }

    public RentalChipRegistry? RentalChips
    {
        get => GetValue(RentalChipsProperty);
        set => SetValue(RentalChipsProperty, value);
    }

    public ICommand? ToggleRentalChipCommand
    {
        get => GetValue(ToggleRentalChipCommandProperty);
        set => SetValue(ToggleRentalChipCommandProperty, value);
    }

    public string? RowHighlightPath
    {
        get => GetValue(RowHighlightPathProperty);
        set => SetValue(RowHighlightPathProperty, value);
    }

    // ── Template parts
    private SheetHeaderPanel? _header;
    private ListBox? _body;
    private ScrollViewer? _headerScroll;
    private ScrollViewer? _bodyScroll;
    private ScrollViewer? _statusScroll;
    private SheetStatusPanel? _statusPanel;
    private Border? _statusBar;
    private Border? _statusSumsRow;
    private TextBlock? _statusCounts;
    private TextBlock? _statusInfo;
    private TextBlock? _statusSelection;
    private TextBlock? _statusRow;
    private IDisposable? _statusRowBinding;
    private TextBox? _search;
    private Button? _searchClear;

    // The full band set as built (every column, hidden or not) — the input to filtering, the basis for
    // reorder/width carry. _visibleBands is what the header and rows actually render: the same bands
    // with hidden leaves dropped (and any band left with no visible leaf removed).
    private IReadOnlyList<SheetBand> _bands = [];
    private IReadOnlyList<SheetBand> _visibleBands = [];
    private RosterCellFactory? _cellFactory;
    private bool _editing;

    /// <summary>Raised after the column set (or any column's hidden state) changes, so a columns picker
    /// bound to this table can refresh its checkbox list.</summary>
    public event EventHandler? ColumnsChanged;

    public SheetTable()
    {
        // The table itself can hold keyboard focus (programmatically only — Tab still lands on the cells)
        // so the keyboard stays with it when the focused cell is virtualized away (see OnCellFocusLost).
        Focusable = true;
        IsTabStop = false;
        AddHandler(KeyDownEvent, OnTunnelKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnBubbleKeyDown, RoutingStrategies.Bubble);
        AddHandler(PointerPressedEvent, OnTunnelPointerPressed, RoutingStrategies.Tunnel);
        // A roster cell refuses on its own (its day is closed while the table as a whole is not), and
        // bubbles it here so the page gets one place to answer from.
        AddHandler(LazyEditCell.LockedEditAttemptedEvent, OnCellLockedEditAttempted);
        AddHandler(PointerPressedEvent, OnCellRightClick, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnTunnelPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnTunnelPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(PointerWheelChangedEvent, OnTunnelPointerWheel, RoutingStrategies.Tunnel);
        // The fill handle's drag (SheetTable.Fill.cs): the toggle key let go, and the table losing the pointer.
        AddHandler(KeyUpEvent, OnTunnelKeyUp, RoutingStrategies.Tunnel);
        AddHandler(PointerCaptureLostEvent, (_, e) =>
        {
            if (ReferenceEquals(e.Source, this))
                CancelFillDrag();
        });
    }

    // A focused ComboBox eats the mouse wheel to cycle its SelectedItem, so scrolling the table while a
    // combo cell is active would silently change that cell's value. Intercept the wheel in tunnel (the
    // table sees it before the combo): when it targets a closed combo, scroll the body ourselves and
    // swallow the event so the combo never spins. Open dropdowns keep their own wheel scrolling.
    private void OnTunnelPointerWheel(object? sender, PointerWheelEventArgs e)
    {
        if (_bodyScroll is null || e.Source is not Visual source)
            return;

        // While a press-drag selection is in progress the table holds the pointer capture, so the wheel
        // event is delivered to the table itself instead of being hit-tested — the body ScrollViewer (a
        // descendant) never sees it and the wheel appears dead. Scroll the body ourselves and, like edge
        // autoscroll, extend the selection to the cell that lands under the (stationary) cursor.
        // The same during a fill-handle drag, which then re-reads the cells it adds.
        if (_fillDragging)
        {
            ScrollBodyByWheel(e);
            _dragPoint = e.GetPosition(this);
            e.Handled = true;
            Dispatcher.UIThread.Post(() => UpdateFillTarget(_dragPoint), DispatcherPriority.Loaded);
            return;
        }
        // The fill layer lies over the body: a wheel over the dot scrolls the body, not nothing.
        if (IsInFillLayer(source))
        {
            ScrollBodyByWheel(e);
            e.Handled = true;
            return;
        }
        if (_dragging)
        {
            ScrollBodyByWheel(e);
            _dragPoint = e.GetPosition(this);
            e.Handled = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (_dragging)
                    ExtendDragSelectionTo(_dragPoint);
            }, DispatcherPriority.Loaded);
            return;
        }

        // The frozen header and the status-bar sums row are slaved to the body through their own
        // (scrollbar-hidden) ScrollViewers, which would still take a Shift+wheel / touchpad swipe and scroll
        // only themselves — the header drifting away from its columns. The body drives the offset: hand the
        // wheel to it, and the slaves follow through OffsetSync.
        if (IsInSlaveScroller(source))
        {
            ScrollBodyByWheel(e);
            e.Handled = true;
            return;
        }

        var combo = source as ComboBox ?? source.FindAncestorOfType<ComboBox>();
        if (combo is null || combo.IsDropDownOpen)
            return;

        ScrollBodyByWheel(e);
        e.Handled = true;
    }

    private bool IsInSlaveScroller(Visual source) =>
        (_headerScroll is not null && (source == _headerScroll || _headerScroll.IsVisualAncestorOf(source))) ||
        (_statusScroll is not null && (source == _statusScroll || _statusScroll.IsVisualAncestorOf(source)));

    // Applies one wheel notch to the body offset, the way the ScrollViewer would: a vertical wheel
    // scrolls rows, Shift turns it horizontal, and a horizontal delta (touchpad swipe, tilt wheel)
    // scrolls columns.
    private void ScrollBodyByWheel(PointerWheelEventArgs e)
    {
        if (_bodyScroll is null)
            return;
        const double step = 50;
        var delta = e.Delta;
        if ((e.KeyModifiers & KeyModifiers.Shift) != 0 && delta.X == 0)
            delta = new Vector(delta.Y, 0);
        var offset = _bodyScroll.Offset;
        _bodyScroll.Offset = new Vector(offset.X - delta.X * step, offset.Y - delta.Y * step);
    }

    // A focused cell that scrolls out of the viewport is recycled by the virtualizing body: its container
    // leaves the visual tree and Avalonia clears keyboard focus to nothing, so the next Ctrl+C / Shift+Arrow
    // goes to the window instead of this table and the selection looks dead. The cell reports that here
    // (see SheetCell); when focus really went nowhere, the table takes it so the keys keep arriving.
    // A focus move the user made (another cell, an editor, a button elsewhere) is left alone.
    internal void OnCellFocusLost(SheetCell cell)
    {
        if (_anchorRow < 0)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_anchorRow < 0 || !this.IsAttachedToVisualTree() || !IsEffectivelyVisible)
                return;
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            if (focused is not null && focused is not TopLevel)
                return;
            if (cell.IsAttachedToVisualTree() && cell.IsEffectivelyVisible)
                return;
            Focus();
        }, DispatcherPriority.Background);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == DaysProperty || change.Property == BlocksProperty ||
            change.Property == LocalizationProperty || change.Property == ToggleBlockCommandProperty ||
            change.Property == BandsProperty || change.Property == RentalChipsProperty ||
            change.Property == ToggleRentalChipCommandProperty ||
            change.Property == DiscountsProperty || change.Property == RaisedFeeEnabledProperty ||
            change.Property == ShowScoreProperty ||
            change.Property == PaymentPerDayProperty || change.Property == CustomFieldsProperty)
        {
            Rebuild();
        }
        else if (change.Property == ItemsSourceProperty && _body is not null)
        {
            HookItemsSource();
            ApplySortedView();
        }
        else if (change.Property == SelectedItemProperty)
        {
            if (_body is not null)
                _body.SelectedItem = SelectedItem;
            UpdateSelectionCaption();
        }
        else if (change.Property == StatusInfoProperty)
        {
            UpdateStatusBar();
        }
        else if (change.Property == AddedRowProperty && AddedRow is { Row: not null } added)
        {
            ShowAddedRow(added, AddedRowAttempts);
        }
        else if (change.Property == IsLockedProperty && _body is not null)
        {
            // Pushed, not bound: a binding to the table would keep every row it ever built alive (see SheetLock).
            // A frame's cells (no control yet, Child) take the lock when filled.
            foreach (var d in _body.GetVisualDescendants())
                if (d is SheetCell { Child: Control content })
                    SheetLock.Apply(content, IsLocked);
        }

        // The fill handle is offered only on an open table, outside a live edit.
        if (change.Property == IsLockedProperty || change.Property == IsEditingProperty)
            UpdateFillOverlay();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        // The banded header is built in code (its column set is dynamic); host it in a template slot.
        if (Localization is not null && e.NameScope.Find<Decorator>("PART_HeaderSlot") is { } slot)
        {
            _header = new SheetHeaderPanel(Localization);
            slot.Child = _header;
        }

        _headerScroll = e.NameScope.Find<ScrollViewer>("PART_HeaderScroll");

        // Global search box: typing re-filters the body live; the ✕ clears it and is shown only while
        // there is text. Escape (handled here so it works while the box has focus) clears + returns focus
        // to the table body.
        _search = e.NameScope.Find<TextBox>("PART_Search");
        _searchClear = e.NameScope.Find<Button>("PART_SearchClear");
        if (_search is not null)
        {
            _search.Text = _globalSearch;
            _search.GetObservable(TextBox.TextProperty).Subscribe(new SearchTextSync(this));
            _search.KeyDown += OnSearchKeyDown;
        }
        if (_searchClear is not null)
            _searchClear.Click += (_, _) =>
            {
                if (_search is not null)
                {
                    _search.Text = string.Empty;
                    _search.Focus();
                }
            };

        // Status bar parts. The per-column sums live in their own slot (a grid mirroring the leaf
        // columns), hosted in a scroller slaved to the body's horizontal offset like the header.
        _statusScroll = e.NameScope.Find<ScrollViewer>("PART_StatusScroll");
        _statusBar = e.NameScope.Find<Border>("PART_StatusBar");
        _statusSumsRow = e.NameScope.Find<Border>("PART_StatusSumsRow");
        _statusCounts = e.NameScope.Find<TextBlock>("PART_StatusCounts");
        _statusInfo = e.NameScope.Find<TextBlock>("PART_StatusInfo");
        _statusSelection = e.NameScope.Find<TextBlock>("PART_StatusSelection");
        _statusRow = e.NameScope.Find<TextBlock>("PART_StatusRow");
        UpdateSelectionCaption();
        if (e.NameScope.Find<Decorator>("PART_StatusSlot") is { } statusSlot)
        {
            _statusPanel = new SheetStatusPanel();
            statusSlot.Child = _statusPanel;
        }

        AttachFillLayer(e.NameScope.Find<Canvas>("PART_FillLayer"));

        _body = e.NameScope.Find<ListBox>("PART_Body");
        if (_body is not null)
        {
            HookItemsSource();
            _body.ItemsSource = ItemsSource;
            _body.SelectedItem = SelectedItem;
            _body.SelectionChanged += (_, args) =>
            {
                SelectedItem = _body.SelectedItem;
                if (args.AddedItems.Count > 0)
                    ScheduleScrollToSelected();
            };
            // A row scrolled (back) into view is built anew; its cells pick up the range wash and the anchor's
            // focus themselves once they land in the tree (SheetCell → OnCellRealized) — at ContainerPrepared the
            // row's cells don't exist yet.
            _body.ContainerPrepared += (_, args) =>
            {
                // A container made while the lock was different picks up the current state here.
                foreach (var d in args.Container.GetVisualDescendants())
                    if (d is SheetCell { Child: Control content })
                        SheetLock.Apply(content, IsLocked);
            };
            // The body's own ScrollViewer is created with its template; grab it once realized and
            // slave the header's horizontal offset to it so the two scroll left/right together.
            _body.TemplateApplied += (_, args) =>
            {
                _bodyScroll = args.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
                if (_bodyScroll is not null)
                {
                    _bodyScroll.GetObservable(ScrollViewer.OffsetProperty).Subscribe(new OffsetSync(this));
                    // The vertical scrollbar can appear/disappear (filtering, resize) without the offset
                    // changing; re-run the sync so the header's compensating padding follows the viewport.
                    _bodyScroll.GetObservable(ScrollViewer.ViewportProperty)
                        .Subscribe(new ViewportSync(this));
                }
            };
        }

        Rebuild();
    }

    // ── Column rebuild

    /// <summary>Call after a collapse/expand toggle (RosterColumnsChanged).</summary>
    public void Rebuild()
    {
        if (Localization is null)
            return;

        // Seed order/hidden/widths from the saved per-competition view the first time we build for this
        // (table + competition). Done before building bands so ApplyBandOrder/hidden re-apply pick it up.
        LoadLayoutIfNeeded();

        _cellFactory = new RosterCellFactory(Localization, RequestDelete, RentalChips);

        if (Bands is not null)
        {
            _bands = Bands;
        }
        else
        {
            if (Days is null || Blocks is null)
                return;
            var builder = new RosterColumnBuilder(Localization);
            _bands = builder.Build(Days, AsList(Blocks), Discounts ?? [], RaisedFeeEnabled, ShowScore, PaymentPerDay, _bands,
                CustomFields);
        }

        // Apply any user reorder (drag), keyed by a stable band signature so it survives rebuilds.
        _bands = ApplyBandOrder(_bands);

        // Re-apply the persisted hidden-key set: every rebuild creates fresh SheetColumn instances
        // (language change, collapse toggle, day-set change), so the hidden flag is restored by key.
        // Refresh each active filter's header from the matching fresh column too, so a chip's label
        // re-localizes on a language change (the filter itself survives by key).
        foreach (var band in _bands)
            foreach (var col in band.Columns)
            {
                col.IsHidden = _hiddenKeys.Contains(col.Key);
                // Remember the built width the first time this key appears, before a saved one lands on
                // top of it — ResetLayout has nothing else to restore from.
                if (!_builtWidths.ContainsKey(col.Key))
                    _builtWidths[col.Key] = col.Width;
                // A reset restores the built width BY KEY here, after the bands are built — see ResetLayout
                // for why it cannot be done before the rebuild.
                else if (_restoreBuiltWidths)
                    col.Width = _builtWidths[col.Key];
                // Restore a saved width by key — the first build has no previous bands for CarryWidths
                // to copy from, so saved widths would otherwise be lost until the next rebuild.
                if (_savedWidths is not null && _savedWidths.TryGetValue(col.Key, out var w))
                    col.Width = w;
                if (_filters.TryGetValue(col.Key, out var filter))
                    filter.Header = string.IsNullOrEmpty(col.PickerLabel) ? col.Header : col.PickerLabel;
            }
        _restoreBuiltWidths = false;

        _visibleBands = ComputeVisibleBands(_bands);

        if (_header is not null)
        {
            _header.ToggleBlock = ToggleBlockCommand;
            _header.SortBy = (column, additive) => ApplySort(column, additive);
            _header.MoveBand = MoveBand;
            _header.HideColumn = HideColumn;
            _header.BulkEditColumn = column => BulkEditColumnRequested?.Invoke(this, column);
            _header.CanBulkEdit = column => CanBulkEditColumn?.Invoke(column) == true;
            _header.ColumnResized = PersistLayout;
            _header.FilterColumn = ShowColumnFilter;
            _header.RemoveFilter = column => ClearColumnFilter(column.Key);
            _header.HasFilter = column => _filters.ContainsKey(column.Key);
            _header.SortColumn = _sortColumn;
            _header.SortDescending = _sortDescending;
            _header.SortLevels = _sortLevels;
            _header.Rebuild(_visibleBands);
        }

        _statusPanel?.Rebuild(_visibleBands);

        // (Re)stamp rows so their cell hosts pick up the current column set. The row grid's structure
        // depends only on the current _bands (identical for every row), so containers are safe to
        // recycle as the body scrolls — cell content is binding-driven and re-points to the new row's
        // DataContext on reuse. A new FuncDataTemplate instance on each Rebuild() forces ListBox to
        // discard the old containers, so collapse/expand/language/day-set changes still regenerate the
        // per-row grids cleanly. Recycling is the main win against scroll allocation / GC churn at 600 rows.
        ResetLazyRows();
        if (_body is not null)
            _body.ItemTemplate = new FuncDataTemplate<object>((_, _) => BuildRow(), supportsRecycling: true);

        ApplySortedView();
        ColumnsChanged?.Invoke(this, EventArgs.Empty);
    }

    // ── Column visibility
    // Keys of the columns the user has hidden. Persisted at the table level (not on a column instance)
    // because every Rebuild() makes fresh SheetColumn instances — the set is re-applied by key there.
    private readonly HashSet<string> _hiddenKeys = new();

    // ── Column filters
    // Active filters keyed by SheetColumn.Key (parallel to _hiddenKeys, and for the same reason: fresh
    // column instances on every Rebuild are matched back by key). Filtering is display-only — it shapes
    // the body's item list in ApplySortedView and never touches the bound source collection.
    private readonly Dictionary<string, SheetFilter> _filters = new();

    // Filter keys in the order they were first added, so Shift+F3 can clear the most recent one when no
    // filtered column is in focus. Re-applying an existing column's filter keeps its original position.
    private readonly List<string> _filterOrder = new();

    // ── Global search
    // A free-text "search every column" term, additive to the per-column filters: a row is shown only
    // when each whitespace-separated token appears (case-insensitively) in at least one of its visible
    // columns' displayed text. Display-only, like the column filters — it never touches the source
    // collection. Edited via the toolbar search box and refreshed through ApplySortedView.
    private string _globalSearch = string.Empty;
    private string _searchTerm = string.Empty;
    // Layout-tolerant variants of _searchTerm (wrong-keyboard-layout + s/i→ы), precomputed when the
    // term changes so PassesGlobalSearch only does substring checks per row. Empty when no search.
    private IReadOnlyList<string> _searchVariants = Array.Empty<string>();

    /// <summary>So a filter-chips bar can refresh.</summary>
    public event EventHandler? FiltersChanged;

    /// <summary>In no particular order; for the chips bar.</summary>
    public IReadOnlyCollection<SheetFilter> ActiveFilters => _filters.Values;

    public SheetFilter? GetColumnFilter(string key)
        => _filters.TryGetValue(key, out var f) ? f : null;

    /// <summary>An inactive filter clears it instead.</summary>
    public void SetColumnFilter(string key, SheetFilter filter)
    {
        if (!filter.IsActive)
        {
            ClearColumnFilter(key);
            return;
        }
        if (!_filters.ContainsKey(key))
            _filterOrder.Add(key);
        _filters[key] = filter;
        ApplySortedView();
        FiltersChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Rebuilds the body view.</summary>
    public void ClearColumnFilter(string key)
    {
        if (_filters.Remove(key))
        {
            _filterOrder.Remove(key);
            ApplySortedView();
            FiltersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Shift+F3 when the focused column has no filter to clear.</summary>
    public void ClearLastFilter()
    {
        if (_filterOrder.Count == 0)
            return;
        ClearColumnFilter(_filterOrder[^1]);
    }

    public void ClearAllFilters()
    {
        if (_filters.Count == 0)
            return;
        _filters.Clear();
        _filterOrder.Clear();
        ApplySortedView();
        FiltersChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The global "search all columns" term. Setting it re-filters the displayed rows so the whole
    /// (whitespace-trimmed) phrase appears as a substring of some visible column's text — spaces inside
    /// the term are matched literally, not split into independent tokens. Empty ⇒ no search.
    /// </summary>
    public string GlobalSearch
    {
        get => _globalSearch;
        set
        {
            var text = value ?? string.Empty;
            if (text == _globalSearch)
                return;
            _globalSearch = text;
            _searchTerm = text.Trim();
            _searchVariants = TextSearch.Variants(_searchTerm);
            // Debounce: typing fires this on every keystroke, and re-filtering scans every row's every
            // column (reflection-heavy). Coalesce a burst of keystrokes into one filter pass that runs
            // after a short pause, off the UI thread, so typing stays responsive at hundreds of rows.
            ScheduleSearchFilter();
        }
    }

    // ── Debounced search filtering
    // A timer that fires the actual re-filter a short moment after the last keystroke. Each keystroke
    // restarts it, so we filter once when typing pauses rather than on every character.
    private DispatcherTimer? _searchDebounce;
    // A monotonically increasing token: the background filter pass captures the current value and, when it
    // finishes, only applies its result if the token is still current (no newer keystroke has landed).
    private int _searchGeneration;
    private static readonly TimeSpan SearchDebounceDelay = TimeSpan.FromMilliseconds(180);

    private void ScheduleSearchFilter()
    {
        _searchDebounce ??= new DispatcherTimer { Interval = SearchDebounceDelay };
        _searchDebounce.Stop();
        // Re-point the tick handler each schedule so it always runs the latest closure state; simpler than
        // sharing one handler and reading fields, and the timer only ever has this one subscriber.
        _searchDebounce.Tick -= OnSearchDebounceTick;
        _searchDebounce.Tick += OnSearchDebounceTick;
        _searchDebounce.Start();
    }

    private void OnSearchDebounceTick(object? sender, EventArgs e)
    {
        _searchDebounce?.Stop();
        RunSearchFilterAsync();
    }

    // Computes the displayed list for the current search term OFF the UI thread (the reflection-heavy
    // filter/sort scan), then marshals only the body-assignment back to the UI thread. Guarded by a
    // generation token so a slow pass whose term is already stale is discarded instead of flickering the
    // old result back in.
    private async void RunSearchFilterAsync()
    {
        if (_body is null)
            return;

        var generation = ++_searchGeneration;

        // Snapshot the source on the UI thread (enumerating a live ObservableCollection off-thread is
        // unsafe); the per-row property reads inside BuildDisplayedItems are plain getters and safe to run
        // on the pool thread.
        var snapshot = new List<object?>();
        foreach (var item in ItemsSource ?? Array.Empty<object?>())
            snapshot.Add(item);

        List<object?>? displayed;
        try
        {
            displayed = await System.Threading.Tasks.Task.Run(() => BuildDisplayedItems(snapshot)).ConfigureAwait(true);
        }
        catch
        {
            // A row property throwing mid-scan (rare) shouldn't wedge search — fall back to a synchronous
            // pass on the UI thread, which matches the old behaviour.
            if (generation == _searchGeneration)
                ApplySortedView();
            return;
        }

        // A newer keystroke already scheduled another pass; drop this now-stale result.
        if (generation != _searchGeneration || _body is null)
            return;

        ClearRange();
        if (displayed is null)
        {
            // Search cleared and nothing else filters/sorts: bind the live source directly again.
            var unsorted = new List<object?>();
            foreach (var item in ItemsSource ?? Array.Empty<object?>())
                unsorted.Add(item);
            _sortedItems = unsorted;
            _body.ItemsSource = ItemsSource;
        }
        else
        {
            _sortedItems = displayed;
            _body.ItemsSource = displayed;
        }
        UpdateStatusBar();
    }

    /// <summary>Ctrl+F. No-op until templated.</summary>
    public void FocusSearch()
    {
        if (_search is null)
            return;
        _search.Focus();
        _search.SelectAll();
    }

    private void OnSearchTextChanged(string? text)
    {
        GlobalSearch = text ?? string.Empty;
        if (_searchClear is not null)
            _searchClear.IsVisible = !string.IsNullOrEmpty(text);
    }

    // Escape in the search box clears it and hands focus back to the table body, so the user can resume
    // keyboard cell navigation; an empty Escape just moves focus out without changing anything.
    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;
        e.Handled = true;
        if (_search is { } box && !string.IsNullOrEmpty(box.Text))
            box.Text = string.Empty;
        _body?.Focus();
    }

    private sealed class SearchTextSync(SheetTable owner) : IObserver<string?>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(string? value) => owner.OnSearchTextChanged(value);
    }

    /// <summary>
    /// The rows currently displayed, in on-screen order — the active column sort and filters applied.
    /// Equals the bound source order when nothing is sorted or filtered. Kept in sync on every
    /// filter/sort/source/rebuild by <see cref="ApplySortedView"/>.
    /// </summary>
    public IReadOnlyList<object?> VisibleItems => _sortedItems;

    /// <summary>
    /// For the values picker, in the column's own sort order: by the value under <see cref="SheetColumn.SortPath"/>
    /// (a date by the date, not «01.02.1990» before «02.01.1959» as text), the shown text naturally sorted when the
    /// column has no sort path or two texts share a key. <paramref name="passingOtherFilters"/> keeps only the rows
    /// that pass every OTHER column's filter and the search — the column's own filter is ignored, so the
    /// values it currently hides stay listed (unchecked) and can be brought back.
    /// </summary>
    public IReadOnlyList<string> DistinctValues(SheetColumn column, bool passingOtherFilters = false)
    {
        var sortPath = column.SortPath;
        var keys = new Dictionary<string, object?>();
        foreach (var item in ItemsSource ?? Array.Empty<object?>())
            if (item is not null && (!passingOtherFilters || PassesFilters(item, exceptColumnKey: column.Key)))
            {
                var text = CellText(column, item);
                if (!keys.ContainsKey(text))
                    keys[text] = string.IsNullOrEmpty(sortPath) ? null : ReadPath(item, sortPath);
            }
        var list = new List<string>(keys.Keys);
        list.Sort((a, b) =>
        {
            // The empty value («(порожні)») stays first whatever its key.
            if (a.Length == 0 || b.Length == 0)
                return (a.Length == 0 ? 0 : 1) - (b.Length == 0 ? 0 : 1);
            var byKey = CompareKeys(keys[a], keys[b]);
            return byKey != 0 ? byKey : NaturalCompare(a, b);
        });
        return list;
    }

    public SheetColumn? FindColumnByKey(string key)
    {
        foreach (var band in _bands)
            foreach (var col in band.Columns)
                if (col.Key == key)
                    return col;
        return null;
    }

    /// <summary>
    /// Shows <paramref name="row"/> («Перейти» from another page): when the column filters or the search hide it, they
    /// are cleared at once (no debounce); then the row is selected, scrolled into view and the cell of
    /// <paramref name="columnKey"/> (a column's key or its header's localization key) focused — the selected row's current
    /// column when it names no visible column.
    /// False when the row is not in the table at all (or the table is not templated yet).
    /// </summary>
    public bool RevealRow(object row, string? columnKey = null)
    {
        if (_body is null)
            return false;
        if (RowIndexOf(row) < 0)
        {
            var inSource = false;
            foreach (var item in ItemsSource ?? Array.Empty<object?>())
                if (Equals(item, row))
                {
                    inSource = true;
                    break;
                }
            if (!inSource)
                return false;

            ClearSearchNow();
            if (_filters.Count > 0)
            {
                _filters.Clear();
                _filterOrder.Clear();
                FiltersChanged?.Invoke(this, EventArgs.Empty);
            }
            ApplySortedView();
        }

        var index = RowIndexOf(row);
        if (index < 0)
            return false;
        var column = columnKey is null ? -1 : LeafIndexOf(columnKey);
        if (column < 0)
            column = Math.Clamp(_focusedColumn, 0, Math.Max(0, LeafColumnCount() - 1));

        SelectedItem = row;
        _body.SelectedItem = row;
        _body.ScrollIntoView(index);
        CollapseRange(index, column);
        // The row may need a layout pass to realize; focus its cell once it exists (as MoveRow).
        Dispatcher.UIThread.Post(FocusSelectedRowCell, DispatcherPriority.Loaded);
        return true;
    }

    // A table shown a moment ago may not have its body or rows yet: try a few layout passes later.
    private const int AddedRowAttempts = 3;

    // Posted, so the add has finished (bands rebuilt, a dialog or the busy overlay closed) before the focus moves.
    private void ShowAddedRow(ViewModels.AddedRow added, int attempts) =>
        Dispatcher.UIThread.Post(() =>
        {
            // Superseded by a newer row, or shown by another table of the page.
            if (!ReferenceEquals(AddedRow, added) || added.Row is not { } row)
                return;
            if (RevealRow(row, FirstEditableColumnKey(row)))
                added.Done();
            else if (attempts > 1)
                ShowAddedRow(added, attempts - 1);
        }, DispatcherPriority.Background);

    // The first visible column the user can type into on this row (not a flag), or null.
    private string? FirstEditableColumnKey(object row)
    {
        foreach (var band in _visibleBands)
            foreach (var col in band.Columns)
                if (col is { PastePath: not null, CheckPaste: false } && IsCellEnabled(col, row))
                    return col.Key;
        return null;
    }

    /// <summary>
    /// Selects <paramref name="row"/> and scrolls to it from a background event (a chip just read), also when it is selected
    /// already but scrolled away. Unlike <see cref="RevealRow"/> it keeps the filters and the search, and the focus moves only
    /// when it is on the table's cells, so typing elsewhere on the page goes on. False when the row is not shown.
    /// </summary>
    public bool ShowRow(object row)
    {
        if (_body is null)
            return false;
        var index = RowIndexOf(row);
        if (index < 0)
            return false;
        var focusCell = _body.IsKeyboardFocusWithin;
        SelectedItem = row;
        _body.SelectedItem = row;
        CollapseRange(index, Math.Clamp(_focusedColumn, 0, Math.Max(0, LeafColumnCount() - 1)));
        ScheduleScrollToSelected();
        if (focusCell)
            Dispatcher.UIThread.Post(FocusSelectedRowCell, DispatcherPriority.Loaded);
        return true;
    }

    // Drops the search term now, without the debounced pass (the caller re-applies the view itself).
    private void ClearSearchNow()
    {
        if (_globalSearch.Length == 0)
            return;
        _globalSearch = string.Empty;
        _searchTerm = string.Empty;
        _searchVariants = Array.Empty<string>();
        // The box's change handler then sees the same (empty) term and schedules nothing.
        if (_search is not null)
            _search.Text = string.Empty;
        if (_searchClear is not null)
            _searchClear.IsVisible = false;
    }

    // The leaf index of a visible column (as BuildRow lays them out) by its key or its header key, or -1.
    private int LeafIndexOf(string key)
    {
        var index = 0;
        foreach (var band in _visibleBands)
            foreach (var col in band.Columns)
            {
                if (col.Key == key || (col.HeaderKey.Length > 0 && col.HeaderKey == key))
                    return index;
                index++;
            }
        return -1;
    }

    // The text a column renders for a row — the single source of truth shared by filtering, the values
    // picker and the cell "filter by this value" menu, so all three agree on "the value of this cell".
    // Combo/option columns read their label path; dates format to match the dd.MM.yyyy display.
    private static string CellText(SheetColumn column, object row)
        => FormatValue(ReadPath(row, column.FilterPath));

    // The text a filter compares for a row: the "by status" mode reads the column's status token path when
    // it has one of its own (the roster's «Номер» → CheckedIn), every other mode the visible cell text.
    private static string FilterText(SheetColumn column, object row, SheetFilterMode mode)
        => mode == SheetFilterMode.Status && column.StatusPath.Length > 0
            ? FormatValue(ReadPath(row, column.StatusPath))
            : CellText(column, row);

    // The rental states of a chip column's cell for the "by status" mode (SheetColumn.RentalStatusFilter): the
    // cell's own chip, or every chip its StatusPath lists (the roster's merged all-days cell; none on a day the
    // participant does not run). Judged against RentalChips — the set that bold-reds a non-rental chip.
    private IEnumerable<string> RentalStatuses(SheetColumn column, object row)
    {
        if (column.StatusPath.Length == 0)
            return [RentalChipStatus.Of(RentalChips, CellText(column, row))];
        return ReadPath(row, column.StatusPath) is IEnumerable<string> chips
            ? chips.Select(chip => RentalChipStatus.Of(RentalChips, chip)).ToList()
            : [];
    }

    // The text COPY reads for a cell of an off-screen (unrealized) row — uses CopyPath, which defaults
    // to FilterPath but is overridden where the filter value differs from the display (payment amount
    // vs. its status token, collapsed merged values). A realized cell is read directly instead (its
    // rendered text wins); this is the fallback only.
    private static string CopyText(SheetColumn column, object row)
        => FormatValue(ReadPath(row, column.CopyPath));

    private static string FormatValue(object? value)
        => value switch
        {
            null => string.Empty,
            DateTimeOffset dto => dto.ToString("dd.MM.yyyy"),
            DateTime dt => dt.ToString("dd.MM.yyyy"),
            // Fees/sums are whole numbers — format like the fee cells (FormatSum: trim trailing zeros,
            // invariant) so copy/filter agree with what's on screen, no stray ",0".
            decimal dec => FormatSum(dec),
            double dbl => FormatSum((decimal)dbl),
            bool b => b ? CheckedMark : UncheckedMark,
            _ => value.ToString() ?? string.Empty
        };

    // True when a row passes every active filter (an absent/now-hidden column's filter is ignored) AND
    // the global search term. The two are independent gates; both must pass. `exceptColumnKey` skips that
    // one column's filter (the values picker lists what the other filters leave).
    private bool PassesFilters(object? row, string? exceptColumnKey = null)
    {
        if (row is null)
            return true;
        foreach (var filter in _filters.Values)
        {
            if (filter.ColumnKey == exceptColumnKey)
                continue;
            var col = FindColumnByKey(filter.ColumnKey);
            if (col is null)
                continue;
            var passes = filter.Mode == SheetFilterMode.Status && col.RentalStatusFilter
                ? filter.MatchesAnyStatus(RentalStatuses(col, row))
                : filter.Matches(FilterText(col, row, filter.Mode));
            if (!passes)
                return false;
        }
        return PassesGlobalSearch(row);
    }

    // True when the whole search phrase appears (case-insensitively) as a substring of at least one
    // visible column's text. The phrase is matched literally — spaces inside it are part of the term, so
    // "4 в 1" only matches a cell that actually contains "4 в 1", not any cell that happens to contain a
    // "4", a "в" and a "1" separately. An empty term passes everything. Hidden columns are excluded so a
    // search matches what the user can actually see, mirroring the column filters. The term is expanded
    // via TextSearch into wrong-keyboard-layout and s/i→ы variants — a cell matches any of them.
    private bool PassesGlobalSearch(object row)
    {
        if (_searchTerm.Length == 0)
            return true;

        foreach (var band in _visibleBands)
            foreach (var col in band.Columns)
            {
                if (!col.Filterable || !col.Searchable)
                    continue;
                if (TextSearch.ContainsAny(CellText(col, row), _searchVariants))
                    return true;
            }
        return false;
    }

    // Opens the per-column filter editor anchored at the given control (header cell or cell).
    private void ShowColumnFilter(SheetColumn column, Control anchor)
    {
        if (Localization is null || !column.Filterable)
            return;
        var popup = new ColumnFilterPopup(this, column, Localization);
        popup.Show(anchor);
    }

    // Header entry point (a right-click): anchor the popup at the header cell that was right-clicked.
    private void ShowColumnFilter(SheetColumn column)
    {
        var anchor = _header is not null && _header.HeaderCellFor(column) is { } cell ? cell : (Control)this;
        ShowColumnFilter(column, anchor);
    }

    /// <summary>The filter editor's «Інші дії»: the column menu (remove filter, bulk edit, hide) at its header.</summary>
    internal void ShowColumnMenu(SheetColumn column) => _header?.ShowColumnMenu(column);

    /// <summary>
    /// The leaf columns the user can show/hide, in display order, with a readable label each. The
    /// trailing action column and any column without a picker label are excluded — only real data
    /// columns are listable. Used by the columns picker to render its checkbox list.
    /// </summary>
    public IReadOnlyList<SheetColumn> ToggleableColumns()
    {
        var list = new List<SheetColumn>();
        // Any column carrying a PickerLabel is toggleable — including the participants tables' Actions
        // (delete) column, which now sets one. Tables whose delete column has no label (the generic
        // SheetColumnBuilder.DeleteAction) stay excluded.
        foreach (var band in _bands)
            foreach (var col in band.Columns)
                if (!string.IsNullOrEmpty(col.PickerLabel))
                    list.Add(col);
        return list;
    }

    /// <summary>Shows or hides the column with the given key, then rebuilds. No-op if already in that state.</summary>
    public void SetColumnHidden(string key, bool hidden)
    {
        var changed = hidden ? _hiddenKeys.Add(key) : _hiddenKeys.Remove(key);
        if (changed)
        {
            Rebuild();
            PersistLayout();
            ColumnVisibilityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>True if the column with this key is currently shown (not in the hidden set).</summary>
    public bool IsColumnVisible(string key) => !_hiddenKeys.Contains(key);

    /// <summary>Raised after a column is hidden or shown, so a page can lazily (re)compute the data
    /// behind a column only while it's visible.</summary>
    public event EventHandler? ColumnVisibilityChanged;

    // Hide a column from the header context menu.
    private void HideColumn(SheetColumn column) => SetColumnHidden(column.Key, true);

    // Drops hidden leaves from each band; a band with no visible leaf is removed entirely. Returns the
    // input list unchanged (same references) when nothing is hidden, so the common case allocates nothing.
    private static IReadOnlyList<SheetBand> ComputeVisibleBands(IReadOnlyList<SheetBand> bands)
    {
        // A band with no columns at all (e.g. a roster day block while the day list is momentarily empty) is dropped
        // too: the header would span it over zero grid columns, which Avalonia rejects.
        var anyHidden = false;
        foreach (var b in bands)
        {
            if (b.Columns.Count == 0)
                anyHidden = true;
            foreach (var c in b.Columns)
                if (c.IsHidden) { anyHidden = true; break; }
        }

        if (!anyHidden)
            return bands;

        var result = new List<SheetBand>(bands.Count);
        foreach (var band in bands)
        {
            var visible = new List<SheetColumn>(band.Columns.Count);
            foreach (var c in band.Columns)
                if (!c.IsHidden)
                    visible.Add(c);
            if (visible.Count == 0)
                continue;
            result.Add(visible.Count == band.Columns.Count
                ? band
                : new SheetBand(band.Kind, visible) { Header = band.Header, Block = band.Block });
        }
        return result;
    }

    // ── Band reorder (drag)
    // The desired top-level band order, as stable signatures. Null until the user reorders.
    private List<string>? _bandOrder;

    // The active sort, as an ordered list of levels: sort first by [0], ties broken by [1], and so on.
    // Empty ⇒ unsorted (source order). A plain header click replaces the whole list with one level;
    // Shift+click appends/toggles an additional level; the custom-sort dialog sets the list wholesale.
    private readonly List<SortLevel> _sortLevels = new();

    // The primary (first) sort level's column/direction, kept in sync so the header arrow indicator and
    // the existing single-level fast path keep working unchanged.
    private SheetColumn? _sortColumn => _sortLevels.Count > 0 ? _sortLevels[0].Column : null;
    private bool _sortDescending => _sortLevels.Count > 0 && _sortLevels[0].Descending;

    // ── Persisted view (per-competition views.json)
    // Saved widths by column key, applied onto freshly built columns (the first build has no previous
    // bands for CarryWidths to copy from). Loaded once per (LayoutKey + competition).
    private Dictionary<string, double>? _savedWidths;
    // The width each column was BUILT with, captured the first time a key is seen (before any saved width
    // is applied over it). ResetLayout restores from here — the column instances outlive a rebuild, so
    // there is otherwise nothing left that remembers the un-resized width.
    private readonly Dictionary<string, double> _builtWidths = new();
    // Set by ResetLayout for the duration of the rebuild it triggers, so the width restore happens by key
    // after the bands are built (the roster builder's positional CarryWidths would otherwise win).
    private bool _restoreBuiltWidths;
    // "<LayoutKey>|<scopeId>" the cached layout was loaded for; cleared on a competition/key change so
    // Rebuild reloads (and never carries one competition's view into another).
    private string? _loadedFor;

    // Loads the saved view for (LayoutKey + current competition) the first time it is needed, seeding
    // _bandOrder / _hiddenKeys / _savedWidths. Reloads when the competition (or key) changes, so one
    // competition's view never carries into another. No-op when persistence isn't configured.
    private void LoadLayoutIfNeeded()
    {
        if (LayoutStore is not { } store || LayoutKey is not { } key)
            return;

        var scope = $"{key}|{store.CurrentScopeId ?? string.Empty}";
        if (_loadedFor == scope)
            return;
        _loadedFor = scope;

        // Reset any in-memory view from the previous competition before applying the new one.
        _bandOrder = null;
        _hiddenKeys.Clear();
        _savedWidths = null;

        var layout = store.Load(key);
        if (layout is null)
            return;

        if (layout.Order.Count > 0)
            _bandOrder = new List<string>(layout.Order);
        foreach (var hidden in layout.Hidden)
            _hiddenKeys.Add(hidden);
        _savedWidths = new Dictionary<string, double>();
        foreach (var (colKey, col) in layout.Columns)
            if (col.Width is { } w)
                _savedWidths[colKey] = w;
    }

    // Serializes the current order / hidden set / widths and saves them for this table. Called after a
    // hide/show, a band reorder, or a finished column resize. Loading seeds the cache fields directly
    // (not through these mutation paths), so there's no save-back loop to guard against. No-op when
    // persistence isn't configured.
    private void PersistLayout()
    {
        if (LayoutStore is not { } store || LayoutKey is not { } key)
            return;

        store.Save(key, CaptureLayout());
    }

    /// <summary>
    /// Stores the table's current view (order, hidden set, widths) as the application-wide default for
    /// this table, so competitions that have no view of their own start from it. Only this table's entry
    /// is written. No-op when persistence isn't configured.
    /// </summary>
    public void SaveLayoutAsDefault()
    {
        if (LayoutStore is not { } store || LayoutKey is not { } key)
            return;

        var layout = CaptureLayout();
        store.SaveDefault(key, layout);
        // Also pin it as this competition's own view, so "save as default" doesn't read as a no-op here
        // while every other competition changes.
        store.Save(key, layout);
    }

    /// <summary>
    /// Drops this table's saved view in both layers (this competition and the application default) and
    /// rebuilds from the layout the view itself declares. No-op when persistence isn't configured.
    /// </summary>
    public void ResetLayout()
    {
        if (LayoutStore is not { } store || LayoutKey is not { } key)
            return;

        store.ClearLayout(key);
        _bandOrder = null;
        _hiddenKeys.Clear();
        _savedWidths = null;
        // Widths live on the column instances and survive a rebuild, so ask the rebuild to restore each
        // column's built width. It must happen INSIDE Rebuild, by key, after the bands are built: the
        // roster builder's CarryWidths copies widths from the previous bands POSITIONALLY (index + Kind),
        // and the previous bands are still in the order being reset away from — so anything written here
        // would be overwritten, landing widths on the wrong columns.
        _restoreBuiltWidths = true;
        Rebuild();
        ColumnVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>True when persistence is configured for this table, so the view actions apply to it.</summary>
    public bool SupportsLayoutPersistence => LayoutStore is not null && LayoutKey is not null;

    // Snapshots the current order / hidden set / widths. Also refreshes the in-memory width cache, so the
    // next Rebuild re-applies the CURRENT widths by key (line ~335) rather than the stale values loaded
    // once at session start — without it, resizing a column then hiding/reordering any column reverts the
    // resize on rebuild.
    private TableLayout CaptureLayout()
    {
        var layout = new TableLayout
        {
            Order = new List<string>(_bandOrder ?? CurrentBandSignatures()),
            Hidden = new List<string>(_hiddenKeys),
        };
        _savedWidths = new Dictionary<string, double>();
        foreach (var band in _bands)
            foreach (var col in band.Columns)
                if (!string.IsNullOrEmpty(col.Key))
                {
                    layout.Columns[col.Key] = new ColumnLayout { Width = col.Width };
                    if (col.Width is { } w)
                        _savedWidths[col.Key] = w;
                }

        return layout;
    }

    // The signatures of the current bands in their built order (used when the user hasn't reordered but
    // we still want to persist a stable order alongside widths/hidden).
    private List<string> CurrentBandSignatures()
    {
        var sigs = new List<string>(_bands.Count);
        foreach (var band in _bands)
            sigs.Add(Signature(band));
        return sigs;
    }

    private static string Signature(SheetBand band)
    {
        // Field blocks are identified by their block reference; identity/action bands by first kind+header.
        if (band.Block is not null)
            return "block:" + band.Block.Field;
        return "id:" + band.Columns[0].Kind + ":" + band.Header;
    }

    private IReadOnlyList<SheetBand> ApplyBandOrder(IReadOnlyList<SheetBand> bands)
    {
        if (_bandOrder is null)
            return bands;

        var bySig = new Dictionary<string, SheetBand>();
        foreach (var b in bands)
            bySig[Signature(b)] = b;

        var ordered = new List<SheetBand>(bands.Count);
        foreach (var sig in _bandOrder)
            if (bySig.Remove(sig, out var b))
                ordered.Add(b);
        // A band the saved order does not know (a column added since — a new field, a day) goes right after the band
        // built before it, so it appears where the build puts it rather than at the far end.
        for (var i = 0; i < bands.Count; i++)
        {
            var b = bands[i];
            if (!bySig.ContainsValue(b))
                continue;
            var at = 0;
            for (var p = i - 1; p >= 0; p--)
            {
                var placed = ordered.IndexOf(bands[p]);
                if (placed >= 0)
                {
                    at = placed + 1;
                    break;
                }
            }
            ordered.Insert(at, b);
        }
        return ordered.Count == bands.Count ? ordered : bands;
    }

    // The header reorders over the VISIBLE bands, so its from/to are indices into _visibleBands. Map
    // them onto the full _bands (which may contain hidden bands between them) by signature, then move.
    private void MoveBand(int from, int to)
    {
        if (from < 0 || from >= _visibleBands.Count || to < 0 || to >= _visibleBands.Count || from == to)
            return;

        var fromSig = Signature(_visibleBands[from]);
        var toSig = Signature(_visibleBands[to]);

        var order = new List<string>(_bands.Count);
        foreach (var b in _bands)
            order.Add(Signature(b));

        var fromIndex = order.IndexOf(fromSig);
        var toIndex = order.IndexOf(toSig);
        if (fromIndex < 0 || toIndex < 0)
            return;

        order.RemoveAt(fromIndex);
        order.Insert(toIndex, fromSig);
        _bandOrder = order;
        Rebuild();
        PersistLayout();
    }

    // Keep the sorted view fresh when rows are added/removed in the source collection.
    private INotifyCollectionChanged? _hookedSource;

    private void HookItemsSource()
    {
        if (_hookedSource is not null)
            _hookedSource.CollectionChanged -= OnSourceCollectionChanged;
        _hookedSource = ItemsSource as INotifyCollectionChanged;
        if (_hookedSource is not null)
            _hookedSource.CollectionChanged += OnSourceCollectionChanged;
    }

    private void OnSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Read before the view takes the change: layout hasn't run yet, so the scroller still measures the old rows.
        var follow = FollowNewRows && e.Action == NotifyCollectionChangedAction.Add && IsScrolledToBottom();
        ApplySortedView();
        if (follow)
            ScheduleScrollToBottom();
    }

    // At the bottom = no more rows below the viewport (also true while every row fits). An empty table is not
    // following anything: a day switch / first load refills it from empty and must open at the top.
    private bool IsScrolledToBottom()
    {
        if (_bodyScroll is null || _sortedItems.Count == 0)
            return false;
        var max = _bodyScroll.Extent.Height - _bodyScroll.Viewport.Height;
        return _bodyScroll.Offset.Y >= max - 1;
    }

    private bool _scrollToBottomPending;

    // Once the added rows are laid out (Loaded runs after the layout pass), scroll to the new bottom. One pass per
    // batch: a read-out sync adding several rows posts once. The horizontal offset is kept — ScrollIntoView would
    // reset it on a table wider than the viewport.
    private void ScheduleScrollToBottom()
    {
        if (_scrollToBottomPending)
            return;
        _scrollToBottomPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollToBottomPending = false;
            if (_bodyScroll is null)
                return;
            var maxY = Math.Max(0, _bodyScroll.Extent.Height - _bodyScroll.Viewport.Height);
            if (_bodyScroll.Offset.Y < maxY)
                _bodyScroll.Offset = new Vector(_bodyScroll.Offset.X, maxY);
        }, DispatcherPriority.Loaded);
    }

    // ── Sorting
    // One level of a multi-column sort: the column and its direction. The sort is an ordered list of
    // these — rows are ordered by the first, ties broken by the second, and so on.
    public sealed class SortLevel(SheetColumn column, bool descending)
    {
        public SheetColumn Column { get; } = column;
        public bool Descending { get; set; } = descending;
    }

    // A plain header click: cycles unsorted → ascending → descending on that column, REPLACING any
    // existing multi-level sort with a single level. Shift+click instead adds/toggles this column as an
    // additional (secondary, tertiary, …) sort level, preserving the earlier levels. Sorting reorders a
    // display copy of the items; the source collection is left untouched so the VM's selection/delete
    // keep working by reference.
    private void ApplySort(SheetColumn column) => ApplySort(column, additive: false);

    private void ApplySort(SheetColumn column, bool additive)
    {
        if (string.IsNullOrEmpty(column.SortPath))
            return;

        var existing = _sortLevels.Find(l => l.Column.Key == column.Key);
        if (additive)
        {
            // Shift+click: toggle this column's direction if it's already a level, else append it.
            if (existing is not null)
                existing.Descending = !existing.Descending;
            else
                _sortLevels.Add(new SortLevel(column, descending: false));
        }
        else
        {
            // Plain click: if this column is ALREADY the sole primary sort, flip its direction; otherwise
            // start a fresh single-level ascending sort on it (discarding any multi-level sort).
            var flipToDescending = _sortLevels.Count == 1 && _sortLevels[0].Column.Key == column.Key && !_sortLevels[0].Descending;
            _sortLevels.Clear();
            _sortLevels.Add(new SortLevel(column, descending: flipToDescending));
        }

        RefreshSortHeader();
        ApplySortedView();
        SortChanged?.Invoke(this, EventArgs.Empty);
    }

    // Pushes the current primary level to the header (arrow indicator) and the full level list (so it can
    // paint the "1/2/3" rank badges on secondary columns), then rebuilds the header visuals.
    private void RefreshSortHeader()
    {
        if (_header is null)
            return;
        _header.SortColumn = _sortColumn;
        _header.SortDescending = _sortDescending;
        _header.SortLevels = _sortLevels;
        _header.Rebuild(_visibleBands);
    }

    /// <summary>Raised after the active sort (columns or directions) changes, so a sort dialog can refresh.</summary>
    public event EventHandler? SortChanged;

    /// <summary>The active sort levels, in priority order (first = primary). Empty ⇒ unsorted.</summary>
    public IReadOnlyList<SortLevel> SortLevels => _sortLevels;

    /// <summary>The leaf columns that can take part in a sort (have a sort path, are toggleable), in
    /// display order — the choices offered by the custom-sort dialog.</summary>
    public IReadOnlyList<SheetColumn> SortableColumns()
    {
        var list = new List<SheetColumn>();
        foreach (var band in _bands)
            foreach (var col in band.Columns)
                if (!string.IsNullOrEmpty(col.SortPath) && !string.IsNullOrEmpty(col.PickerLabel))
                    list.Add(col);
        return list;
    }

    /// <summary>Replaces the whole sort with the given ordered levels (as (column key, descending) pairs).
    /// Unknown keys are ignored. Used by the custom-sort dialog's Apply.</summary>
    public void SetSortLevels(IReadOnlyList<(string Key, bool Descending)> levels)
    {
        _sortLevels.Clear();
        foreach (var (key, desc) in levels)
        {
            var col = FindColumnByKey(key);
            if (col is not null && !string.IsNullOrEmpty(col.SortPath))
                _sortLevels.Add(new SortLevel(col, desc));
        }
        RefreshSortHeader();
        ApplySortedView();
        SortChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Clears the sort entirely (back to source order).</summary>
    public void ClearSort()
    {
        if (_sortLevels.Count == 0)
            return;
        _sortLevels.Clear();
        RefreshSortHeader();
        ApplySortedView();
        SortChanged?.Invoke(this, EventArgs.Empty);
    }

    // The body's current item order (sorted view, or the source order when unsorted). Cached so row
    // navigation (MoveRow) doesn't re-materialise and re-scan the whole collection on every keystroke.
    private IReadOnlyList<object?> _sortedItems = Array.Empty<object?>();

    private void ApplySortedView()
    {
        if (_body is null)
            return;

        // A pending debounced search pass would clobber this result a moment later; cancel it. Any
        // structural change routed through here (sort, filter, source change, rebuild) already reflects
        // the current search term via BuildDisplayedItems, so the queued pass is redundant.
        _searchDebounce?.Stop();
        _searchGeneration++;

        // The view is about to change order/membership, which invalidates the range's row indices.
        // Drop any multi-cell selection so it can't highlight (or copy) the wrong rows.
        ClearRange();

        // When nothing is sorted or filtered, bind the live source directly (cheapest path — keeps
        // optimistic row add/delete reflecting instantly). BuildDisplayedItems returns null to signal this.
        var displayed = BuildDisplayedItems(ItemsSource);
        if (displayed is null)
        {
            var unsorted = new List<object?>();
            foreach (var item in ItemsSource ?? Array.Empty<object?>())
                unsorted.Add(item);
            _sortedItems = unsorted;
            _body.ItemsSource = ItemsSource;
            UpdateStatusBar();
            return;
        }

        _sortedItems = displayed;
        _body.ItemsSource = displayed;
        UpdateStatusBar();
    }

    // Computes the filtered + sorted display list from a source, doing only reflective row reads (no UI
    // access) so it can run on a background thread for the debounced search path. Returns null when
    // nothing is sorted or filtered, meaning the caller should bind the live source directly. `source`
    // is any snapshot/collection of rows; callers on a pool thread must pass a snapshot, not a live one.
    private List<object?>? BuildDisplayedItems(IEnumerable? source)
    {
        var hasFilters = _filters.Count > 0 || _searchTerm.Length > 0;

        if (_sortColumn is null || string.IsNullOrEmpty(_sortColumn.SortPath) || source is null)
        {
            if (!hasFilters)
                return null;

            var filtered = new List<object?>();
            foreach (var item in source ?? Array.Empty<object?>())
                if (PassesFilters(item))
                    filtered.Add(item);
            return filtered;
        }

        // Multi-level Schwartzian transform: read every level's sort key for each item once (reflection is
        // the costly part), then compare the key arrays level by level. Avoids re-reading operands on every
        // comparison. Filtered rows are dropped before keying so we don't sort what we won't show.
        var levels = _sortLevels;
        var keyed = new List<(object?[] Keys, int Index, object Item)>();
        var index = 0;
        foreach (var item in source)
        {
            if (item is null || !PassesFilters(item))
                continue;
            var keys = new object?[levels.Count];
            for (var i = 0; i < levels.Count; i++)
                keys[i] = ReadPath(item, levels[i].Column.SortPath);
            keyed.Add((keys, index++, item));
        }

        keyed.Sort((a, b) =>
        {
            for (var i = 0; i < levels.Count; i++)
            {
                var cmp = CompareKeys(a.Keys[i], b.Keys[i]);
                if (cmp != 0)
                    return levels[i].Descending ? -cmp : cmp;
            }
            // All levels equal: keep the source order (stable sort) rather than an arbitrary shuffle.
            return a.Index.CompareTo(b.Index);
        });

        var items = new List<object?>(keyed.Count);
        foreach (var (_, _, item) in keyed)
            items.Add(item);
        return items;
    }

    // ── Status bar
    // Recomputes the bar from the current displayed (filtered/sorted) view: total + shown row counts,
    // each summary column's sum, and the page-supplied system-info text. The whole bar collapses when
    // there is nothing to show (no summary columns, no info text). Called on every view change
    // (filter/sort/source/rebuild) and when StatusInfo changes.
    private void UpdateStatusBar()
    {
        if (_statusBar is null)
            return;

        var summaryColumns = SummaryColumns();
        var hasInfo = !string.IsNullOrWhiteSpace(StatusInfo);
        var hasCountColumn = HasCountColumn();

        // The bar is opt-in: it stays for tables that declare a summary/count column (the participants
        // tables) or whose page supplies system-info text. Other tables (control points, groups, …) show it
        // only while more than one cell is selected, for that count alone (see UpdateSelectionSum).
        _ownStatusBar = summaryColumns.Count > 0 || hasInfo || hasCountColumn || SelectionCaptionPath is not null;
        if (!_ownStatusBar)
        {
            if (_statusCounts is not null)
                _statusCounts.IsVisible = false;
            if (_statusSumsRow is not null)
                _statusSumsRow.IsVisible = false;
            UpdateSelectionSum();
            return;
        }
        _statusBar.IsVisible = true;

        // Total = the full bound source; shown = the displayed view (after filtering). _sortedItems is
        // the displayed set (it equals the source when nothing is filtered).
        var total = Count(ItemsSource);
        var shown = _sortedItems.Count;
        var (countText, countTip) = CountText(shown, total);

        // The count sits under the «Номер» column when a ShowCount column declared a cell; otherwise it
        // falls back to the fixed left area. Only one of the two is shown at a time.
        if (_statusPanel?.HasCountCell == true)
        {
            _statusPanel.SetCount(countText, countTip);
            if (_statusCounts is not null)
                _statusCounts.IsVisible = false;
        }
        else if (_statusCounts is not null)
        {
            _statusCounts.IsVisible = true;
            _statusCounts.Text = countTip;
        }

        if (_statusInfo is not null)
            _statusInfo.Text = StatusInfo ?? string.Empty;

        // Per-column sums over the displayed rows.
        // The sums row hosts both the count cell (under «Номер») and the per-column sums, so it shows
        // whenever either is present.
        if (_statusSumsRow is not null)
            _statusSumsRow.IsVisible = summaryColumns.Count > 0 || _statusPanel?.HasCountCell == true;
        _summaryColumns = summaryColumns;
        if (summaryColumns.Count > 0)
        {
            HookRowsForSums();
            WriteSums(summaryColumns);
        }
        else
        {
            UnhookRows();
        }
        UpdateSelectionSum();
    }

    // ── Selected row
    // The status bar's left text: the selected row's SelectionCaptionPath property, bound to that row (a weak binding —
    // the table holds nothing of the row past it), so renumbering or renaming the row shows at once.
    private void UpdateSelectionCaption()
    {
        if (_statusRow is null)
            return;
        _statusRowBinding?.Dispose();
        _statusRowBinding = null;
        if (SelectionCaptionPath is { Length: > 0 } path && SelectedItem is { } row)
        {
            _statusRowBinding = _statusRow.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(path) { Source = row });
            _statusRow.IsVisible = true;
        }
        else
        {
            _statusRow.Text = string.Empty;
            _statusRow.IsVisible = false;
        }
    }

    // ── Selection count and sum
    // The status bar's middle text: how many cells the multi-cell selection covers, then the sum of the
    // numeric cells of every summary column (fee / payment) in it, per column — the spreadsheet habit of
    // selecting a few payments to see what they add up to. Blank for a single cell. Recomputed on every
    // range change and live edit.
    private void UpdateSelectionSum()
    {
        if (_statusSelection is null)
            return;
        var text = SelectionStatusText();
        _statusSelection.Text = text;
        _statusSelection.IsVisible = text.Length > 0;
        // A narrow window trims the line (the sum comes after the count); the hover shows it whole.
        ToolTip.SetTip(_statusSelection, text.Length > 0 ? text : null);
        // A table without a bar of its own shows the bar just for this line.
        if (_statusBar is not null && !_ownStatusBar)
            _statusBar.IsVisible = text.Length > 0;
    }

    // True when the table keeps its status bar (counts, sums, page info, selected row); set by UpdateStatusBar.
    private bool _ownStatusBar;

    // «Виділено клітинок: 12», then «· Сума виділених: …» when the range covers a summary column; blank for one cell.
    private string SelectionStatusText()
    {
        var count = SelectedCellCount();
        if (count < 2)
            return string.Empty;
        var countText = Localization?.Get("Sheet.Status.SelectionCount").Replace("{0}", count.ToString()) ?? count.ToString();
        var sum = SelectionSumText();
        return sum.Length == 0 ? countText : countText + " · " + sum;
    }

    // The cells of the selection rectangle (visible columns × displayed rows); 0 without a range.
    private int SelectedCellCount()
    {
        if (!HasRange)
            return 0;
        var rows = Math.Min(Math.Max(_anchorRow, _activeRow), _sortedItems.Count - 1) - Math.Min(_anchorRow, _activeRow) + 1;
        var cols = Math.Abs(_activeCol - _focusedColumn) + 1;
        return Math.Max(0, rows) * cols;
    }

    private string SelectionSumText()
    {
        if (!HasRange || _summaryColumns.Count == 0)
            return string.Empty;

        var minRow = Math.Min(_anchorRow, _activeRow);
        var maxRow = Math.Min(Math.Max(_anchorRow, _activeRow), _sortedItems.Count - 1);
        var minCol = Math.Min(_focusedColumn, _activeCol);
        var maxCol = Math.Max(_focusedColumn, _activeCol);

        var parts = new List<string>();
        var leaf = 0;
        foreach (var band in _visibleBands)
            foreach (var column in band.Columns)
            {
                var index = leaf++;
                if (index < minCol || index > maxCol || !column.HasSummary)
                    continue;
                decimal sum = 0m;
                for (var r = minRow; r <= maxRow; r++)
                {
                    if (_sortedItems[r] is not { } row)
                        continue;
                    if (TryReadDecimal(ReadPath(row, column.SummaryPath), out var value))
                        sum += value;
                }
                parts.Add($"{ColumnHeader(column)} = {FormatSum(sum)}");
            }
        if (parts.Count == 0)
            return string.Empty;

        var joined = string.Join(" · ", parts);
        return Localization?.Get("Sheet.Status.SelectionSum").Replace("{0}", joined) ?? $"Σ {joined}";
    }

    private List<SheetColumn> _summaryColumns = new();

    private void WriteSums(List<SheetColumn> summaryColumns)
    {
        if (_statusPanel is null)
            return;
        foreach (var col in summaryColumns)
        {
            var paid = SumColumn(col);
            _statusPanel.SetSum(col.Key, FormatSum(paid), col.HasSummaryOwed ? PaymentTooltip(col, paid) : null);
        }
    }

    // The payment column's hover tooltip: a "вже заплачено / ще мають заплатити" breakdown over the
    // displayed rows. Already-paid is the column sum (passed in); still-owed sums each row's shortfall
    // (computed total fee minus its payment, never below zero) so an overpaid row doesn't cancel an
    // unpaid one. Falls back to plain labels when no localization is set.
    private string PaymentTooltip(SheetColumn column, decimal paid)
    {
        decimal owed = 0m;
        foreach (var row in _sortedItems)
        {
            if (row is null)
                continue;
            TryReadDecimal(ReadPath(row, column.SummaryPath), out var rowPaid);
            if (TryReadDecimal(ReadPath(row, column.SummaryOwedPath), out var fee))
            {
                var shortfall = fee - rowPaid;
                if (shortfall > 0m)
                    owed += shortfall;
            }
        }

        var paidText = FormatSum(paid);
        var owedText = FormatSum(owed);
        if (Localization is not { } loc)
            return $"Вже заплачено: {paidText}\nЩе мають заплатити: {owedText}";
        return loc.Get("Sheet.Status.PaidLine").Replace("{0}", paidText)
            + "\n"
            + loc.Get("Sheet.Status.OwedLine").Replace("{0}", owedText);
    }

    // ── Live sums on inline edits
    // A summed value (the fee total, the typed payment) changes as the user edits; to keep the footer
    // sums live we subscribe to the displayed rows' PropertyChanged. A change to a property that feeds a
    // sum schedules one coalesced recompute (Background priority) so a burst of edits costs one pass.
    private readonly HashSet<INotifyPropertyChanged> _summedRows = new();
    private bool _sumRecomputeQueued;
    // The leading property-name segment of each summary path (e.g. "TotalEntryFee", "Payment"), so a
    // row change to an unrelated property doesn't trigger a recompute.
    private HashSet<string> _summedProps = new();

    private void HookRowsForSums()
    {
            _summedProps = new HashSet<string>(StringComparer.Ordinal);
        foreach (var col in _summaryColumns)
        {
            var first = col.SummaryPath.Split('.', '[')[0];
            if (first.Length > 0)
                _summedProps.Add(first);
            // A per-day summary path (Days[i].Payment) is read off a child cell, whose PropertyChanged the
            // row never re-raises. The roster row does raise its paid aggregate whenever a day cell's
            // payment moves, so watch that instead and the footer sum stays live for those columns too.
            if (col.SummaryPath.Contains('['))
                _summedProps.Add(nameof(ParticipantRosterRowViewModel.TotalPaid));
            // The payment column's tooltip also reacts to the owed (total-fee) value, so watch it too.
            if (col.HasSummaryOwed)
            {
                var owedFirst = col.SummaryOwedPath.Split('.', '[')[0];
                if (owedFirst.Length > 0)
                    _summedProps.Add(owedFirst);
            }
        }

        var current = new HashSet<INotifyPropertyChanged>();
        foreach (var row in _sortedItems)
            if (row is INotifyPropertyChanged inpc)
                current.Add(inpc);

        foreach (var old in _summedRows)
            if (!current.Contains(old))
                old.PropertyChanged -= OnSummedRowChanged;
        foreach (var row in current)
            if (_summedRows.Add(row))
                row.PropertyChanged += OnSummedRowChanged;
        _summedRows.RemoveWhere(r => !current.Contains(r));
    }

    private void UnhookRows()
    {
        foreach (var row in _summedRows)
            row.PropertyChanged -= OnSummedRowChanged;
        _summedRows.Clear();
    }

    private void OnSummedRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null || !_summedProps.Contains(e.PropertyName) || _sumRecomputeQueued)
            return;
        _sumRecomputeQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _sumRecomputeQueued = false;
            if (_summaryColumns.Count > 0)
                WriteSums(_summaryColumns);
            UpdateSelectionSum();
        }, DispatcherPriority.Background);
    }

    private bool HasCountColumn()
    {
        foreach (var band in _visibleBands)
            foreach (var col in band.Columns)
                if (col.ShowCount)
                    return true;
        return false;
    }

    // The compact count text ("4 з 344", or just "344" when nothing is filtered) and the full-text hover
    // tooltip ("Показано 4 з 344"). Falls back to a plain "shown / total" when no localization is set.
    private (string Text, string Tooltip) CountText(int shown, int total)
    {
        var filtered = _filters.Count > 0 || _searchTerm.Length > 0;
        if (Localization is not { } loc)
            return filtered ? ($"{shown} / {total}", $"{shown} / {total}") : (total.ToString(), total.ToString());

        var text = filtered
            ? loc.Get("Sheet.Status.CountFilteredShort").Replace("{0}", shown.ToString()).Replace("{1}", total.ToString())
            : loc.Get("Sheet.Status.CountShort").Replace("{0}", total.ToString());
        var tip = filtered
            ? loc.Get("Sheet.Status.CountFiltered").Replace("{0}", shown.ToString()).Replace("{1}", total.ToString())
            : loc.Get("Sheet.Status.Count").Replace("{0}", total.ToString());
        return (text, tip);
    }

    private List<SheetColumn> SummaryColumns()
    {
        var list = new List<SheetColumn>();
        foreach (var band in _visibleBands)
            foreach (var col in band.Columns)
                if (col.HasSummary)
                    list.Add(col);
        return list;
    }

    // A real number or a numeric string (the free-text «Оплата»); non-numeric / blank contributes 0.
    private decimal SumColumn(SheetColumn column)
    {
        decimal sum = 0m;
        foreach (var row in _sortedItems)
        {
            if (row is null)
                continue;
            if (TryReadDecimal(ReadPath(row, column.SummaryPath), out var value))
                sum += value;
        }
        return sum;
    }

    // Leniently coerces a cell value to a decimal: a real number is used directly; a string is parsed
    // (invariant first, then the current culture) after trimming spaces and common thousands gaps so a
    // typed "1 200,50" still counts. Anything unparseable ⇒ false (contributes nothing to the sum).
    private static bool TryReadDecimal(object? value, out decimal result)
    {
        switch (value)
        {
            case null:
                result = 0m;
                return false;
            case decimal d:
                result = d;
                return true;
            case int i:
                result = i;
                return true;
            case long l:
                result = l;
                return true;
            case double db:
                result = (decimal)db;
                return true;
            case float f:
                result = (decimal)f;
                return true;
        }

        var text = value.ToString();
        if (string.IsNullOrWhiteSpace(text))
        {
            result = 0m;
            return false;
        }
        text = text.Replace(" ", string.Empty);
        const System.Globalization.NumberStyles styles = System.Globalization.NumberStyles.Number;
        if (decimal.TryParse(text, styles, System.Globalization.CultureInfo.InvariantCulture, out result))
            return true;
        // A comma decimal separator ("120,50") fails invariant parsing; retry against the UI culture.
        return decimal.TryParse(text, styles, System.Globalization.CultureInfo.CurrentCulture, out result);
    }

    private static string FormatSum(decimal value)
        => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    private static int Count(IEnumerable? source)
    {
        if (source is null)
            return 0;
        if (source is System.Collections.ICollection collection)
            return collection.Count;
        var n = 0;
        foreach (var _ in source)
            n++;
        return n;
    }

    private static int CompareKeys(object? va, object? vb)
    {
        if (va is null && vb is null) return 0;
        if (va is null) return -1;
        if (vb is null) return 1;
        // Genuine numbers / dates / etc. keep their native ordering; text uses the natural comparison
        // so digit runs sort by value ("Група 2" before "Група 10"), not by character ("1" before "2").
        if (va is string || vb is string)
            return NaturalCompare(va.ToString(), vb.ToString());
        if (va is IComparable ca && va.GetType() == vb.GetType())
            return ca.CompareTo(vb);
        return NaturalCompare(va.ToString(), vb.ToString());
    }

    // Natural (human) string order — the shared rule (NaturalText): "Група 2" < "Група 10", "Ж12" < "Ж105".
    private static int NaturalCompare(string? sa, string? sb) =>
        OrientPyx.BusinessLogic.Services.Text.NaturalText.Compare(sa, sb);

    // Caches reflected PropertyInfo per (declaring type, property name) so a sort over 600 rows does not
    // re-resolve the same property hundreds of times. Misses (no such property) are cached as null.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(Type, string), System.Reflection.PropertyInfo?> PropertyCache = new();

    // Reads a dotted property path (e.g. "SelectedGroup.Label" or "Days[0].Chip") off an object via
    // reflection, tolerating nulls and indexers along the way.
    private static object? ReadPath(object? root, string path)
    {
        var current = root;
        foreach (var rawSegment in path.Split('.'))
        {
            if (current is null)
                return null;
            var segment = rawSegment;
            int? index = null;
            string? key = null;
            var bracket = segment.IndexOf('[');
            if (bracket >= 0 && segment.EndsWith(']'))
            {
                var inner = segment.Substring(bracket + 1, segment.Length - bracket - 2);
                if (int.TryParse(inner, out var idx))
                    index = idx;
                else
                    key = inner;   // a string indexer, e.g. ResultExtras[penalty]
                segment = segment.Substring(0, bracket);
            }

            var type = current.GetType();
            var prop = PropertyCache.GetOrAdd((type, segment), static key => key.Item1.GetProperty(key.Item2));
            if (prop is null)
                return null;
            current = prop.GetValue(current);

            if (index is { } i && current is System.Collections.IList list)
                current = i >= 0 && i < list.Count ? list[i] : null;
            else if (key is not null && current is not null)
                current = current.GetType().GetProperty("Item", [typeof(string)])?.GetValue(current, [key]);
        }
        return current;
    }

    private static List<RosterFieldBlockViewModel> AsList(IEnumerable<RosterFieldBlockViewModel> blocks)
    {
        var list = new List<RosterFieldBlockViewModel>();
        foreach (var b in blocks)
            list.Add(b);
        return list;
    }

    // ── Row assembly
    // One body row: a horizontal Grid mirroring the header's leaf columns, each cell width bound to
    // the same SheetColumn.Width so header and rows stay aligned.
    // A row is built as a frame — its cells without their controls — and filled at once or, while the body scrolls,
    // when idle (SheetTable.LazyRows.cs).
    private Control BuildRow()
    {
        var grid = new SheetRow(this) { HorizontalAlignment = HorizontalAlignment.Left };
        var col = 0;
        foreach (var band in _visibleBands)
        {
            foreach (var column in band.Columns)
            {
                var def = new ColumnDefinition { MinWidth = column.MinWidth };
                def[!ColumnDefinition.WidthProperty] = new Avalonia.Data.Binding(nameof(SheetColumn.Width))
                {
                    Source = column,
                    Converter = PixelToGridLength.Instance
                };
                grid.ColumnDefinitions.Add(def);

                var cell = new SheetCell(column, col);
                if (column.Kind is SheetCellKind.PaymentText or SheetCellKind.DayPayment or SheetCellKind.CollapsedPayment)
                {
                    // Tint the whole cell by the payment status (so empty cells colour too), not the inner
                    // label's text footprint. The cell inherits the row DataContext; the converter returns a
                    // transparent brush for the no-tint case so the cell stays hit-testable. The column names
                    // the status to read — the row's own by default, a per-day cell's in the roster's per-day
                    // payment block, so those columns don't all tint alike.
                    var statusPath = string.IsNullOrEmpty(column.PaymentStatusPath)
                        ? nameof(ParticipantRosterRowViewModel.PaymentStatus)
                        : column.PaymentStatusPath;
                    cell[!TemplatedControl.BackgroundProperty] =
                        new Avalonia.Data.Binding(statusPath)
                        {
                            Converter = Behaviors.PaymentHighlight.Instance
                        };
                }
                else if (column.Kind == SheetCellKind.BirthDate)
                {
                    // Red-tint the birth-date cell when the participant's birth year is outside their group's
                    // allowed age window (same red as an unrecognised finish-read chip). Both the day-grid and
                    // roster row VMs expose this bool under the same name, so one binding serves both tables.
                    cell[!TemplatedControl.BackgroundProperty] =
                        new Avalonia.Data.Binding(nameof(ParticipantRosterRowViewModel.BirthDateViolatesAge))
                        {
                            Converter = Behaviors.RowHighlight.Instance
                        };
                    // Explain the breach on hover. The bound text is empty when within the window, which
                    // suppresses the tooltip; both row VMs expose this property under the same name.
                    cell[!ToolTip.TipProperty] =
                        new Avalonia.Data.Binding(nameof(ParticipantRosterRowViewModel.AgeViolationTooltip));
                }
                else if (column.CellBackgroundBrushPath is { Length: > 0 } cellBrushPath)
                {
                    // Per-column cell tint where the row picks the brush (e.g. the finish-read «Id» cell:
                    // red for a missing punch, yellow for any other bad status). Composes with a whole-row
                    // tint the same way the bool cell-tint does — the row tint wins so a flagged row (e.g.
                    // an unknown chip's red) stays uniform, and the row-chosen brush only fills in otherwise.
                    if (RowHighlightPath is { Length: > 0 } rowPath)
                    {
                        var multi = new Avalonia.Data.MultiBinding
                        {
                            Converter = Behaviors.CellBrushOrRowHighlight.Instance
                        };
                        multi.Bindings.Add(new Avalonia.Data.Binding(rowPath));
                        multi.Bindings.Add(new Avalonia.Data.Binding(cellBrushPath)
                        {
                            Converter = column.CellBackgroundBrushConverter
                        });
                        cell[!TemplatedControl.BackgroundProperty] = multi;
                    }
                    else
                    {
                        cell[!TemplatedControl.BackgroundProperty] = new Avalonia.Data.Binding(cellBrushPath)
                        {
                            Converter = column.CellBackgroundBrushConverter
                        };
                    }
                    if (column.CellBackgroundTooltipPath is { Length: > 0 } brushTipPath)
                        cell[!ToolTip.TipProperty] = new Avalonia.Data.Binding(brushTipPath);
                }
                else if (column.CellBackgroundPath is { Length: > 0 } cellTintPath)
                {
                    // Per-column cell tint (e.g. the amber "collect this rental chip" cell on the finish-read
                    // log): this column's cell paints its chosen brush when its bool path reads true. When the
                    // table also has a whole-row tint, the two compose via a MultiBinding — the row tint wins
                    // so a flagged row (e.g. an unknown chip's red) stays uniform, and the cell brush only
                    // fills in where the row isn't flagged. The brush is the converter parameter so each
                    // column picks its own colour.
                    if (RowHighlightPath is { Length: > 0 } rowPath)
                    {
                        var multi = new Avalonia.Data.MultiBinding
                        {
                            Converter = Behaviors.CellHighlight.Instance,
                            ConverterParameter = column.CellBackgroundBrush
                        };
                        multi.Bindings.Add(new Avalonia.Data.Binding(rowPath));
                        multi.Bindings.Add(new Avalonia.Data.Binding(cellTintPath));
                        cell[!TemplatedControl.BackgroundProperty] = multi;
                    }
                    else
                    {
                        cell[!TemplatedControl.BackgroundProperty] = new Avalonia.Data.Binding(cellTintPath)
                        {
                            Converter = Behaviors.CellHighlight.Instance,
                            ConverterParameter = column.CellBackgroundBrush
                        };
                    }
                    if (column.CellBackgroundTooltipPath is { Length: > 0 } tipPath)
                        cell[!ToolTip.TipProperty] = new Avalonia.Data.Binding(tipPath);
                }
                else if (RowHighlightPath is { Length: > 0 } highlightPath)
                {
                    // Whole-row tint (e.g. an unrecognised chip on the finish-read log): every cell in the
                    // row binds the same row-level bool path, so the tint covers the row, not one column.
                    cell[!TemplatedControl.BackgroundProperty] = new Avalonia.Data.Binding(highlightPath)
                    {
                        Converter = Behaviors.RowHighlight.Instance
                    };
                }
                Grid.SetColumn(cell, col);
                grid.Children.Add(cell);
                col++;
            }
        }
        if (col > 0)
        {
            // The selected-row frame, drawn over the cells (see Border.sheetRowOutline in
            // Styles/SheetTable.axaml): the cell wash is translucent so tints show through, and the frame
            // keeps the selection visible on a fully tinted row. Not hit-testable — clicks reach the cells.
            var outline = new Border { IsHitTestVisible = false, ZIndex = 1 };
            outline.Classes.Add("sheetRowOutline");
            Grid.SetColumnSpan(outline, col);
            grid.Children.Add(outline);
        }
        return grid;
    }

    // Keep the frozen header (and the status-bar sums row) lined up with the body's horizontal scroll.
    // The body's viewport is narrower than the header's by the width of its vertical scrollbar, so its
    // maximum horizontal offset is larger by that same amount. A ScrollViewer clamps Offset to
    // Extent - Viewport, so at the far right the header would stop short and drift out of alignment with
    // the columns. Pad the header/status content on the right by the viewport difference to give those
    // scrollers the same scrollable range as the body.
    private void SyncHeaderOffset(Vector bodyOffset)
    {
        SyncSlaveScroll(_headerScroll, bodyOffset.X);
        SyncSlaveScroll(_statusScroll, bodyOffset.X);
    }

    private void SyncSlaveScroll(ScrollViewer? slave, double offsetX)
    {
        if (slave is null)
            return;

        if (_bodyScroll is not null && slave.Content is Control content)
        {
            var gap = Math.Max(0, slave.Viewport.Width - _bodyScroll.Viewport.Width);
            var margin = content.Margin;
            if (Math.Abs(margin.Right - gap) > 0.5)
                content.Margin = new Thickness(margin.Left, margin.Top, gap, margin.Bottom);
        }

        slave.Offset = new Vector(offsetX, 0);
    }

    /// <summary>Forwards the body scroller's offset to <see cref="SyncHeaderOffset"/>.</summary>
    private sealed class OffsetSync(SheetTable owner) : IObserver<Vector>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(Vector value)
        {
            owner.NoteVerticalOffset(value.Y);
            owner.SyncHeaderOffset(value);
        }
    }

    /// <summary>Re-syncs on a body viewport change (scrollbar shown/hidden, table resized).</summary>
    private sealed class ViewportSync(SheetTable owner) : IObserver<Size>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(Size value) =>
            owner.SyncHeaderOffset(owner._bodyScroll?.Offset ?? default);
    }

    private void OnCellLockedEditAttempted(object? sender, SheetLockedEditEventArgs e)
    {
        e.Handled = true;
        LockedEditAttempted?.Invoke(this, e);
    }

    private void RequestDelete(object row)
    {
        if (DeleteCommand?.CanExecute(row) == true)
            DeleteCommand.Execute(row);
    }

    private void ToggleRental(string chip)
    {
        if (ToggleRentalChipCommand?.CanExecute(chip) == true)
            ToggleRentalChipCommand.Execute(chip);
    }

    // ── Excel-style edit + delete keyboard handling
    private bool _ctrlDown;
    // The leaf-column index of the currently selected cell, carried across rows during up/down nav.
    // This is also the anchor column of any multi-cell selection (anchor = the first cell selected).
    private int _focusedColumn;

    // ── Multi-cell range selection (Excel-style)
    // The rectangle is the inclusive min/max of the anchor and active corners, in (_sortedItems row
    // index, leaf-column index) coordinates. The anchor is also the focus/edit cell and never moves
    // while extending; a plain (non-Shift) click/arrow collapses the range back to a single cell.
    private int _anchorRow = -1;
    private int _activeRow = -1;
    private int _activeCol = -1;
    // Pointer in a press-drag selection: the cell pressed, until the pointer enters a different cell.
    private bool _dragging;
    // True once a press-drag actually extended the selection past the anchor cell — used on release to
    // suppress the deferred "open the editor" (a drag-select must not drop into edit mode).
    private bool _dragExtended;
    // A resting cell's edit is deferred from press to release so a press-and-drag selects without editing.
    private LazyEditCell? _pendingEditCell;
    private Point _pendingEditPoint;

    // ── Edge autoscroll (Excel/Google-Sheets style)
    // While drag-selecting, holding the pointer near (or past) the body's viewport edge scrolls the body
    // toward that edge on a timer and keeps extending the selection to the cell now under the cursor, so
    // a range can grow beyond what's on screen without releasing the button.
    private DispatcherTimer? _edgeScrollTimer;
    private bool _edgeScrollActive;
    // The per-tick scroll delta (px) computed from how deep into the edge margin the pointer is; updated
    // on each move so scrolling accelerates as the cursor pushes further past the edge.
    private Vector _edgeScrollDelta;
    // The last drag-pointer position, in table coordinates — re-hit-tested on each timer tick.
    private Point _dragPoint;
    // How close to the viewport edge (px) the pointer must be to trigger autoscroll, and the speed cap.
    private const double EdgeScrollMargin = 28;
    private const double EdgeScrollMaxStep = 24;

    private bool HasRange => _anchorRow >= 0 && (_anchorRow != _activeRow || _focusedColumn != _activeCol);

    // The index of a row object in the current sorted/filtered view, or -1 if not present.
    private int RowIndexOf(object? row)
    {
        for (var i = 0; i < _sortedItems.Count; i++)
            if (Equals(_sortedItems[i], row))
                return i;
        return -1;
    }

    // The number of visible leaf columns (across all visible bands), matching BuildRow's layout.
    private int LeafColumnCount()
    {
        var count = 0;
        foreach (var band in _visibleBands)
            count += band.Columns.Count;
        return count;
    }

    // Collapse any active range to the single cell at (row, col): anchor = active = that cell, and
    // clear the highlight. Called on every plain selection so the range follows the focused cell.
    private void CollapseRange(int row, int col)
    {
        _anchorRow = _activeRow = row;
        _focusedColumn = _activeCol = col;
        RepaintRange();
    }

    // Drop the selection entirely (no anchor) and clear any highlight. Used when the view re-sorts or
    // re-filters and the cached row indices no longer mean anything.
    private void ClearRange()
    {
        // A fill drag counts rows by their place in the view, so it can't outlive the view.
        CancelFillDrag();
        _anchorRow = _activeRow = _activeCol = -1;
        RepaintRange();
    }

    private void OnTunnelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // A press on the fill handle starts its drag (or, double-clicked, fills down to the end) and nothing else.
        if (TryBeginFill(e))
            return;

        _ctrlDown = PlatformKeys.IsCommandClick(e.KeyModifiers);

        // Ctrl+click on macOS is the context-menu click: the cell menu, without selecting / editing / dragging.
        if (PlatformKeys.IsMacContextClick(
                e.GetCurrentPoint(this).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed, e.KeyModifiers))
        {
            OnCellRightClick(sender, e);
            return;
        }

        // A click anywhere in a cell selects that cell (Excel-style focused-cell outline) and — since
        // every editable cell now rests as plain text — immediately enters edit mode: a LazyEditCell
        // materialises its editor and opens it (caret in a TextBox, dropdown for a combo/date). A click
        // that already landed directly on a live editor (TextBox/ComboBox/date picker) is left alone so
        // the caret lands where clicked.
        var cell = CellFromSource(e.Source as Visual);
        if (cell is null)
            return;

        // An open combo dropdown is a light-dismiss popup: a press on a different cell dismisses it, but
        // that dismissing press is swallowed by the overlay, so the cell the user actually clicked never
        // gets selected/entered — the dropdown just closes and the click is lost. When we detect a press
        // on a cell OTHER than the one whose combo is open, close that dropdown ourselves and re-dispatch
        // the selection to the clicked cell, so a single click moves to it (and opens its editor) as if
        // no dropdown had been open. The press itself is handled so it can't also re-toggle anything.
        if (OpenComboCell() is { } openCell && !ReferenceEquals(openCell, cell))
        {
            CloseOpenCombo();
            e.Handled = true;
            var target = cell;
            Dispatcher.UIThread.Post(() => EnterCellFromClick(target), DispatcherPriority.Input);
            return;
        }

        // Shift+Click extends the selection rectangle to the clicked cell, keeping the anchor (and the
        // focus/edit cell) where it was. No row re-select, no begin-edit — it's a pure range gesture.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _anchorRow >= 0
            && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (RowItemFromCell(cell) is { } shiftRow)
            {
                e.Handled = true;
                ExtendRangeTo(RowIndexOf(shiftRow), cell.ColumnIndex);
                return;
            }
        }

        _focusedColumn = cell.ColumnIndex;

        // Two-click-to-edit: the first click on a cell only selects it; a second click on the SAME,
        // already-selected cell enters edit mode. Decide that here, BEFORE CollapseRange below moves the
        // active cell onto the clicked one — compare the click against the currently active cell.
        var clickedRowIndex = RowItemFromCell(cell) is { } clickedRow ? RowIndexOf(clickedRow) : -1;
        var wasActiveCell = clickedRowIndex >= 0 && clickedRowIndex == _activeRow && cell.ColumnIndex == _activeCol;

        // Select the clicked cell's row. The ListBox would normally do this itself on bubble, but a
        // click that lands in an editor (and focuses it / begins editing) never reaches that path, so
        // the row would stay unselected. Set it explicitly from the row's data context.
        if (RowItemFromCell(cell) is { } row)
        {
            SelectedItem = row;
            // A plain click is a new anchor: collapse any prior range onto this cell.
            CollapseRange(RowIndexOf(row), cell.ColumnIndex);
        }

        if (e.Source is Visual src && IsInsideEditor(src, cell))
            return; // let the live editor take the click (caret placement / text drag-select)

        // Arm a press-drag range selection: the user can now sweep out a rectangle without releasing.
        // Only for a press on a resting cell (not a live editor, handled above) so in-cell text
        // drag-select keeps working. We capture lazily on first move (see OnTunnelPointerMoved) so a
        // plain click that opens an editor isn't robbed of the pointer.
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragging = true;
            _dragExtended = false;
        }

        // A resting lazy cell: focus the SheetCell for the outline now. Only ARM the deferred edit when
        // this is a second click on the already-selected cell — the first click on a cell just selects it
        // (Excel-like single-click-select, double-click-edit). The edit is deferred to pointer release so a
        // press-and-drag selects a range without ever entering edit mode (see OnTunnelPointerReleased).
        if (FindLazyCell(cell.Content as Control) is { } lazy)
        {
            cell.Focus();
            if (wasActiveCell)
            {
                // The editor never opens when the day is closed, so clicking again looks like the app is
                // ignoring the user. Explain instead — this is the click that meant "let me edit this".
                // Two sources: the whole table is locked (a per-day grid), or this one cell is held by a
                // closed day (the roster, where each column is a different day).
                if (IsLocked || lazy.IsLockedByDay)
                {
                    e.Handled = true;
                    var info = lazy.LockInfo;
                    LockedEditAttempted?.Invoke(this, new SheetLockedEditEventArgs(
                        LazyEditCell.LockedEditAttemptedEvent,
                        info?.DayNumber ?? 0,
                        info?.Merged ?? false));
                    return;
                }

                _pendingEditCell = lazy;
                _pendingEditPoint = e.GetPosition(lazy);
            }
            else
            {
                // First click: select only. Swallow the press in the tunnel phase so it never reaches the
                // lazy cell's own OnPointerPressed, which would otherwise materialise and open its editor
                // immediately — defeating the single-click-select behaviour.
                e.Handled = true;
            }
            return;
        }

        cell.Focus();
    }

    // While the button is held after a press (the pointer is captured), sweeping over cells extends the
    // selection rectangle to the cell under the pointer — without stealing focus or beginning an edit.
    // We only treat it as a drag once the pointer reaches a *different* cell, so a plain click that
    // lands and opens an editor in place is unaffected.
    private void OnTunnelPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_fillDragging)
        {
            OnFillPointerMoved(e);
            return;
        }
        if (!_dragging || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;

        // Track the live pointer position (in table coordinates) so the edge-autoscroll timer can keep
        // extending the selection toward the cursor while the body scrolls, even with no new move events.
        _dragPoint = e.GetPosition(this);

        // First real move out of the anchor cell: grab the pointer so moves keep coming to us even when
        // the cursor leaves the table, and so the cell's editor doesn't also react to the drag. We grab
        // it as soon as the pointer leaves the anchor cell OR reaches an autoscroll edge.
        var leftAnchorCell = ExtendDragSelectionTo(_dragPoint);
        UpdateEdgeAutoScroll(_dragPoint);

        if (!leftAnchorCell && !_edgeScrollActive)
            return;

        if (e.Pointer.Captured != this)
            e.Pointer.Capture(this);
        e.Handled = true;
    }

    // Hit-test the cell under a table-space point and extend the selection rectangle to it. Returns true
    // when the pointer is over a cell other than the current active corner (a real drag step), so the
    // caller can decide to capture the pointer / mark the gesture a drag. Shared by the move handler and
    // the edge-autoscroll timer.
    private bool ExtendDragSelectionTo(Point point)
    {
        // Hit-test by position rather than e.Source: once we capture the pointer the source is the
        // capture target, not the cell under the cursor.
        SheetCell? cell = null;
        foreach (var hit in this.GetVisualsAt(point))
            if (CellFromSource(hit) is { } c) { cell = c; break; }
        if (cell is null || RowItemFromCell(cell) is not { } row)
            return false;

        var rowIndex = RowIndexOf(row);
        if (rowIndex == _activeRow && cell.ColumnIndex == _activeCol)
            return false; // still in the same cell — nothing to extend

        // A real drag-select: cancel the deferred edit so releasing won't drop into edit mode.
        _dragExtended = true;
        _pendingEditCell = null;
        ExtendRangeTo(rowIndex, cell.ColumnIndex);
        return true;
    }

    private void OnTunnelPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_fillDragging)
        {
            OnFillPointerReleased(e);
            return;
        }
        if (!_dragging)
            return;
        _dragging = false;
        StopEdgeAutoScroll();
        if (e.Pointer.Captured == this)
            e.Pointer.Capture(null);

        // A plain click (press with no drag) opens the editor we deferred at press time. A drag-select
        // (the pointer left the anchor cell) leaves _pendingEditCell cleared, so no edit begins.
        if (!_dragExtended && _pendingEditCell is { } lazy)
        {
            _editingLazy = lazy;
            lazy.BeginEdit(open: true, caretAt: _pendingEditPoint);
        }
        _pendingEditCell = null;
    }

    // Recompute the autoscroll direction/speed from where the drag pointer sits relative to the body's
    // viewport, then start or stop the timer. Within EdgeScrollMargin of an edge (or beyond it) we scroll
    // toward that edge; the further past the margin the cursor is, the larger the per-tick step (capped).
    private void UpdateEdgeAutoScroll(Point point)
    {
        if (_bodyScroll is null)
        {
            StopEdgeAutoScroll();
            return;
        }

        // The body viewport in table coordinates (the scroller occupies the body's bounds).
        var topLeft = _bodyScroll.TranslatePoint(new Point(0, 0), this) ?? new Point(0, 0);
        var bounds = new Rect(topLeft, _bodyScroll.Bounds.Size);
        var extent = _bodyScroll.Extent;
        var viewport = _bodyScroll.Viewport;
        var offset = _bodyScroll.Offset;

        double dx = 0, dy = 0;
        // Vertical: only when there's hidden content in that direction, so we don't spin uselessly.
        if (point.Y < bounds.Top + EdgeScrollMargin && offset.Y > 0)
            dy = -EdgeStep(bounds.Top + EdgeScrollMargin - point.Y);
        else if (point.Y > bounds.Bottom - EdgeScrollMargin && offset.Y < extent.Height - viewport.Height - 0.5)
            dy = EdgeStep(point.Y - (bounds.Bottom - EdgeScrollMargin));
        // Horizontal: same, mirrored.
        if (point.X < bounds.Left + EdgeScrollMargin && offset.X > 0)
            dx = -EdgeStep(bounds.Left + EdgeScrollMargin - point.X);
        else if (point.X > bounds.Right - EdgeScrollMargin && offset.X < extent.Width - viewport.Width - 0.5)
            dx = EdgeStep(point.X - (bounds.Right - EdgeScrollMargin));

        _edgeScrollDelta = new Vector(dx, dy);
        if (dx == 0 && dy == 0)
        {
            StopEdgeAutoScroll();
            return;
        }

        if (_edgeScrollTimer is null)
        {
            _edgeScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _edgeScrollTimer.Tick += OnEdgeScrollTick;
        }
        _edgeScrollActive = true;
        if (!_edgeScrollTimer.IsEnabled)
            _edgeScrollTimer.Start();
    }

    // Maps the pointer's overshoot past the edge margin (px) to a per-tick scroll step, ramping linearly
    // from a gentle 4px at the margin to EdgeScrollMaxStep deep past it.
    private static double EdgeStep(double overshoot)
        => Math.Clamp(4 + overshoot * 0.6, 4, EdgeScrollMaxStep);

    private void StopEdgeAutoScroll()
    {
        _edgeScrollActive = false;
        _edgeScrollTimer?.Stop();
    }

    // One autoscroll step: nudge the body offset (clamped to its scrollable range) toward the edge, then
    // re-hit-test the (stationary) cursor against the freshly scrolled rows and extend the selection.
    private void OnEdgeScrollTick(object? sender, EventArgs e)
    {
        if (!(_dragging || _fillDragging) || _bodyScroll is null)
        {
            StopEdgeAutoScroll();
            return;
        }

        var extent = _bodyScroll.Extent;
        var viewport = _bodyScroll.Viewport;
        var offset = _bodyScroll.Offset;
        var maxX = Math.Max(0, extent.Width - viewport.Width);
        var maxY = Math.Max(0, extent.Height - viewport.Height);
        var newOffset = new Vector(
            Math.Clamp(offset.X + _edgeScrollDelta.X, 0, maxX),
            Math.Clamp(offset.Y + _edgeScrollDelta.Y, 0, maxY));
        if (newOffset == offset)
            return; // already at the edge in that direction
        _bodyScroll.Offset = newOffset;

        // Extend the selection to whatever cell now sits under the unchanged cursor. Deferred to Loaded so
        // the rows realized by the scroll above exist before we hit-test them.
        Dispatcher.UIThread.Post(() =>
        {
            if (_dragging)
                ExtendDragSelectionTo(_dragPoint);
            else if (_fillDragging)
                UpdateFillTarget(_dragPoint);
        }, DispatcherPriority.Loaded);
    }

    // The cell whose combo dropdown is currently open (a lazy combo cell we put into edit, or a combo we
    // opened directly), or null when nothing is open. Used to redirect a click that lands on a different
    // cell while a dropdown is open: the popup's light dismiss swallows that click, so we close it
    // ourselves and re-dispatch the entry to the clicked cell.
    private SheetCell? OpenComboCell()
    {
        Visual? combo = _editingLazy?.Editor is ComboBox { IsDropDownOpen: true } lazyCombo ? lazyCombo
            : _openCombo is { IsDropDownOpen: true } open ? open
            : null;
        if (combo is null)
            return null;
        var v = (Visual?)combo;
        while (v is not null)
        {
            if (v is SheetCell cell)
                return cell;
            v = v.GetVisualParent();
        }
        return null;
    }

    private void CloseOpenCombo()
    {
        if (_editingLazy?.Editor is ComboBox { IsDropDownOpen: true } lazyCombo)
            lazyCombo.IsDropDownOpen = false;
        if (_openCombo is { IsDropDownOpen: true })
            _openCombo.IsDropDownOpen = false;
    }

    // Select a cell as if it had just been clicked: select its row, collapse the range onto it, and focus
    // it. Used to complete a click that we had to intercept because an open combo dropdown would otherwise
    // have swallowed it (see OnTunnelPointerPressed). This is a FIRST click on the clicked cell (the open
    // combo was in a different cell), so it only selects — a second click enters edit, per the table's
    // single-click-select / double-click-edit rule.
    private void EnterCellFromClick(SheetCell cell)
    {
        _focusedColumn = cell.ColumnIndex;
        if (RowItemFromCell(cell) is { } row)
        {
            SelectedItem = row;
            CollapseRange(RowIndexOf(row), cell.ColumnIndex);
        }
        cell.Focus();
    }

    // Right-click on a body cell offers "filter by this value" (a Values filter pinned to that cell's
    // text) and, when the column already has a filter, "clear filter". Left untouched: left click and
    // the focus-to-edit flow. Skips non-filterable columns (actions / no value path).
    //
    // Each item shows its keyboard shortcut on the right; the shortcut keys themselves are wired in
    // OnCellShortcutKey so the menu and the keyboard stay in lockstep (one set of action helpers).
    private void OnCellRightClick(object? sender, PointerPressedEventArgs e)
    {
        if (Localization is null || !PlatformKeys.IsContextPress(e.GetCurrentPoint(this).Properties, e.KeyModifiers))
            return;
        var cell = CellFromSource(e.Source as Visual);
        if (cell is null || !cell.Column.Filterable)
            return;
        if (RowItemFromCell(cell) is not { } row)
            return;

        e.Handled = true; // don't let the right-press begin editing / move selection
        var column = cell.Column;
        var value = CellText(column, row);
        var undoHeader = UndoMenu?.UndoMenuHeader(this);
        var redoHeader = UndoMenu?.RedoMenuHeader(this);

        var menu = new StackPanel { Spacing = 2, Margin = new Thickness(4) };
        var flyout = new Flyout
        {
            Placement = PlacementMode.Pointer,
            Content = new LayoutTransformControl
            {
                LayoutTransform = SheetColumnsButton.BuildUiScaleTransform(),
                Child = menu
            }
        };

        // A ghost button whose content is the localized label on the left and a grey shortcut hint on
        // the right. Clicking hides the flyout then runs the action.
        Button MenuItem(string textKey, string shortcut, Action onClick)
            => MenuItemText(Localization.Get(textKey), shortcut, onClick);

        Button MenuItemText(string text, string shortcut, Action onClick)
        {
            var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            var hint = new TextBlock
            {
                Text = shortcut,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24, 0, 0, 0),
                Foreground = (IBrush?)this.FindResource("TextSecondary") ?? Brushes.Gray
            };
            Grid.SetColumn(label, 0);
            Grid.SetColumn(hint, 1);
            content.Children.Add(label);
            content.Children.Add(hint);

            var b = new Button
            {
                Classes = { "ghost" },
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 6)
            };
            b.Click += (_, _) => { flyout.Hide(); onClick(); };
            menu.Children.Add(b);
            return b;
        }

        // Undo / redo of the page's last step, at the very top (the same step Ctrl+Z / Ctrl+Y would take). The
        // menu ends any live edit first, so the undo acts on what was typed (У-1).
        if (undoHeader is not null)
            MenuItemText(undoHeader, PlatformKeys.Format("Ctrl+Z"), () => UndoMenu?.UndoFromMenu(this));
        if (redoHeader is not null)
            MenuItemText(redoHeader, PlatformKeys.Format("Ctrl+Y"), () => UndoMenu?.RedoFromMenu(this));
        if (undoHeader is not null || redoHeader is not null)
            menu.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(6, 3),
                Background = (IBrush?)this.FindResource("BorderSubtle") ?? Brushes.LightGray,
            });

        // Copy — the selected range when the click landed inside it, else this cell; with or without
        // the column header line. Shown first: it is the most common thing to do with a selection.
        MenuItem("Sheet.Copy", PlatformKeys.Format("Ctrl+C"), () => CopyFromMenu(cell, row, withHeaders: false));
        MenuItem("Sheet.CopyWithHeaders", PlatformKeys.Format("Ctrl+Shift+C"), () => CopyFromMenu(cell, row, withHeaders: true));

        MenuItem("Sheet.Filter.ByValue", "F3", () => FilterByValue(column, value));

        if (_filters.ContainsKey(column.Key))
            MenuItem("Sheet.Filter.Remove", "Shift+F3", () => ClearColumnFilter(column.Key));

        // Column-specific extra: a chip column adds a "mark (non-)rental" item, labelled for the chip's
        // current state. Filter-by-value stays the default for every cell; this is the per-column add-on.
        var chip = column.RentalChipColumn ? value.Trim() : string.Empty;
        if (chip.Length > 0 && ToggleRentalChipCommand?.CanExecute(chip) == true)
        {
            var isRental = RentalChips?.Contains(chip) == true;
            MenuItem(isRental ? "Participants.Chip.UnmarkRental" : "Participants.Chip.MarkRental",
                "F4", () => ToggleRental(chip));
        }

        // Column-specific extra: a "bulk edit this column" item when the page reports the column is
        // bulk-editable. It opens the page's bulk-edit modal preselected to this column. A click inside a
        // selection of several cells of this one column first offers to edit just those cells.
        if (CanBulkEditColumn?.Invoke(column) == true)
        {
            if (IsInsideRange(cell, row) && SingleColumnSelectionRows() is { } selectedRows)
                MenuItemText(string.Format(Localization.Get("Sheet.BulkEditSelection"), selectedRows.Count),
                    "Shift+F6", () => BulkEditSelectionRequested?.Invoke(this, new(column, selectedRows)));
            MenuItem("Sheet.Columns.BulkEdit", "F6", () => BulkEditColumnRequested?.Invoke(this, column));
        }

        // The page's row action (e.g. «Мандатку пройдено» on the roster): over the selected rows when the
        // clicked row is one of them, else over the clicked row alone. The label comes from the page.
        var actionRows = RowsForAction(row);
        if (RowActionLabel?.Invoke(actionRows) is { Length: > 0 } actionLabel)
            MenuItemText(actionLabel, "F8", () => RowActionRequested?.Invoke(this, actionRows));

        // Hiding the selected cell's column — also available from the header menu, here as a cell action.
        MenuItem("Sheet.Columns.Hide", PlatformKeys.Format("Ctrl+H"), () => HideColumn(column));

        flyout.ShowAt(cell);
    }

    // The rows a row action runs over from a right-click on `clickedRow`: the selection when the click
    // landed inside it (a multi-row range keeps its rows), else just the clicked row.
    private IReadOnlyList<object> RowsForAction(object clickedRow)
    {
        var selected = SelectedRowItems;
        foreach (var item in selected)
            if (ReferenceEquals(item, clickedRow))
                return selected;
        return [clickedRow];
    }

    // The rows of a selection that spans several rows of a single column, in view order; null for no
    // selection, a single cell, or a range over more than one column. "Bulk edit the selected" acts on these.
    private IReadOnlyList<object>? SingleColumnSelectionRows()
    {
        if (!HasRange || _focusedColumn != _activeCol)
            return null;
        var rows = SelectedRowItems;
        return rows.Count > 1 ? rows : null;
    }

    // Shift+F6: bulk-edit the selected cells of the focused column (no-op unless the selection is several
    // rows of that one column and the page can bulk-edit it).
    private void BulkEditSelection(SheetColumn column)
    {
        if (FindFocusedCell() is { } focused && focused.ColumnIndex == _focusedColumn
            && CanBulkEditColumn?.Invoke(column) == true && SingleColumnSelectionRows() is { } rows)
            BulkEditSelectionRequested?.Invoke(this, new(column, rows));
    }

    // F8: run the page's row action over the selected rows (no-op when the page offers none for them).
    private void RunRowAction()
    {
        var rows = SelectedRowItems;
        if (rows.Count > 0 && RowActionLabel?.Invoke(rows) is { Length: > 0 })
            RowActionRequested?.Invoke(this, rows);
    }

    // Ctrl+A: select every row and column of the current (filtered, sorted) view as one range, so a
    // following F8 / Ctrl+C acts on the whole table as shown. Focus stays where it was; the next plain
    // click or arrow collapses the range like any other.
    private bool SelectAllRange()
    {
        var rows = _sortedItems.Count;
        var cols = LeafColumnCount();
        if (rows == 0 || cols == 0)
            return false;
        _anchorRow = 0;
        _focusedColumn = 0;
        ExtendRangeTo(rows - 1, cols - 1);
        return true;
    }

    // Apply a "filter by this value" Values filter for the column (shared by the menu and the F3 key).
    private void FilterByValue(SheetColumn column, string value)
    {
        SetColumnFilter(column.Key, new SheetFilter
        {
            ColumnKey = column.Key,
            Header = string.IsNullOrEmpty(column.PickerLabel) ? column.Header : column.PickerLabel,
            Mode = SheetFilterMode.Values,
            AllowedValues = new HashSet<string> { value }
        });

        // Re-binding the body's ItemsSource destroyed the focused SheetCell, so keyboard focus would
        // otherwise escape the table (leaving the row visually selected but no cell focused, and a
        // follow-up Shift+F3 then misses the table's own handler). The filtered-by-its-own-value row
        // survives the filter, so put focus back on its same-column cell once the body relayouts.
        Dispatcher.UIThread.Post(FocusSelectedRowCell, DispatcherPriority.Loaded);
    }

    // The key chords that map to a cell context-menu action: F3 (filter), Shift+F3 (clear), F4 (rental),
    // F6 / Shift+F6 (bulk-edit the column / the selected cells), F8 (row action), Ctrl+H (hide). Recognised
    // before the edit branch in OnTunnelKeyDown so they fire even while a cell is being edited — they're keys
    // a text editor never needs.
    private static bool IsCellShortcut(KeyEventArgs e)
    {
        if (e.Key == Key.H && PlatformKeys.HasCommand(e.KeyModifiers))
            return true;
        var plain = (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None;
        return plain && e.Key is Key.F3 or Key.F4 or Key.F6 or Key.F8;
    }

    // Keyboard shortcuts for the cell context-menu actions, dispatched against the focused cell's
    // column + row. Mirrors OnCellRightClick exactly: each key runs the same action, and is a no-op
    // when that action isn't available for the column (non-filterable, not a chip, not bulk-editable).
    // Returns true if the key was an action key (so the caller can mark it handled).
    private bool OnCellShortcutKey(KeyEventArgs e)
    {
        // Ctrl+H hides the focused cell's column regardless of filterability (actions aside).
        if (e.Key == Key.H && PlatformKeys.HasCommand(e.KeyModifiers))
        {
            if (FindFocusedCell()?.Column is { } hideCol && hideCol.Filterable)
                HideColumn(hideCol);
            return true;
        }

        // The remaining shortcuts are unmodified F-keys (Shift+F3 is the one exception).
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var plain = (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None;
        if (!plain || e.Key is not (Key.F3 or Key.F4 or Key.F6 or Key.F8))
            return false;

        // F8 runs the page's row action over the selected rows — it needs no focused cell and no
        // particular column, so it goes before the filterable-cell gate.
        if (e.Key == Key.F8)
        {
            if (!shift)
                RunRowAction();
            return true;
        }

        // Shift+F3 clears a filter even with no column in focus: the focused column's filter if it has
        // one, otherwise the most recently added filter on the table. Handled before the filterable-cell
        // gate so it works when no cell (or a non-filterable one) is selected.
        if (e.Key == Key.F3 && shift)
        {
            var focusedKey = FindFocusedCell()?.Column?.Key;
            if (focusedKey is not null && _filters.ContainsKey(focusedKey))
                ClearColumnFilter(focusedKey);
            else
                ClearLastFilter();
            return true;
        }

        if (FindFocusedCell() is not { } cell || !cell.Column.Filterable)
            return e.Key is Key.F3 or Key.F4 or Key.F6; // swallow the key even with nothing to act on
        if (RowItemFromCell(cell) is not { } row)
            return true;

        var column = cell.Column;
        var value = CellText(column, row);

        switch (e.Key)
        {
            case Key.F3:
                FilterByValue(column, value);
                return true;
            case Key.F4:
                var chip = column.RentalChipColumn ? value.Trim() : string.Empty;
                if (chip.Length > 0 && ToggleRentalChipCommand?.CanExecute(chip) == true)
                    ToggleRental(chip);
                return true;
            case Key.F6 when shift:
                BulkEditSelection(column);
                return true;
            case Key.F6:
                if (CanBulkEditColumn?.Invoke(column) == true)
                    BulkEditColumnRequested?.Invoke(this, column);
                return true;
        }
        return false;
    }

    // The row item a cell belongs to: the cell inherits the row container's DataContext (the item).
    private object? RowItemFromCell(SheetCell cell)
    {
        var row = cell.DataContext;
        if (row is null || _body?.ItemsSource is null)
            return row;
        // Make sure it's actually one of the rows we display (guards against header/stray contexts).
        foreach (var item in _body.ItemsSource)
            if (ReferenceEquals(item, row))
                return row;
        return null;
    }

    // Walks up from a hit-tested visual to the SheetCell that contains it (or null).
    private static SheetCell? CellFromSource(Visual? source)
    {
        var v = source;
        while (v is not null)
        {
            if (v is SheetCell cell)
                return cell;
            v = v.GetVisualParent();
        }
        return null;
    }

    // The lazy cell a SheetCell hosts, if any: either its direct content or the first visible one nested
    // in a wrapper (the roster's per-day backdrop Panel, or a collapsed block's combo/"різні" Panel).
    private static LazyEditCell? FindLazyCell(Control? content)
    {
        if (content is null)
            return null;
        if (content is LazyEditCell direct)
            return direct;

        // Visible but NOT necessarily enabled: a cell a closed day holds read-only is disabled, and
        // skipping it here would hide it from the caller that wants to explain the lock. Whether the
        // edit may actually start is decided afterwards (IsLocked / IsLockedByDay), not by this lookup.
        LazyEditCell? disabled = null;
        foreach (var d in content.GetVisualDescendants())
        {
            if (d is not LazyEditCell lazy || !lazy.IsVisible)
                continue;
            if (lazy.IsEnabled)
                return lazy;
            disabled ??= lazy;
        }
        return disabled;
    }

    // True when the clicked visual is (inside) an interactive editor within the cell.
    private static bool IsInsideEditor(Visual source, SheetCell cell)
    {
        var v = source;
        while (v is not null && v != cell)
        {
            if (v is TextBox or ComboBox or CalendarDatePicker or Button or CheckBox)
                return true;
            v = v.GetVisualParent();
        }
        return false;
    }

    private void OnTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        // A fill-handle drag owns the keyboard while the button is held: Esc cancels it, Ctrl (⌥) switches copy ↔ series.
        if (OnFillKey(e, down: true))
            return;

        // Ctrl+F focuses the toolbar's global-search box from anywhere in the table (incl. mid-edit),
        // selecting any existing term so the user can type over it. Handled first so it wins over the
        // cell-edit / navigation branches below.
        if (e.Key == Key.F && PlatformKeys.HasCommand(e.KeyModifiers) && _search is not null)
        {
            e.Handled = true;
            FocusSearch();
            return;
        }

        // The focused element decides whether we're already editing (a focused TextBox in a cell).
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();

        // A combo opened via Enter drives its own keyboard: arrows move the highlight, Enter commits,
        // Escape closes. When the dropdown opens focus lands on a ComboBoxItem *inside the popup*, not
        // on the ComboBox itself, so resolve the owning combo by walking up. Stay out of its way so
        // cell-nav doesn't hijack those keys — except we step down a row after a commit, like text cells.
        if (OwningComboBox(focused as Visual) is { } combo)
        {
            if (e.Key == Key.Enter && combo.IsDropDownOpen)
                Dispatcher.UIThread.Post(() => MoveRow(+1), DispatcherPriority.Background);
            return;
        }

        _editing = focused is TextBox;

        // Escape cancels the current cell edit and must be intercepted UNCONDITIONALLY here — before the
        // _editing branch and before it can reach the focused TextBox. Two reasons it kept leaking through
        // (typing the U+241B ␛ glyph) when handled only inside the _editing branch:
        //   • a KeyDown handled here does NOT suppress the separate TextInput event the Escape key raises,
        //     so the control char still arrived at the box — we now also block that in LazyTextCell, but
        //   • the branch is gated on `focused is TextBox`, which flips between presses (first Esc moves
        //     focus to the cell host, so a second Esc saw _editing=false and fell straight through).
        // Handling it up here for any focus state stops both the alternation and the stray glyph.
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (FindFocusedCell() is { } cancelCell)
            {
                if (FindLazyCell(cancelCell.Content as Control) is { } lazy)
                    lazy.CancelEdit();
                cancelCell.Focus();
            }
            return;
        }

        // Context-menu action shortcuts must work even while a cell is in edit mode (focus is on the
        // cell's TextBox). They're F-keys / Ctrl+H — keys a text editor never needs — so intercept them
        // before the editing branch: commit the open edit first (so e.g. "filter by value" sees what was
        // just typed), then run the action on the next cycle once the bound value has propagated.
        if (IsCellShortcut(e))
        {
            e.Handled = true;
            if (_editing)
            {
                CommitEdit();
                Dispatcher.UIThread.Post(() => OnCellShortcutKey(e), DispatcherPriority.Background);
            }
            else
            {
                OnCellShortcutKey(e);
            }
            return;
        }

        if (_editing)
        {
            var box = focused as TextBox;

            // Ctrl+V while editing a fill-down column: a *multi-line* clipboard should fill down the
            // rows, but a single value should still paste into the caret as usual. We can't read the
            // clipboard synchronously to decide, so swallow the key (stops the TextBox's default paste)
            // and decide asynchronously in PasteWhileEditing.
            if (e.Key == Key.V && PlatformKeys.HasCommand(e.KeyModifiers)
                && box is not null && FindFocusedCell()?.Column?.PastePath is not null)
            {
                e.Handled = true;
                PasteWhileEditing(box);
                return;
            }

            // (Escape is handled unconditionally above, before this branch.)

            // Enter leaves edit mode by returning focus to the cell host (the TextBox commits on
            // LostFocus), then advances down a row like a spreadsheet.
            if (e.Key == Key.Enter && FindFocusedCell() is { } editingCell)
            {
                editingCell.Focus();
                e.Handled = true;
                Dispatcher.UIThread.Post(() => MoveRow(+1), DispatcherPriority.Background);
                return;
            }

            // Up/Down commit the edit and move to the adjacent row's same-column cell, like a
            // spreadsheet. Without this the key would leak to the body ListBox, which moves its
            // selection but leaves no cell focused (forcing a second click to resume editing).
            if (e.Key is Key.Up or Key.Down && CommitEdit())
            {
                e.Handled = true;
                var delta = e.Key == Key.Down ? +1 : -1;
                Dispatcher.UIThread.Post(() => MoveRow(delta), DispatcherPriority.Background);
                return;
            }

            // Left/Right move the caret within the text until it reaches an edge; at the edge they
            // commit and step to the neighbouring cell (Tab still works mid-text for an explicit jump).
            if (e.Key == Key.Left && box is not null && box.CaretIndex == 0 && CommitEdit())
            {
                e.Handled = true;
                MoveColumn(-1);
                return;
            }
            if (e.Key == Key.Right && box is not null && box.CaretIndex >= (box.Text?.Length ?? 0) && CommitEdit())
            {
                e.Handled = true;
                MoveColumn(+1);
                return;
            }

            // Anything else (incl. mid-text arrows/Tab) stays with the editor for caret movement / typing.
            return;
        }

        // Shift+Arrow extends the selection rectangle from the anchor (which keeps focus), Excel-style.
        // Shift+Tab is left as plain column navigation, not range-extend.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _anchorRow >= 0
            && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            var dCol = e.Key == Key.Left ? -1 : e.Key == Key.Right ? +1 : 0;
            var dRow = e.Key == Key.Up ? -1 : e.Key == Key.Down ? +1 : 0;
            if (ExtendRange(dRow, dCol))
                e.Handled = true;
            return;
        }

        // Arrow / Tab navigation between cells (only when a cell, not an editor, holds focus).
        switch (e.Key)
        {
            case Key.Left:
                if (MoveColumn(-1)) e.Handled = true;
                return;
            case Key.Right:
                if (MoveColumn(+1)) e.Handled = true;
                return;
            case Key.Tab:
                if (MoveColumn(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : +1)) e.Handled = true;
                return;
            case Key.Up:
                if (MoveRow(-1)) e.Handled = true;
                return;
            case Key.Down:
                if (MoveRow(+1)) e.Handled = true;
                return;
        }

        var ctrlOrAlt = PlatformKeys.HasCommand(e.KeyModifiers) || e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        // (Context-menu action shortcuts — F3/Shift+F3/F4/F6/Ctrl+H — are handled at the top of this
        //  method so they fire in edit mode too; see the IsCellShortcut check there.)

        // Ctrl+A selects the whole filtered view as one range (outside a text edit, where the TextBox
        // keeps its own select-all).
        if (e.Key == Key.A && PlatformKeys.HasCommand(e.KeyModifiers))
        {
            if (SelectAllRange())
                e.Handled = true;
            return;
        }

        // Ctrl+C copies the focused cell / the selected range; Ctrl+Shift+C prepends a header row.
        if (e.Key == Key.C && PlatformKeys.HasCommand(e.KeyModifiers))
        {
            if (CopyFocusedCell(withHeaders: e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
                e.Handled = true;
            return;
        }

        if (e.Key == Key.V && PlatformKeys.HasCommand(e.KeyModifiers))
        {
            // A multi-line clipboard pasted onto a fill-down-capable column writes one line per
            // successive row (Excel-style). Otherwise fall back to single-cell paste into the editor.
            e.Handled = true;
            Dispatcher.UIThread.Post(PasteFromClipboard, DispatcherPriority.Background);
            return;
        }

        if (e.Key is Key.Enter or Key.F2)
        {
            BeginEditFocusedCell();
            e.Handled = true;
            return;
        }

        // Delete / Backspace over a selection of several cells empties them (SheetTable.Clear.cs) and never deletes a
        // row: the row delete (OnBubbleKeyDown) and Backspace's clear-and-type below are the gestures of a single cell.
        if (HasRange && IsClearRangeKey(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            ClearSelectedCells();
            return;
        }

        // Backspace clears the cell and opens it for typing, like a spreadsheet. Its KeySymbol is the
        // U+0008 control char, so it must not reach the type-to-edit branch below — that would seed the
        // editor with the BS glyph instead of emptying it. Escape still reverts (the edit snapshots first).
        if (e.Key == Key.Back && !ctrlOrAlt)
        {
            if (BeginEditFocusedCell())
            {
                e.Handled = true;
                Dispatcher.UIThread.Post(() => SeedEditor(string.Empty), DispatcherPriority.Background);
            }
            return;
        }

        // Type-to-edit: a printable keystroke starts the edit seeded with that character. A key whose
        // symbol is a control character (Backspace above, Escape, Enter, Tab…) never seeds the editor.
        if (!ctrlOrAlt && e.KeySymbol is { Length: > 0 } symbol && !HasControlChar(symbol))
        {
            if (BeginEditFocusedCell())
            {
                e.Handled = true;
                Dispatcher.UIThread.Post(() => SeedEditor(symbol), DispatcherPriority.Background);
            }
        }
    }

    private void OnBubbleKeyDown(object? sender, KeyEventArgs e)
    {
        if (!PlatformKeys.IsDeleteRowKey(e.Key, e.KeyModifiers))
            return;
        if (IsLocked)
            return;
        // Several selected cells are cleared instead (OnTunnelKeyDown); only a single cell deletes its row.
        if (HasRange)
            return;
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
            return;
        if (SelectedItem is null)
            return;

        e.Handled = true;
        DeleteRequested?.Invoke(this, new SheetDeleteEventArgs(SelectedItem, PlatformKeys.DeleteSkipsConfirmation(e.Key, e.KeyModifiers)));
    }

    // Find the focused cell and put its editor into edit. Every editable cell is now a LazyEditCell, so
    // we ask it to begin editing: a text cell focuses its TextBox for the caret; a combo/date cell opens
    // its list/calendar so the user can pick with the keyboard straight away. A few non-lazy cells
    // remain (a bare ComboBox or TextBox in a custom column), handled as before.
    private bool BeginEditFocusedCell()
    {
        if (IsLocked)
            return false;

        if (FindFocusedCell()?.Content is not Control content)
            return false;

        // Editing happens on the anchor (focus) cell — collapse any active selection onto it first.
        if (HasRange)
            CollapseRange(_anchorRow, _focusedColumn);

        if (FindLazyCell(content) is { } lazy)
        {
            // Enter/F2 on a cell a closed day holds: explain, exactly as a click on it does.
            if (IsLocked || lazy.IsLockedByDay)
            {
                var info = lazy.LockInfo;
                LockedEditAttempted?.Invoke(this, new SheetLockedEditEventArgs(
                    LazyEditCell.LockedEditAttemptedEvent,
                    info?.DayNumber ?? 0,
                    info?.Merged ?? false));
                return true;
            }

            _editingLazy = lazy;
            lazy.BeginEdit(open: lazy.OpensOnEnter);
            return true;
        }

        if (FindVisibleCombo(content) is { } combo)
            return OpenCombo(combo);

        var box = content as TextBox ?? FindDescendantTextBox(content);
        if (box is null)
            return false;

        box.Focus();
        return true;
    }

    // The combo whose dropdown the table opened (via Enter/F2), so the key handler can recognise its
    // popup focus and step away. Cleared when it closes.
    private ComboBox? _openCombo;

    // The lazy cell currently being edited (set whenever we ask one to BeginEdit). Lets the key handler
    // resolve the live editor — whose dropdown popup is a separate visual tree from the focused element
    // — without the table tracking each combo's open/close lifecycle itself.
    private LazyEditCell? _editingLazy;

    // Open a combo's dropdown and move focus into it so arrow keys move the highlight and Enter
    // commits — no mouse needed. Focusing the ComboBox before opening lets its own key handling drive
    // the open popup; opening moves focus to the selected ComboBoxItem inside the popup.
    private bool OpenCombo(ComboBox combo)
    {
        _openCombo = combo;
        EventHandler? onClosed = null;
        onClosed = (_, _) =>
        {
            if (ReferenceEquals(_openCombo, combo))
            {
                _openCombo = null;
                // The bare combo was the edit; a lazy cell that went live meanwhile keeps the flag up.
                if (_liveEditCell is null)
                    IsEditing = false;
            }
            combo.DropDownClosed -= onClosed;
        };
        combo.DropDownClosed += onClosed;

        combo.Focus();
        combo.IsDropDownOpen = true;
        IsEditing = true;
        return true;
    }

    // The combo that currently owns keyboard focus: the focused element itself, the combo we opened
    // (focus is on a ComboBoxItem in its popup, a separate visual tree), or a combo we can walk up to.
    private ComboBox? OwningComboBox(Visual? focused)
    {
        if (focused is null)
            return null;
        // A lazy combo cell we put into edit: its dropdown popup is a separate visual tree, so resolve
        // it from the cell's live editor rather than by walking up from the focused popup item.
        if (_editingLazy?.Editor is ComboBox { IsDropDownOpen: true } lazyCombo)
            return lazyCombo;
        if (_openCombo is { IsDropDownOpen: true })
            return _openCombo;
        var v = focused;
        while (v is not null)
        {
            if (v is ComboBox combo)
                return combo;
            v = v.GetVisualParent();
        }
        return null;
    }

    // The combo a cell edits, if any. A cell may host a bare ComboBox or wrap it in a Panel (the
    // roster's collapsed group cell), so fall back to the first visible descendant combo.
    private static ComboBox? FindVisibleCombo(Control content)
    {
        if (content is ComboBox direct)
            return direct;
        foreach (var d in content.GetVisualDescendants())
            if (d is ComboBox combo && combo.IsVisible && combo.IsEnabled)
                return combo;
        return null;
    }

    // Leave edit mode by moving focus back to the cell host — the editor's TwoWay/LostFocus binding
    // commits as it loses focus. Returns false if there's no focused cell to fall back to.
    private bool CommitEdit()
    {
        if (FindFocusedCell() is not { } cell)
            return false;
        cell.Focus();
        return true;
    }

    private SheetCell? FindFocusedCell()
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
        while (focused is not null)
        {
            if (focused is SheetCell cell)
                return cell;
            focused = focused.GetVisualParent();
        }
        return null;
    }

    // ── Cell navigation
    // Move the focused cell left/right within its own row (delta = ±1). Returns false at the edges.
    private bool MoveColumn(int delta)
    {
        var current = FindFocusedCell();
        if (current?.GetVisualParent() is not Grid rowGrid)
            return false;

        var target = current.ColumnIndex + delta;
        foreach (var child in rowGrid.Children)
            if (child is SheetCell cell && cell.ColumnIndex == target)
            {
                cell.Focus();
                // Plain column move: the new cell becomes the anchor, collapsing any selection.
                CollapseRange(RowIndexOf(_body?.SelectedItem), target);
                return true;
            }
        return false;
    }

    // Move the selection to the row above/below (delta = ±1) and focus the cell at the same column.
    // Driving the ListBox selection scrolls the (possibly virtualized) target row into view first.
    private bool MoveRow(int delta)
    {
        if (_body?.ItemsSource is null)
            return false;

        // Use the cached current order (built in ApplySortedView) rather than re-materialising and
        // re-scanning the whole collection on every arrow keystroke.
        var items = _sortedItems;
        var index = -1;
        for (var i = 0; i < items.Count; i++)
            if (Equals(items[i], _body.SelectedItem))
            {
                index = i;
                break;
            }

        var target = index + delta;
        if (index < 0 || target < 0 || target >= items.Count)
            return false;

        // Scroll before selecting: the ListBox would otherwise bring the new selection into view itself,
        // the expensive way (see ScrollRowIntoView).
        ScrollRowIntoView(target);
        _body.SelectedItem = items[target];
        // Plain row move: collapse any selection onto the new cell (same column, target row).
        CollapseRange(target, _focusedColumn);
        // The target row may need a layout pass to realize; focus its cell once it exists.
        Dispatcher.UIThread.Post(FocusSelectedRowCell, DispatcherPriority.Loaded);
        return true;
    }

    // Brings the row at `index` into view. A row just past the viewport's edge (an arrow key on the last or
    // first visible row) is reached by moving the body's offset by a row: Avalonia's ScrollIntoView of a row
    // it has not realized treats the viewport as a jump elsewhere and recycles every realized row, and a
    // recycled row is built anew — so each such step rebuilt the whole screen of rows (a visible lag on
    // «Мандатка»), where an offset change builds only the row that comes in.
    private void ScrollRowIntoView(int index)
    {
        if (_body is null)
            return;
        if (_body.ContainerFromIndex(index) is null && _bodyScroll is { } scroll)
        {
            var above = _body.ContainerFromIndex(index - 1); // the target comes right after a realized row
            var below = above is null ? _body.ContainerFromIndex(index + 1) : null;
            if ((above ?? below) is { } near && near.TranslatePoint(default, scroll) is { } at)
            {
                var height = near.Bounds.Height;
                var shift = above is not null
                    ? Math.Max(0, at.Y + 2 * height - scroll.Viewport.Height)
                    : Math.Min(0, at.Y - height);
                if (shift != 0)
                {
                    // Not onto the very top: at offset 0 the panel anchors on the first row, and while that row
                    // is not realized yet it is the same jump again. A pixel short, ScrollIntoView finishes it.
                    scroll.Offset = new Vector(scroll.Offset.X, Math.Max(scroll.Offset.Y + shift, Math.Min(1, scroll.Offset.Y)));
                    _body.UpdateLayout();
                }
            }
        }
        // Realized by now (or a real jump): this only lines the row up with the viewport's edge.
        _body.ScrollIntoView(index);
    }

    private bool _scrollToSelectedPending;

    // Brings a newly selected row into view — picked by the page (the row an undo touched, a new row) or by the mouse —
    // once per burst, at the index it has when the post runs. It stands in for the ListBox's own auto-scroll (off in
    // the template): that one posts a ScrollIntoView(index) on every change of the selection's anchor INDEX, so a
    // reload that reorders rows (RowSync's Moves — «Мандатка» after its names were cleared or put back) queued hundreds
    // of scrolls to stale indexes, each a layout pass that jumped and rebuilt every visible row: the window froze for
    // a minute and more after a Ctrl+Z. The selected row itself did not change, so nothing is scrolled for it here.
    private void ScheduleScrollToSelected()
    {
        if (_scrollToSelectedPending)
            return;
        _scrollToSelectedPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollToSelectedPending = false;
            if (_body?.SelectedItem is not { } item || !_body.IsAttachedToVisualTree())
                return;
            var index = _body.Items.IndexOf(item);
            if (index >= 0)
                ScrollRowIntoView(index);
        });
    }

    // Focus the cell at _focusedColumn in the currently selected row's container.
    private void FocusSelectedRowCell()
    {
        if (_body is null || _body.SelectedItem is null)
            return;
        if (_body.ContainerFromItem(_body.SelectedItem) is not Control container)
            return;

        foreach (var d in container.GetVisualDescendants())
            if (d is SheetCell cell && cell.ColumnIndex == _focusedColumn)
            {
                cell.Focus();
                return;
            }
    }

    private static TextBox? FindDescendantTextBox(Control root)
    {
        foreach (var d in root.GetVisualDescendants())
            if (d is TextBox box)
                return box;
        return null;
    }

    // ── Multi-cell range selection
    // Grow/shrink the selection rectangle by (dRow, dCol) from its current active corner; the anchor
    // (and focus/edit cell) stays put. Scrolls a newly-reached row into view. Returns false at edges.
    private bool ExtendRange(int dRow, int dCol)
    {
        if (_anchorRow < 0)
            return false;
        var row = Math.Clamp(_activeRow + dRow, 0, Math.Max(0, _sortedItems.Count - 1));
        var col = Math.Clamp(_activeCol + dCol, 0, Math.Max(0, LeafColumnCount() - 1));
        if (row == _activeRow && col == _activeCol)
            return false;
        ExtendRangeTo(row, col);
        if (dRow != 0)
            ScrollRowIntoView(row);
        return true;
    }

    // Set the rectangle's active corner to (row, col) and repaint the highlight. The anchor is left
    // untouched so focus and editing stay on the first selected cell.
    private void ExtendRangeTo(int row, int col)
    {
        if (_anchorRow < 0 || row < 0 || col < 0)
            return;
        _activeRow = row;
        _activeCol = col;
        RepaintRange();
        // Newly realized rows (after a scroll) need the highlight re-applied once laid out.
        Dispatcher.UIThread.Post(RepaintRange, DispatcherPriority.Loaded);
    }

    // Re-paint every realized body cell's InRange flag to match the current rectangle (or clear all,
    // when there's no multi-cell selection). Off-screen rows are virtualized away and re-painted when
    // they realize (see ExtendRangeTo's posted pass).
    private void RepaintRange()
    {
        UpdateSelectionSum();
        if (_body is null)
            return;
        foreach (var d in _body.GetVisualDescendants())
            if (d is SheetCell cell)
                cell.InRange = CellInRange(cell);
        UpdateFillOverlay();
    }

    // A cell that just landed in the tree, or got another row: a row scrolled out of the viewport and back is
    // built anew, so its cells start without the range wash and the anchor cell without the focus. Re-apply both.
    internal void OnCellRealized(SheetCell cell)
    {
        cell.InRange = CellInRange(cell);
        if (IsAnchorCell(cell))
            Dispatcher.UIThread.Post(() => RestoreAnchorFocus(cell), DispatcherPriority.Loaded);
    }

    // A press on a scrollbar (or the empty area under the rows, the header) focuses the table — the nearest focusable
    // ancestor of what was pressed — so the current cell lost its outline while its row was still on screen: dragging
    // the scrollbar looked like dropping the selection. The focus goes straight back to the cell.
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.NavigationMethod == NavigationMethod.Pointer && ReferenceEquals(e.Source, this) && RealizedAnchorCell() is { } cell)
            Dispatcher.UIThread.Post(() => RestoreAnchorFocus(cell), DispatcherPriority.Send);
    }

    private SheetCell? RealizedAnchorCell()
    {
        if (_body is null || _anchorRow < 0 || _anchorRow >= _sortedItems.Count)
            return null;
        if (_body.ContainerFromItem(_sortedItems[_anchorRow]) is not Control row || !row.IsEffectivelyVisible)
            return null;
        foreach (var d in row.GetVisualDescendants())
            if (d is SheetCell cell && IsAnchorCell(cell))
                return cell;
        return null;
    }

    // The anchor cell scrolled away took the keyboard focus with it and OnCellFocusLost parked it on the table;
    // now that the cell is back, hand the focus back to it (its outline, typing to edit). Only from the table
    // itself (or nowhere) — a focus the user moved elsewhere (a search box, an editor) is left alone.
    private void RestoreAnchorFocus(SheetCell cell)
    {
        if (!IsAnchorCell(cell) || !cell.IsAttachedToVisualTree() || !cell.IsEffectivelyVisible)
            return;
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (focused is not null && focused is not TopLevel && !ReferenceEquals(focused, this))
            return;
        // The anchor may come back only half on screen, mid-scroll: a focused cell is scrolled fully into view by
        // default, which would jerk the body away from where the user is scrolling. Keep the offset.
        var scroll = _bodyScroll;
        var bringIntoView = scroll?.BringIntoViewOnFocusChange ?? false;
        if (scroll is not null)
            scroll.BringIntoViewOnFocusChange = false;
        try
        {
            cell.Focus();
        }
        finally
        {
            if (scroll is not null)
                scroll.BringIntoViewOnFocusChange = bringIntoView;
        }
    }

    private bool IsAnchorCell(SheetCell cell) =>
        _anchorRow >= 0 && _anchorRow < _sortedItems.Count && cell.ColumnIndex == _focusedColumn
        && cell.DataContext is { } item && Equals(_sortedItems[_anchorRow], item);

    // True when a cell falls inside the current selection rectangle (false when there's no range).
    private bool CellInRange(SheetCell cell)
    {
        if (!HasRange || cell.DataContext is not { } item)
            return false;
        // The column first: it is free, the row index is a scan of the view.
        if (cell.ColumnIndex < Math.Min(_focusedColumn, _activeCol) || cell.ColumnIndex > Math.Max(_focusedColumn, _activeCol))
            return false;
        var index = RowIndexOf(item);
        return index >= 0 && index >= Math.Min(_anchorRow, _activeRow) && index <= Math.Max(_anchorRow, _activeRow);
    }

    private static bool HasControlChar(string text)
    {
        foreach (var c in text)
        {
            if (char.IsControl(c))
                return true;
        }
        return false;
    }

    private void SeedEditor(string text)
    {
        // A combo cell: route the keystroke into the dropdown's search box so typing a letter both opens
        // the combo and starts filtering by that letter (the editor is the SearchableComboBox, not a
        // TextBox, so FocusedEditor() below wouldn't see it).
        if (_editingLazy?.Editor is SearchableComboBox combo)
        {
            combo.SeedSearch(text);
            return;
        }

        if (FocusedEditor() is { } box)
        {
            box.Text = text;
            box.CaretIndex = text.Length;
        }
    }

    // Copy the focused cell's text to the clipboard (Ctrl+C). Returns false if there's no focused
    // cell or it has no copyable text. Reads the cell's display value rather than a binding path so
    // it works uniformly across every cell kind (text editors, group combos, dates, "різні").
    // `withHeaders` (Ctrl+Shift+C / the menu item) prepends the column header(s) as the first line.
    private bool CopyFocusedCell(bool withHeaders = false)
    {
        // A multi-cell selection copies as TSV (tab between columns, newline between rows) so it
        // round-trips with Excel/Sheets and the table's own fill-down paste.
        if (HasRange)
            return CopyToClipboard(BuildRangeTsv(withHeaders));

        if (FindFocusedCell() is not { } cell)
            return false;
        return CopyCell(cell, withHeaders);
    }

    // Copy one cell's rendered text (optionally under its column header). False when it has no text.
    private bool CopyCell(SheetCell cell, bool withHeaders)
    {
        var text = ExtractCellText(cell.Content as Control);
        if (string.IsNullOrEmpty(text))
            return false;
        if (withHeaders)
            text = ColumnHeader(cell.Column) + "\n" + text;
        return CopyToClipboard(text);
    }

    // The cell-menu copy: the whole selection when the clicked cell lies inside it, else the clicked
    // cell alone (a right-click never moves the selection, so the menu must follow where it landed).
    private void CopyFromMenu(SheetCell cell, object row, bool withHeaders)
    {
        if (IsInsideRange(cell, row))
            CopyToClipboard(BuildRangeTsv(withHeaders));
        else
            CopyCell(cell, withHeaders);
    }

    // Whether the cell (of `row`) sits inside the current multi-cell selection rectangle.
    private bool IsInsideRange(SheetCell cell, object row)
    {
        if (!HasRange)
            return false;
        var r = RowIndexOf(row);
        var c = cell.ColumnIndex;
        return r >= Math.Min(_anchorRow, _activeRow) && r <= Math.Max(_anchorRow, _activeRow)
            && c >= Math.Min(_focusedColumn, _activeCol) && c <= Math.Max(_focusedColumn, _activeCol);
    }

    private bool CopyToClipboard(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return false;
        _ = clipboard.SetTextAsync(text);
        return true;
    }

    // Render the current selection rectangle as TSV (tab between columns, newline between rows). For
    // each cell we prefer the *realized* cell's rendered text (ExtractCellText) so copy matches exactly
    // what's on screen — the collapsed "<group> (n днів)" / "різні" summaries, combo labels, the payment
    // value (not its status), and discount check states. Rows scrolled out of view aren't realized, so
    // those fall back to CellText (the value-path reader). Off-screen composite/checkbox columns are the
    // only case where the two can differ — acceptable for a visible-selection copy. With `withHeaders`
    // the first line holds the spanned columns' export headers (the same text ExportView writes).
    private string BuildRangeTsv(bool withHeaders = false)
    {
        var minRow = Math.Min(_anchorRow, _activeRow);
        var maxRow = Math.Max(_anchorRow, _activeRow);
        var minCol = Math.Min(_focusedColumn, _activeCol);
        var maxCol = Math.Max(_focusedColumn, _activeCol);

        // Map leaf-column index -> SheetColumn, in the same order BuildRow lays cells out.
        var columns = new List<SheetColumn>();
        foreach (var band in _visibleBands)
            foreach (var column in band.Columns)
                columns.Add(column);

        // Index the realized body cells by (row index in the sorted view, column index) for O(1) lookup.
        var realized = new Dictionary<(int Row, int Col), SheetCell>();
        if (_body is not null)
            foreach (var d in _body.GetVisualDescendants())
                if (d is SheetCell sc && sc.DataContext is { } item)
                {
                    var ri = RowIndexOf(item);
                    if (ri >= 0)
                        realized[(ri, sc.ColumnIndex)] = sc;
                }

        var sb = new System.Text.StringBuilder();
        if (withHeaders)
        {
            for (var c = minCol; c <= maxCol && c < columns.Count; c++)
            {
                if (c > minCol)
                    sb.Append('\t');
                sb.Append(ColumnHeader(columns[c]));
            }
            sb.Append('\n');
        }
        for (var r = minRow; r <= maxRow && r < _sortedItems.Count; r++)
        {
            if (_sortedItems[r] is not { } row)
                continue;
            for (var c = minCol; c <= maxCol && c < columns.Count; c++)
            {
                if (c > minCol)
                    sb.Append('\t');
                // A realized cell is authoritative (even when blank) so we don't fall back and pick up
                // e.g. the payment column's status token for an empty payment.
                var text = realized.TryGetValue((r, c), out var cell)
                    ? ExtractCellText(cell.Content as Control) ?? string.Empty
                    : CopyText(columns[c], row);
                sb.Append(text);
            }
            if (r < maxRow)
                sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Snapshots the table's current on-screen view for export: the visible leaf columns (in display
    /// order, hidden columns dropped) as the header, then one row per displayed item (the active sort +
    /// filters applied — exactly what <see cref="VisibleItems"/> holds). Each cell uses the same text the
    /// user sees: a realized cell's rendered text wins (so combo labels, collapsed "різні"/"(n днів)"
    /// summaries, payment amounts and checkbox flags match the screen), falling back to the value-path
    /// reader for rows scrolled out of view. The trailing action column carries no value and is excluded.
    /// Returns an empty table (no columns/rows) when the table hasn't been built yet. <paramref name="rowItems"/>
    /// limits the export to those rows (e.g. the selected ones), in their order.
    /// </summary>
    public CsvParticipantData ExportView(IReadOnlyList<object?>? rowItems = null)
    {
        var items = rowItems ?? _sortedItems;
        // The visible leaf columns, in the order BuildRow lays cells out; skip the action column (no value).
        var columns = new List<SheetColumn>();
        foreach (var band in _visibleBands)
            foreach (var column in band.Columns)
                if (column.Kind != SheetCellKind.Actions)
                    columns.Add(column);

        var header = new List<string>(columns.Count);
        foreach (var column in columns)
            header.Add(ColumnHeader(column));

        // Index the realized body cells by (row index in the displayed view, leaf-column index) so a
        // visible cell's rendered text is preferred — the same approach BuildRangeTsv uses.
        var realized = new Dictionary<(int Row, int Col), SheetCell>();
        if (_body is not null)
            foreach (var d in _body.GetVisualDescendants())
                if (d is SheetCell sc && sc.DataContext is { } item)
                {
                    var ri = RowIndexOf(item);
                    if (ri >= 0)
                        realized[(ri, sc.ColumnIndex)] = sc;
                }

        var rows = new List<IReadOnlyList<string>>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not { } row)
                continue;
            var r = rowItems is null ? i : RowIndexOf(row);
            var cells = new string[columns.Count];
            for (var c = 0; c < columns.Count; c++)
                // The action column was dropped from `columns` but not from the cell layout, so map our
                // export column index back to the leaf index by header position is unnecessary: the
                // realized cell's ColumnIndex is the leaf index, which equals c here only when no column
                // before it was skipped. The action column is always last, so every kept column's leaf
                // index equals its export index — the lookup stays aligned.
                cells[c] = realized.TryGetValue((r, c), out var cell)
                    ? ExtractCellText(cell.Content as Control) ?? string.Empty
                    : CopyText(columns[c], row);
            rows.Add(cells);
        }

        return new CsvParticipantData { Header = header, Rows = rows };
    }

    // The export header text for a column: the band label + sub-header when a column sits under a named
    // band (e.g. "День 1 — Група"), otherwise the column's own header. Mirrors the picker-label idea so
    // a per-day column reads unambiguously in the file.
    private string ColumnHeader(SheetColumn column)
    {
        foreach (var band in _visibleBands)
        {
            if (!band.Columns.Contains(column))
                continue;
            if (band.Kind == SheetBand.BandKind.FieldBlock && !string.IsNullOrEmpty(band.Header)
                && !string.IsNullOrEmpty(column.Header))
                return $"{band.Header} — {column.Header}";
            break;
        }
        return string.IsNullOrEmpty(column.Header) ? column.PickerLabel : column.Header;
    }

    // A checkbox/flag cell copies as "TRUE" when checked, "" otherwise, so a bool column
    // (discounts, out-of-competition, «Член ФСОУ») round-trips as a readable flag.
    // A bool copies as TRUE / FALSE — what Excel/Sheets write for a boolean cell, so a copied flag column
    // round-trips through them and back through the table's own flag paste (TryParseFlag).
    private const string CheckedMark = "TRUE";
    private const string UncheckedMark = "FALSE";

    // Pulls the visible text out of a cell's content control, regardless of how it renders it.
    private static string? ExtractCellText(Control? content)
    {
        switch (content)
        {
            case null:
                return null;
            case LazyEditCell { Editor: null } resting:
                return string.IsNullOrEmpty(resting.Text) ? null : resting.Text;
            case TextBox box:
                return box.Text;
            case TextBlock block:
                return block.Text;
            case ComboBox combo:
                return combo.SelectedItem is GroupOption option ? option.Label : combo.SelectionBoxItem?.ToString();
            case CalendarDatePicker picker:
                return picker.SelectedDate?.ToString("dd.MM.yyyy");
            case CheckBox check:
                return check.IsChecked == true ? CheckedMark : UncheckedMark;
        }

        // Composite cells (per-day chip Panel with backdrop+editor, collapsed merged cells, the
        // out-of-competition checkbox): pick the first visible descendant that carries a value.
        foreach (var d in content.GetVisualDescendants())
        {
            if (d is not Control c || !c.IsVisible)
                continue;
            switch (c)
            {
                case LazyEditCell { Editor: null } resting when !string.IsNullOrEmpty(resting.Text):
                    return resting.Text;
                case TextBox box when !string.IsNullOrEmpty(box.Text):
                    return box.Text;
                case TextBlock block when !string.IsNullOrEmpty(block.Text):
                    return block.Text;
                case ComboBox combo:
                    var label = combo.SelectedItem is GroupOption option ? option.Label : combo.SelectionBoxItem?.ToString();
                    if (!string.IsNullOrEmpty(label))
                        return label;
                    break;
                case CheckBox check:
                    return check.IsChecked == true ? CheckedMark : UncheckedMark;
            }
        }
        return null;
    }

    // Ctrl+V intercepted while a fill-down column's editor is focused. A multi-line clipboard commits
    // the edit and fills down the rows (Excel-style); a single value is inserted at the caret, the same
    // as the TextBox's own paste would have done (we suppressed it to make this decision).
    private async void PasteWhileEditing(TextBox box)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        var text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text))
            return;

        var lines = SplitClipboardLines(text);
        var editing = FindFocusedCell()?.Column;
        if (lines.Length > 1 && editing?.PastePath is { } path)
        {
            // Leave edit mode (commit the current cell) before filling down so the first line overwrites
            // it cleanly, then write the column straight to the row view models.
            if (CommitEdit())
                Dispatcher.UIThread.Post(() => FillDown(editing, path, lines), DispatcherPriority.Background);
            return;
        }

        // Single value: splice it into the caret, replacing any selection, like a normal paste.
        var current = box.Text ?? string.Empty;
        var start = Math.Min(box.SelectionStart, box.SelectionEnd);
        var end = Math.Max(box.SelectionStart, box.SelectionEnd);
        start = Math.Clamp(start, 0, current.Length);
        end = Math.Clamp(end, 0, current.Length);
        box.Text = current[..start] + text + current[end..];
        box.CaretIndex = start + text.Length;
    }

    // Handle Ctrl+V on a focused (non-editing) cell. A clipboard with several newline-separated lines
    // pasted onto a fill-down-capable column (its SheetColumn carries a PastePath) is written one line
    // per successive row — the spreadsheet "paste a column" gesture. Anything else (single value, or a
    // column with no flat text path) falls back to opening the editor and pasting into it as before.
    private async void PasteFromClipboard()
    {
        if (IsLocked)
            return;
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
            return;
        var text = await clipboard.TryGetTextAsync();
        if (string.IsNullOrEmpty(text))
            return;

        var lines = SplitClipboardLines(text);
        var column = FindFocusedCell()?.Column;

        // A checkbox column has no text editor to paste into: each line is read as a flag (TRUE/1/так/+ …
        // or FALSE/0/ні/blank) and written to the row's bool — a single value sets the focused row, several
        // lines fill down one row each. A line that is not a flag leaves that row untouched.
        if (column?.CheckPaste == true && column.PastePath is { } flagPath)
        {
            FillDownFlags(column, flagPath, lines.Length > 1 ? lines : [text]);
            return;
        }

        // A combo (option-list) column resolves the pasted value(s) to an option by exact label match and
        // only then changes the selection — a single value writes the focused row, several lines fill down
        // one row each. A line that matches no option leaves that row's selection untouched. Never opens
        // the dropdown / inserts free text, so pasting can't half-set a combo.
        if (column?.IsComboPaste == true)
        {
            FillDownCombo(column, lines.Length > 1 ? lines : new[] { text });
            return;
        }

        // Several lines fill down; a column with no text editor of its own (PasteWritesValue) takes a single
        // value the same way, written straight to its row.
        // A merged cell showing «різні» has no editor to paste into either: its one value is written straight to it (on every
        // day, by the merged setter — as the fill handle does).
        if (column?.PastePath is { } path
            && (lines.Length > 1 || column.PasteWritesValue || IsMixed(column, _body?.SelectedItem))
            && FillDown(column, path, lines))
            return;

        // Single value (or a column we can't fill down): open the cell's editor and paste into it. The
        // lazy cell focuses its editor on a posted Input-priority pass, so write the text afterwards on
        // a Background pass — the original single-cell paste flow.
        if (BeginEditFocusedCell())
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (FocusedEditor() is { } box)
                {
                    box.Text = text;
                    box.CaretIndex = text.Length;
                }
            }, DispatcherPriority.Background);
        }
    }

    // Write one clipboard line per row to the column's PastePath property, starting at the focused row
    // and walking down the current (sorted/filtered) view. Stops at the end of the table — extra lines
    // are dropped. Returns false if we can't locate the starting row. The two-way-bound property's own
    // setter raises change notification (and any debounced save), so no extra commit is needed.
    private bool FillDown(SheetColumn column, string path, string[] lines)
    {
        var items = _sortedItems;
        if (items.Count == 0 || _body?.SelectedItem is not { } start)
            return false;

        var startIndex = -1;
        for (var i = 0; i < items.Count; i++)
            if (Equals(items[i], start)) { startIndex = i; break; }
        if (startIndex < 0)
            return false;

        // The whole paste is one undo step.
        // A cell its row greys out (a closed day, a day the participant doesn't run) keeps its value and takes its line.
        using var gesture = PasteGesture(Math.Min(lines.Length, items.Count - startIndex));
        for (var i = 0; i < lines.Length && startIndex + i < items.Count; i++)
            if (items[startIndex + i] is { } row && IsCellEnabled(column, row))
                SetStringPath(row, path, lines[i]);
        return true;
    }

    // Flag fill-down: write one clipboard line per row, starting at the focused row, to the column's bool
    // property. Lines that do not read as a flag (see TryParseFlag) are skipped, so pasting arbitrary text
    // onto a checkbox column never flips anything.
    private void FillDownFlags(SheetColumn column, string path, string[] lines)
    {
        var items = _sortedItems;
        if (items.Count == 0 || _body?.SelectedItem is not { } start)
            return;

        var startIndex = -1;
        for (var i = 0; i < items.Count; i++)
            if (Equals(items[i], start)) { startIndex = i; break; }
        if (startIndex < 0)
            return;

        using var gesture = PasteGesture(Math.Min(lines.Length, items.Count - startIndex));
        for (var i = 0; i < lines.Length && startIndex + i < items.Count; i++)
            if (items[startIndex + i] is { } row && IsCellEnabled(column, row) && TryParseFlag(lines[i], out var value))
                SetFlagPath(row, path, value);
    }

    // Reads a pasted cell as a flag. Accepts what the table itself copies (TRUE/FALSE), what Excel/Sheets
    // and plain lists carry (1/0, так/ні, yes/no, +/-, ✓) and a blank (= cleared). Anything else is not a
    // flag and the caller leaves the row alone.
    private static bool TryParseFlag(string text, out bool value)
    {
        value = false;
        var t = text.Trim();
        if (t.Length == 0)
            return true;
        switch (t.ToLowerInvariant())
        {
            case "true": case "1": case "так": case "yes": case "y": case "+": case "✓": case "✔":
                value = true;
                return true;
            case "false": case "0": case "ні": case "no": case "n": case "-": case "—":
                return true;
            default:
                return false;
        }
    }

    // Assign a flag to the row's two-way bool (or bool?) property at the path, walking any intermediate
    // segments like SetStringPath does. A missing segment or a non-bool target is a no-op.
    private static void SetFlagPath(object? row, string path, bool value)
    {
        if (row is null)
            return;

        var segments = path.Split('.');
        object? current = row;
        for (var i = 0; i < segments.Length - 1 && current is not null; i++)
            current = ResolveSegment(current, segments[i]);
        if (current is null)
            return;

        var prop = current.GetType().GetProperty(segments[^1], BindingFlags.Public | BindingFlags.Instance);
        if (prop is { CanWrite: true } && (prop.PropertyType == typeof(bool) || prop.PropertyType == typeof(bool?)))
            prop.SetValue(current, value);
    }

    // Combo fill-down: write one clipboard line per row, starting at the focused row, by resolving each
    // line to an option on THAT row and assigning it to the column's selected-option path. A line is only
    // applied when exactly one of the row's options matches it 1:1 by label (case-insensitive, trimmed);
    // a non-matching (or blank, or ambiguous) line leaves that row's selection unchanged. Each row reads
    // its own options list, so per-row option sets (e.g. each roster day's own GroupOptions) are honoured.
    private void FillDownCombo(SheetColumn column, string[] lines)
    {
        var items = _sortedItems;
        if (items.Count == 0 || _body?.SelectedItem is not { } start)
            return;

        var startIndex = -1;
        for (var i = 0; i < items.Count; i++)
            if (Equals(items[i], start)) { startIndex = i; break; }
        if (startIndex < 0)
            return;

        using var gesture = PasteGesture(Math.Min(lines.Length, items.Count - startIndex));
        for (var i = 0; i < lines.Length && startIndex + i < items.Count; i++)
        {
            var row = items[startIndex + i];
            var value = lines[i].Trim();
            if (row is null || value.Length == 0 || !IsCellEnabled(column, row))
                continue;
            if (ResolveComboOption(row, column, value) is { } option)
                SetOptionPath(row, column.ComboSelectedPath!, option);
        }
    }

    // Find the single option on a row whose label matches the pasted value 1:1 (case-insensitive,
    // trimmed). Returns null when no option matches OR more than one does (ambiguous) — the caller leaves
    // the cell unchanged in either case, so a paste can never guess between equally-named options.
    private static object? ResolveComboOption(object row, SheetColumn column, string value)
    {
        if (ReadPath(row, column.ComboItemsPath!) is not IEnumerable options)
            return null;

        object? match = null;
        foreach (var option in options)
        {
            if (option is null)
                continue;
            var label = ReadPath(option, column.ComboLabelPath!) as string;
            if (label is null || !TextKey.Same(label.Trim(), value))
                continue;
            if (match is not null)
                return null; // ambiguous — two options share this label
            match = option;
        }
        return match;
    }

    // Assign a resolved option to the row's two-way selected-option property, walking any intermediate
    // path segments (e.g. "Days[2].SelectedGroup"). No-op if the path can't be resolved or written.
    private static void SetOptionPath(object row, string path, object option)
    {
        var segments = path.Split('.');
        object? current = row;
        for (var i = 0; i < segments.Length - 1 && current is not null; i++)
            current = ResolveSegment(current, segments[i]);
        if (current is null)
            return;

        var prop = current.GetType().GetProperty(segments[^1], BindingFlags.Public | BindingFlags.Instance);
        if (prop is { CanWrite: true } && prop.PropertyType.IsInstanceOfType(option))
            prop.SetValue(current, option);
    }

    // Split clipboard text into rows. Excel/Sheets copy a single column as CR/LF-separated lines (and a
    // trailing newline); a manually typed list is plain LF. We split on either and drop a single empty
    // trailing line, but keep interior blanks so a deliberately blank cell still clears its row.
    private static string[] SplitClipboardLines(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalized.EndsWith('\n'))
            normalized = normalized[..^1];
        return normalized.Split('\n');
    }

    // Resolve a value path like "FeeText" or "Days[2].Chip" against a row view model and assign a
    // string value to the final property. Walks intermediate property/indexer segments; a missing
    // segment or another target type is a no-op (paste tolerates rows that don't carry the field). A date
    // target (the birth date) takes dd.MM.yyyy — a blank clears it, text that is no date leaves it.
    private static void SetStringPath(object? row, string path, string value)
    {
        if (row is null)
            return;

        var segments = path.Split('.');
        object? current = row;
        for (var i = 0; i < segments.Length - 1 && current is not null; i++)
            current = ResolveSegment(current, segments[i]);

        if (current is null)
            return;

        var last = segments[^1];
        var prop = current.GetType().GetProperty(last, BindingFlags.Public | BindingFlags.Instance);
        if (prop is not { CanWrite: true })
            return;
        if (prop.PropertyType == typeof(string))
            prop.SetValue(current, value);
        else if (prop.PropertyType == typeof(DateTimeOffset?))
        {
            if (string.IsNullOrWhiteSpace(value))
                prop.SetValue(current, null);
            else if (ParsePastedDate(value) is { } date)
                prop.SetValue(current, date);
        }
    }

    private static readonly string[] PastedDateFormats = ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd"];

    // A calendar day as the date cells keep it: the wall-clock date at offset zero (DateTimeOffsetToDateTimeConverter).
    private static DateTimeOffset? ParsePastedDate(string text) =>
        DateTime.TryParseExact(text.Trim(), PastedDateFormats, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var date)
            ? new DateTimeOffset(date.Date, TimeSpan.Zero)
            : null;

    // Resolve one path segment: a plain property name, "Name[index]" for an indexed list access, or "Name[key]" for a
    // string indexer (e.g. "Fields[gender]", an additional participant field — whose key may be all digits).
    private static object? ResolveSegment(object target, string segment)
    {
        var bracket = segment.IndexOf('[');
        if (bracket < 0)
            return target.GetType().GetProperty(segment, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);

        var name = segment[..bracket];
        var inner = segment[(bracket + 1)..].TrimEnd(']');
        var owner = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);
        if (owner is IList items && int.TryParse(inner, out var index))
            return index >= 0 && index < items.Count ? items[index] : null;
        return owner?.GetType().GetProperty("Item", [typeof(string)])?.GetValue(owner, [inner]);
    }

    private TextBox? FocusedEditor() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as TextBox;
}

/// <summary>A focusable cell host so the table can select cells and start editing on keystrokes.</summary>
/// <remarks>
/// No template, on purpose: the cell paints its background, its gridline and the selection wash itself, and gets the focus
/// outline as a child only while it is the current cell. The templated cell it replaces (Panel › Border › Panel › wash
/// Border › ContentPresenter, plus an outline Border) put six more controls, a template and their styles into each of the
/// ~30 cells of a row, and a row is built anew whenever it scrolls into view — that was half the cost of a scroll step.
/// The look stays in Styles/SheetTable.axaml: <c>Background</c>, <c>BorderBrush</c> / <c>BorderThickness</c> (the gridline),
/// <c>Wash</c> (:selected / :range) and <c>OutlineBrush</c> (:focus / :editing).
/// </remarks>
internal sealed class SheetCell : Decorator
{
    public static readonly StyledProperty<IBrush?> BackgroundProperty = Border.BackgroundProperty.AddOwner<SheetCell>();
    public static readonly StyledProperty<IBrush?> BorderBrushProperty = Border.BorderBrushProperty.AddOwner<SheetCell>();
    public static readonly StyledProperty<Thickness> BorderThicknessProperty = Border.BorderThicknessProperty.AddOwner<SheetCell>();
    public static readonly StyledProperty<double> FontSizeProperty =
        Avalonia.Controls.Documents.TextElement.FontSizeProperty.AddOwner<SheetCell>();

    /// <summary>The translucent selection wash, painted over the background (tints included) and under the content.</summary>
    public static readonly StyledProperty<IBrush?> WashProperty =
        AvaloniaProperty.Register<SheetCell, IBrush?>(nameof(Wash));

    /// <summary>The current / editing cell's accent outline, laid over the content; null = none.</summary>
    public static readonly StyledProperty<IBrush?> OutlineBrushProperty =
        AvaloniaProperty.Register<SheetCell, IBrush?>(nameof(OutlineBrush));

    public SheetCell(SheetColumn column, int columnIndex)
    {
        Column = column;
        ColumnIndex = columnIndex;
        Focusable = true;
        // The transparent (not null) background that makes the whole cell area hit-testable comes from the base
        // SheetCell style, not from here: a local value would win over the tint bindings' absence and any style.
    }

    /// <summary>
    /// The cell's control, built by the table's cell factory. A cell of a row that is still a frame (see SheetRow) has
    /// none yet: reading this fills the row first. Code that must not build it reads <see cref="Decorator.Child"/>.
    /// </summary>
    public Control? Content
    {
        get
        {
            if (Child is null && Parent is SheetRow row)
                row.EnsureFilled();
            return Child;
        }
        set => Child = value;
    }

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public IBrush? BorderBrush
    {
        get => GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    public Thickness BorderThickness
    {
        get => GetValue(BorderThicknessProperty);
        set => SetValue(BorderThicknessProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    public IBrush? Wash
    {
        get => GetValue(WashProperty);
        set => SetValue(WashProperty, value);
    }

    public IBrush? OutlineBrush
    {
        get => GetValue(OutlineBrushProperty);
        set => SetValue(OutlineBrushProperty, value);
    }

    public SheetColumn Column { get; }

    /// <summary>This cell's leaf-column index across the whole row, for up/down navigation.</summary>
    public int ColumnIndex { get; }

    /// <summary>True while this cell lies inside the current multi-cell selection rectangle. Drives a
    /// translucent highlight via the <c>:range</c> pseudo-class; the anchor still shows the focus outline.</summary>
    public static readonly StyledProperty<bool> InRangeProperty =
        AvaloniaProperty.Register<SheetCell, bool>(nameof(InRange));

    public bool InRange
    {
        get => GetValue(InRangeProperty);
        set => SetValue(InRangeProperty, value);
    }

    static SheetCell()
    {
        AffectsRender<SheetCell>(BackgroundProperty, BorderBrushProperty, BorderThicknessProperty, WashProperty);
        AffectsMeasure<SheetCell>(BorderThicknessProperty);
        InRangeProperty.Changed.AddClassHandler<SheetCell>((cell, e) =>
            cell.PseudoClasses.Set(":range", e.NewValue is true));
        OutlineBrushProperty.Changed.AddClassHandler<SheetCell>((cell, e) => cell.ShowOutline(e.NewValue as IBrush));
    }

    // Background, then the wash inside the gridline, then the gridline — what the template's Border › wash Border drew.
    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (Background is { } background)
            context.FillRectangle(background, bounds);
        var line = BorderThickness;
        if (UseLayoutRounding && line != default)
            line = LayoutHelper.RoundLayoutThickness(line, LayoutHelper.GetLayoutScale(this));
        if (Wash is { } wash)
            context.FillRectangle(wash, bounds.Deflate(line));
        if (BorderBrush is not { } brush || line == default)
            return;
        if (line.Right > 0)
            context.FillRectangle(brush, new Rect(bounds.Width - line.Right, 0, line.Right, bounds.Height));
        if (line.Bottom > 0)
            context.FillRectangle(brush, new Rect(0, bounds.Height - line.Bottom, bounds.Width, line.Bottom));
        if (line.Left > 0)
            context.FillRectangle(brush, new Rect(0, 0, line.Left, bounds.Height));
        if (line.Top > 0)
            context.FillRectangle(brush, new Rect(0, 0, bounds.Width, line.Top));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _outline?.Measure(availableSize);
        return LayoutHelper.MeasureChild(Child, availableSize, Padding, BorderThickness);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _outline?.Arrange(new Rect(finalSize));
        return LayoutHelper.ArrangeChild(Child, finalSize, Padding, BorderThickness);
    }

    // The outline: one at a time in the whole table, so it is made when the cell becomes current and dropped after.
    // A fixed 1.5 px laid over the whole cell (gridline included): it never changes the cell's size — growing the
    // gridline instead made a row whose content fills it (a CheckBox, a Button.small) jump taller on every focus.
    private Border? _outline;

    private void ShowOutline(IBrush? brush)
    {
        if (brush is null)
        {
            if (_outline is null)
                return;
            VisualChildren.Remove(_outline);
            _outline = null;
        }
        else if (_outline is null)
        {
            _outline = new Border { BorderThickness = new Thickness(1.5), BorderBrush = brush, IsHitTestVisible = false, ZIndex = 1 };
            VisualChildren.Add(_outline);
        }
        else
        {
            _outline.BorderBrush = brush;
            return;
        }
        InvalidateMeasure();
    }

    /// <summary>
    /// Driven by the hosted <see cref="LazyEditCell"/> while it has a live editor. The built-in :focus
    /// pseudo-class is true only when the SheetCell ITSELF has focus, so it drops the instant the editor
    /// (or, for a combo, its popup) takes focus — which would lose the cell outline mid-edit. This
    /// explicit flag keeps the accent outline for the whole edit, popup included.
    /// </summary>
    public void SetEditing(bool editing) => PseudoClasses.Set(":editing", editing);

    private IDisposable? _selectedSub;

    // A tinted cell (payment/age/row highlight) paints its own Background over the ListBoxItem, so the
    // row-selection highlight is hidden under those columns. To keep selection visible everywhere, the
    // cell mirrors its containing row's selected state as a :selected pseudo-class and the SheetCell
    // template paints a translucent wash *above* the tint (see Styles/SheetTable.axaml). We track the
    // ListBoxItem via the visual tree once attached, since a virtualized cell has no owner at build time.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _owner = this.FindAncestorOfType<SheetTable>();
        var row = this.FindAncestorOfType<ListBoxItem>();
        if (row is not null)
        {
            _selectedSub = row.GetObservable(ListBoxItem.IsSelectedProperty)
                .Subscribe(new AnonymousObserver<bool>(sel => PseudoClasses.Set(":selected", sel)));
            // A body row (re)entering the viewport: take the range wash / anchor focus the table holds for it.
            _owner?.OnCellRealized(this);
        }
    }

    // A recycled row re-pointed at another item: its range state belongs to the new row.
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_selectedSub is not null)
            _owner?.OnCellRealized(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _selectedSub?.Dispose();
        _selectedSub = null;
        PseudoClasses.Set(":selected", false);
        // Recycled while holding the keyboard (the row scrolled out of view): let the table keep the keys.
        if (IsKeyboardFocusWithin)
            _owner?.OnCellFocusLost(this);
        base.OnDetachedFromVisualTree(e);
    }

    // The owning table, resolved on attach (a recycled cell has no ancestors by the time it is detached).
    private SheetTable? _owner;

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        // Focus cleared because the cell (or its row) is gone from the screen, not by a user action.
        if (!this.IsAttachedToVisualTree() || !IsEffectivelyVisible)
            _owner?.OnCellFocusLost(this);
    }
}

/// <summary>"Bulk edit the selected values" payload: the one column the selection spans and its rows, in view order.</summary>
public sealed class SheetBulkEditSelectionEventArgs(SheetColumn column, IReadOnlyList<object> rows) : EventArgs
{
    public SheetColumn Column { get; } = column;
    public IReadOnlyList<object> Rows { get; } = rows;
}

/// <summary>Delete-key request payload.</summary>
public sealed class SheetDeleteEventArgs(object row, bool skipConfirm) : EventArgs
{
    public object Row { get; } = row;
    public bool SkipConfirm { get; } = skipConfirm;
}
