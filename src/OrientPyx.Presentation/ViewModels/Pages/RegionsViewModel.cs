using System.Collections.ObjectModel;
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
/// Spreadsheet-like region database for the CURRENT competition (regions are competition-level, so
/// there is no day picker). Each row is a region name plus a read-only count of participants from it.
/// Cells auto-save in the background (debounced per row) like the other grid pages. Mirrors
/// <see cref="ChipsViewModel"/> minus the auto-read / bulk / clear machinery.
/// </summary>
public sealed partial class RegionsViewModel : PageViewModelBase
{
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(600);

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly Dictionary<Guid, CancellationTokenSource> _saveTimers = new();
    private readonly PendingSaves _pendingSaves = new();

    public RegionsViewModel(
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
        UseUndo(undo);
        LayoutStore = layoutStore;
        _editor = editor;
        _session = session;
        _busy = busy;
        _dialogs = dialogs;

        // Singleton VM: reload when the competition changes (the event can be raised on a pool thread).
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => LoadAsync().Forget());
        // Live data: the list and the per-row participant counts.
        ObserveData(bus, session, mode, DataArea.Regions, DataArea.Participants);
    }

    /// <summary>Per-competition table-view store; persists this page's table column order/width/visibility.</summary>
    public ITableLayoutStore LayoutStore { get; }

    public override string NavKey => "Nav.Regions";
    public override string TitleKey => "Page.Regions.Title";
    public override string TextKey => "Page.Regions.Text";

    public ObservableCollection<RegionRowViewModel> Regions { get; } = [];

    /// <summary>The row selected in the grid; the Delete key acts on it.</summary>
    [ObservableProperty]
    private RegionRowViewModel? _selectedRegion;

    /// <summary>Reloads the regions for the current competition. Called when the page is shown.</summary>
    public async Task LoadAsync()
    {
        CancelAllTimers();
        await LoadCoreAsync(merge: false);
    }

    /// <inheritdoc />
    /// <remarks>Lets the pending row saves finish first (LoadAsync cancels them, see <see cref="PendingSaves"/>), then merges
    /// the fresh rows into the existing ones (<see cref="RowSync"/>) so the selected row and the scroll position survive.</remarks>
    protected override async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        await _pendingSaves.WaitAsync();
        await LoadCoreAsync(merge: true);
        if (SelectedRegion is { } selected && !Regions.Contains(selected))
            SelectedRegion = null;
    }

    /// <inheritdoc />
    public override Task FlushPendingWritesAsync() => _pendingSaves.WaitAsync();

    /// <inheritdoc />
    public override void OnUndoApplied(BusinessLogic.Models.UndoRevertResult result)
    {
        if (result.RowIds is { Count: > 0 } ids && Regions.FirstOrDefault(r => ids.Contains(r.Id)) is { } row)
            SelectedRegion = row;
    }

    // Reads the rows and either rebuilds the collection (first open / session switch) or merges them in place.
    private async Task LoadCoreAsync(bool merge)
    {
        var hasEvent = _session.CurrentEvent is not null;
        var regions = hasEvent
            ? await _busy.RunAsync(() => _editor.GetRegionsAsync())
            : (IReadOnlyList<Region>)[];
        var counts = hasEvent
            ? await _busy.RunAsync(() => _editor.GetRegionParticipantCountsAsync())
            : (IReadOnlyDictionary<Guid, int>)new Dictionary<Guid, int>();

        if (!merge)
            Regions.Clear();

        int CountOf(Region item) => counts.TryGetValue(item.Id, out var c) ? c : 0;
        RowSync.Sync(Regions, regions,
            itemKey: item => item.Id,
            rowKey: row => row.Id,
            create: item =>
            {
                var row = CreateRow(item);
                row.ParticipantCount = CountOf(item);
                return row;
            },
            update: (row, item) => row.Apply(item, CountOf(item)));
    }

    private RegionRowViewModel CreateRow(Region region) =>
        new(region, Localization, RequestRowSave);

    [RelayCommand]
    private async Task AddRegionAsync()
    {
        if (_session.CurrentEvent is null)
            return;

        // Persist immediately so the new row carries its real id for later debounced updates.
        var step = CaptureUndoAction(Localization.Get("Undo.Label.AddRow"));
        var region = await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.AddRegionRowAsync()));
        var row = CreateRow(region);
        Regions.Add(row);
        ShowAddedRow(row);
    }


    /// <summary>«Імпорт з IOF XML»: the new clubs and regions of an IOF OrganisationList (preview first, one undo step).</summary>
    public async Task ImportOrganisationsAsync(string xml)
    {
        if (_session.CurrentEvent is null)
            return;
        if (await IofListImport.OrganisationsAsync(xml, Localization, _editor, _dialogs, _busy,
                write => RunUndoAsync(CaptureUndoAction(Localization.Get("IofLists.Organisations.Title")), write)))
            await LoadAsync();
    }

    // The grid's delete button binds to this command. A plain click confirms first; Ctrl+Click and
    // the Delete key route through the no-confirm / selected variants below.
    [RelayCommand]
    private Task DeleteRegionAsync(RegionRowViewModel? row) => RemoveRegionAsync(row, skipConfirm: false);

    public Task DeleteRegionNoConfirmAsync(RegionRowViewModel? row) => RemoveRegionAsync(row, skipConfirm: true);

    /// <summary>Deletes the currently selected region (Delete key); confirms unless skipConfirm.</summary>
    public Task DeleteSelectedRegionAsync(bool skipConfirm) => RemoveRegionAsync(SelectedRegion, skipConfirm);

    private async Task RemoveRegionAsync(RegionRowViewModel? row, bool skipConfirm)
    {
        if (row is null)
            return;

        var confirmed = false;
        if (!skipConfirm)
        {
            confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                Localization,
                titleKey: "Regions.Delete.ConfirmTitle",
                messageKey: "Regions.Delete.ConfirmMessage"));
            if (!confirmed)
                return;
        }

        // One step: the editor clears the reference from every participant and deletes the row in the same call.
        var step = CaptureUndoAction(string.Format(Localization.Get("Undo.Label.DeleteRow"), RowName(row)));

        if (_saveTimers.TryGetValue(row.Id, out var cts))
        {
            cts.Cancel();
            _saveTimers.Remove(row.Id);
        }

        // Remove from the grid immediately and run the SQLite delete in the background — the user never
        // waits on the DB for a delete. The service clears this region from any participant using it.
        if (ReferenceEquals(SelectedRegion, row))
            SelectedRegion = GridSelection.NeighbourAfterRemoval(Regions, row);
        Regions.Remove(row);

        var id = row.Id;
        _ = RunUndoAsync(step, () => _editor.DeleteRegionAsync(id));

        if (confirmed)
            RequestGridFocus();
    }

    // --- Debounced save

    // The undo step is captured here, at the change (the write is debounced); a refresh applying stored values has none.
    private void RequestRowSave(RegionRowViewModel row)
    {
        if (row.IsApplying)
            return;
        var step = CaptureUndo(UndoLabel("Regions.Col.Name", RowName(row)));

        if (_saveTimers.TryGetValue(row.Id, out var existing))
            existing.Cancel();

        var cts = new CancellationTokenSource();
        _saveTimers[row.Id] = cts;
        _pendingSaves.Track(SaveRowDebouncedAsync(row, step, cts.Token));
    }

    private async Task SaveRowDebouncedAsync(RegionRowViewModel row, UndoEntry? step, CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounce, token);
            var entity = row.ToEntity();
            await RunUndoAsync(step, () => _editor.UpdateRegionAsync(entity, token));
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    // The row's name in an undo label: its name, else the entity's for a blank one.
    private string RowName(RegionRowViewModel row)
        => string.IsNullOrWhiteSpace(row.Name) ? Localization.Get("Undo.Entity.Region") : row.Name.Trim();

    private void CancelAllTimers()
    {
        foreach (var cts in _saveTimers.Values)
            cts.Cancel();
        _saveTimers.Clear();
    }
}
