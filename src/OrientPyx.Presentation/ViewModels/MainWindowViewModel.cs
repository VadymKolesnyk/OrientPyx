using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Disciplines.Plugins;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models.Network;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.ViewModels;

/// <summary>
/// Root coordinator. Owns the always-visible top menu, gates the app between the competition
/// selection / creation screens and the working shell, and hosts the global Settings overlay.
/// Restores the last session on startup.
/// </summary>
public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly ISessionService _session;
    private readonly INavigationService _navigation;
    private readonly EventSelectionViewModel _selection;
    private readonly CreateEventViewModel _create;
    private readonly ShellViewModel _shell;

    [ObservableProperty]
    private ViewModelBase _currentView;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _isAboutOpen;

    [ObservableProperty]
    private bool _isNetworkOpen;

    // ── Network mode («Спільна робота»)
    private readonly NetworkViewModel _network;
    private readonly IWorkspaceMode _mode;
    private readonly INetworkHost _host;
    private readonly INetworkClient _client;
    private readonly IActivityLog _log;
    // The role after the last handled change; a Local↔Station switch replaces the competition list.
    private WorkspaceRole _lastRole = WorkspaceRole.Local;
    // The startup restore may connect the station itself — no list swap until it is done.
    private bool _initializing = true;
    private bool _networkShutdownDone;

    private readonly IUiScaleService _uiScale;
    private readonly IAppSettingsService _appSettings;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly IBackgroundActivityService _activities;
    private readonly Services.IEventArchiveFlow _archiveFlow;

    private readonly DashboardViewModel _dashboard;
    private readonly CompetitionInfoViewModel _competitionInfo;
    private readonly CompetitionDaysViewModel _competitionDays;
    private readonly ControlPointsViewModel _controlPoints;
    private readonly GroupsViewModel _groups;
    private readonly ChipsViewModel _chips;
    private readonly ChipReturnViewModel _chipReturn;
    private readonly FinishReadViewModel _finishRead;
    private readonly BackupsViewModel _backups;
    private readonly Services.AutoBackupService _autoBackup;
    private readonly ParticipantsViewModel _participants;
    private readonly RegionsViewModel _regions;
    private readonly RelayTeamsViewModel _relayTeams;
    private readonly TeamRankingsViewModel _teamRankings;
    private readonly ClubsViewModel _clubs;
    private readonly DusshViewModel _dussh;
    private readonly RanksViewModel _ranks;
    private readonly PointsViewModel _points;
    private readonly EntryFeesViewModel _entryFees;
    private readonly ProtocolsViewModel _protocols;
    private readonly SummaryProtocolsViewModel _summaryProtocols;
    private readonly TeamStandingsViewModel _teamStandings;
    private readonly StartProtocolsViewModel _startProtocols;
    private readonly OnlineResultsViewModel _onlineResults;
    private readonly MonitorResultsViewModel _monitorResults;
    private readonly SplitsExportViewModel _splitsExport;
    private readonly IofExportViewModel _iofExport;
    private readonly DrawViewModel _draw;
    private readonly ClassicDrawViewModel _classicDraw;
    private readonly IUiPreferencesService _preferences;
    private readonly MassStartDrawViewModel _massStartDraw;
    private readonly MapCountsViewModel _mapCounts;
    private readonly DayReadinessViewModel _dayReadiness;
    private readonly ActionLogViewModel _actionLog;
    private readonly NumberVariantsViewModel _numberVariants;
    private readonly PluginsViewModel _plugins;
    private readonly PluginSettingsViewModel _pluginSettings;
    private readonly PluginReportViewModel _pluginReport;
    private readonly IPluginCatalog _pluginCatalog;
    private readonly ICompetitionEditorService _editor;

    public MainWindowViewModel(
        ISessionService session,
        INavigationService navigation,
        EventSelectionViewModel selection,
        CreateEventViewModel create,
        ShellViewModel shell,
        SettingsViewModel settings,
        AboutViewModel about,
        DashboardViewModel dashboard,
        CompetitionInfoViewModel competitionInfo,
        CompetitionDaysViewModel competitionDays,
        ControlPointsViewModel controlPoints,
        GroupsViewModel groups,
        ChipsViewModel chips,
        ChipReturnViewModel chipReturn,
        FinishReadViewModel finishRead,
        BackupsViewModel backups,
        Services.AutoBackupService autoBackup,
        ParticipantsViewModel participants,
        RegionsViewModel regions,
        RelayTeamsViewModel relayTeams,
        TeamRankingsViewModel teamRankings,
        ClubsViewModel clubs,
        DusshViewModel dussh,
        RanksViewModel ranks,
        PointsViewModel points,
        EntryFeesViewModel entryFees,
        ProtocolsViewModel protocols,
        SummaryProtocolsViewModel summaryProtocols,
        TeamStandingsViewModel teamStandings,
        StartProtocolsViewModel startProtocols,
        OnlineResultsViewModel onlineResults,
        MonitorResultsViewModel monitorResults,
        SplitsExportViewModel splitsExport,
        IofExportViewModel iofExport,
        DrawViewModel draw,
        ClassicDrawViewModel classicDraw,
        IUiPreferencesService preferences,
        MassStartDrawViewModel massStartDraw,
        MapCountsViewModel mapCounts,
        DayReadinessViewModel dayReadiness,
        ActionLogViewModel actionLog,
        NumberVariantsViewModel numberVariants,
        PluginsViewModel plugins,
        PluginSettingsViewModel pluginSettings,
        PluginReportViewModel pluginReport,
        NetworkViewModel network,
        IWorkspaceMode mode,
        INetworkHost host,
        INetworkClient client,
        IActivityLog log,
        IPluginCatalog pluginCatalog,
        ICompetitionEditorService editor,
        IDataChangeBus bus,
        ILocalizationService localization,
        IUiScaleService uiScale,
        IAppSettingsService appSettings,
        IBusyService busy,
        IDialogService dialogs,
        IBackgroundActivityService activities,
        IToastService toasts,
        Services.IEventArchiveFlow archiveFlow,
        BusinessLogic.Services.ImportFileRecognizer fileRecognizer,
        Services.ResultsDebugSnapshot resultsSnapshot,
        EditMenuViewModel editMenu,
        ViewModels.Shared.McpConfirmBarViewModel mcpConfirm)
    {
        _resultsSnapshot = resultsSnapshot;
        EditMenu = editMenu;
        McpConfirm = mcpConfirm;
        // Undo acts on the working shell only — not behind the selection screen or an overlay.
        editMenu.IsShellShown = () => IsEventSelected;
        _session = session;
        _navigation = navigation;
        _selection = selection;
        _create = create;
        _shell = shell;
        Settings = settings;
        About = about;
        _dashboard = dashboard;
        _competitionInfo = competitionInfo;
        _competitionDays = competitionDays;
        _controlPoints = controlPoints;
        _groups = groups;
        _chips = chips;
        _chipReturn = chipReturn;
        _finishRead = finishRead;
        _backups = backups;
        _autoBackup = autoBackup;
        _participants = participants;
        _regions = regions;
        _relayTeams = relayTeams;
        _teamRankings = teamRankings;
        _clubs = clubs;
        _dussh = dussh;
        _ranks = ranks;
        _points = points;
        _entryFees = entryFees;
        _protocols = protocols;
        _summaryProtocols = summaryProtocols;
        _teamStandings = teamStandings;
        _startProtocols = startProtocols;
        _onlineResults = onlineResults;
        _monitorResults = monitorResults;
        _splitsExport = splitsExport;
        _iofExport = iofExport;
        _draw = draw;
        _classicDraw = classicDraw;
        _preferences = preferences;
        classicDraw.MethodSwitch.Requested += async (_, way) => await OpenDrawWayAsync(way);
        _massStartDraw = massStartDraw;
        _mapCounts = mapCounts;
        _dayReadiness = dayReadiness;
        _actionLog = actionLog;
        _numberVariants = numberVariants;
        _plugins = plugins;
        _pluginSettings = pluginSettings;
        _pluginReport = pluginReport;
        _pluginCatalog = pluginCatalog;
        _editor = editor;
        _network = network;
        _mode = mode;
        _host = host;
        _client = client;
        _log = log;
        Localization = localization;
        _uiScale = uiScale;
        _appSettings = appSettings;
        _busy = busy;
        _dialogs = dialogs;
        _dialogs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IDialogService.Current))
                OnDialogChanged();
        };
        _activities = activities;
        Toasts = toasts;
        _archiveFlow = archiveFlow;
        _fileRecognizer = fileRecognizer;

        Pages = navigation.Pages;

        _selection.CreateRequested += (_, _) => ShowCreate();
        // Runs inside the create operation's busy scope, so the loader stays up until the list is ready.
        // A new competition opens straight away on its first day; the refreshed picker stays only if it cannot.
        _create.OnCreatedAsync = async created =>
        {
            await ShowSelectionAsync();
            if (await _selection.TryOpenAsync(created.Identifier, dayNumber: null))
                _log.Action($"Opened the new competition '{created.Identifier}'");
        };
        _create.Cancelled += async (_, _) => await ShowSelectionAsync();
        _shell.ChangeEventRequested += async (_, _) => await ChangeEventInternalAsync();
        // The dashboard's live tiles auto-refresh only while it is the shown page — start that when it
        // becomes the selected page and stop it when anything else takes over. Watched here (not on the
        // sidebar Navigate command) so it covers every open path, including the top-menu ones that set
        // SelectedPage directly. A cycle-free wiring: the dashboard can't depend on the shell/navigation
        // (NavigationService is built from the dashboard), so the host — which holds both — bridges them.
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ShellViewModel.SelectedPage))
                return;
            if (ReferenceEquals(_shell.SelectedPage, _dashboard))
                _dashboard.StartAutoRefresh();
            else
                _dashboard.StopAutoRefresh();
        };
        // "Go to settings" on the chip auto-read activity opens the Chips page.
        _chips.NavigateToSelfRequested += async (_, _) => await OpenChipsAsync();
        // «Здача чіпів» has no menu item: it opens from «Чіпи» (and its own activity) and goes back there.
        _chips.OpenReturnRequested += (_, _) => OpenChipReturnAsync().Forget();
        _chipReturn.NavigateToSelfRequested += (_, _) => OpenChipReturnAsync().Forget();
        _chipReturn.BackRequested += (_, _) => OpenChipsAsync().Forget();
        // Same for the finish-read auto-read activity.
        _finishRead.NavigateToSelfRequested += async (_, _) => await OpenFinishReadAsync();
        // «Змінити» of the IOF content on the auto-export tab.
        _onlineResults.AutoExport.OpenIofSettingsRequested += async (_, _) => await OpenIofExportAsync();
        // «Файл → Резервні копії»: the top-bar activity's «go to the page»; «Відновити…» runs the archive import of a copy.
        _backups.NavigateToSelfRequested += async (_, _) => await OpenBackupsAsync();
        _backups.RestoreRequested += async (_, path) => await ImportCompetitionFileAsync(path);
        // "Go to settings" on the online-results publish activity opens the Online-results page.
        _onlineResults.NavigateToSelfRequested += async (_, _) => await OpenOnlineResultsAsync();
        // Same for the results-monitor generation activity.
        _monitorResults.NavigateToSelfRequested += async (_, _) => await OpenMonitorResultsAsync();
        // Dashboard quick-action buttons route through here (the dashboard owns no page-open commands).
        _dashboard.QuickActionRequested += async (_, action) => await OnDashboardQuickActionAsync(action);
        // «Перейти» on the day readiness check opens the page the problem is fixed on, at its row.
        _dayReadiness.GoToRequested += async (_, issue) => await GoToReadinessIssueAsync(issue);
        // A plugin row's «Налаштування» opens that plugin's page; switching a plugin on/off rebuilds its menu items.
        _plugins.OpenSettingsRequested += async (_, pluginId) => await OpenPluginSettingsAsync(pluginId);
        // A plugin's discipline may be based on the relay, so switching it on/off can change the «Естафета» menu too.
        _pluginCatalog.EnabledChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            RefreshPluginMenu();
            RefreshRelayMenuAsync().Forget();
        });
        RefreshPluginMenu();
        _session.SessionChanged += OnSessionChanged;
        // A day's or a group's type, a group or a number's variant changed (here, by another station, or by an
        // import) — the «Естафета» menu may appear or go. Own writes count too: the «Групи» page made them.
        bus.Changed += (_, change) =>
        {
            if (change.Area is DataArea.Days or DataArea.Groups or DataArea.GroupDaySettings or DataArea.Relay
                or DataArea.Any)
                Dispatcher.UIThread.Post(() => RefreshRelayMenuAsync().Forget());
        };
        Localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(RoleIndicatorText));
            OnPropertyChanged(nameof(RelayMenuHeader));
            // The plugins' report names are translated.
            RefreshPluginMenu();
        };

        // Network mode: the picker's «Підключитися до хоста…» and the top-bar activity's «Відкрити налаштування»
        // open the overlay; a role switch (Local ↔ Station) swaps the competition list for the host's (or back).
        // The transport raises these on its own threads.
        _selection.ConnectRequested += (_, _) => OpenNetwork();
        _network.OpenRequested += (_, _) => Dispatcher.UIThread.Post(OpenNetwork);
        _mode.Changed += (_, _) => Dispatcher.UIThread.Post(OnRoleChanged);
        _host.Changed += (_, _) => Dispatcher.UIThread.Post(RefreshRoleIndicator);
        _client.Changed += (_, _) => Dispatcher.UIThread.Post(RefreshRoleIndicator);

        // Every page's «?» header button raises HelpRequested; the root coordinator owns the dialog
        // service, so it opens the per-screen help modal here (same wiring as the quick-action events).
        foreach (var page in new PageViewModelBase[]
                 {
                     _dashboard, _competitionInfo, _competitionDays, _controlPoints, _groups, _chips, _chipReturn,
                     _finishRead, _participants, _relayTeams, _teamRankings, _regions, _clubs, _dussh, _ranks, _points, _entryFees,
                     _protocols, _summaryProtocols, _teamStandings, _startProtocols, _onlineResults, _monitorResults,
                     _splitsExport, _iofExport, _draw, _classicDraw, _massStartDraw, _mapCounts, _dayReadiness, _actionLog, _numberVariants, _plugins, _pluginSettings, Settings, _network,
                     _backups, _pluginReport,
                 })
        {
            page.HelpRequested += OnPageHelpRequested;
            page.BlockHelpRequested += OnPageBlockHelpRequested;
        }

        // Initial view; replaced by InitializeAsync.
        _currentView = _selection;
    }

    public ILocalizationService Localization { get; }

    /// <summary>Exposed for the root FontSize binding (global font scaling).</summary>
    public IUiScaleService UiScale => _uiScale;

    /// <summary>Exposed for the global loader overlay.</summary>
    public IBusyService Busy => _busy;

    /// <summary>Exposed for the global modal-dialog overlay.</summary>
    public IDialogService Dialogs => _dialogs;

    /// <summary>Exposed for the top-bar running-processes block.</summary>
    public IBackgroundActivityService Activities => _activities;

    /// <summary>Exposed for the bottom-right toast stack (non-blocking notices over every page).</summary>
    public IToastService Toasts { get; }

    /// <summary>The «Правка» menu (undo / redo of the shown page) and the undo keys.</summary>
    public EditMenuViewModel EditMenu { get; }

    /// <summary>The assistant's confirmation bar (MCP).</summary>
    public ViewModels.Shared.McpConfirmBarViewModel McpConfirm { get; }

    public SettingsViewModel Settings { get; }

    /// <summary>«Про програму» content shown in the global overlay.</summary>
    public AboutViewModel About { get; }

    /// <summary>«Спільна робота» (network mode) content shown in its global overlay.</summary>
    public NetworkViewModel Network => _network;

    /// <summary>True while the working shell is active (enables the "change competition" item).</summary>
    public bool IsEventSelected => _session.HasSelection && !IsSettingsOpen && !IsNetworkOpen;

    /// <summary>True while this instance works on a host's data over the network.</summary>
    public bool IsStation => _mode.IsStation;

    /// <summary>The Debug results snapshot writes into the competition folder — there is none on a station.</summary>
    public bool ShowDebugSnapshot => IsDebugBuild && !IsStation;

    /// <summary>«Хост · станцій: 2» / «Станція · Головний-ноут» — the top-bar role button, hidden while local.</summary>
    public string RoleIndicatorText => _mode.Role switch
    {
        WorkspaceRole.Host => string.Format(Localization.Get("Network.Role.Host"),
            _host.IsRunning ? _host.Stations.Count(s => s.IsOnline) : 0),
        WorkspaceRole.Station => string.Format(Localization.Get("Network.Role.Station"),
            _mode.Station?.HostName ?? _client.Host?.HostName ?? string.Empty),
        _ => string.Empty,
    };

    public bool IsRoleIndicatorVisible => _mode.Role != WorkspaceRole.Local;

    /// <summary>Navigation pages, surfaced as top-menu items once a competition is open.</summary>
    public ReadOnlyObservableCollection<PageViewModelBase> Pages { get; }

    /// <summary>
    /// Window title: the app name, plus the active competition once one is selected,
    /// e.g. "OrientPyx — City Championship 2026". The day is now a per-page concern.
    /// </summary>
    public string WindowTitle
    {
        get
        {
            var appName = Localization.Get("App.Title");
            if (!_session.HasSelection)
                return appName;

            var name = _session.CurrentEvent?.Name ?? string.Empty;
            var title = $"{appName} — {name}";
            return _mode.IsStation
                ? string.Format(Localization.Get("App.Title.Station"), title, _mode.Station?.HostName ?? string.Empty)
                : title;
        }
    }

    [RelayCommand]
    private void Navigate(PageViewModelBase? page)
    {
        if (page is null)
            return;

        // Setting SelectedPage drives the dashboard's auto-refresh start/stop (and its initial reload)
        // via the _shell.PropertyChanged handler wired in the constructor — no explicit reload here.
        _shell.SelectedPage = page;
    }

    /// <summary>Opens the dashboard (Панель) — the only navigable sidebar page.</summary>
    [RelayCommand]
    private void OpenDashboard() => Navigate(_dashboard);

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenCompetitionInfoAsync()
    {
        await _competitionInfo.LoadAsync();
        _shell.SelectedPage = _competitionInfo;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenCompetitionDaysAsync()
    {
        await _competitionDays.LoadAsync();
        _shell.SelectedPage = _competitionDays;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenControlPointsAsync()
    {
        await _controlPoints.LoadAsync();
        _shell.SelectedPage = _controlPoints;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenGroupsAsync()
    {
        await _groups.LoadAsync();
        _shell.SelectedPage = _groups;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenChipsAsync()
    {
        await _chips.LoadAsync();
        _shell.SelectedPage = _chips;
    }

    private async Task OpenChipReturnAsync()
    {
        await _chipReturn.LoadAsync();
        _shell.SelectedPage = _chipReturn;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenParticipantsAsync()
    {
        await _participants.LoadAsync();
        _shell.SelectedPage = _participants;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenFinishReadAsync()
    {
        await _finishRead.LoadAsync();
        _shell.SelectedPage = _finishRead;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenBackupsAsync()
    {
        await _backups.LoadAsync();
        _shell.SelectedPage = _backups;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenRelayTeamsAsync()
    {
        await _relayTeams.ShowKind(rogaine: false);
        await _relayTeams.LoadAsync();
        _shell.SelectedPage = _relayTeams;
    }

    /// <summary>«Рогейн → Команди»: the same page with the rogaine teams.</summary>
    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenRogaineTeamsAsync()
    {
        await _relayTeams.ShowKind(rogaine: true);
        await _relayTeams.LoadAsync();
        _shell.SelectedPage = _relayTeams;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenTeamRankingsAsync()
    {
        await _teamRankings.LoadAsync();
        _shell.SelectedPage = _teamRankings;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenRegionsAsync()
    {
        await _regions.LoadAsync();
        _shell.SelectedPage = _regions;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenClubsAsync()
    {
        await _clubs.LoadAsync();
        _shell.SelectedPage = _clubs;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenDusshAsync()
    {
        await _dussh.LoadAsync();
        _shell.SelectedPage = _dussh;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenRanksAsync()
    {
        await _ranks.LoadAsync();
        _shell.SelectedPage = _ranks;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenPointsAsync()
    {
        await _points.LoadAsync();
        _shell.SelectedPage = _points;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenEntryFeesAsync()
    {
        await _entryFees.LoadAsync();
        _shell.SelectedPage = _entryFees;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenProtocolsAsync()
    {
        await _protocols.LoadAsync();
        _shell.SelectedPage = _protocols;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenSummaryProtocolAsync()
    {
        await _summaryProtocols.LoadAsync();
        _shell.SelectedPage = _summaryProtocols;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenTeamStandingsAsync()
    {
        await _teamStandings.LoadAsync();
        _shell.SelectedPage = _teamStandings;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private Task OpenStartProtocolAsync() => OpenStartProtocolKindAsync(BusinessLogic.Models.StartProtocolKind.Regular);

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private Task OpenStartProtocolJudgesAsync() => OpenStartProtocolKindAsync(BusinessLogic.Models.StartProtocolKind.Judges);

    // The start-protocol page is one singleton VM reused for both kinds: set the kind (and re-raise its
    // nav/title labels) before loading so the heading + saved template match the chosen protocol.
    private async Task OpenStartProtocolKindAsync(BusinessLogic.Models.StartProtocolKind kind)
    {
        _startProtocols.Kind = kind;
        _startProtocols.RaiseKindLabels();
        await _startProtocols.LoadAsync();
        _shell.SelectedPage = _startProtocols;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenOnlineResultsAsync()
    {
        await _onlineResults.LoadAsync();
        _shell.SelectedPage = _onlineResults;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenMonitorResultsAsync()
    {
        await _monitorResults.LoadAsync();
        _shell.SelectedPage = _monitorResults;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenSplitsExportAsync()
    {
        await _splitsExport.LoadAsync();
        _shell.SelectedPage = _splitsExport;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private Task OpenIofExportAsync() => OpenIofExportKindAsync(BusinessLogic.Models.IofListKind.ResultList);

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private Task OpenIofStartListAsync() => OpenIofExportKindAsync(BusinessLogic.Models.IofListKind.StartList);

    // «Результати → Результати й спліти (IOF XML)» and «Старт → Стартовий протокол (IOF XML)» open the one page in its
    // mode (title, text, help and options follow the kind).
    private async Task OpenIofExportKindAsync(BusinessLogic.Models.IofListKind kind)
    {
        _iofExport.Kind = kind;
        await _iofExport.LoadAsync();
        _shell.SelectedPage = _iofExport;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenDrawAsync()
    {
        await _draw.LoadAsync();
        _preferences.StartDrawWay = _draw.MethodSwitch.Way = StartDrawWay.Lanes;
        _shell.SelectedPage = _draw;
    }

    // «Старт → Жеребкування»: the tab used last on this computer (by start groups, classic, mass start).
    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private Task OpenStartDrawAsync() => OpenDrawWayAsync(_preferences.StartDrawWay);

    // Where minutes are drawn (a readiness problem, the assistant): the way used last, never the mass start tab.
    private Task OpenMinuteDrawAsync() =>
        OpenDrawWayAsync(_preferences.StartDrawWay == StartDrawWay.Classic ? StartDrawWay.Classic : StartDrawWay.Lanes);

    private Task OpenDrawWayAsync(StartDrawWay way) => way switch
    {
        StartDrawWay.Classic => OpenClassicDrawAsync(),
        StartDrawWay.MassStart => OpenMassStartDrawAsync(),
        _ => OpenDrawAsync(),
    };

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenMapCountsAsync()
    {
        await _mapCounts.LoadAsync();
        _shell.SelectedPage = _mapCounts;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenDayReadinessAsync()
    {
        // Loaded on every open: this machine's own writes on the other pages are not on the bus for it.
        await _dayReadiness.LoadAsync();
        _shell.SelectedPage = _dayReadiness;
    }

    // «Довідка → Журнал дій»: loaded on every open (this machine's own writes are not on the bus for it).
    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenActionLogAsync()
    {
        await _actionLog.LoadAsync();
        _shell.SelectedPage = _actionLog;
    }

    // Routes a readiness problem to the page it is fixed on (by where, not by discipline) and asks that page to show the
    // row: the participant on the day grid, the group, the team, the day; the draw / mass start / numbers pages open.
    private async Task GoToReadinessIssueAsync(BusinessLogic.Models.ReadinessIssue issue)
    {
        if (!_session.HasSelection)
            return;

        switch (issue.Target)
        {
            case BusinessLogic.Models.ReadinessTarget.Participant when issue.LinkId is { } link:
                await RevealAsync(_participants, link, ReadinessColumns.Participants(issue), OpenParticipantsAsync);
                break;
            case BusinessLogic.Models.ReadinessTarget.Group when issue.GroupSettingsId is { } settings:
                await RevealAsync(_groups, settings, ReadinessColumns.Groups(issue), OpenGroupsAsync);
                break;
            case BusinessLogic.Models.ReadinessTarget.RelayTeam when issue.TeamId is { } team:
                await RevealAsync(_relayTeams, team, null, issue.TeamHasLegs ? OpenRelayTeamsAsync : OpenRogaineTeamsAsync);
                break;
            case BusinessLogic.Models.ReadinessTarget.TeamRankings:
                await OpenTeamRankingsAsync();
                break;
            case BusinessLogic.Models.ReadinessTarget.Day when issue.DayId is { } day:
                await RevealAsync(_competitionDays, day, ReadinessColumns.Days, OpenCompetitionDaysAsync);
                break;
            case BusinessLogic.Models.ReadinessTarget.ControlPoints:
                await OpenControlPointsAsync();
                break;
            case BusinessLogic.Models.ReadinessTarget.Draw:
                await OpenMinuteDrawAsync();
                break;
            case BusinessLogic.Models.ReadinessTarget.MassStart:
                await OpenMassStartDrawAsync();
                break;
            case BusinessLogic.Models.ReadinessTarget.NumberVariants:
                await OpenNumberVariantsAsync();
                break;
            case BusinessLogic.Models.ReadinessTarget.TeamStandings:
                await OpenTeamStandingsAsync();
                break;
        }
    }

    /// <summary>
    /// The assistant's «show_in_app» (MCP): opens one of the pages it may name — and, on the participants page, reveals
    /// the participant's day row (<paramref name="participantLinkId"/>). False when nothing is open or the page is unknown.
    /// Runs on the UI thread.
    /// </summary>
    public async Task<bool> ShowForAssistantAsync(string page, Guid? participantLinkId)
    {
        if (!_session.HasSelection)
            return false;
        IsSettingsOpen = false;
        switch (page)
        {
            case "participants" or "roster" when participantLinkId is { } link:
                await RevealAsync(_participants, link, null, OpenParticipantsAsync);
                break;
            case "participants" or "roster": await OpenParticipantsAsync(); break;
            case "groups": await OpenGroupsAsync(); break;
            case "controls": await OpenControlPointsAsync(); break;
            case "days": await OpenCompetitionDaysAsync(); break;
            case "info": await OpenCompetitionInfoAsync(); break;
            case "finish": await OpenFinishReadAsync(); break;
            case "results" or "protocols": await OpenProtocolsAsync(); break;
            case "start_protocols": await OpenStartProtocolAsync(); break;
            case "draw": await OpenMinuteDrawAsync(); break;
            case "mass_start": await OpenMassStartDrawAsync(); break;
            case "relay_teams":
                await (HasRelayGroups || !HasRogaineGroups ? OpenRelayTeamsAsync() : OpenRogaineTeamsAsync());
                break;
            case "rogaine_teams": await OpenRogaineTeamsAsync(); break;
            case "team_rankings": await OpenTeamRankingsAsync(); break;
            case "readiness": await OpenDayReadinessAsync(); break;
            case "dashboard": Navigate(_dashboard); break;
            case "chips": await OpenChipsAsync(); break;
            case "clubs": await OpenClubsAsync(); break;
            case "regions": await OpenRegionsAsync(); break;
            default: return false;
        }
        return true;
    }

    // The row is asked for before the page loads (the participants page picks its day grid by it), taken by the page's
    // view once shown — on attach for a first open, or by the notice when the view is already there.
    private static async Task RevealAsync(PageViewModelBase page, Guid rowId, string? columnKey, Func<Task> open)
    {
        page.RequestReveal(rowId, columnKey);
        await open();
        page.NotifyPendingReveal();
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenNumberVariantsAsync()
    {
        await _numberVariants.LoadAsync();
        _shell.SelectedPage = _numberVariants;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenClassicDrawAsync()
    {
        await _classicDraw.LoadAsync();
        _preferences.StartDrawWay = _classicDraw.MethodSwitch.Way = StartDrawWay.Classic;
        _shell.SelectedPage = _classicDraw;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenMassStartDrawAsync()
    {
        await _massStartDraw.LoadAsync();
        _preferences.StartDrawWay = _massStartDraw.MethodSwitch.Way = StartDrawWay.MassStart;
        _shell.SelectedPage = _massStartDraw;
    }

    // ── «Змагання → Естафета»: «Команди» only while some group runs a relay; «Варіанти за номерами» also serves a scatter
    // whose variants OCAD handed out by number, so the submenu stays while any number has a variant — then, with no relay
    // group at all, it is «Змагання → Розсіювання». «Змагання → Рогейн» («Команди», «Заліки») is a menu of its own, shown
    // while some group runs a rogaine.

    /// <summary>Some group of the open competition runs a relay on some day.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRelayMenuVisible))]
    [NotifyPropertyChangedFor(nameof(RelayMenuHeader))]
    [NotifyPropertyChangedFor(nameof(IsNumberVariantsMenuVisible))]
    private bool _hasRelayGroups;

    /// <summary>Some number of the open competition has a course variant (a relay, or a scatter by number).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRelayMenuVisible))]
    [NotifyPropertyChangedFor(nameof(IsNumberVariantsMenuVisible))]
    private bool _hasNumberedVariants;

    /// <summary>Some group of the open competition runs a rogaine (teams without legs) on some day: the «Рогейн» submenu.</summary>
    [ObservableProperty]
    private bool _hasRogaineGroups;

    /// <summary>The «Естафета» submenu (its «Команди» and «Варіанти за номерами» items).</summary>
    public bool IsRelayMenuVisible => HasRelayGroups || HasNumberedVariants;

    /// <summary>«Варіанти за номерами»: a relay, or numbers handed course variants.</summary>
    public bool IsNumberVariantsMenuVisible => HasRelayGroups || HasNumberedVariants;

    /// <summary>«Естафета» while some group runs a relay, else «Розсіювання» (only the numbers' variants are left).</summary>
    public string RelayMenuHeader => Localization.Get(
        HasRelayGroups ? "Menu.Competition.Relay" : "Menu.Competition.Scatter");

    private bool _relayMenuRefreshing;
    private bool _relayMenuRefreshAgain;

    // On the UI thread. A refresh asked for while one runs is folded into one more pass after it (an import writes in bursts).
    private async Task RefreshRelayMenuAsync()
    {
        if (_relayMenuRefreshing)
        {
            _relayMenuRefreshAgain = true;
            return;
        }
        _relayMenuRefreshing = true;
        try
        {
            do
            {
                _relayMenuRefreshAgain = false;
                var info = _session.HasSelection ? await _editor.GetRelayMenuInfoAsync() : BusinessLogic.Models.RelayMenuInfo.None;
                HasRelayGroups = info.HasRelayGroups;
                HasNumberedVariants = info.HasNumberedVariants;
                HasRogaineGroups = info.HasRogaineGroups;
            }
            while (_relayMenuRefreshAgain);
        }
        catch (Exception ex)
        {
            // A station offline, a store failure: the menu keeps what it showed; the next change asks again.
            _log.Error("«Естафета» menu refresh", ex);
        }
        finally
        {
            _relayMenuRefreshing = false;
        }
    }

    // ── «Плагіни» menu: the management page, then one item per switched-on plugin — its settings page, or a submenu
    // with the settings and the plugin's reports (Р-63).

    /// <summary>The switched-on plugins, in catalog order — the dynamic part of the «Плагіни» menu (built by the view).</summary>
    public ObservableCollection<PluginMenuEntry> PluginMenu { get; } = [];

    private void RefreshPluginMenu()
    {
        var reports = PluginReports.Enabled(_pluginCatalog);
        PluginMenu.Clear();
        foreach (var plugin in _pluginCatalog.Plugins.Where(p => _pluginCatalog.IsEnabled(p.Info.Id)))
            PluginMenu.Add(new PluginMenuEntry(plugin.Info.Id, plugin.Info.Name)
            {
                Reports = reports
                    .Where(r => r.PluginId == plugin.Info.Id)
                    .Select(r => new PluginReportMenuEntry(r.Id, Localization.Get(r.NameKey)))
                    .ToList()
            });
    }

    /// <summary>A plugin report's page: one singleton VM for every report — set the report before loading.</summary>
    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenPluginReportAsync(string? reportId)
    {
        if (string.IsNullOrEmpty(reportId))
            return;
        _pluginReport.ReportId = reportId;
        await _pluginReport.LoadAsync();
        _shell.SelectedPage = _pluginReport;
    }

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenPluginsAsync()
    {
        await _plugins.LoadAsync();
        _shell.SelectedPage = _plugins;
    }

    // The plugin-settings page is one singleton VM reused for every plugin: set the plugin before loading.
    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task OpenPluginSettingsAsync(string? pluginId)
    {
        if (string.IsNullOrEmpty(pluginId))
            return;
        _pluginSettings.PluginId = pluginId;
        await _pluginSettings.LoadAsync();
        _shell.SelectedPage = _pluginSettings;
    }

    // Routes a dashboard quick-action to the matching page-open command (guarded by HasSelection like
    // the menu commands). Kept here because the page-open commands live on this root coordinator.
    private async Task OnDashboardQuickActionAsync(DashboardQuickAction action)
    {
        if (!_session.HasSelection)
            return;

        switch (action)
        {
            case DashboardQuickAction.Participants:
                await OpenParticipantsAsync();
                break;
            case DashboardQuickAction.FinishRead:
                await OpenFinishReadAsync();
                break;
            case DashboardQuickAction.Draw:
                await OpenStartDrawAsync();
                break;
            case DashboardQuickAction.StartProtocol:
                await OpenStartProtocolAsync();
                break;
            case DashboardQuickAction.Protocols:
                await OpenProtocolsAsync();
                break;
            case DashboardQuickAction.Splits:
                await OpenSplitsExportAsync();
                break;
            case DashboardQuickAction.Groups:
                await OpenGroupsAsync();
                break;
            case DashboardQuickAction.Chips:
                await OpenChipsAsync();
                break;
            case DashboardQuickAction.ParticipantsWithoutChip:
                _participants.RequestQuickFilter(ParticipantQuickFilter.WithoutChip);
                await OpenParticipantsAsync();
                break;
            case DashboardQuickAction.ParticipantsWithoutGroup:
                _participants.RequestQuickFilter(ParticipantQuickFilter.WithoutGroup);
                await OpenParticipantsAsync();
                break;
            case DashboardQuickAction.ParticipantsOnCourse:
                _participants.RequestQuickFilter(ParticipantQuickFilter.OnCourse);
                await OpenParticipantsAsync();
                break;
            case DashboardQuickAction.MonitorResults:
                await OpenMonitorResultsAsync();
                break;
            case DashboardQuickAction.OnlineResults:
                await OpenOnlineResultsAsync();
                break;
            case DashboardQuickAction.ControlPoints:
                await OpenControlPointsAsync();
                break;
            case DashboardQuickAction.DayReadiness:
                await OpenDayReadinessAsync();
                break;
        }
    }

    // Opens the per-screen help modal for whichever page raised the event.
    private void OnPageHelpRequested(object? sender, EventArgs e)
    {
        if (sender is not PageViewModelBase page)
            return;

        _ = _dialogs.ShowScreenHelpAsync(
            new ViewModels.Dialogs.ScreenHelpViewModel(Localization, page.HelpKeyPrefix));
    }

    // Opens the per-block help modal for a section that raised the event with its own key prefix.
    private void OnPageBlockHelpRequested(object? sender, string keyPrefix)
        => _ = _dialogs.ShowScreenHelpAsync(
            new ViewModels.Dialogs.ScreenHelpViewModel(Localization, keyPrefix));

    /// <summary>
    /// The «?» in a dialog's header: the help of the given key prefix over that dialog, which comes back when it closes.
    /// </summary>
    [RelayCommand]
    private void ShowDialogHelp(string keyPrefix) => OnPageBlockHelpRequested(this, keyPrefix);

    /// <summary>The launch after an update: «OrientPyx оновлено до версії …» with a link to its «Що нового».</summary>
    public Task ShowAppUpdatedAsync(string version)
        => _dialogs.ShowAppUpdatedAsync(new ViewModels.Dialogs.AppUpdatedViewModel(Localization, version));

    /// <summary>
    /// Right before an update replaces the app (<see cref="IUpdateService.BeforeRestart"/>): what closing the window
    /// does — the shown page's pending writes reach the database and the network host stops / the station leaves.
    /// </summary>
    public Task PrepareForUpdateRestartAsync() => Dispatcher.UIThread.InvokeAsync(async () =>
    {
        if (_shell.SelectedPage is { } page)
            await page.FlushPendingWritesAsync();
        await ShutdownNetworkAsync();
    });

    /// <summary>Called once after construction to restore the last session or show the picker.</summary>
    /// <param name="restoreLastSession">False when the program was started to open a competition archive: the last
    /// competition is then not opened first (<see cref="RestoreLastSessionAsync"/> does it if the archive is not
    /// imported).</param>
    public async Task InitializeAsync(bool restoreLastSession = true)
    {
        // BD work runs off the UI thread inside RunAsync; UI-state writes happen after the await.
        string savedLanguage = string.Empty;
        bool restored;
        try
        {
            restored = await _busy.RunAsync(async () =>
            {
                await _uiScale.InitializeAsync();
                savedLanguage = await _appSettings.GetLanguageAsync();
                return restoreLastSession && await _session.TryRestoreLastAsync();
            });
        }
        catch (Exception)
        {
            // Restoring the last competition failed (its database is unreadable or gone). The busy service
            // has already logged the exception; fall through to the picker instead of surfacing a crash —
            // nothing awaits this task, so a throw here would reach the unobserved-exception handler.
            restored = false;
        }

        // Restore the saved UI language (SetLanguage touches culture/UI, so apply after the await).
        ApplySavedLanguage(savedLanguage);

        StartupTimeline.Mark(restored ? "last competition restored" : "no competition to restore");
        if (restored)
            ShowShell();
        else
            await ShowSelectionAsync();
        StartupTimeline.Mark(restored ? "shell shown" : "competition list shown");

        // From here on a role switch swaps the competition list (the restore above may have connected the station).
        _lastRole = _mode.Role;
        _initializing = false;
        RefreshRoleIndicator();

        // The host autostarts when it was switched on last time; never fatal (the overlay shows the error).
        await _network.AutoStartHostAsync();
    }

    /// <summary>Opens the last competition as a normal start would — after a start for an archive that was not imported.
    /// Stays on the competition list when there is none to open.</summary>
    public async Task RestoreLastSessionAsync()
    {
        if (_session.HasSelection)
            return;
        try
        {
            if (await _busy.RunAsync(() => _session.TryRestoreLastAsync()))
                ShowShell();
        }
        catch (Exception)
        {
            // Logged by the busy service; the competition list stays.
        }
    }

    // Applies a persisted language culture name at startup, if one was saved and is available.
    // SetLanguage itself no-ops when the culture is already active or not loaded.
    private void ApplySavedLanguage(string cultureName)
    {
        if (string.IsNullOrWhiteSpace(cultureName))
            return;

        var culture = Localization.AvailableCultures
            .FirstOrDefault(c => string.Equals(c.Name, cultureName, StringComparison.OrdinalIgnoreCase));
        if (culture is not null)
            Localization.SetLanguage(culture);
    }

    [RelayCommand]
    private void OpenSettings()
    {
        IsSettingsOpen = true;
        RaiseSettings();
        Settings.CheckArchivesCommand.Execute(null);
    }

    [RelayCommand]
    private void CloseSettings() => IsSettingsOpen = false;

    [RelayCommand]
    private void OpenAbout() => IsAboutOpen = true;

    [RelayCommand]
    private void CloseAbout() => IsAboutOpen = false;

    [RelayCommand]
    private void OpenNetwork()
    {
        if (IsNetworkOpen)
            return;
        IsNetworkOpen = true;
        _ = _network.OnOpenedAsync();
    }

    [RelayCommand]
    private void CloseNetwork()
    {
        if (!IsNetworkOpen)
            return;
        IsNetworkOpen = false;
        _network.OnClosed();
    }

    partial void OnIsNetworkOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEventSelected));
        OnNetworkOverlayChanged(value);
    }

    // The role changed (host switched on/off, station connected/disconnected). Only a switch into or out of the
    // station role changes WHOSE competitions are listed: drop the session and re-show the picker, which now reads
    // the host's list (or the local one again). Hosting keeps the local data, so the open competition stays.
    private void OnRoleChanged()
    {
        var role = _mode.Role;
        RefreshRoleIndicator();
        if (_initializing || role == _lastRole)
        {
            _lastRole = role;
            return;
        }
        var wasStation = _lastRole == WorkspaceRole.Station;
        _lastRole = role;
        if (!wasStation && role != WorkspaceRole.Station)
            return;

        _log.Action(role == WorkspaceRole.Station
            ? $"Network: now a station of '{_mode.Station?.HostName}'"
            : "Network: back to local data");
        _dashboard.StopAutoRefresh();
        _session.Clear();
        _ = ShowSelectionSafelyAsync(role == WorkspaceRole.Station ? _client.HostCurrentCompetition : null);
    }

    // After a station connects it lands in the competition and day the host has open; the picker shows only when
    // the host has none open (or it is not in the list).
    private async Task ShowSelectionSafelyAsync((string Identifier, int? DayNumber)? openLikeHost = null)
    {
        try
        {
            await ShowSelectionAsync();
            if (openLikeHost is { } target && await _selection.TryOpenAsync(target.Identifier, target.DayNumber))
                _log.Action($"Network: opened the host's competition '{target.Identifier}'");
        }
        catch (Exception ex)
        {
            // The busy service has already logged a store failure; the picker stays with its previous list.
            _log.Error("Competition list after a role change", ex);
            CurrentView = _selection;
        }
    }

    private void RefreshRoleIndicator()
    {
        OnPropertyChanged(nameof(RoleIndicatorText));
        OnPropertyChanged(nameof(IsRoleIndicatorVisible));
        OnPropertyChanged(nameof(IsStation));
        OnPropertyChanged(nameof(ShowDebugSnapshot));
        OnPropertyChanged(nameof(WindowTitle));
    }

    /// <summary>True once the network was shut down for exit (the window's Closing handler then lets the close through).</summary>
    public bool NetworkShutdownDone => _networkShutdownDone;

    /// <summary>Stops the host / leaves the host before exit, best-effort and bounded to ~2 s.</summary>
    public async Task ShutdownNetworkAsync()
    {
        if (_networkShutdownDone)
            return;
        _networkShutdownDone = true;
        // The exit copy of the automatic backups first: a station downloads it from the host, which it is about to leave.
        try
        {
            await Task.Run(() => _autoBackup.BackupOnExit(TimeSpan.FromSeconds(15)));
        }
        catch (Exception ex)
        {
            _log.Error("Auto-backup on exit", ex);
        }
        try
        {
            await _network.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex)
        {
            _log.Error("Network shutdown on exit", ex);
        }
    }

    private bool CanChangeEvent() => _session.HasSelection;

    /// <summary>Exposed so the main window can hand the flow its file picker (needs the window's StorageProvider).</summary>
    public Services.IEventArchiveFlow ArchiveFlow => _archiveFlow;

    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private Task ChangeEventAsync() => ChangeEventInternalAsync();

    private readonly Services.ResultsDebugSnapshot _resultsSnapshot;

    /// <summary>True in a Debug build — shows developer-only menu items (results snapshot).</summary>
#if DEBUG
    public bool IsDebugBuild => true;
#else
    public bool IsDebugBuild => false;
#endif

    // Debug: writes the computed results of every day to events/<id>/_debug/results-*.json for diffing.
    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task WriteResultsSnapshotAsync()
    {
        var path = await _resultsSnapshot.WriteAsync();
        // Developer tool: reveal the written file in the file manager rather than a localized dialog.
        Services.FileReveal.TryReveal(path);
    }

    // Exports the currently-open competition to a single archive file (File → Export competition).
    [RelayCommand(CanExecute = nameof(CanChangeEvent))]
    private async Task ExportCompetitionAsync()
    {
        var current = _session.CurrentEvent;
        if (current is null)
            return;

        await _archiveFlow.ExportAsync(current);
    }

    // Imports a competition archive as a new competition (File → Import competition). Available even
    // with no competition open; on success the imported competition opens straight away.
    [RelayCommand]
    private Task ImportCompetitionAsync() => AfterImportAsync(_archiveFlow.ImportAsync);

    /// <summary>
    /// Imports an archive file the app was launched with (a double-clicked <c>.opyx</c>) — the same flow as
    /// File → Import competition, starting from the given file instead of the open-file dialog.
    /// </summary>
    /// <summary>Imports a competition archive and opens it; true when it was imported.</summary>
    public Task<bool> ImportCompetitionFileAsync(string path) => AfterImportAsync(() => _archiveFlow.ImportFileAsync(path));

    private async Task<bool> AfterImportAsync(Func<Task<BusinessLogic.Models.EventSummary?>> import)
    {
        IsSettingsOpen = false;
        var imported = await import();
        if (imported is null)
            return false;

        // Open it on its first day straight from the import's summary — the competition list is read again whenever
        // it is shown, so there is no need to read every competition for it now. If it cannot be opened (no days),
        // the user lands on the list.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        _dashboard.StopAutoRefresh();
        _session.Clear();
        if (await _selection.OpenAsync(imported, dayNumber: null))
            _log.Action($"Opened the imported competition '{imported.Identifier}'");
        else
            await ShowSelectionAsync();
        _log.Info($"Archive import: opened in {clock.ElapsedMilliseconds} ms.");
        return true;
    }

    private async Task ChangeEventInternalAsync()
    {
        IsSettingsOpen = false;
        // Leaving the shell for the selection screen doesn't change SelectedPage, so stop the
        // dashboard's auto-refresh explicitly — otherwise it would keep polling a hidden page.
        _dashboard.StopAutoRefresh();
        _session.Clear();
        await ShowSelectionAsync();
    }

    [RelayCommand]
    private async Task ExitAsync()
    {
        await ShutdownNetworkAsync();
        if (Avalonia.Application.Current?.ApplicationLifetime
            is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        // SessionChanged can be raised on a pool thread (session writes run inside RunAsync); this
        // handler touches commands and CurrentView, so hop to the UI thread before doing anything.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnSessionChanged(sender, e));
            return;
        }

        // On a station the identifier names the competition on the host (for its version poll / log batches).
        _client.NotifyCurrentEvent(_session.CurrentEvent?.Identifier);

        ChangeEventCommand.NotifyCanExecuteChanged();
        ExportCompetitionCommand.NotifyCanExecuteChanged();
        WriteResultsSnapshotCommand.NotifyCanExecuteChanged();
        OpenCompetitionInfoCommand.NotifyCanExecuteChanged();
        OpenCompetitionDaysCommand.NotifyCanExecuteChanged();
        OpenControlPointsCommand.NotifyCanExecuteChanged();
        OpenGroupsCommand.NotifyCanExecuteChanged();
        OpenChipsCommand.NotifyCanExecuteChanged();
        OpenFinishReadCommand.NotifyCanExecuteChanged();
        OpenBackupsCommand.NotifyCanExecuteChanged();
        OpenParticipantsCommand.NotifyCanExecuteChanged();
        OpenRegionsCommand.NotifyCanExecuteChanged();
        OpenRelayTeamsCommand.NotifyCanExecuteChanged();
        OpenRogaineTeamsCommand.NotifyCanExecuteChanged();
        OpenTeamRankingsCommand.NotifyCanExecuteChanged();
        OpenNumberVariantsCommand.NotifyCanExecuteChanged();
        OpenMapCountsCommand.NotifyCanExecuteChanged();
        OpenClubsCommand.NotifyCanExecuteChanged();
        OpenDusshCommand.NotifyCanExecuteChanged();
        OpenRanksCommand.NotifyCanExecuteChanged();
        OpenPointsCommand.NotifyCanExecuteChanged();
        OpenEntryFeesCommand.NotifyCanExecuteChanged();
        OpenProtocolsCommand.NotifyCanExecuteChanged();
        OpenSummaryProtocolCommand.NotifyCanExecuteChanged();
        OpenTeamStandingsCommand.NotifyCanExecuteChanged();
        OpenStartProtocolCommand.NotifyCanExecuteChanged();
        OpenStartProtocolJudgesCommand.NotifyCanExecuteChanged();
        OpenOnlineResultsCommand.NotifyCanExecuteChanged();
        OpenMonitorResultsCommand.NotifyCanExecuteChanged();
        OpenSplitsExportCommand.NotifyCanExecuteChanged();
        OpenIofExportCommand.NotifyCanExecuteChanged();
        OpenIofStartListCommand.NotifyCanExecuteChanged();
        OpenDrawCommand.NotifyCanExecuteChanged();
        OpenStartDrawCommand.NotifyCanExecuteChanged();
        OpenClassicDrawCommand.NotifyCanExecuteChanged();
        OpenMassStartDrawCommand.NotifyCanExecuteChanged();
        OpenDayReadinessCommand.NotifyCanExecuteChanged();
        OpenActionLogCommand.NotifyCanExecuteChanged();
        OpenPluginsCommand.NotifyCanExecuteChanged();
        OpenPluginSettingsCommand.NotifyCanExecuteChanged();
        OpenPluginReportCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsEventSelected));
        OnPropertyChanged(nameof(WindowTitle));
        RefreshRelayMenuAsync().Forget();

        if (_session.HasSelection)
            ShowShell();
    }

    partial void OnIsSettingsOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEventSelected));
        RaiseLevels();
    }

    private async Task ShowSelectionAsync()
    {
        // Fetch the list off the UI thread, then populate the collection and swap views on it.
        var events = await _busy.RunAsync(() => _selection.FetchEventsAsync());
        _selection.Populate(events);
        CurrentView = _selection;
    }

    private void ShowCreate()
    {
        _create.Reset();
        CurrentView = _create;
    }

    private void ShowShell()
    {
        CurrentView = _shell;
        // On entering the shell the dashboard is usually the already-selected page, so SelectedPage
        // won't change and the PropertyChanged handler won't fire — kick off its auto-refresh here.
        if (ReferenceEquals(_shell.SelectedPage, _dashboard))
            _dashboard.StartAutoRefresh();
    }
}

/// <summary>One switched-on plugin in the «Плагіни» menu.</summary>
public sealed record PluginMenuEntry(string Id, string Name)
{
    /// <summary>The plugin's reports; with any, the plugin's item is a submenu (settings + reports).</summary>
    public IReadOnlyList<PluginReportMenuEntry> Reports { get; init; } = [];
}

/// <summary>One plugin report in its plugin's submenu: its id and translated name.</summary>
public sealed record PluginReportMenuEntry(string Id, string Name);
