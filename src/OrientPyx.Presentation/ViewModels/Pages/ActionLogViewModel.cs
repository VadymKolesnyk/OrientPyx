using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Довідка → Журнал дій»: every change made to the competition's data, newest first — who (which computer), when,
/// what (added / changed / deleted), in which table, on which row, and the values before and after
/// (<see cref="ICompetitionEditorService.GetActionLogAsync"/>, the competition folder's <c>action-log.jsonl</c>).
/// Read-only. Loaded on every open and by «Оновити»; other stations' writes reload it while shown.
/// </summary>
public sealed partial class ActionLogViewModel : PageViewModelBase
{
    /// <summary>Writes read from the end of the log.</summary>
    private const int MaxEntries = 5000;

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IBusyService _busy;
    private readonly IWorkspaceMode _mode;
    private IReadOnlyList<ActionLogItem> _items = [];

    public ActionLogViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IBusyService busy,
        ITableLayoutStore layoutStore,
        IDataChangeBus bus,
        IWorkspaceMode mode)
        : base(localization)
    {
        _editor = editor;
        _session = session;
        _busy = busy;
        _mode = mode;
        LayoutStore = layoutStore;

        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsActive)
                LoadAsync().Forget();
        });
        ObserveData(bus, session, mode, Enum.GetValues<DataArea>().Where(a => a != DataArea.AppData).ToArray());
        localization.PropertyChanged += (_, _) => Rebuild();
    }

    public override string NavKey => "Nav.ActionLog";
    public override string TitleKey => "Page.ActionLog.Title";
    public override string TextKey => "Page.ActionLog.Text";

    // Lucide "history".
    public override string IconData =>
        "M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8 M3 3v5h5 M12 7v5l4 2";

    /// <summary>Persists the table's column layout. Bound by the view.</summary>
    public ITableLayoutStore LayoutStore { get; }

    public ObservableCollection<ActionLogRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    private ActionLogRowViewModel? _selectedRow;

    /// <summary>«Записів: N» or «Журнал порожній».</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    /// <inheritdoc />
    protected override Task ReloadAsync(CancellationToken cancellationToken = default) => LoadAsync();

    public async Task LoadAsync()
    {
        _items = await _busy.RunAsync(() => _editor.GetActionLogAsync(MaxEntries));
        Rebuild();
    }

    private void Rebuild()
    {
        SelectedRow = null;
        Rows.Clear();
        foreach (var item in _items)
            Rows.Add(new ActionLogRowViewModel(item, this));
        Summary = _items.Count == 0
            ? Localization.Get("ActionLog.Empty")
            : string.Format(CultureInfo.CurrentCulture, Localization.Get("ActionLog.Summary"), _items.Count);
    }

    internal string OriginText(string origin) =>
        string.Equals(origin, _mode.SelfOrigin, StringComparison.Ordinal) || origin == BusinessLogic.Services.Network.WorkspaceMode.LocalOrigin
            ? Localization.Get("ActionLog.Origin.Self")
            : origin;

    internal string KindText(ActionLogChangeKind kind) => Localization.Get($"ActionLog.Kind.{kind}");

    // A known entity / field gets its own text; an unknown one (a new column) shows its code name.
    internal string EntityText(string entity) => Localized($"ActionLog.Entity.{entity}", entity);

    internal string FieldText(string field) => Localized($"ActionLog.Field.{field}", field);

    internal string ValueText(string? value) => value switch
    {
        null or "" => "—",
        "true" => Localization.Get("ActionLog.Yes"),
        "false" => Localization.Get("ActionLog.No"),
        _ => value,
    };

    private string Localized(string key, string fallback)
    {
        var text = Localization.Get(key);
        return text == key ? fallback : text;
    }
}

/// <summary>One row change on «Журнал дій». Read-only; the page rebuilds the rows on a language switch.</summary>
public sealed class ActionLogRowViewModel
{
    public ActionLogRowViewModel(ActionLogItem item, ActionLogViewModel page)
    {
        Item = item;
        Time = item.At.LocalDateTime.ToString("dd.MM HH:mm:ss", CultureInfo.CurrentCulture);
        TimeSort = item.Sequence;
        Origin = page.OriginText(item.Origin);
        Kind = page.KindText(item.Kind);
        Table = page.EntityText(item.Entity);
        Subject = item.Subject;
        Day = item.DayNumber?.ToString(CultureInfo.CurrentCulture) ?? string.Empty;

        var parts = item.Kind switch
        {
            ActionLogChangeKind.Modified => item.Fields.Select(f =>
                $"{page.FieldText(f.Name)}: {page.ValueText(f.Before)} → {page.ValueText(f.After)}"),
            ActionLogChangeKind.Deleted => item.Fields.Select(f => $"{page.FieldText(f.Name)}: {page.ValueText(f.Before)}"),
            ActionLogChangeKind.Added => item.Fields.Select(f => $"{page.FieldText(f.Name)}: {page.ValueText(f.After)}"),
            _ => [],
        };
        var details = string.Join("; ", parts);
        if (item.OmittedInWrite > 0)
        {
            var more = string.Format(CultureInfo.CurrentCulture, page.Localization.Get("ActionLog.Omitted"), item.OmittedInWrite);
            details = details.Length == 0 ? more : details + "  " + more;
        }
        Details = details;
        DetailsTip = details.Replace("; ", Environment.NewLine, StringComparison.Ordinal);
    }

    public ActionLogItem Item { get; }

    public string Time { get; }

    /// <summary>The order of the writes (newest = largest), for sorting by time.</summary>
    public long TimeSort { get; }

    public string Origin { get; }

    public string Kind { get; }

    public string Table { get; }

    public string Subject { get; }

    public string Day { get; }

    public string Details { get; }

    public string DetailsTip { get; }
}
