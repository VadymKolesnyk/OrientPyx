using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Стартові внески» — the money side of a competition (competition-level, so there is no day picker).
/// It holds four sections: a per-group entry fee shared across days, a standalone raised (late) fee, a
/// chip-rental base price plus note-keyed price overrides, and a list of percentage discounts. Cells
/// auto-save in the background (debounced) like the other grid pages. These values feed the computed
/// «Стартовий внесок» column and the per-discount / raised-fee columns on the participants table.
///
/// Each of the four blocks has its own «?» help button (in addition to the page-level one) that opens
/// the shared screen-help modal with a block-specific key prefix via the base
/// <see cref="PageViewModelBase.ShowBlockHelpCommand"/>, so the detailed explanation of how that block
/// affects the participants table sits next to it.
/// </summary>
public sealed partial class EntryFeesViewModel : PageViewModelBase
{
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(600);

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;

    private readonly Dictionary<Guid, CancellationTokenSource> _groupFeeTimers = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _chipPriceTimers = new();
    private readonly Dictionary<Guid, CancellationTokenSource> _discountTimers = new();
    private CancellationTokenSource? _settingsTimer;
    private readonly PendingSaves _pendingSaves = new();

    // The current competition's metadata, kept so a settings save preserves the unrelated fields.
    private CompetitionInfo? _info;

    // Suppresses settings saves while LoadAsync seeds the scalar fields.
    private bool _loadingSettings;

    public EntryFeesViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IBusyService busy,
        IDialogService dialogs,
        ITableLayoutStore layoutStore,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        IUndoHistory undo)
        : base(localization)
    {
        // Undo covers the three tables (group fees, chip prices, discounts); the settings fields above them and the
        // payment-mode switch are a form, like «Інформація», and write outside every step.
        UseUndo(undo);
        LayoutStore = layoutStore;
        _editor = editor;
        _session = session;
        _busy = busy;
        _dialogs = dialogs;

        // Singleton VM: reload when the competition changes (the event can be raised on a pool thread).
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => LoadAsync().Forget());
        // Live data (another station's writes) — see ReloadAsync.
        ObserveData(bus, session, mode,
            DataArea.Fees, DataArea.Groups, DataArea.Competition);
    }

    /// <summary>Per-competition table-view store; persists this page's tables' column order/width/visibility.</summary>
    public ITableLayoutStore LayoutStore { get; }

    public override string NavKey => "Nav.EntryFees";
    public override string TitleKey => "Page.EntryFees.Title";
    public override string TextKey => "Page.EntryFees.Text";

    public ObservableCollection<GroupFeeRowViewModel> GroupFees { get; } = [];
    public ObservableCollection<ChipPriceOverrideRowViewModel> ChipPriceOverrides { get; } = [];
    public ObservableCollection<EntryFeeDiscountRowViewModel> Discounts { get; } = [];

    /// <summary>Rows selected in each grid; the Delete key acts on them.</summary>
    [ObservableProperty]
    private ChipPriceOverrideRowViewModel? _selectedChipPrice;

    [ObservableProperty]
    private EntryFeeDiscountRowViewModel? _selectedDiscount;

    // --- Standalone settings (saved into CompetitionInfo)

    /// <summary>Whether a raised (late) start-entry fee applies after the deadline.</summary>
    [ObservableProperty]
    private bool _raisedFeeEnabled;

    /// <summary>The raised fee amount, as editable text (blank = unset).</summary>
    [ObservableProperty]
    private string _raisedFeeAmountText = string.Empty;

    /// <summary>Base rental-chip price per day, as editable text (blank = unset).</summary>
    [ObservableProperty]
    private string _chipBasePriceText = string.Empty;

    /// <summary>
    /// Whether the entry fee is paid per day rather than once for the whole competition. Unlike the other
    /// settings on this page this one is NOT saved by the debounced settings write: flipping it migrates
    /// every participant's payment value, so it goes through <see cref="ApplyPaymentPerDayAsync"/> after a
    /// confirmation, and reverts silently if the user backs out.
    /// </summary>
    [ObservableProperty]
    private bool _paymentPerDay;

    // Suppresses the confirmation flow while LoadAsync (or a revert) seeds the toggle.
    private bool _applyingPaymentMode;

    /// <inheritdoc />
    protected override async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        // Pending saves finish first (LoadAsync cancels them, see PendingSaves); the three tables are then merged in
        // place (RowSync), so the selections survive and only the cells that changed repaint.
        await _pendingSaves.WaitAsync();
        await LoadCoreAsync(merge: true);
        if (SelectedChipPrice is { } price && !ChipPriceOverrides.Contains(price))
            SelectedChipPrice = null;
        if (SelectedDiscount is { } discount && !Discounts.Contains(discount))
            SelectedDiscount = null;
    }

    /// <inheritdoc />
    public override Task FlushPendingWritesAsync() => _pendingSaves.WaitAsync();

    /// <inheritdoc />
    public override void OnUndoApplied(BusinessLogic.Models.UndoRevertResult result)
    {
        if (result.RowIds is not { Count: > 0 } ids)
            return;
        if (ChipPriceOverrides.FirstOrDefault(r => ids.Contains(r.Id)) is { } price)
            SelectedChipPrice = price;
        if (Discounts.FirstOrDefault(r => ids.Contains(r.Id)) is { } discount)
            SelectedDiscount = discount;
    }

    /// <summary>Reloads everything for the current competition. Called when the page is shown.</summary>
    public async Task LoadAsync()
    {
        CancelAllTimers();
        await LoadCoreAsync(merge: false);
    }

    // Reads the competition and either rebuilds the tables (first open / session switch) or merges them in place.
    private async Task LoadCoreAsync(bool merge)
    {
        var hasEvent = _session.CurrentEvent is not null;
        var groups = hasEvent
            ? await _busy.RunAsync(() => _editor.GetGroupsAsync())
            : (IReadOnlyList<Group>)[];
        var chipPrices = hasEvent
            ? await _busy.RunAsync(() => _editor.GetChipPriceOverridesAsync())
            : (IReadOnlyList<ChipPriceOverride>)[];
        var discounts = hasEvent
            ? await _busy.RunAsync(() => _editor.GetEntryFeeDiscountsAsync())
            : (IReadOnlyList<EntryFeeDiscount>)[];
        _info = hasEvent ? await _busy.RunAsync(() => _editor.GetInfoAsync()) : null;

        // Seed the standalone settings without triggering a save.
        _loadingSettings = true;
        try
        {
            RaisedFeeEnabled = _info?.RaisedFeeEnabled ?? false;
            RaisedFeeAmountText = FormatDecimal(_info?.RaisedFeeAmount);
            ChipBasePriceText = FormatDecimal(_info?.ChipRentalPricePerDay);
            _applyingPaymentMode = true;
            PaymentPerDay = _info?.PaymentPerDay ?? false;
            _applyingPaymentMode = false;
        }
        finally
        {
            _loadingSettings = false;
        }

        if (!merge)
        {
            foreach (var existing in GroupFees)
                existing.PropertyChanged -= OnGroupFeeRowChanged;
            GroupFees.Clear();
            ChipPriceOverrides.Clear();
            Discounts.Clear();
        }

        RowSync.Sync(GroupFees, groups,
            itemKey: group => group.Id,
            rowKey: row => row.Id,
            create: group => new GroupFeeRowViewModel(group, Localization, RequestGroupFeeSave),
            update: (row, group) => row.Apply(group));

        RowSync.Sync(ChipPriceOverrides, chipPrices,
            itemKey: price => price.Id,
            rowKey: row => row.Id,
            create: price => new ChipPriceOverrideRowViewModel(price, Localization, RequestChipPriceSave),
            update: (row, price) => row.Apply(price));

        RowSync.Sync(Discounts, discounts,
            itemKey: discount => discount.Id,
            rowKey: row => row.Id,
            create: discount => new EntryFeeDiscountRowViewModel(discount, Localization, RequestDiscountSave),
            update: (row, discount) => row.Apply(discount));
    }

    // The group-fee table only edits an existing group's fee — rows aren't added/deleted here
    // (groups are managed on the Groups page). PropertyChanged is unused but kept for symmetry.
    private void OnGroupFeeRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
    }

    // --- Add commands


// --- Discount delete

// --- Chip-price delete
    [RelayCommand]
    private async Task AddChipPriceAsync()
    {
        if (_session.CurrentEvent is null)
            return;

        var step = CaptureUndoAction(Localization.Get("Undo.Label.AddRow"));
        var priceOverride = await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.AddChipPriceOverrideRowAsync()));
        var row = new ChipPriceOverrideRowViewModel(priceOverride, Localization, RequestChipPriceSave);
        ChipPriceOverrides.Add(row);
        ShowAddedRow(row);
    }

    [RelayCommand]
    private async Task AddDiscountAsync()
    {
        if (_session.CurrentEvent is null)
            return;

        var step = CaptureUndoAction(Localization.Get("Undo.Label.AddRow"));
        var discount = await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.AddEntryFeeDiscountRowAsync()));
        var row = new EntryFeeDiscountRowViewModel(discount, Localization, RequestDiscountSave);
        Discounts.Add(row);
        ShowAddedRow(row);
    }


    [RelayCommand]
    private Task DeleteChipPriceAsync(ChipPriceOverrideRowViewModel? row) => RemoveChipPriceAsync(row, skipConfirm: false);

    public Task DeleteChipPriceNoConfirmAsync(ChipPriceOverrideRowViewModel? row) => RemoveChipPriceAsync(row, skipConfirm: true);

    public Task DeleteSelectedChipPriceAsync(bool skipConfirm) => RemoveChipPriceAsync(SelectedChipPrice, skipConfirm);

    private async Task RemoveChipPriceAsync(ChipPriceOverrideRowViewModel? row, bool skipConfirm)
    {
        if (row is null)
            return;

        var confirmed = false;
        if (!skipConfirm)
        {
            confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                Localization,
                titleKey: "EntryFees.ChipPrice.Delete.ConfirmTitle",
                messageKey: "EntryFees.ChipPrice.Delete.ConfirmMessage"));
            if (!confirmed)
                return;
        }

        var step = CaptureUndoAction(string.Format(Localization.Get("Undo.Label.DeleteRow"), ChipPriceName(row)));

        if (_chipPriceTimers.TryGetValue(row.Id, out var cts))
        {
            cts.Cancel();
            _chipPriceTimers.Remove(row.Id);
        }

        if (ReferenceEquals(SelectedChipPrice, row))
            SelectedChipPrice = GridSelection.NeighbourAfterRemoval(ChipPriceOverrides, row);
        ChipPriceOverrides.Remove(row);

        var id = row.Id;
        _ = RunUndoAsync(step, () => _editor.DeleteChipPriceOverrideAsync(id));

        if (confirmed)
            RequestGridFocus();
    }


    [RelayCommand]
    private Task DeleteDiscountAsync(EntryFeeDiscountRowViewModel? row) => RemoveDiscountAsync(row, skipConfirm: false);

    public Task DeleteDiscountNoConfirmAsync(EntryFeeDiscountRowViewModel? row) => RemoveDiscountAsync(row, skipConfirm: true);

    public Task DeleteSelectedDiscountAsync(bool skipConfirm) => RemoveDiscountAsync(SelectedDiscount, skipConfirm);

    private async Task RemoveDiscountAsync(EntryFeeDiscountRowViewModel? row, bool skipConfirm)
    {
        if (row is null)
            return;

        // The FSOU-member discount is permanent (its delete button is hidden; the store also rejects
        // it). Ignore a keyboard Delete targeting it so it never disappears from the grid.
        if (row.IsFsouMemberDiscount)
            return;

        var confirmed = false;
        if (!skipConfirm)
        {
            confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                Localization,
                titleKey: "EntryFees.Discount.Delete.ConfirmTitle",
                messageKey: "EntryFees.Discount.Delete.ConfirmMessage"));
            if (!confirmed)
                return;
        }

        // One step: the store drops the participants' links to the discount together with it.
        var step = CaptureUndoAction(string.Format(Localization.Get("Undo.Label.DeleteRow"), DiscountName(row)));

        if (_discountTimers.TryGetValue(row.Id, out var cts))
        {
            cts.Cancel();
            _discountTimers.Remove(row.Id);
        }

        if (ReferenceEquals(SelectedDiscount, row))
            SelectedDiscount = GridSelection.NeighbourAfterRemoval(Discounts, row);
        Discounts.Remove(row);

        var id = row.Id;
        _ = RunUndoAsync(step, () => _editor.DeleteEntryFeeDiscountAsync(id));

        if (confirmed)
            RequestGridFocus();
    }

    // --- Standalone settings save

    partial void OnRaisedFeeEnabledChanged(bool value) => QueueSettingsSave();
    partial void OnRaisedFeeAmountTextChanged(string value) => QueueSettingsSave();
    partial void OnChipBasePriceTextChanged(string value) => QueueSettingsSave();

    // The payment-mode switch: confirm first (it rewrites every participant's payment), then apply. On
    // cancel the checkbox goes back to where it was without touching the database.
    partial void OnPaymentPerDayChanged(bool value)
    {
        if (_applyingPaymentMode || _loadingSettings || _session.CurrentEvent is null)
            return;
        _ = ApplyPaymentPerDayAsync(value);
    }

    private async Task ApplyPaymentPerDayAsync(bool value)
    {
        var affected = await _busy.RunAsync(() => _editor.CountParticipantsWithPaymentAsync());

        var dialog = new ConfirmDialogViewModel(
            Localization,
            "EntryFees.PaymentPerDay.Confirm.Title",
            value ? "EntryFees.PaymentPerDay.Confirm.On" : "EntryFees.PaymentPerDay.Confirm.Off",
            confirmKey: "EntryFees.PaymentPerDay.Confirm.Apply")
        {
            // Nothing is lost either way — the source column is kept — so this is not a red button.
            IsDestructive = false,
            MessageArgs = [affected]
        };

        if (!await _dialogs.ConfirmAsync(dialog))
        {
            // Put the checkbox back without re-entering this handler or writing anything.
            _applyingPaymentMode = true;
            PaymentPerDay = !value;
            _applyingPaymentMode = false;
            return;
        }

        await _busy.RunAsync(() => _editor.SetPaymentPerDayAsync(value));
        // Keep the cached metadata in step so a later settings save doesn't write a stale flag.
        if (_info is not null)
            _info.PaymentPerDay = value;

        // The participants page bakes the mode into its columns and rows, so nudge the session to make it
        // (and anything else listening) reload with the new mode in force.
        if (_session.CurrentEvent is { } current)
            _session.UpdateCurrentEvent(current);
    }

    private void QueueSettingsSave()
    {
        if (_loadingSettings || _session.CurrentEvent is null)
            return;

        _settingsTimer?.Cancel();
        var cts = new CancellationTokenSource();
        _settingsTimer = cts;
        _pendingSaves.Track(SaveSettingsDebouncedAsync(cts.Token));
    }

    private async Task SaveSettingsDebouncedAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounce, token);

            // Reuse the loaded metadata so unrelated fields are preserved; fall back to a fresh row.
            var info = _info ?? new CompetitionInfo();
            info.RaisedFeeEnabled = RaisedFeeEnabled;
            info.RaisedFeeAmount = ParseDecimalOrNull(RaisedFeeAmountText);
            info.ChipRentalPricePerDay = ParseDecimalOrNull(ChipBasePriceText);

            await Task.Run(() => _editor.SaveInfoAsync(info, token), token);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    // --- Per-row debounced saves

    // Each callback ignores a row a live refresh is applying (IsApplying): those values came from the store. The undo
    // step is captured here, at the change, and handed to the debounced write. The row's values are read when the
    // write fires (UI thread); the editor proxy offloads the SQLite work.
    private void RequestGroupFeeSave(GroupFeeRowViewModel row)
    {
        if (row.IsApplying)
            return;
        var step = CaptureUndo(UndoLabel("EntryFees.Col.Fee", row.Name));
        Debounce(_groupFeeTimers, row.Id,
            token => RunUndoAsync(step, () => _editor.UpdateGroupEntryFeeAsync(row.Id, row.Fee, token)));
    }

    private void RequestChipPriceSave(ChipPriceOverrideRowViewModel row, string columnKey)
    {
        if (row.IsApplying)
            return;
        var step = CaptureUndo(UndoLabel(columnKey, ChipPriceName(row)));
        Debounce(_chipPriceTimers, row.Id, token =>
        {
            var entity = row.ToEntity();
            return RunUndoAsync(step, () => _editor.UpdateChipPriceOverrideAsync(entity, token));
        });
    }

    private void RequestDiscountSave(EntryFeeDiscountRowViewModel row, string columnKey)
    {
        if (row.IsApplying)
            return;
        var step = CaptureUndo(UndoLabel(columnKey, DiscountName(row)));
        Debounce(_discountTimers, row.Id, token =>
        {
            var entity = row.ToEntity();
            return RunUndoAsync(step, () => _editor.UpdateEntryFeeDiscountAsync(entity, token));
        });
    }

    // Row names in undo labels (a blank cell falls back to the entity's name).
    private string ChipPriceName(ChipPriceOverrideRowViewModel row)
        => string.IsNullOrWhiteSpace(row.Note) ? Localization.Get("EntryFees.Col.Note") : row.Note.Trim();

    private string DiscountName(EntryFeeDiscountRowViewModel row)
        => string.IsNullOrWhiteSpace(row.Name) ? Localization.Get("Undo.Entity.EntryFeeDiscount") : row.Name.Trim();

    // Shared debounce: reset the row's timer and, after the delay, run the save (swallowing
    // cancellation/background errors), mirroring the other grid pages.
    private void Debounce(Dictionary<Guid, CancellationTokenSource> timers, Guid id, Func<CancellationToken, Task> save)
    {
        if (timers.TryGetValue(id, out var existing))
            existing.Cancel();

        var cts = new CancellationTokenSource();
        timers[id] = cts;
        _pendingSaves.Track(RunDebouncedAsync(save, cts.Token));
    }

    private static async Task RunDebouncedAsync(Func<CancellationToken, Task> save, CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounce, token);
            await save(token);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private void CancelAllTimers()
    {
        foreach (var cts in _groupFeeTimers.Values) cts.Cancel();
        foreach (var cts in _chipPriceTimers.Values) cts.Cancel();
        foreach (var cts in _discountTimers.Values) cts.Cancel();
        _groupFeeTimers.Clear();
        _chipPriceTimers.Clear();
        _discountTimers.Clear();
        _settingsTimer?.Cancel();
        _settingsTimer = null;
    }

    private static string FormatDecimal(decimal? value)
        => value?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;

    private static decimal? ParseDecimalOrNull(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var normalized = text.Trim().Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }
}
