using Avalonia.Threading;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>A formula variable shown in the insert palette: the token to insert + a localized description.</summary>
public sealed record PointsVariableItem(string Token, string Description);

/// <summary>A formula helper function shown in the reference list: its signature + a localized description.</summary>
public sealed record PointsFunctionItem(string Signature, string Description);

/// <summary>
/// The application-level points ("Очки") settings page: a master-detail editor for the rules that award
/// ranking points. The left list holds every rule; the right pane edits the selected one. A rule is
/// either a <b>placement table</b> (place→points grid) or a <b>formula</b> (expression over the allowed
/// variables, e.g. <c>100*(2-T_у/T_л)</c>). Rules live in the app database (shared across competitions),
/// so this page talks to <see cref="IAppStore"/> directly. Edits auto-save (debounced) per rule.
///
/// The page only defines the rule catalogue; linking a rule to days/groups for scoring comes later.
/// </summary>
public sealed partial class PointsViewModel : PageViewModelBase
{
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(600);

    private readonly IAppStore _appStore;
    private readonly ICompetitionEditorService _editor;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly IWorkspaceMode _mode;

    // Debounced save timers keyed by rule id (the detail editor and rename both route through here).
    private readonly Dictionary<Guid, CancellationTokenSource> _saveTimers = new();
    private readonly PendingSaves _pendingSaves = new();

    // Guards detail-editor change handlers while we load a freshly selected rule into the pane.
    private bool _loadingDetail;

    public PointsViewModel(
        ILocalizationService localization,
        IAppStore appStore,
        ICompetitionEditorService editor,
        IBusyService busy,
        IDialogService dialogs,
        ITableLayoutStore layoutStore,
        ISessionService session,
        IDataChangeBus bus,
        IWorkspaceMode mode)
        : base(localization)
    {
        LayoutStore = layoutStore;
        _appStore = appStore;
        _editor = editor;
        _busy = busy;
        _dialogs = dialogs;
        _mode = mode;
        // Live data: the host's app-data tables (DataArea.AppData is published with no competition key).
        ObserveData(bus, session, mode, DataArea.AppData);
        mode.Changed += (_, _) => Dispatcher.UIThread.Post(RaiseReadOnly);
        Localization.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ReadOnlyText));
        Variables = PointsFormula.Variables
            .Select(v => new PointsVariableItem(v.Token, Localization.Get(v.DescriptionKey)))
            .ToList();
        Functions = PointsFormula.Functions
            .Select(f => new PointsFunctionItem(f.Signature, Localization.Get(f.DescriptionKey)))
            .ToList();
    }

    /// <summary>
    /// True on a station: the rules are edited on the host — the results use the host's rules (through
    /// IResultsAppData), so this page only shows this machine's own copy. The editor is disabled, the add/delete
    /// actions are off and <see cref="ReadOnlyText"/> says so.
    /// </summary>
    public bool IsReadOnly => _mode.IsStation;

    /// <summary>The banner text shown while <see cref="IsReadOnly"/>.</summary>
    public string ReadOnlyText => Localization.Get("Banner.StationReadOnly");

    private void RaiseReadOnly()
    {
        OnPropertyChanged(nameof(IsReadOnly));
        OnPropertyChanged(nameof(ReadOnlyText));
    }

    /// <summary>Per-competition table-view store; persists this page's tables' column order/width/visibility.</summary>
    public ITableLayoutStore LayoutStore { get; }

    public override string NavKey => "Nav.Points";
    public override string TitleKey => "Page.Points.Title";
    public override string TextKey => "Page.Points.Text";

    public ObservableCollection<PointsRuleListItemViewModel> Rules { get; } = [];

    /// <summary>The rule currently being edited; selecting one loads it into the detail pane.</summary>
    [ObservableProperty]
    private PointsRuleListItemViewModel? _selectedRule;

    // ── Detail pane: shared

    /// <summary>Whether a rule is selected (the detail pane is shown).</summary>
    public bool HasSelection => SelectedRule is not null;

    /// <summary>True when the selected rule is a placement table.</summary>
    public bool IsTableEditor => SelectedRule?.Kind == PointsRuleKind.Table;

    /// <summary>True when the selected rule is a formula.</summary>
    public bool IsFormulaEditor => SelectedRule?.Kind == PointsRuleKind.Formula;

    /// <summary>The editable name of the selected rule (shown above the detail editor).</summary>
    [ObservableProperty]
    private string _editName = string.Empty;

    // ── Detail pane: table editor

    /// <summary>The place→points rows for a table rule (index 0 = 1st place).</summary>
    public ObservableCollection<PointsTableRowViewModel> TableRows { get; } = [];

    // ── Detail pane: formula editor

    /// <summary>The formula expression text for a formula rule.</summary>
    [ObservableProperty]
    private string _formulaText = string.Empty;

    /// <summary>Whether the current formula text parses (drives the validity badge).</summary>
    [ObservableProperty]
    private bool _formulaValid;

    /// <summary>The variables a formula may reference (for the insert palette), with localized descriptions.</summary>
    public IReadOnlyList<PointsVariableItem> Variables { get; }

    /// <summary>The helper functions a formula may call (reference list), with localized descriptions.</summary>
    public IReadOnlyList<PointsFunctionItem> Functions { get; }

    /// <summary>
    /// Where the formula caret currently sits, so a palette insert lands at the cursor. Bound to the
    /// editor's caret index by the View; defaults to the end.
    /// </summary>
    [ObservableProperty]
    private int _formulaCaret;

    /// <inheritdoc />
    /// <remarks>
    /// The rules live in this machine's app database. Locally that is the only copy; on a station the page shows
    /// the station's own rules while the results are computed from the host's (through IResultsAppData), hence
    /// read-only there (see <see cref="IsReadOnly"/>). LoadAsync keeps the selected rule by id already.
    /// </remarks>
    protected override async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        // The list is merged in place (RowSync), so the selected rule survives; its detail pane is then refreshed
        // in place too, since the selection setter does not re-run for the same item.
        await _pendingSaves.WaitAsync();
        await LoadCoreAsync(merge: true);
    }

    public async Task LoadAsync()
    {
        CancelAllTimers();
        await LoadCoreAsync(merge: false);
    }

    // Reads the rules and either rebuilds the list (first open) or merges it in place (a live refresh).
    private async Task LoadCoreAsync(bool merge)
    {
        var rules = await _busy.RunAsync(() => _appStore.GetPointsRulesAsync());

        var previous = SelectedRule;
        if (!merge)
            Rules.Clear();

        RowSync.Sync(Rules, rules,
            itemKey: rule => rule.Id,
            rowKey: item => item.Id,
            create: rule => new PointsRuleListItemViewModel(rule, Localization),
            update: (item, rule) => item.Apply(rule));

        // Restore the prior selection if it still exists, else select the first rule.
        var selected = previous is not null && Rules.Contains(previous) ? previous : Rules.FirstOrDefault();
        if (ReferenceEquals(selected, SelectedRule))
            await LoadDetailAsync(selected, merge: true);
        else
            SelectedRule = selected;
    }

    partial void OnSelectedRuleChanged(PointsRuleListItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(IsTableEditor));
        OnPropertyChanged(nameof(IsFormulaEditor));
        _ = LoadDetailAsync(value);
    }

    // merge: keep the table rows (matched by place) and change only what moved — a live refresh of the rule
    // being shown; otherwise the pane is rebuilt for a newly selected rule.
    private async Task LoadDetailAsync(PointsRuleListItemViewModel? item, bool merge = false)
    {
        if (!merge)
            TableRows.Clear();
        if (item is null)
        {
            _loadingDetail = true;
            EditName = string.Empty;
            FormulaText = string.Empty;
            FormulaValid = false;
            _loadingDetail = false;
            return;
        }

        // Re-read the full rule (the list item only carries name + kind).
        var rules = await _appStore.GetPointsRulesAsync();
        var rule = rules.FirstOrDefault(r => r.Id == item.Id);
        if (rule is null || !ReferenceEquals(SelectedRule, item))
            return;

        _loadingDetail = true;
        try
        {
            EditName = rule.Name;

            if (rule.Kind == PointsRuleKind.Table)
            {
                var values = PointsTable.Parse(rule.TableJson);
                RowSync.Sync(TableRows, values.Select((v, i) => (Place: i + 1, Points: v)).ToList(),
                    itemKey: v => v.Place,
                    rowKey: row => row.Place,
                    create: v => new PointsTableRowViewModel(v.Place, v.Points, OnTableEdited),
                    update: (row, v) => row.Apply(v.Points));
                FormulaText = string.Empty;
            }
            else
            {
                TableRows.Clear();
                FormulaText = rule.Formula ?? string.Empty;
                FormulaValid = PointsFormula.TryValidate(FormulaText, out _);
            }
        }
        finally
        {
            _loadingDetail = false;
        }
    }

    // ── Name / table / formula change handlers

    partial void OnEditNameChanged(string value)
    {
        if (_loadingDetail || SelectedRule is null)
            return;

        SelectedRule.Name = value;
        QueueSave();
    }

    private void OnTableEdited()
    {
        if (!_loadingDetail)
            QueueSave();
    }

    partial void OnFormulaTextChanged(string value)
    {
        FormulaValid = PointsFormula.TryValidate(value, out _);
        if (!_loadingDetail)
            QueueSave();
    }

    // ── Commands

    [RelayCommand]
    private Task AddTableRuleAsync() => IsReadOnly ? Task.CompletedTask : AddRuleAsync(PointsRuleKind.Table);

    [RelayCommand]
    private Task AddFormulaRuleAsync() => IsReadOnly ? Task.CompletedTask : AddRuleAsync(PointsRuleKind.Formula);

    private async Task AddRuleAsync(PointsRuleKind kind)
    {
        var rule = await _busy.RunAsync(() => _appStore.AddPointsRuleAsync(kind));
        var item = new PointsRuleListItemViewModel(rule, Localization);
        Rules.Add(item);
        SelectedRule = item;
    }

    /// <summary>Appends a place row to the table editor (next place number, 0 points).</summary>
    [RelayCommand]
    private void AddPlace()
    {
        if (IsReadOnly)
            return;
        if (!IsTableEditor)
            return;
        var row = new PointsTableRowViewModel(TableRows.Count + 1, 0m, OnTableEdited);
        TableRows.Add(row);
        QueueSave();
        ShowAddedRow(row);
    }

    /// <summary>Removes the last place row from the table editor.</summary>
    [RelayCommand]
    private void RemovePlace()
    {
        if (IsReadOnly)
            return;
        if (!IsTableEditor || TableRows.Count == 0)
            return;
        TableRows.RemoveAt(TableRows.Count - 1);
        QueueSave();
    }

    /// <summary>Inserts a variable token into the formula text at the caret.</summary>
    [RelayCommand]
    private void InsertVariable(string? token)
    {
        if (token is null || !IsFormulaEditor)
            return;

        var text = FormulaText ?? string.Empty;
        var caret = Math.Clamp(FormulaCaret, 0, text.Length);
        FormulaText = text[..caret] + token + text[caret..];
        FormulaCaret = caret + token.Length;
    }

    [RelayCommand]
    private async Task DeleteRuleAsync()
    {
        if (IsReadOnly)
            return;
        var item = SelectedRule;
        if (item is null)
            return;

        var confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
            Localization,
            titleKey: "Points.Delete.ConfirmTitle",
            messageKey: "Points.Delete.ConfirmMessage"));
        if (!confirmed)
            return;

        if (_saveTimers.TryGetValue(item.Id, out var cts))
        {
            cts.Cancel();
            _saveTimers.Remove(item.Id);
        }

        var neighbour = GridSelection.NeighbourAfterRemoval(Rules, item);
        Rules.Remove(item);
        SelectedRule = neighbour;

        var id = item.Id;
        _ = Task.Run(() => _appStore.DeletePointsRuleAsync(id));
    }

    // ── Debounced save

    private void QueueSave()
    {
        if (IsReadOnly)
            return;
        var item = SelectedRule;
        if (item is null)
            return;

        if (_saveTimers.TryGetValue(item.Id, out var existing))
            existing.Cancel();

        var cts = new CancellationTokenSource();
        _saveTimers[item.Id] = cts;
        _pendingSaves.Track(SaveDebouncedAsync(BuildEntity(item), cts.Token));
    }

    private PointsRule BuildEntity(PointsRuleListItemViewModel item) => new()
    {
        Id = item.Id,
        Name = (EditName ?? string.Empty).Trim(),
        Kind = item.Kind,
        TableJson = item.Kind == PointsRuleKind.Table
            ? PointsTable.Serialize(TableRows.Select(r => r.Points))
            : null,
        Formula = item.Kind == PointsRuleKind.Formula ? (FormulaText ?? string.Empty) : null,
    };

    private async Task SaveDebouncedAsync(PointsRule entity, CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounce, token);
            await Task.Run(async () =>
            {
                await _appStore.UpdatePointsRuleAsync(entity, token);
                // The open competition keeps a copy of the rules it uses (for instances that do not know their ids).
                await _editor.RefreshPointsRuleCopiesAsync(token);
            }, token);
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
        foreach (var cts in _saveTimers.Values)
            cts.Cancel();
        _saveTimers.Clear();
    }
}
