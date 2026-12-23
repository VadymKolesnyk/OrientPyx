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
/// Spreadsheet-like club database for the CURRENT competition (clubs are competition-level, so there
/// is no day picker). Each row is a club name plus a read-only count of participants in it. Mirrors
/// <see cref="RegionsViewModel"/>.
/// </summary>
public sealed partial class ClubsViewModel : PageViewModelBase
{
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(600);

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly Dictionary<Guid, CancellationTokenSource> _saveTimers = new();
    private readonly PendingSaves _pendingSaves = new();

    public ClubsViewModel(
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

        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => LoadAsync().Forget());
        // Live data: the list and the per-row participant counts.
        ObserveData(bus, session, mode, DataArea.Clubs, DataArea.Participants);
    }

    /// <summary>Per-competition table-view store; persists this page's table column order/width/visibility.</summary>
    public ITableLayoutStore LayoutStore { get; }

    public override string NavKey => "Nav.Clubs";
    public override string TitleKey => "Page.Clubs.Title";
    public override string TextKey => "Page.Clubs.Text";

    public ObservableCollection<ClubRowViewModel> Clubs { get; } = [];

    /// <summary>The row selected in the grid; the Delete key acts on it.</summary>
    [ObservableProperty]
    private ClubRowViewModel? _selectedClub;

    /// <summary>Reloads the clubs for the current competition. Called when the page is shown.</summary>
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
        if (SelectedClub is { } selected && !Clubs.Contains(selected))
            SelectedClub = null;
    }

    /// <inheritdoc />
    public override Task FlushPendingWritesAsync() => _pendingSaves.WaitAsync();

    /// <inheritdoc />
    public override void OnUndoApplied(BusinessLogic.Models.UndoRevertResult result)
    {
        if (result.RowIds is { Count: > 0 } ids && Clubs.FirstOrDefault(r => ids.Contains(r.Id)) is { } row)
            SelectedClub = row;
    }

    // Reads the rows and either rebuilds the collection (first open / session switch) or merges them in place.
    private async Task LoadCoreAsync(bool merge)
    {
        var hasEvent = _session.CurrentEvent is not null;
        var clubs = hasEvent
            ? await _busy.RunAsync(() => _editor.GetClubsAsync())
            : (IReadOnlyList<Club>)[];
        var counts = hasEvent
            ? await _busy.RunAsync(() => _editor.GetClubParticipantCountsAsync())
            : (IReadOnlyDictionary<Guid, int>)new Dictionary<Guid, int>();

        if (!merge)
            Clubs.Clear();

        int CountOf(Club item) => counts.TryGetValue(item.Id, out var c) ? c : 0;
        RowSync.Sync(Clubs, clubs,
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

    private ClubRowViewModel CreateRow(Club club) => new(club, Localization, RequestRowSave);

    [RelayCommand]
    private async Task AddClubAsync()
    {
        if (_session.CurrentEvent is null)
            return;

        var step = CaptureUndoAction(Localization.Get("Undo.Label.AddRow"));
        var club = await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.AddClubRowAsync()));
        var row = CreateRow(club);
        Clubs.Add(row);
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

    [RelayCommand]
    private Task DeleteClubAsync(ClubRowViewModel? row) => RemoveClubAsync(row, skipConfirm: false);

    public Task DeleteClubNoConfirmAsync(ClubRowViewModel? row) => RemoveClubAsync(row, skipConfirm: true);

    /// <summary>Deletes the currently selected club (Delete key); confirms unless skipConfirm.</summary>
    public Task DeleteSelectedClubAsync(bool skipConfirm) => RemoveClubAsync(SelectedClub, skipConfirm);

    private async Task RemoveClubAsync(ClubRowViewModel? row, bool skipConfirm)
    {
        if (row is null)
            return;

        var confirmed = false;
        if (!skipConfirm)
        {
            confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                Localization,
                titleKey: "Clubs.Delete.ConfirmTitle",
                messageKey: "Clubs.Delete.ConfirmMessage"));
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

        if (ReferenceEquals(SelectedClub, row))
            SelectedClub = GridSelection.NeighbourAfterRemoval(Clubs, row);
        Clubs.Remove(row);

        var id = row.Id;
        _ = RunUndoAsync(step, () => _editor.DeleteClubAsync(id));

        if (confirmed)
            RequestGridFocus();
    }

    // --- Debounced save

    // The undo step is captured here, at the change (the write is debounced); a refresh applying stored values has none.
    private void RequestRowSave(ClubRowViewModel row)
    {
        if (row.IsApplying)
            return;
        var step = CaptureUndo(UndoLabel("Clubs.Col.Name", RowName(row)));

        if (_saveTimers.TryGetValue(row.Id, out var existing))
            existing.Cancel();

        var cts = new CancellationTokenSource();
        _saveTimers[row.Id] = cts;
        _pendingSaves.Track(SaveRowDebouncedAsync(row, step, cts.Token));
    }

    private async Task SaveRowDebouncedAsync(ClubRowViewModel row, UndoEntry? step, CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounce, token);
            var entity = row.ToEntity();
            await RunUndoAsync(step, () => _editor.UpdateClubAsync(entity, token));
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    // The row's name in an undo label: its name, else the entity's for a blank one.
    private string RowName(ClubRowViewModel row)
        => string.IsNullOrWhiteSpace(row.Name) ? Localization.Get("Undo.Entity.Club") : row.Name.Trim();

    private void CancelAllTimers()
    {
        foreach (var cts in _saveTimers.Values)
            cts.Cancel();
        _saveTimers.Clear();
    }
}
