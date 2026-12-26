using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using NameKey = OrientPyx.Plugins.Sdk.Toolkit.TextKey;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// The IOF XML 3.0 export page in three modes, one singleton with the mode (<see cref="Kind"/>) set by the open command:
/// «Результати → Результати й спліти (IOF XML)» writes the <c>ResultList</c> (results with splits; relay legs optionally as
/// persons for RouteGadget), «Старт → Стартовий протокол (IOF XML)» the <c>StartList</c>, «Учасники → Експорт → Заявки (IOF XML)» the <c>EntryList</c> — of one day, or of several days
/// in one file (Event/Race + <c>raceNumber</c>) — for WinSplits Online, Livelox, RouteGadget and ranking systems. Each
/// mode has its own title, text and help. Picking a day switches the session's day (like «Спліти (HTML)»). The options are
/// kept per competition (<see cref="IofExportSettings"/>, shared by the modes but «Кілька днів»); the group choice is not.
/// </summary>
public sealed partial class IofExportViewModel : PageViewModelBase
{
    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IIofExportService _iof;
    private readonly IBusyService _busy;
    private readonly IDayLockService _dayLock;
    private readonly IDisciplineStrategyProvider _strategies;

    // Guards the property handlers while a load rebuilds the lists.
    private bool _loading;

    // The groups the user unticked, by name — kept across reloads and day changes, so a new group starts ticked.
    private readonly HashSet<string> _unticked = new(NameKey.Comparer);

    public IofExportViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IIofExportService iof,
        IBusyService busy,
        IDayLockService dayLock,
        IExportFileSaver fileSaver,
        IToastService toasts,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        IDisciplineStrategyProvider strategies)
        : base(localization)
    {
        _strategies = strategies;
        _editor = editor;
        _session = session;
        _iof = iof;
        _busy = busy;
        _dayLock = dayLock;
        FileSaver = fileSaver;
        Toasts = toasts;

        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => LoadAsync().Forget());
        // Live data (another station's writes): the days, the groups of a day, the competition name.
        ObserveData(bus, session, mode,
            DataArea.Days, DataArea.Groups, DataArea.GroupDaySettings, DataArea.Competition,
            DataArea.CustomFields);
    }

    /// <summary>Writes the file the user picked (handles a locked target). Used by the view.</summary>
    public IExportFileSaver FileSaver { get; }

    /// <summary>The «збережено» toast. Used by the view.</summary>
    public IToastService Toasts { get; }

    // Each mode is a page of its own to the user: its own title, text and «?» (the start mode's «?» is a block help in the
    // view with the same prefix, so the help-key tests see it).
    public override string NavKey => ByKind("Nav.IofExport", "Nav.IofStartList", "Nav.IofEntryList");
    public override string TitleKey => ByKind("Page.IofExport.Title", "Page.IofStartList.Title", "Page.IofEntryList.Title");
    public override string TextKey => ByKind("Page.IofExport.Text", "Page.IofStartList.Text", "Page.IofEntryList.Text");
    public override string HelpKeyPrefix => ByKind("Help.IofExport", "Help.IofStartList", "Help.IofEntryList");

    private string ByKind(string results, string startList, string entryList) => Kind switch
    {
        IofListKind.ResultList => results,
        IofListKind.EntryList => entryList,
        _ => startList
    };

    // Lucide "file-code".
    public override string IconData =>
        "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6 M10 13l-2 2 2 2 M14 17l2-2-2-2";

    // ── The mode (set by the open command)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsResults), nameof(IsStartList), nameof(IsEntryList), nameof(Title), nameof(Text), nameof(NavLabel),
        nameof(ShowRelayLegsOption))]
    private IofListKind _kind = IofListKind.ResultList;

    public bool IsResults => Kind == IofListKind.ResultList;

    public bool IsStartList => Kind == IofListKind.StartList;

    public bool IsEntryList => Kind == IofListKind.EntryList;

    // The saved options; the ones of the mode not on screen are written back as they were.
    private IofExportSettings _saved = new();

    // The mode's own options at once: until the load ends the page would show — and save — the other mode's.
    partial void OnKindChanged(IofListKind value)
    {
        _loading = true;
        try
        {
            ApplyModeOptions();
        }
        finally
        {
            _loading = false;
        }
    }

    private void ApplyModeOptions()
    {
        IncludeExtensions = _saved.Extensions;
        MultiDay = (IsEntryList ? _saved.EntryMultiDay : _saved.MultiDay) && HasSeveralDays;
    }

    // ── Days

    public ObservableCollection<DayOption> DayOptions { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    /// <summary>The «Дні» card: only a competition of several days can put several in one file.</summary>
    public bool HasSeveralDays => DayOptions.Count > 1;

    /// <summary>The day picker in the heading — one day per file.</summary>
    public bool ShowDaySelector => HasSeveralDays && !MultiDay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SingleDay), nameof(ShowDaySelector), nameof(CanGenerate))]
    private bool _multiDay;

    public bool SingleDay
    {
        get => !MultiDay;
        set { if (value) MultiDay = false; }
    }

    /// <summary>The days ticked for a file of several days.</summary>
    public ObservableCollection<IofDayToggle> DayToggles { get; } = [];

    // ── Groups

    public ObservableCollection<GroupToggle> Groups { get; } = [];

    // ── Options

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OrganisationClub))]
    private bool _organisationRegion;

    public bool OrganisationClub
    {
        get => !OrganisationRegion;
        set { if (value) OrganisationRegion = false; }
    }

    [ObservableProperty]
    private bool _includeBirthDates = true;

    /// <summary>«Додаткові дані учасників»: what IOF has no element for (<see cref="IofExtensions"/>) — one
    /// setting of every IOF file, the auto-export's and the API's too.</summary>
    [ObservableProperty]
    private bool _includeExtensions = true;

    /// <summary>What of the additional data the file has: a tick each; the result's own only in results.</summary>
    public ObservableCollection<IofFieldToggle> ExtensionFields { get; } = [];

    // The unticked ones, those not on screen (another mode's, another day's plugin columns) too.
    private readonly HashSet<string> _hiddenFields = new(StringComparer.Ordinal);

    // The competition's additional fields, read with the options.
    private IReadOnlyList<CustomField> _customFields = [];

    /// <summary>Results: every relay leg as a person of a class «група — етап N» (RouteGadget reads only persons).</summary>
    [ObservableProperty]
    private bool _relayLegsAsPersons;

    /// <summary>A relay group is among the exported days' groups.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRelayLegsOption))]
    private bool _hasRelayGroups;

    /// <summary>«Етапи естафети — окремими учасниками» only in results with a relay group.</summary>
    public bool ShowRelayLegsOption => IsResults && HasRelayGroups;

    /// <summary>A group and a day (one, or at least one ticked) are chosen.</summary>
    public bool CanGenerate =>
        Groups.Any(g => g.IsSelected)
        && (MultiDay ? DayToggles.Any(d => d.IsSelected) : SelectedDay?.Day is not null);

    protected override Task ReloadAsync(CancellationToken cancellationToken = default) => LoadAsync();

    public async Task LoadAsync()
    {
        if (_session.CurrentEvent is null)
            return;
        await _saving;
        var (days, settings, customFields) = await _busy.RunAsync(async () =>
        {
            var d = await _editor.GetDaysAsync();
            var s = await _editor.GetIofExportSettingsAsync();
            return (d, s, await _editor.GetCustomFieldsAsync());
        });
        _customFields = customFields;

        _loading = true;
        try
        {
            DayOptions.Clear();
            foreach (var day in days.OrderBy(d => d.Number))
                DayOptions.Add(new DayOption(day, Localization));
            var current = _session.CurrentDay?.Number;
            SelectedDay = DayOptions.FirstOrDefault(o => o.Number == current) ?? DayOptions.FirstOrDefault();

            settings ??= new IofExportSettings();
            _saved = settings;
            _hiddenFields.Clear();
            _hiddenFields.UnionWith(settings.HiddenFields ?? []);
            OrganisationRegion = settings.Organisation == IofOrganisationSource.Region;
            IncludeBirthDates = settings.IncludeBirthDates;
            RelayLegsAsPersons = settings.RelayLegsAsPersons;
            ApplyModeOptions();

            foreach (var toggle in DayToggles)
                toggle.PropertyChanged -= OnDayToggleChanged;
            DayToggles.Clear();
            var ticked = settings.DayIds.Count > 0 ? settings.DayIds.ToHashSet() : null;
            foreach (var day in days.OrderBy(d => d.Number))
            {
                var toggle = new IofDayToggle(day, $"{Localization.Get("Header.Day")} {day.Number}")
                {
                    IsSelected = ticked is null || ticked.Contains(day.Id)
                };
                toggle.PropertyChanged += OnDayToggleChanged;
                DayToggles.Add(toggle);
            }
        }
        finally
        {
            _loading = false;
        }
        OnPropertyChanged(nameof(HasSeveralDays));
        OnPropertyChanged(nameof(ShowDaySelector));
        await LoadGroupsAsync();
    }

    // The groups of the exported days (a file of several days: every group of the ticked days, by name), each ticked
    // unless the user unticked it before.
    private async Task LoadGroupsAsync()
    {
        var dayIds = ExportedDays().Select(d => d.Id).ToList();
        var rows = await _busy.RunAsync(async () =>
        {
            var all = new List<GroupDayRow>();
            foreach (var dayId in dayIds)
                all.AddRange(await _editor.GetGroupsForDayAsync(dayId));
            return all;
        });
        HasRelayGroups = rows.Any(r =>
            _strategies.For(r.DisciplineOverride ?? r.DayDefaultDiscipline).Competitors == CompetitorModel.TeamWithLegs);

        foreach (var group in Groups)
            group.PropertyChanged -= OnGroupToggleChanged;
        Groups.Clear();
        foreach (var name in rows.Select(r => r.Name.Trim()).Where(n => n.Length > 0).Distinct(NameKey.Comparer))
        {
            var toggle = new GroupToggle(name) { IsSelected = !_unticked.Contains(name) };
            toggle.PropertyChanged += OnGroupToggleChanged;
            Groups.Add(toggle);
        }
        LoadExtensionFields(rows.Select(r => r.DisciplineOverride ?? r.DayDefaultDiscipline).Distinct());
        OnPropertyChanged(nameof(CanGenerate));
    }

    // The choices of the mode: the participant's data, the additional fields, and in results the result's own data with the
    // columns of the plugins the days' groups run.
    private void LoadExtensionFields(IEnumerable<DisciplineId> disciplines)
    {
        var fields = IofExtensions.PersonChoices.Select(id => (Id: id, Label: Localization.Get("IofExport.Field." + id))).ToList();
        fields.AddRange(_customFields
            .Where(f => !f.IsSystem && f.Key != CustomField.StatementPrintedKey)
            .OrderBy(f => f.Order)
            .Select(f => (IofExtensions.FieldChoice(f.Key), f.Label)));
        if (IsResults)
        {
            fields.AddRange(IofExtensions.ResultChoices.Select(id => (id, Localization.Get("IofExport.Field." + id))));
            fields.AddRange(ExtraResultColumn.ForDay(_strategies, disciplines, [])
                .Where(c => c.Plugin is not null)
                .Select(c => (IofExtensions.ColumnChoice(c.Key), Localization.Get(c.LabelKey))));
        }

        foreach (var toggle in ExtensionFields)
            toggle.PropertyChanged -= OnExtensionFieldChanged;
        ExtensionFields.Clear();
        foreach (var (id, label) in fields)
        {
            var toggle = new IofFieldToggle(id, label) { IsSelected = !_hiddenFields.Contains(id) };
            toggle.PropertyChanged += OnExtensionFieldChanged;
            ExtensionFields.Add(toggle);
        }
    }

    private void OnExtensionFieldChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not IofFieldToggle toggle || e.PropertyName != nameof(IofFieldToggle.IsSelected))
            return;
        if (toggle.IsSelected ? _hiddenFields.Remove(toggle.Id) : _hiddenFields.Add(toggle.Id))
            SaveSettings();
    }

    // The days the file is of: the ticked ones (several days), else the picked one.
    private IReadOnlyList<EventDay> ExportedDays() =>
        MultiDay
            ? DayToggles.Where(d => d.IsSelected).Select(d => d.Day).OrderBy(d => d.Number).ToList()
            : SelectedDay?.Day is { } day ? [day] : [];

    private void OnGroupToggleChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not GroupToggle toggle || e.PropertyName != nameof(GroupToggle.IsSelected))
            return;
        if (toggle.IsSelected)
            _unticked.Remove(toggle.Name);
        else
            _unticked.Add(toggle.Name);
        OnPropertyChanged(nameof(CanGenerate));
    }

    private void OnDayToggleChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_loading || e.PropertyName != nameof(IofDayToggle.IsSelected))
            return;
        OnPropertyChanged(nameof(CanGenerate));
        SaveSettings();
        _ = LoadGroupsAsync();
    }

    // The day picker switches the session's day (the other day pages follow); the reload re-selects it.
    partial void OnSelectedDayChanged(DayOption? value)
    {
        if (_loading || value?.Day is null)
            return;
        if (_session.CurrentDay?.Number == value.Number)
        {
            _ = LoadGroupsAsync();
            return;
        }
        _busy.RunAsync(() => _session.SetCurrentDayAsync(value.Day)).Forget();
    }

    partial void OnMultiDayChanged(bool value)
    {
        if (_loading)
            return;
        SaveSettings();
        _ = LoadGroupsAsync();
    }

    partial void OnOrganisationRegionChanged(bool value)
    {
        if (!_loading)
            SaveSettings();
    }

    partial void OnIncludeBirthDatesChanged(bool value)
    {
        if (!_loading)
            SaveSettings();
    }

    partial void OnIncludeExtensionsChanged(bool value)
    {
        if (!_loading)
            SaveSettings();
    }

    partial void OnRelayLegsAsPersonsChanged(bool value)
    {
        if (!_loading)
            SaveSettings();
    }

    [RelayCommand]
    private void SelectAllGroups()
    {
        foreach (var group in Groups)
            group.IsSelected = true;
    }

    [RelayCommand]
    private void SelectAllFields()
    {
        foreach (var field in ExtensionFields)
            field.IsSelected = true;
    }

    [RelayCommand]
    private void SelectNoFields()
    {
        foreach (var field in ExtensionFields)
            field.IsSelected = false;
    }

    [RelayCommand]
    private void SelectNoGroups()
    {
        foreach (var group in Groups)
            group.IsSelected = false;
    }

    private IofExportSettings BuildSettings() => _saved = new()
    {
        Organisation = OrganisationRegion ? IofOrganisationSource.Region : IofOrganisationSource.Club,
        IncludeBirthDates = IncludeBirthDates,
        MultiDay = IsEntryList ? _saved.MultiDay : MultiDay,
        EntryMultiDay = IsEntryList ? MultiDay : _saved.EntryMultiDay,
        Extensions = IncludeExtensions,
        HiddenFields = _hiddenFields.Order(StringComparer.Ordinal).ToList(),
        RelayLegsAsPersons = RelayLegsAsPersons,
        // Every day ticked is stored as «all», so a day added later is in the file too.
        DayIds = DayToggles.All(d => d.IsSelected) ? [] : DayToggles.Where(d => d.IsSelected).Select(d => d.Day.Id).ToList()
    };

    // Saved right away, like the chip-scan set-up; a failed save only loses the remembered choice.
    private void SaveSettings()
    {
        if (_session.CurrentEvent is not null)
            _saving = SaveAsync(_saving, BuildSettings());
    }

    // One after another; a load waits for the last one, else it would read — and later save back — the options before it.
    private Task _saving = Task.CompletedTask;

    private async Task SaveAsync(Task previous, IofExportSettings settings)
    {
        await previous;
        try
        {
            await _editor.SaveIofExportSettingsAsync(settings);
        }
        catch (Exception)
        {
            // Not worth a dialog: the export itself does not depend on it.
        }
    }

    /// <summary>
    /// Builds the IOF XML of the chosen kind, days and groups; null when there is nothing to export. The view runs the
    /// save dialog.
    /// </summary>
    public async Task<IofExportResult?> GenerateAsync()
    {
        var days = ExportedDays();
        if (_session.CurrentEvent is null || days.Count == 0 || !CanGenerate)
            return null;

        // The file carries splits, and a closed day makes it final («Complete»): offer to close a single open day
        // first, as the HTML splits do. It never blocks the export. Several days are not asked one by one.
        if (Kind == IofListKind.ResultList && !MultiDay)
            await _dayLock.OfferCloseBeforeSplitsAsync(days[0]);

        var competition = _session.CurrentEvent.Name;
        var several = days.Count > 1;
        var kind = Kind;
        // The options on screen (their auto-save may not have landed yet); the event name, the creator and the summary
        // settings are the service's, as for the assistant's export.
        var request = new IofExportRequest(kind, days.Select(d => d.Id).ToList(), Localization.Get("Header.Day"))
        {
            // Every group ticked in the entries = everyone, those without a group too.
            Groups = kind == IofListKind.EntryList && Groups.All(g => g.IsSelected)
                ? null
                : Groups.Where(g => g.IsSelected).Select(g => g.Name).ToHashSet(NameKey.Comparer),
            Organisation = OrganisationRegion ? IofOrganisationSource.Region : IofOrganisationSource.Club,
            IncludeBirthDates = IncludeBirthDates,
            RelayLegsAsPersons = kind == IofListKind.ResultList && RelayLegsAsPersons,
            LegLabel = Localization.Get("IofExport.LegLabel"),
            Extensions = IncludeExtensions,
            HiddenFields = _hiddenFields.ToHashSet(StringComparer.Ordinal),
            FeeLabel = Localization.Get("IofExport.FeeLabel"),
            Text = Localization.Get,
        };

        var bytes = await _busy.RunAsync(() => _iof.BuildAsync(request));

        var nameKey = kind switch
        {
            IofListKind.ResultList => "IofExport.NamePart.Results",
            IofListKind.EntryList => "IofExport.NamePart.Entries",
            _ => "IofExport.NamePart.Start"
        };
        var fileName = several
            ? ExportFileName.Build(Localization, nameKey, competition, "xml", date: days[^1].Date)
            : ExportFileName.Build(Localization, nameKey, competition, "xml", days[0], multiDay: DayOptions.Count > 1);
        return new IofExportResult(bytes, fileName);
    }
}

/// <summary>A day of the competition ticked for a file of several days.</summary>
public sealed partial class IofDayToggle : ObservableObject
{
    public IofDayToggle(EventDay day, string label)
    {
        Day = day;
        Label = label;
    }

    public EventDay Day { get; }

    public string Label { get; }

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>One piece of the additional data that can be left out of the file.</summary>
public sealed partial class IofFieldToggle(string id, string label) : ObservableObject
{
    /// <summary>Its choice id (<see cref="IofExtensions.PersonChoices"/>…).</summary>
    public string Id { get; } = id;

    public string Label { get; } = label;

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>The IOF XML bytes and a suggested file name.</summary>
public sealed record IofExportResult(byte[] Bytes, string SuggestedFileName);
