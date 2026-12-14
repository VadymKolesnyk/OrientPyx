using System.IO;
using OrientPyx.BusinessLogic.Services.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.Views.Pages;

public partial class ParticipantsView : UserControl
{
    private ParticipantsViewModel? _vm;

    public ParticipantsView()
    {
        InitializeComponent();
        SheetEditing.Bind(this, DayTable, RosterTable);
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) => Unsubscribe();

        // After navigation the new page isn't given keyboard focus — it sits on the sidebar button — so a
        // tunnel KeyDown on this control never sees Ctrl+F / Shift+F3 until the user clicks into the page.
        // Pull focus onto the page root on attach (the control is Focusable) so those shortcuts work the
        // moment the page opens. A subsequent click into the table just moves focus deeper, which is fine.
        AttachedToVisualTree += (_, _) =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Focus());
            // Apply a quick filter requested before the page was shown (dashboard drill-in first open).
            ApplyPendingQuickFilter();
            // And a row «Перейти» asked for (the day readiness check).
            ApplyPendingReveal();

            // Focus does not stay on the page: the busy overlay of the first load and every closed modal
            // drop it (the focused control leaves the tree and nothing takes its place), after which a key
            // routes from the window and never reaches this page's handler — so the shortcuts only worked
            // after a click into the table. Listen on the window as well, while this page is the one shown.
            _topLevel = TopLevel.GetTopLevel(this);
            _topLevel?.AddHandler(KeyDownEvent, OnTopLevelKeyDown, RoutingStrategies.Tunnel);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _topLevel?.RemoveHandler(KeyDownEvent, OnTopLevelKeyDown);
            _topLevel = null;
        };

        // Ctrl+F (focus search) and Shift+F3 (clear the last filter) work even when focus is on the page,
        // not yet inside the table. Tunnel so the page sees them before any child; the table also handles
        // both itself (for focus already inside it). FocusSearch is idempotent and ClearLastFilter is a
        // no-op when there's nothing to clear, so a double-route is harmless.
        AddHandler(KeyDownEvent, OnPageKeyDown, RoutingStrategies.Tunnel);

        // The header context menu offers "bulk edit this column" for every column that maps to a field,
        // and routes the pick here. Both tables share the same column model, so both are wired.
        // Both tables offer the column menu for every column that maps to a bulk-editable field. The
        // roster supports group/start/OOC too: they fan out to a participant's days (group resolved per
        // day by id), mirroring the roster's collapsed cells.
        DayTable.CanBulkEditColumn = c => BulkEditKeyFor(c) is not null;
        RosterTable.CanBulkEditColumn = c => BulkEditKeyFor(c) is not null;
        DayTable.BulkEditColumnRequested += OnBulkEditColumnRequested;
        RosterTable.BulkEditColumnRequested += OnBulkEditColumnRequested;
        // The cell menu's «Масово редагувати виділені» (Shift+F6): the same dialog over the selected cells only.
        DayTable.BulkEditSelectionRequested += OnBulkEditSelectionRequested;
        RosterTable.BulkEditSelectionRequested += OnBulkEditSelectionRequested;

        // «Мандатку пройдено»: the roster's row action (F8 / the cell menu) toggles the flag on the selected
        // rows. Only the roster — the flag is competition-level and the day grid doesn't show it.
        RosterTable.RowActionLabel = rows => _vm?.CheckedInActionLabel(rows);
        RosterTable.RowActionRequested += (_, rows) => _vm?.ToggleCheckedIn(rows);

        // Skip the per-row fee recompute while the «Стартовий внесок» column is hidden; flush it when the
        // column is shown again. The active table owns the fee:total column (same key on both).
        DayTable.ColumnVisibilityChanged += OnFeeColumnVisibilityChanged;
        RosterTable.ColumnVisibilityChanged += OnFeeColumnVisibilityChanged;
    }

    private const string FeeTotalKey = "fee:total";

    // The fee column is on whichever table is currently shown; default to visible when neither is up yet.
    private bool IsFeeColumnVisible()
        => ActiveTable is not { } table || table.IsColumnVisible(FeeTotalKey);

    private SheetTable? ActiveTable
        => _vm is null ? null : _vm.IsRosterMode ? RosterTable : DayTable;

    private void OnFeeColumnVisibilityChanged(object? sender, System.EventArgs e)
    {
        if (sender is SheetTable table && table.IsColumnVisible(FeeTotalKey))
            _vm?.OnFeeColumnShown();
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        Unsubscribe();
        _vm = DataContext as ParticipantsViewModel;
        if (_vm is null)
            return;

        _vm.RosterColumnsChanged += OnRosterColumnsChanged;
        _vm.FocusGridRequested += OnFocusGridRequested;
        _vm.QuickFilterRequested += OnQuickFilterRequested;
        _vm.RevealRequested += OnRevealRequested;
        _vm.IsFeeColumnVisible = IsFeeColumnVisible;

        // The VM may already hold a quick filter requested before this view got its DataContext (first
        // open via a dashboard drill-in). Apply it now; the attach handler / event covers the other orders.
        ApplyPendingQuickFilter();
        ApplyPendingReveal();
    }

    private void OnRevealRequested(object? sender, System.EventArgs e) => ApplyPendingReveal();

    // «Перейти» from the day readiness check: the participant's row on the day grid (the page forces day mode for it).
    private void ApplyPendingReveal()
    {
        if (_vm is not { } vm)
            return;
        if (!vm.IsDayMode)
        {
            vm.ConsumePendingReveal();
            return;
        }
        Controls.SheetReveal.Apply(vm, DayTable, id => vm.Participants.FirstOrDefault(r => r.Id == id));
    }

    // Stable column keys (DayColumnBuilder keys identity columns off their header key).
    private const string ChipColumnKey = "id:Participants.Col.Chip";
    private const string GroupColumnKey = "id:Participants.Col.Group";
    private const string ActualStartColumnKey = "id:Participants.Col.ActualStart";
    private const string FinishColumnKey = "id:Participants.Col.Finish";
    private const string StatusColumnKey = "id:Participants.Col.ResultStatus";

    // An "is empty" condition filter on a day-grid column (keyed off its header loc key).
    private void SetEmptyFilter(string columnKey, string headerKey) =>
        DayTable.SetColumnFilter(columnKey, new SheetFilter
        {
            ColumnKey = columnKey,
            Header = _vm!.Localization.Get(headerKey),
            Mode = SheetFilterMode.Condition,
            Condition = SheetFilterCondition.IsEmpty,
        });

    // The VM signals (re-navigation case) that a pending quick filter is ready; consume + apply it.
    private void OnQuickFilterRequested(object? sender, ParticipantQuickFilter filter)
        => ApplyPendingQuickFilter();

    // A dashboard drill-in ("учасники без чіпа / без групи") opens the page and asks for a pre-applied
    // day-grid filter. Consume the VM's pending filter and apply it to the day table once its bands/rows
    // are up (post to let the load settle). Called both on the VM event and when the page is shown
    // (attach) — whichever comes first consumes it; the other then no-ops (filter is None).
    private void ApplyPendingQuickFilter()
    {
        if (_vm is null)
            return;

        var filter = _vm.ConsumePendingQuickFilter();
        if (filter == ParticipantQuickFilter.None)
            return;

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            switch (filter)
            {
                case ParticipantQuickFilter.WithoutChip:
                    // Chip cell is empty for a chipless member → an IsEmpty condition matches exactly.
                    SetEmptyFilter(ChipColumnKey, "Participants.Col.Chip");
                    break;

                case ParticipantQuickFilter.OnCourse:
                    // Still on course: no actual (chip) start, no finish and no status — three IsEmpty
                    // filters AND together. The status column filters on its effective short code (blank
                    // for an un-computed status; see DayColumnBuilder), so IsEmpty catches it.
                    SetEmptyFilter(ActualStartColumnKey, "Participants.Col.ActualStart");
                    SetEmptyFilter(FinishColumnKey, "Participants.Col.Finish");
                    SetEmptyFilter(StatusColumnKey, "Participants.Col.ResultStatus");
                    break;

                case ParticipantQuickFilter.WithoutGroup:
                    // A groupless member shows «без групи» (the group column filters by its shown text), so keep
                    // exactly that value.
                    DayTable.SetColumnFilter(GroupColumnKey, new SheetFilter
                    {
                        ColumnKey = GroupColumnKey,
                        Header = _vm.Localization.Get("Participants.Col.Group"),
                        Mode = SheetFilterMode.Values,
                        AllowedValues = new System.Collections.Generic.HashSet<string>
                        {
                            _vm.Localization.Get("Participants.Group.Missing"),
                        },
                    });
                    break;
            }
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private TopLevel? _topLevel;

    // The window-level fallback for the page shortcuts: runs them when the key would otherwise miss the page
    // because focus is outside it (or nowhere). Skipped when focus is inside the page — the page's own tunnel
    // handler below gets the key — or when the user is in a modal, the busy overlay, the settings / network
    // overlays or a text field elsewhere in the window (the top-bar search, a dropdown filter).
    private void OnTopLevelKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Handled)
            return;
        if (e.Source is Avalonia.Visual source && (ReferenceEquals(source, this) || source.GetVisualAncestors().Contains(this)))
            return;
        if (e.Source is Avalonia.Controls.TextBox)
            return;
        if (_topLevel?.DataContext is ViewModels.MainWindowViewModel main
            && (main.Dialogs.IsOpen || main.Busy.IsBusy || main.IsSettingsOpen || main.IsNetworkOpen))
            return;

        OnPageKeyDown(sender, e);
    }

    private void OnFocusGridRequested(object? sender, System.EventArgs e)
        => Avalonia.Threading.Dispatcher.UIThread.Post(() => DayTable.Focus());

    // Page-level shortcuts that should fire even when focus is on the page chrome (not inside the table):
    //   • Ctrl+F        → focus the active table's search box.
    //   • Shift+F3      → clear the most recently added column filter.
    // Plus the grouped toolbar actions (the «Імпорт» / «Дії» dropdowns), so each menu item has a hotkey:
    //   • Ctrl+I        → import from UOF XML file       • Ctrl+Shift+I → import from CSV/Excel
    //   • Ctrl+E        → export the current view         • Ctrl+B       → assign start numbers
    //   • Ctrl+K        → assign rental chips             • Ctrl+G       → mark out-of-competition by age
    //   • Ctrl+Shift+K  → scan chips at the station
    //   • F6            → bulk-edit (matches the table's in-cell F6); routed here when focus is outside
    //                     the table so it opens the modal on all visible rows.
    // The table's own handler covers focus already inside it; this one covers focus elsewhere on the page.
    private void OnPageKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        var ctrl = PlatformKeys.HasCommand(e.KeyModifiers);
        var shift = e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift);

        if (e.Key == Avalonia.Input.Key.F && ctrl)
        {
            ActiveTable?.FocusSearch();
            e.Handled = true;
            return;
        }

        // The grouped action shortcuts. These run the same handlers/commands as the dropdown menu items,
        // so they fire regardless of which dropdown is open (or closed). Ctrl+Shift+I must be checked
        // before Ctrl+I so the CSV variant isn't shadowed.
        if (ctrl && e.Key == Avalonia.Input.Key.I)
        {
            if (shift) _ = ImportCsvAsync(); else _ = ImportXmlAsync();
            e.Handled = true;
            return;
        }
        // Ctrl+Shift+E = export the statement to Word (checked before Ctrl+E so it isn't shadowed).
        if (ctrl && shift && e.Key == Avalonia.Input.Key.E)
        {
            _ = OpenStatementAsync();
            e.Handled = true;
            return;
        }
        // Ctrl+Shift+P = quick print: print the statement straight to the configured A4 printer, no modal
        // (checked before Ctrl+P so it isn't shadowed).
        if (ctrl && shift && e.Key == Avalonia.Input.Key.P)
        {
            _ = PrintStatementDirectAsync();
            e.Handled = true;
            return;
        }
        // Ctrl+Shift+K = scan chips at the station (checked before Ctrl+K so it isn't shadowed).
        if (ctrl && shift && e.Key == Avalonia.Input.Key.K)
        {
            _ = ScanChipsAsync();
            e.Handled = true;
            return;
        }
        // Ctrl+P = print the statement on A4 (opens the same modal).
        if (ctrl && !shift && e.Key == Avalonia.Input.Key.P)
        {
            _ = OpenStatementAsync();
            e.Handled = true;
            return;
        }
        if (ctrl && !shift)
        {
            switch (e.Key)
            {
                case Avalonia.Input.Key.E: _ = ExportAsync(); e.Handled = true; return;
                case Avalonia.Input.Key.B: _ = AssignNumbersAsync(); e.Handled = true; return;
                case Avalonia.Input.Key.K: _ = AssignChipsAsync(); e.Handled = true; return;
                case Avalonia.Input.Key.G: _ = MarkAgeViolatorsAsync(); e.Handled = true; return;
                case Avalonia.Input.Key.W:
                    if (_vm?.CanEditStartOrder == true)
                        _ = _vm.QuickWithdrawalCommand.ExecuteAsync(null);
                    e.Handled = true;
                    return;
            }
        }

        // F6 = bulk-edit. The table handles its own in-cell F6 (bulk-edit the focused column); here we
        // cover focus outside the table, opening the modal on whichever field the user last focused.
        if (e.Key == Avalonia.Input.Key.F6
            && (e.KeyModifiers & ~Avalonia.Input.KeyModifiers.Shift) == Avalonia.Input.KeyModifiers.None
            && !shift
            && ActiveTable is { } bulkTable
            && !IsFocusInside(bulkTable))
        {
            _ = BulkEditAsync();
            e.Handled = true;
            return;
        }

        // Shift+F3 clears the last-added filter. Only act when focus is *outside* the table — when focus
        // is inside it the table's own handler runs and does the smarter focused-column case. Match the
        // in-table chord exactly: F3 + Shift only.
        if (e.Key == Avalonia.Input.Key.F3
            && (e.KeyModifiers & ~Avalonia.Input.KeyModifiers.Shift) == Avalonia.Input.KeyModifiers.None
            && shift
            && ActiveTable is { } table
            && !IsFocusInside(table))
        {
            table.ClearLastFilter();
            e.Handled = true;
        }
    }

    // True when the keyboard-focused element lives inside the given table (so the table's own key handler
    // will run for it, and the page-level fallback should stay out of the way).
    private static bool IsFocusInside(SheetTable table)
    {
        var focused = TopLevel.GetTopLevel(table)?.FocusManager?.GetFocusedElement() as Avalonia.Visual;
        while (focused is not null)
        {
            if (ReferenceEquals(focused, table))
                return true;
            focused = focused.GetVisualParent();
        }
        return false;
    }

    // A Button hosted inside a Button.Flyout doesn't dismiss the flyout when clicked (unlike a real
    // MenuItem). So every menu-item handler below closes the containing flyout first: we walk up from the
    // clicked control to its hosting PopupRoot and close whichever Popup opened it. Without this the «Імпорт»
    // / «Дії» dropdowns stay open after a pick.
    private static void CloseContainingFlyout(object? sender)
    {
        if (sender is not Avalonia.Visual visual)
            return;

        // The flyout content lives in a PopupRoot whose hosting control is the Popup; closing it dismisses
        // the flyout. GetTopLevel on anything inside the popup returns that PopupRoot.
        if (TopLevel.GetTopLevel(visual) is Avalonia.Controls.Primitives.PopupRoot { Parent: Avalonia.Controls.Primitives.Popup popup })
            popup.IsOpen = false;
    }

    // File picking is a view concern (it needs the window's StorageProvider). We read the chosen
    // file's bytes and decode them honouring the encoding declared in the XML prolog (UOF files are
    // windows-1251), then hand the text to the VM, which owns the import flow. Mirrors GroupsView.
    private void OnImportClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = ImportXmlAsync();
    }

    private async System.Threading.Tasks.Task ImportXmlAsync()
    {
        if (_vm is null || !await _vm.EnsureDayEditableForActionAsync())
            return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _vm.Localization.Get("ParticipantsImport.PickerTitle"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("UOF XML")
                {
                    Patterns = ["*.xml"],
                    MimeTypes = ["application/xml", "text/xml"]
                }
            ]
        });

        if (files.Count == 0)
            return;

        string xml;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            // Decode by the declared encoding (windows-1251 for these files), not a fixed UTF-8 reader.
            xml = XmlEncodingReader.DecodeXml(memory.ToArray());
        }
        catch
        {
            // Couldn't read the file (permissions, removed, etc.) — let the VM report via the modal.
            xml = string.Empty;
        }

        await _vm.ImportFromXmlAsync(xml);
    }

    // CSV / Excel import: pick the file (needs the window's StorageProvider), read its bytes, then route
    // by extension — an .xlsx workbook goes through the VM's xlsx entry point, anything else is decoded
    // as CSV text. Both share the same column-mapping modal + import. Mirrors OnImportClick.
    private void OnImportCsvClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = ImportCsvAsync();
    }

    private async System.Threading.Tasks.Task ImportCsvAsync()
    {
        if (_vm is null || !await _vm.EnsureDayEditableForActionAsync())
            return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _vm.Localization.Get("ParticipantsImport.PickerCsvTitle"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("CSV / Excel")
                {
                    Patterns = ["*.csv", "*.txt", "*.xlsx"],
                    MimeTypes =
                    [
                        "text/csv", "text/plain",
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
                    ]
                }
            ]
        });

        if (files.Count == 0)
            return;

        // An .xlsx is a binary workbook; everything else is treated as CSV text.
        var isXlsx = files[0].Name.EndsWith(".xlsx", System.StringComparison.OrdinalIgnoreCase);

        byte[] bytes;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            bytes = memory.ToArray();
        }
        catch
        {
            // Couldn't read the file (permissions, removed, etc.) — let the VM report via the modal.
            bytes = [];
        }

        if (isXlsx)
            await _vm.ImportFromXlsxAsync(bytes);
        else
            await _vm.ImportFromCsvAsync(CsvEncodingReader.Decode(bytes));
    }

    // Export the active table's current view. The visible columns + displayed rows live in the
    // SheetTable, so we capture them here (the VM never references the table directly) and hand the
    // snapshot to the VM's export flow, which shows the format modal and serialises the bytes. When the
    // user confirmed, we run the save dialog (it needs the window's StorageProvider) and write the file.
    private void OnExportTableClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = ExportAsync();
    }

    // Export the participant statement («відомість») to Word: open the configurable preview modal off the
    // active table's current view (visible rows + applied filters). The VM/flow owns the rest.
    private void OnExportStatementClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = OpenStatementAsync();
    }

    // Print the statement on A4: same modal, from which the user prints.
    private void OnPrintStatementClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = OpenStatementAsync();
    }

    // Quick print: print the statement straight to the configured A4 printer, no preview/settings modal.
    private void OnPrintStatementDirectClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = PrintStatementDirectAsync();
    }

    private async System.Threading.Tasks.Task OpenStatementAsync()
    {
        if (_vm is null)
            return;
        var table = _vm.IsRosterMode ? RosterTable : DayTable;
        if (await _vm.ResolveActionRowsAsync(table) is { } rows)
            await _vm.OpenStatementAsync(table, rows);
    }

    // Quick print (Ctrl+Shift+P + «Швидкий друк відомості» menu item): print the statement straight to the
    // configured A4 printer with no preview/settings modal.
    private async System.Threading.Tasks.Task PrintStatementDirectAsync()
    {
        if (_vm is null)
            return;
        var table = _vm.IsRosterMode ? RosterTable : DayTable;
        if (await _vm.ResolveActionRowsAsync(table) is { } rows)
            await _vm.PrintStatementDirectAsync(table, rows);
    }

    private async System.Threading.Tasks.Task ExportAsync()
    {
        if (_vm is null)
            return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        var table = _vm.IsRosterMode ? RosterTable : DayTable;
        if (await _vm.ResolveActionRowsAsync(table) is not { } rows)
            return;
        var view = table.ExportView(rows);

        var result = await _vm.ExportAsync(view);
        if (result is null)
            return; // nothing to export or cancelled

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = _vm.Localization.Get("Participants.Export"),
            SuggestedFileName = result.SuggestedFileName,
            DefaultExtension = result.Extension,
            FileTypeChoices =
            [
                new FilePickerFileType(result.Extension.ToUpperInvariant())
                {
                    Patterns = [$"*.{result.Extension}"],
                    MimeTypes = [result.MimeType]
                }
            ]
        });

        if (file is null)
            return; // save cancelled

        // The saver handles a locked target (the workbook open in Excel) by writing "name (2).ext"
        // beside it and telling the user, instead of failing silently.
        await _vm.FileSaver.SaveAsync(file, result.Bytes);
    }

    // Bulk-assign start numbers. The on-screen (filtered + sorted) row order lives in the SheetTable,
    // so we read the active table's VisibleItems here — the VM never references the table directly —
    // and hand that ordered list to the command, which prompts for the start number and applies them.
    private void OnAssignNumbersClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = AssignNumbersAsync();
    }

    private async System.Threading.Tasks.Task AssignNumbersAsync()
    {
        if (_vm is null)
            return;

        var table = _vm.IsRosterMode ? RosterTable : DayTable;
        if (await _vm.ResolveActionRowsAsync(table) is { } rows)
            await _vm.AssignNumbersCommand.ExecuteAsync(rows);
    }

    // Bulk-assign rental chips. Same shape as OnAssignNumbersClick: read the active table's on-screen
    // (filtered + sorted) rows and hand them to the command, which prompts for the note filter.
    private void OnAssignChipsClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = AssignChipsAsync();
    }

    // Scan chips at the station onto the shown rows (the dialog reads the table's on-screen order itself and
    // opens the statement on the same table afterwards).
    private void OnScanChipsClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = ScanChipsAsync();
    }

    private async System.Threading.Tasks.Task ScanChipsAsync()
    {
        if (_vm is null)
            return;

        var table = _vm.IsRosterMode ? RosterTable : DayTable;
        if (await _vm.ResolveActionRowsAsync(table) is { } rows)
            await _vm.ScanChipsAsync(table, rows);
    }

    private async System.Threading.Tasks.Task AssignChipsAsync()
    {
        if (_vm is null)
            return;

        var table = _vm.IsRosterMode ? RosterTable : DayTable;
        if (await _vm.ResolveActionRowsAsync(table) is { } rows)
            await _vm.AssignChipsCommand.ExecuteAsync(rows);
    }

    // Mark every shown participant who breaches their group's age window "поза конкурсом". Same shape as
    // OnAssignChipsClick: read the active table's on-screen (filtered + sorted) rows and hand them to the
    // command, which confirms before applying.
    private void OnMarkAgeViolatorsClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = MarkAgeViolatorsAsync();
    }

    private async System.Threading.Tasks.Task MarkAgeViolatorsAsync()
    {
        if (_vm is null)
            return;

        var table = _vm.IsRosterMode ? RosterTable : DayTable;
        if (await _vm.ResolveActionRowsAsync(table) is { } rows)
            await _vm.MarkAgeViolatorsOutOfCompetitionCommand.ExecuteAsync(rows);
    }

    // Manually re-order the start sequence within a group. Works off the day currently in view (resolved
    // by the VM), not the visible rows, so it just runs the command.
    private void OnEditStartOrderClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = _vm?.EditStartOrderCommand.ExecuteAsync(null);
    }

    // Quick withdrawal ("Швидке зняття"): type a number, set a status. Works off the day currently in view
    // (resolved by the VM), not the visible rows, so it just runs the command.
    private void OnQuickWithdrawalClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = _vm?.QuickWithdrawalCommand.ExecuteAsync(null);
    }

    // Bulk-edit one field across the shown rows. Same shape as OnAssignNumbersClick: read the active
    // table's on-screen (filtered + sorted) rows and hand them to the command, which prompts for the
    // field + value and applies it to each. The dialog opens preselected on the column the user was last
    // focused in, when that column is bulk-editable (otherwise on the first field).
    // Copies the participants of one day onto another; the dialog picks both days, so nothing from the
    // table is needed here.
    private void OnCopyParticipantsClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = _vm?.CopyParticipantsCommand.ExecuteAsync(null);
    }

    private void OnBulkEditClick(object? sender, RoutedEventArgs e)
    {
        CloseContainingFlyout(sender);
        _ = BulkEditAsync();
    }

    private async System.Threading.Tasks.Task BulkEditAsync()
    {
        if (_vm is null)
            return;

        var table = _vm.IsRosterMode ? RosterTable : DayTable;
        var preselect = BulkEditKeyFor(table.FocusedColumn);
        if (await _vm.ResolveActionRowsAsync(table) is { } rows)
            await _vm.BulkEditCommand.ExecuteAsync(new BulkEditRequest(rows, preselect));
    }

    // A "bulk edit this column" header-menu pick: open the dialog preselected on that column. (The menu
    // item only shows for columns BulkEditKeyFor accepts, so the key here is always non-null.)
    private async void OnBulkEditColumnRequested(object? sender, SheetColumn column)
    {
        if (_vm is null)
            return;

        var table = _vm.IsRosterMode ? RosterTable : DayTable;
        if (await _vm.ResolveActionRowsAsync(table) is { } rows)
            await _vm.BulkEditCommand.ExecuteAsync(new BulkEditRequest(rows, BulkEditKeyFor(column)));
    }

    // «Масово редагувати виділені»: several cells of one column are selected — the dialog edits that
    // column's field on the selected rows only. A roster day column (group / start / status … of one day)
    // changes that day's cells only, never the participant's other days; its label names the day.
    private async void OnBulkEditSelectionRequested(object? sender, SheetBulkEditSelectionEventArgs e)
    {
        if (_vm is null || BulkEditKeyFor(e.Column) is not { } key)
            return;

        var dayIndex = sender == RosterTable && IsRosterDayColumn(e.Column) ? e.Column.DayIndex : (int?)null;
        await _vm.BulkEditCommand.ExecuteAsync(new BulkEditRequest(e.Rows, key)
        {
            SelectionOnly = true,
            RosterDayIndex = dayIndex,
            FieldLabel = dayIndex is null ? null : e.Column.PickerLabel,
        });
    }

    // A roster leaf bound to one day's cell (Days[i]) rather than to the participant or to all days.
    private static bool IsRosterDayColumn(SheetColumn column) => column.Kind is
        SheetCellKind.Group or SheetCellKind.DayPayment or SheetCellKind.StartTime
        or SheetCellKind.OutOfCompetition or SheetCellKind.Bonus or SheetCellKind.Status
        or SheetCellKind.DayRaisedFee;

    // Maps a sheet column to the bulk-edit field key it edits, or null when the column can't be
    // bulk-edited (the unique number/chip columns, name, the computed result/fee columns, actions).
    // The mapping is by the column's kind + bound property so it works for both the day grid and the
    // roster (they share kinds and identity paths); per-day cells in the roster (group/start/status/
    // bonus…) map to the same field, which the page fans out over the member days. The custom-built
    // columns (additional fields, discount flags) map by their stable column key.
    private static string? BulkEditKeyFor(SheetColumn? column)
    {
        if (column is null)
            return null;

        switch (column.Kind)
        {
            case SheetCellKind.BirthDate:
                return "BirthDate";
            // The status override: the day grid's row combo, a roster day leaf or the merged block cell.
            case SheetCellKind.RowStatus:
            case SheetCellKind.Status:
            case SheetCellKind.CollapsedStatus:
                return "ResultStatus";
            case SheetCellKind.RowBonus:
            case SheetCellKind.Bonus:
                return "Bonus";
            // The merged (collapsed) «Бонус» block is a read-only result text bound to CollapsedBonus.
            case SheetCellKind.CollapsedResultText:
                return column.IdentityPath == nameof(ParticipantRosterRowViewModel.CollapsedBonus) ? "Bonus" : null;
            // Custom-built cells: an additional field column ("field.<key>", the bulk-edit key itself) or
            // a discount checkbox column ("fee:discount:<id>" → "Discount:<id>").
            case SheetCellKind.Custom:
                if (column.Key.StartsWith(BusinessLogic.Models.CustomField.ColumnPrefix, StringComparison.Ordinal))
                    return column.Key;
                if (column.Key.StartsWith(DiscountColumnKeyPrefix, StringComparison.Ordinal))
                    return ParticipantsViewModel.DiscountFieldKeyPrefix + column.Key[DiscountColumnKeyPrefix.Length..];
                return null;
            case SheetCellKind.RowGroup:
            case SheetCellKind.Group:
            case SheetCellKind.CollapsedGroup:
                return "Group";
            case SheetCellKind.RowRegion:
                return "Region";
            case SheetCellKind.RowClub:
                return "Club";
            case SheetCellKind.RowDussh:
                return "Dussh";
            case SheetCellKind.RowRank:
                return "Rank";
            // «Оплата» in either mode: the competition-level column, and (per-day mode) a day leaf or the
            // merged block cell — bulk edit resolves where the value actually goes from the page's mode.
            case SheetCellKind.PaymentText:
            case SheetCellKind.DayPayment:
            case SheetCellKind.CollapsedPayment:
                return "Payment";
            case SheetCellKind.StartTimeText:
            case SheetCellKind.StartTime:
            case SheetCellKind.CollapsedStartTime:
                return "StartTime";
            // The raised-fee flag in either mode: the competition-level column, and (per-day mode) a day
            // leaf or the merged block cell — the page resolves where the value goes from its mode.
            case SheetCellKind.RaisedFeeFlag:
            case SheetCellKind.DayRaisedFee:
            case SheetCellKind.CollapsedRaisedFee:
                return "PaysRaisedFee";
            case SheetCellKind.OutOfCompetition:
            case SheetCellKind.CollapsedOutOfCompetition:
                return "OutOfCompetition";
            case SheetCellKind.IdentityText:
                // Plain text identity columns map by their bound property; name is excluded (no field).
                return column.IdentityPath switch
                {
                    nameof(ParticipantDayRowViewModel.Coach) => "Coach",
                    nameof(ParticipantDayRowViewModel.Representative) => "Representative",
                    nameof(ParticipantDayRowViewModel.FsouCode) => "FsouCode",
                    nameof(ParticipantDayRowViewModel.Note) => "Note",
                    nameof(ParticipantDayRowViewModel.Team) => "Team",
                    _ => null,
                };
            case SheetCellKind.IdentityBool:
                return column.IdentityPath switch
                {
                    nameof(ParticipantDayRowViewModel.IsFsouMember) => "IsFsouMember",
                    nameof(ParticipantDayRowViewModel.OutOfCompetition) => "OutOfCompetition",
                    _ => null,
                };
            // Number, ChipText/Chip/CollapsedChip, read-only result texts, fee total, actions: not bulk-editable.
            default:
                return null;
        }
    }

    // The stable key prefix EntryFeeColumns gives a discount checkbox column ("fee:discount:<id>").
    private const string DiscountColumnKeyPrefix = "fee:discount:";

    // A collapse/expand toggle (or day-set change) asks the roster table to rebuild its columns.
    private void OnRosterColumnsChanged(object? sender, System.EventArgs e) => RosterTable.Rebuild();

    // The day table raises this on a keyboard Delete (Ctrl+Delete ⇒ skip the prompt).
    private void OnDayDeleteRequested(object? sender, SheetDeleteEventArgs e)
    {
        if (_vm is null || e.Row is not ParticipantDayRowViewModel row)
            return;
        if (e.SkipConfirm)
            _ = _vm.DeleteParticipantNoConfirmAsync(row);
        else
            _ = _vm.DeleteParticipantCommand.ExecuteAsync(row);
    }

    // The roster table raises this on a keyboard Delete (Ctrl+Delete ⇒ skip the prompt).
    private void OnRosterDeleteRequested(object? sender, SheetDeleteEventArgs e)
    {
        if (_vm is null || e.Row is not ParticipantRosterRowViewModel row)
            return;
        if (e.SkipConfirm)
            _ = _vm.DeleteRosterParticipantNoConfirmAsync(row);
        else
            _ = _vm.DeleteRosterParticipantCommand.ExecuteAsync(row);
    }

    private void Unsubscribe()
    {
        if (_vm is not null)
        {
            _vm.RosterColumnsChanged -= OnRosterColumnsChanged;
            _vm.FocusGridRequested -= OnFocusGridRequested;
            _vm.QuickFilterRequested -= OnQuickFilterRequested;
            _vm.RevealRequested -= OnRevealRequested;
            _vm.IsFeeColumnVisible = null;
        }
        _vm = null;
    }

    // The table refused to enter edit because its day is closed. Explain why and how to reopen it —
    // otherwise the click just does nothing and reads as the app being broken.
    private void OnLockedEditAttempted(object? sender, Controls.SheetLockedEditEventArgs e)
    {
        if (DataContext is OrientPyx.Presentation.ViewModels.Pages.PageViewModelBase vm)
            _ = vm.ExplainDayLockAsync(e.DayNumber, e.Merged);
    }
}
