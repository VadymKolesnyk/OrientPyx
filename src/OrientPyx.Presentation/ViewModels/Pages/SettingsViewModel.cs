using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

public sealed partial class SettingsViewModel : PageViewModelBase
{
    private readonly IAppSettingsService _settings;
    private readonly IUiScaleService _uiScale;
    private readonly IBusyService _busy;
    private readonly IUpdateService _updates;
    private readonly IEventsFolderChoice _eventsFolder;
    private readonly IArchiveAssociation _archives;

    [ObservableProperty]
    private string _eventsPath = string.Empty;

    [ObservableProperty]
    private bool _pathsSaved;

    // Why the entered competitions folder was refused; None = nothing to say.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPathsProblem), nameof(PathsProblemText))]
    private EventsFolderProblem _pathsProblem;

    public bool HasPathsProblem => PathsProblem != EventsFolderProblem.None;

    public string PathsProblemText => HasPathsProblem ? Localization.Get($"EventsFolder.Problem.{PathsProblem}") : string.Empty;

    // The folder in use, which «Зберегти шляхи» never refuses.
    private string _loadedEventsPath = string.Empty;

    partial void OnEventsPathChanged(string value)
    {
        PathsProblem = EventsFolderProblem.None;
        PathsSaved = false;
    }

    public SettingsViewModel(
        ILocalizationService localization,
        IAppSettingsService settings,
        IUiScaleService uiScale,
        IBusyService busy,
        IUpdateService updates,
        McpSettingsViewModel mcp,
        StationReadoutService stationReadout,
        IEventsFolderChoice eventsFolder,
        IArchiveAssociation archives)
        : base(localization)
    {
        _stationReadout = stationReadout;
        _eventsFolder = eventsFolder;
        _archives = archives;
        localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ArchivesText));
            OnPropertyChanged(nameof(PathsProblemText));
        };
        Mcp = mcp;
        Mcp.Reload();
        _settings = settings;
        _uiScale = uiScale;
        _busy = busy;
        _updates = updates;
        _ = LoadPathsAsync();
        _ = LoadReadoutTypeAsync();
    }

    /// <summary>The «Асистент (MCP)» block.</summary>
    public McpSettingsViewModel Mcp { get; }

    // --- Updates

    /// <summary>The running app version (e.g. "1.4.0"), or "—" for a dev/xcopy build.</summary>
    public string AppVersion =>
        System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "—";

    /// <summary>Whether the «check for updates» control is meaningful (only for installed builds).</summary>
    public bool CanCheckForUpdates => _updates.IsInstalled;

    /// <summary>Status line under the update button: available version, "up to date", or an error hint.</summary>
    [ObservableProperty]
    private string _updateStatus = string.Empty;

    // Set once a check finds a newer version, so the button flips to «download & restart».
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingUpdate))]
    private string? _availableVersion;

    public bool HasPendingUpdate => AvailableVersion is not null;

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (!_updates.IsInstalled)
            return;

        UpdateStatus = Localization.Get("Page.Settings.Update.Checking");
        var version = await _updates.CheckForUpdateAsync();
        AvailableVersion = version;
        UpdateStatus = version is null
            ? Localization.Get("Page.Settings.Update.UpToDate")
            : string.Format(Localization.Get("Page.Settings.Update.Available"), version);
    }

    [RelayCommand]
    private async Task DownloadUpdateAsync()
    {
        if (AvailableVersion is null)
            return;

        UpdateStatus = Localization.Get("Page.Settings.Update.Downloading");
        var ok = await _updates.DownloadAndRestartAsync();
        // On success the process restarts and never reaches here; a false means it failed and we stay.
        if (!ok)
            UpdateStatus = Localization.Get("Page.Settings.Update.Failed");
    }

    // --- «Файли .opyx»: which program opens competition archives

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArchivesText), nameof(ArchivesLinked), nameof(CanCheckArchives), nameof(CanLinkArchives))]
    private ArchiveAssociationStatus _archivesStatus = new(ArchiveAssociationState.Unavailable);

    // «Прив'язати» was pressed and the system still opens archives with something else.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArchivesText))]
    private bool _archivesLinkRefused;

    public bool ArchivesLinked => ArchivesStatus.State == ArchiveAssociationState.ThisProgram;

    public bool CanCheckArchives => ArchivesStatus.State != ArchiveAssociationState.Unavailable;

    public bool CanLinkArchives => ArchivesStatus.State is ArchiveAssociationState.Other or ArchiveAssociationState.None;

    public string ArchivesText
    {
        get
        {
            var text = string.Format(Localization.Get($"Settings.Archives.State.{ArchivesStatus.State}"), ArchivesStatus.Handler);
            return ArchivesLinkRefused
                ? text + Environment.NewLine + Localization.Get(OperatingSystem.IsMacOS() ? "Settings.Archives.Refused.Mac" : "Settings.Archives.Refused.Windows")
                : text;
        }
    }

    [RelayCommand]
    private async Task CheckArchivesAsync()
    {
        var status = await _archives.CheckAsync();
        ArchivesLinkRefused = false;
        ArchivesStatus = status;
    }

    [RelayCommand]
    private async Task LinkArchivesAsync()
    {
        var status = await _archives.AssociateAsync();
        ArchivesStatus = status;
        ArchivesLinkRefused = CanLinkArchives;
    }

    // --- Readout type (timing system)

    // Guards the setter while LoadReadoutTypeAsync applies the stored value, so it doesn't persist during load.
    private bool _loadingReadoutType;

    /// <summary>The selected timing-system readout format; setting it persists immediately.</summary>
    [ObservableProperty]
    private ReadoutType _readoutType = ReadoutType.SportIdent;

    /// <summary>Radio-button bindings for the two formats (two-way; the checked one sets ReadoutType).</summary>
    public bool IsSportIdent
    {
        get => ReadoutType == ReadoutType.SportIdent;
        set { if (value) ReadoutType = ReadoutType.SportIdent; }
    }

    public bool IsSportTime
    {
        get => ReadoutType == ReadoutType.SportTime;
        set { if (value) ReadoutType = ReadoutType.SportTime; }
    }

    partial void OnReadoutTypeChanged(ReadoutType value)
    {
        OnPropertyChanged(nameof(IsSportIdent));
        OnPropertyChanged(nameof(IsSportTime));
        if (!_loadingReadoutType)
            SaveReadoutTypeAsync(value).Forget();
    }

    // Persists the timing system, then lets the station link follow it (a station reads only for SPORTident).
    private async Task SaveReadoutTypeAsync(ReadoutType value)
    {
        await _settings.SaveReadoutTypeAsync(value);
        await _stationReadout.RefreshAsync();
    }

    private readonly StationReadoutService _stationReadout;

    private async Task LoadReadoutTypeAsync()
    {
        var stored = await _settings.GetReadoutTypeAsync();
        _loadingReadoutType = true;
        try { ReadoutType = stored; }
        finally { _loadingReadoutType = false; }
    }

    public override string NavKey => "Nav.Settings";
    public override string TitleKey => "Page.Settings.Title";
    public override string TextKey => "Page.Settings.Text";

    public double MinFontScale => _settings.MinFontScale;
    public double MaxFontScale => _settings.MaxFontScale;

    /// <summary>Font scale slider value. Setting it applies live and persists.</summary>
    public double FontScale
    {
        get => _uiScale.Scale;
        set
        {
            if (Math.Abs(_uiScale.Scale - value) < 0.0001)
                return;

            _uiScale.SetScaleAsync(value).Forget();
            OnPropertyChanged();
            OnPropertyChanged(nameof(FontScalePercent));
        }
    }

    /// <summary>Human-friendly label, e.g. "120%".</summary>
    public string FontScalePercent => $"{Math.Round(_uiScale.Scale * 100)}%";

    [RelayCommand]
    private void SetLanguage(string cultureName)
    {
        Localization.SetLanguage(CultureInfo.GetCultureInfo(cultureName));
        // Persist so the choice is restored on the next launch.
        _ = _settings.SaveLanguageAsync(cultureName);
    }

    [RelayCommand]
    private async Task SavePathsAsync()
    {
        // Blank = back to the default folder; the folder in use is not questioned.
        var path = EventsPath.Trim();
        if (path.Length > 0 && path != _loadedEventsPath)
        {
            var problem = await Task.Run(() => _eventsFolder.Check(path));
            if (problem != EventsFolderProblem.None)
            {
                PathsSaved = false;
                PathsProblem = problem;
                return;
            }
        }

        await _busy.RunAsync(() =>
            _settings.SavePathsAsync(new AppPaths { EventsPath = path }));
        PathsProblem = EventsFolderProblem.None;
        PathsSaved = true;
    }

    private async Task LoadPathsAsync()
    {
        var paths = await _settings.GetPathsAsync();
        _loadedEventsPath = paths.EventsPath;
        EventsPath = paths.EventsPath;
    }
}
