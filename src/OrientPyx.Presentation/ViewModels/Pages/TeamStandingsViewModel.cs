using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Протоколи → Загальнокомандний залік» (docs/team-standings-plan.md, stage 4): the competition's team standings —
/// a list on the left (new, rename, delete, «Заповнити за регламентом»), the selected one's teams, groups, days and
/// regulations' numbers, and on the right its document («Підсумковий протокол загальнокомандних результатів» or the
/// «Командний (списочний) протокол») as the shared protocol preview, exported to Word. Every change is saved to the
/// competition at once (one JSON row, <see cref="ICompetitionEditorService.SaveTeamStandingsSettingsAsync"/>); the data
/// is every day's protocol results (<see cref="ICompetitionEditorService.GetTeamStandingsDataAsync"/>), reloaded when
/// another station changes them.
/// </summary>
public sealed partial class TeamStandingsViewModel : PageViewModelBase, IProtocolPreviewHost
{
    /// <summary>The on-screen preview shows at most this many rows (≈10 A4 pages); the Word export always has every row.</summary>
    public const int PreviewRowCap = 200;

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly ITeamStandingsBuilder _builder;
    private readonly IResultProtocolWriter _writer;
    private readonly ISummaryProtocolWriter _listWriter;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;

    // Suppresses write-backs while a standing is put on screen.
    private bool _applying;

    // A typed setting (the name, «Макс. учасників») rebuilds the preview once the typing pauses, not on every key.
    private DispatcherTimer? _typingRefresh;

    private TeamStandingsSettings _settings = new();
    private TeamStandingsData _data = TeamStandingsData.Empty;
    private CompetitionInfo? _info;
    private IReadOnlyList<EventDay> _days = [];

    public TeamStandingsViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        ITeamStandingsBuilder builder,
        IResultProtocolWriter writer,
        ISummaryProtocolWriter listWriter,
        IBusyService busy,
        IDialogService dialogs,
        IExportFileSaver fileSaver,
        IDataChangeBus bus,
        IWorkspaceMode mode)
        : base(localization)
    {
        _editor = editor;
        _session = session;
        _builder = builder;
        _writer = writer;
        _listWriter = listWriter;
        _busy = busy;
        _dialogs = dialogs;
        FileSaver = fileSaver;

        // The protocols' areas, plus what names a team (regions, clubs, ДЮСШ) — see ReloadAsync.
        ObserveData(bus, session, mode,
            DataArea.Participants, DataArea.ParticipantDays, DataArea.Readouts, DataArea.Groups, DataArea.GroupDaySettings,
            DataArea.ControlPoints, DataArea.CourseVariants, DataArea.Relay, DataArea.Days, DataArea.Settings,
            DataArea.CustomFields, DataArea.Competition, DataArea.AppData, DataArea.Regions, DataArea.Clubs, DataArea.Dusshes);

        // Every day is computed: only while the page is shown (opening it from the menu loads it anew).
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsActive)
                LoadAsync().Forget();
        });
        // The document's captions follow the language.
        Localization.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsActive && SelectedStanding is not null)
                ApplyStanding(SelectedStanding.Standing);
        });

        TeamByOptions =
        [
            new(TeamBy.Region, "TeamStandings.TeamBy.Region", localization),
            new(TeamBy.Club, "TeamStandings.TeamBy.Club", localization),
            new(TeamBy.Dussh, "TeamStandings.TeamBy.Dussh", localization),
        ];
        TieBreakOptions =
        [
            new(TeamTieBreak.TeamResultsThenIndividual, "TeamStandings.TieBreak.TeamResultsThenIndividual", localization),
            new(TeamTieBreak.PlacesSequence, "TeamStandings.TieBreak.PlacesSequence", localization),
            new(TeamTieBreak.PlacesSequenceOnDay, "TeamStandings.TieBreak.PlacesSequenceOnDay", localization),
        ];
        DocumentOptions =
        [
            new(TeamStandingDocumentKind.Summary, "TeamStandings.Document.Summary", localization),
            new(TeamStandingDocumentKind.List, "TeamStandings.Document.List", localization),
        ];
    }

    public override string NavKey => "Nav.TeamStandings";
    public override string TitleKey => "Page.TeamStandings.Title";
    public override string TextKey => "Page.TeamStandings.Text";
    public override string HelpKeyPrefix => "Help.TeamStandings";

    // Lucide "trophy".
    public override string IconData =>
        "M6 9H4.5a2.5 2.5 0 0 1 0-5H6 M18 9h1.5a2.5 2.5 0 0 0 0-5H18 M4 22h16 M10 14.66V17c0 .55-.47.98-.97 1.21C7.85 18.75 7 20.24 7 22 M14 14.66V17c0 .55.47.98.97 1.21C16.15 18.75 17 20.24 17 22 M18 2H6v7a6 6 0 0 0 12 0V2Z";

    /// <summary>Writes the export to the file the user picked (handles a target locked by Word). Used by the view.</summary>
    public IExportFileSaver FileSaver { get; }

    // ── The standings

    public ObservableCollection<TeamStandingItemViewModel> Standings { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStanding))]
    private TeamStandingItemViewModel? _selectedStanding;

    public bool HasStanding => SelectedStanding is not null;

    [ObservableProperty]
    private string _standingName = string.Empty;

    // ── Teams

    public IReadOnlyList<LocalizedChoice<TeamBy>> TeamByOptions { get; }

    [ObservableProperty]
    private LocalizedChoice<TeamBy>? _selectedTeamBy;

    [ObservableProperty]
    private bool _useTeamNumber;

    /// <summary>«Макс. учасників у команді»: blank = no limit.</summary>
    [ObservableProperty]
    private string _maxMembersText = string.Empty;

    // ── Groups and days

    public ObservableCollection<TeamStandingGroupItemViewModel> Groups { get; } = [];

    public ObservableCollection<TeamStandingDayItemViewModel> Days { get; } = [];

    public bool HasMultipleDays => Days.Count > 1;

    // ── Counting

    [ObservableProperty]
    private int _individualCount;

    [ObservableProperty]
    private int _teamResultCount;

    /// <summary>«Кращих естафетних команд за день» only matters — and is shown — when a counted day has a relay or a
    /// team rogaine in one of the standing's groups.</summary>
    [ObservableProperty]
    private bool _hasTeamDays;

    public IReadOnlyList<LocalizedChoice<TeamTieBreak>> TieBreakOptions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTieBreakOnDay))]
    private LocalizedChoice<TeamTieBreak>? _selectedTieBreak;

    public bool IsTieBreakOnDay => SelectedTieBreak?.Value == TeamTieBreak.PlacesSequenceOnDay;

    public ObservableCollection<TeamStandingDayItemViewModel> TieBreakDayOptions { get; } = [];

    [ObservableProperty]
    private TeamStandingDayItemViewModel? _selectedTieBreakDay;

    // ── Document

    public IReadOnlyList<LocalizedChoice<TeamStandingDocumentKind>> DocumentOptions { get; }

    [ObservableProperty]
    private LocalizedChoice<TeamStandingDocumentKind>? _selectedDocument;

    [ObservableProperty]
    private bool _isLandscape;

    [ObservableProperty]
    private bool _tableBorders;

    [ObservableProperty]
    private bool _pageFooter;

    [ObservableProperty]
    private bool _publishOnline;

    // ── Header text (blank → the placeholder: the competition's own value)

    [ObservableProperty] private string _competitionName = string.Empty;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _subtitle = string.Empty;
    [ObservableProperty] private string _venue = string.Empty;
    [ObservableProperty] private string _competitionType = string.Empty;
    [ObservableProperty] private string _dateText = string.Empty;

    [ObservableProperty] private string _competitionNamePlaceholder = string.Empty;
    [ObservableProperty] private string _titlePlaceholder = string.Empty;
    [ObservableProperty] private string _subtitlePlaceholder = string.Empty;
    [ObservableProperty] private string _venuePlaceholder = string.Empty;
    [ObservableProperty] private string _dateTextPlaceholder = string.Empty;

    // ── The document as the page shows it

    /// <summary>A new instance per build (the view re-binds its table to it). It carries the sheet's orientation, the
    /// standing's name line and «empty» for both documents; the table only for the summary.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSummaryTable))]
    private ProtocolPreviewViewModel _preview = new();

    /// <summary>The «Командний (списочний) протокол» as the preview shows it (its first rows); null for the summary.</summary>
    [ObservableProperty]
    private SummaryProtocolDocument? _listPreview;

    /// <summary>«…перші N рядків із M» under the list preview's last row; blank when it shows them all.</summary>
    public string ListPreviewNote { get; private set; } = string.Empty;

    /// <summary>True when the document is the list protocol (the page shows its table instead of the summary's).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSummaryTable))]
    private bool _isListDocument;

    /// <summary>The summary document's table is on the sheet (the list has a table of its own; an empty table would still
    /// add its top margin above it).</summary>
    public bool ShowSummaryTable => !IsListDocument && !Preview.IsEmpty;

    /// <summary>What the standing warns about («група без правила очок», «команда понад N учасників» + «поза конкурсом»).</summary>
    public ObservableCollection<TeamStandingWarningItemViewModel> Warnings { get; } = [];

    public bool HasWarnings => Warnings.Count > 0;

    /// <inheritdoc />
    protected override Task ReloadAsync(CancellationToken cancellationToken = default) => LoadAsync();

    public async Task LoadAsync()
    {
        if (_session.CurrentEvent is null)
        {
            _settings = new TeamStandingsSettings();
            _data = TeamStandingsData.Empty;
            FillStandings(null);
            return;
        }

        var (days, info, settings, data) = await _busy.RunAsync(async () =>
        {
            var d = await _editor.GetDaysAsync();
            var i = await _editor.GetInfoAsync();
            var s = await _editor.GetTeamStandingsSettingsAsync();
            var x = await _editor.GetTeamStandingsDataAsync(d.Select(day => day.Id).ToList());
            return (d, i, s, x);
        });
        _days = days;
        _info = info;
        _settings = settings;
        _data = data;
        FillStandings(SelectedStanding?.Standing.Id ?? settings.SelectedId);
    }

    // Lists the standings and puts the one with the given id (else the first) on screen.
    private void FillStandings(Guid? selectId)
    {
        _applying = true;
        try
        {
            Standings.Clear();
            foreach (var standing in _settings.Standings)
                Standings.Add(new TeamStandingItemViewModel(standing));
            SelectedStanding = Standings.FirstOrDefault(s => s.Standing.Id == selectId) ?? Standings.FirstOrDefault();
        }
        finally
        {
            _applying = false;
        }
        if (SelectedStanding is { } selected)
            ApplyStanding(selected.Standing);
        else
            ShowNothing();
    }

    partial void OnSelectedStandingChanged(TeamStandingItemViewModel? value)
    {
        if (_applying)
            return;
        _settings.SelectedId = value?.Standing.Id;
        if (value is not null)
            ApplyStanding(value.Standing);
        else
            ShowNothing();
        Save();
    }

    // Puts a standing's settings on screen and shows its document.
    private void ApplyStanding(TeamStanding standing)
    {
        _applying = true;
        try
        {
            StandingName = standing.Name;
            SelectedTeamBy = TeamByOptions.FirstOrDefault(o => o.Value == standing.TeamBy) ?? TeamByOptions[0];
            UseTeamNumber = standing.UseTeamNumber;
            MaxMembersText = standing.MaxMembers?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            IndividualCount = standing.IndividualCount;
            TeamResultCount = standing.TeamResultCount;
            SelectedTieBreak = TieBreakOptions.FirstOrDefault(o => o.Value == standing.TieBreak) ?? TieBreakOptions[0];
            SelectedDocument = DocumentOptions.FirstOrDefault(o => o.Value == standing.Document) ?? DocumentOptions[0];
            IsLandscape = standing.Orientation == ProtocolOrientation.Landscape;
            TableBorders = standing.TableBorders;
            PageFooter = standing.PageFooter;
            PublishOnline = standing.PublishOnline;
            CompetitionName = standing.CompetitionName;
            Title = standing.Title;
            Subtitle = standing.Subtitle;
            Venue = standing.Venue;
            CompetitionType = standing.CompetitionType;
            DateText = standing.DateText;

            Groups.Clear();
            var included = standing.GroupIds.ToHashSet();
            foreach (var group in _data.Groups.OrderBy(g => g.Order))
            {
                var item = new TeamStandingGroupItemViewModel(group.Id, group.Name, TeamDaysHint(group.Id), included.Contains(group.Id));
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(TeamStandingGroupItemViewModel.Included))
                        Commit();
                };
                Groups.Add(item);
            }

            Days.Clear();
            foreach (var day in standing.Days)
            {
                var item = new TeamStandingDayItemViewModel(day.DayId, day.DayNumber, DayLabel(day), day.Counted);
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(TeamStandingDayItemViewModel.Counted))
                    {
                        Commit();
                        FillTieBreakDays();
                    }
                };
                Days.Add(item);
            }
            OnPropertyChanged(nameof(HasMultipleDays));
            FillTieBreakDays(standing.TieBreakDayId);
        }
        finally
        {
            _applying = false;
        }
        ResolvePlaceholders();
        RefreshDocument();
    }

    // The counted days the tie-break can look at; the chosen one, else the first.
    private void FillTieBreakDays(Guid? select = null)
    {
        var keep = select ?? SelectedTieBreakDay?.DayId;
        var applying = _applying;
        _applying = true;
        try
        {
            TieBreakDayOptions.Clear();
            foreach (var day in Days.Where(d => d.Counted))
                TieBreakDayOptions.Add(day);
            SelectedTieBreakDay = TieBreakDayOptions.FirstOrDefault(d => d.DayId == keep) ?? TieBreakDayOptions.FirstOrDefault();
        }
        finally
        {
            _applying = applying;
        }
    }

    // «естафета, день 2; командна, день 3» — the days the group gives team results on.
    private string TeamDaysHint(Guid groupId)
    {
        var parts = new List<string>();
        foreach (var day in _data.Days.OrderBy(d => d.Number))
            foreach (var section in day.Sections.Where(s => s.GroupId == groupId))
            {
                var key = section.Competitors switch
                {
                    CompetitorModel.TeamWithLegs => "TeamStandings.Group.Relay",
                    CompetitorModel.Team => "TeamStandings.Group.Team",
                    _ => null
                };
                if (key is not null)
                    parts.Add(string.Format(CultureInfo.CurrentCulture, Localization.Get(key), day.Number));
            }
        return string.Join("; ", parts);
    }

    private string DayLabel(TeamStandingDay day)
    {
        var label = string.Format(CultureInfo.CurrentCulture, Localization.Get("TeamStandings.DayLabel"), day.DayNumber);
        return _days.FirstOrDefault(d => d.Id == day.DayId)?.Date is { } date
            ? $"{label} · {date:dd.MM.yyyy}"
            : label;
    }

    private void ShowNothing()
    {
        Groups.Clear();
        Days.Clear();
        TieBreakDayOptions.Clear();
        Warnings.Clear();
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasMultipleDays));
        HasTeamDays = false;
        ShowDocument(null);
    }

    // ── Edits: each one writes the standing back, rebuilds the document and saves (the header lines only save: the
    // preview shows them from these properties; a typed value rebuilds once the typing pauses)

    partial void OnStandingNameChanged(string value)
    {
        if (_applying || SelectedStanding is null)
            return;
        SelectedStanding.Name = value;
        CommitTyped();
    }

    partial void OnSelectedTeamByChanged(LocalizedChoice<TeamBy>? value) => Commit();
    partial void OnUseTeamNumberChanged(bool value) => Commit();
    partial void OnMaxMembersTextChanged(string value) => CommitTyped();
    partial void OnIndividualCountChanged(int value) => Commit();
    partial void OnTeamResultCountChanged(int value) => Commit();
    partial void OnSelectedTieBreakChanged(LocalizedChoice<TeamTieBreak>? value) => Commit();
    partial void OnSelectedTieBreakDayChanged(TeamStandingDayItemViewModel? value) => Commit();
    partial void OnPublishOnlineChanged(bool value) => Commit();
    partial void OnIsLandscapeChanged(bool value) => Commit();
    partial void OnTableBordersChanged(bool value) => Commit();
    partial void OnPageFooterChanged(bool value) => Commit();
    partial void OnCompetitionNameChanged(string value) => CommitHeader();
    partial void OnTitleChanged(string value) => CommitHeader();
    partial void OnSubtitleChanged(string value) => CommitHeader();
    partial void OnVenueChanged(string value) => CommitHeader();
    partial void OnCompetitionTypeChanged(string value) => CommitHeader();
    partial void OnDateTextChanged(string value) => CommitHeader();

    partial void OnSelectedDocumentChanged(LocalizedChoice<TeamStandingDocumentKind>? value)
    {
        if (_applying)
            return;
        Commit();
        ResolvePlaceholders();
    }

    private void Commit()
    {
        if (_applying || SelectedStanding?.Standing is not { } standing)
            return;
        _typingRefresh?.Stop();
        WriteBack(standing);
        RefreshDocument();
        Save();
    }

    // A header line: the preview's header is these properties, its table does not change — so no rebuild.
    private void CommitHeader()
    {
        if (_applying || SelectedStanding?.Standing is not { } standing)
            return;
        WriteBack(standing);
        Save();
    }

    private void CommitTyped()
    {
        if (_applying || SelectedStanding?.Standing is not { } standing)
            return;
        WriteBack(standing);
        Save();
        if (_typingRefresh is null)
        {
            _typingRefresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _typingRefresh.Tick += (_, _) =>
            {
                _typingRefresh.Stop();
                RefreshDocument();
            };
        }
        _typingRefresh.Stop();
        _typingRefresh.Start();
    }

    private void WriteBack(TeamStanding standing)
    {
        standing.Name = (StandingName ?? string.Empty).Trim();
        standing.TeamBy = SelectedTeamBy?.Value ?? TeamBy.Region;
        standing.UseTeamNumber = UseTeamNumber;
        standing.MaxMembers = int.TryParse(MaxMembersText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var max) && max > 0
            ? max
            : null;
        standing.IndividualCount = Math.Max(0, IndividualCount);
        standing.TeamResultCount = Math.Max(0, TeamResultCount);
        standing.TieBreak = SelectedTieBreak?.Value ?? TeamTieBreak.TeamResultsThenIndividual;
        standing.TieBreakDayId = SelectedTieBreakDay?.DayId;
        standing.GroupIds = Groups.Where(g => g.Included).Select(g => g.GroupId).ToList();
        standing.Days = Days.Select(d => new TeamStandingDay { DayId = d.DayId, DayNumber = d.Number, Counted = d.Counted }).ToList();
        standing.Document = SelectedDocument?.Value ?? TeamStandingDocumentKind.Summary;
        standing.Orientation = IsLandscape ? ProtocolOrientation.Landscape : ProtocolOrientation.Portrait;
        standing.TableBorders = TableBorders;
        standing.PageFooter = PageFooter;
        standing.PublishOnline = PublishOnline;
        standing.CompetitionName = (CompetitionName ?? string.Empty).Trim();
        standing.Title = (Title ?? string.Empty).Trim();
        standing.Subtitle = (Subtitle ?? string.Empty).Trim();
        standing.Venue = (Venue ?? string.Empty).Trim();
        standing.CompetitionType = (CompetitionType ?? string.Empty).Trim();
        standing.DateText = (DateText ?? string.Empty).Trim();
    }

    // Saves a copy (the page keeps editing its own objects while the write runs on the thread pool).
    private void Save()
    {
        if (_session.CurrentEvent is null)
            return;
        var copy = JsonSerializer.Deserialize<TeamStandingsSettings>(JsonSerializer.Serialize(_settings)) ?? new TeamStandingsSettings();
        _editor.SaveTeamStandingsSettingsAsync(copy).Forget();
    }

    // ── Commands

    [RelayCommand]
    private void AddStanding() => AddStanding(Localization.Get("TeamStandings.NewName"));

    private TeamStanding AddStanding(string name)
    {
        var standing = new TeamStanding
        {
            Name = name,
            Days = _days.OrderBy(d => d.Number)
                .Select(d => new TeamStandingDay { DayId = d.Id, DayNumber = d.Number, Counted = true })
                .ToList(),
        };
        _settings.Standings.Add(standing);
        var item = new TeamStandingItemViewModel(standing);
        Standings.Add(item);
        SelectedStanding = item;
        return standing;
    }

    [RelayCommand]
    private async Task DeleteStandingAsync()
    {
        if (SelectedStanding is not { } item)
            return;
        var confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(Localization,
            "TeamStandings.Delete.Title", "TeamStandings.Delete.Message")
        {
            MessageArgs = [item.Name]
        });
        if (!confirmed)
            return;
        var index = Standings.IndexOf(item);
        _settings.Standings.Remove(item.Standing);
        Standings.Remove(item);
        SelectedStanding = Standings.Count == 0 ? null : Standings[Math.Clamp(index, 0, Standings.Count - 1)];
        Save();
    }

    /// <summary>«Заповнити за регламентом»: fills the selected standing (a new one when there is none) from a template —
    /// the numbers and the groups only; the groups' points rules stay as they are.</summary>
    [RelayCommand]
    private void ApplyTemplate(string? template)
    {
        if (!Enum.TryParse<TeamStandingTemplate>(template, out var kind))
            return;
        var name = Localization.Get($"TeamStandings.Template.{kind}");
        var standing = SelectedStanding?.Standing ?? AddStanding(name);
        TeamStandingTemplates.Apply(standing, kind, _data.Groups);
        // A standing still called «Новий залік» takes the template's name.
        if (standing.Name.Length == 0 || standing.Name == Localization.Get("TeamStandings.NewName"))
            standing.Name = name;
        SelectedStanding!.Name = standing.Name;
        ApplyStanding(standing);
        Save();
    }

    [RelayCommand]
    private void SelectAllGroups() => SetAllGroups(true);

    [RelayCommand]
    private void SelectNoGroups() => SetAllGroups(false);

    private void SetAllGroups(bool included)
    {
        _applying = true;
        try
        {
            foreach (var group in Groups)
                group.Included = included;
        }
        finally
        {
            _applying = false;
        }
        Commit();
    }

    [RelayCommand]
    private void MoveDayUp(TeamStandingDayItemViewModel? item) => MoveDay(item, -1);

    [RelayCommand]
    private void MoveDayDown(TeamStandingDayItemViewModel? item) => MoveDay(item, 1);

    private void MoveDay(TeamStandingDayItemViewModel? item, int by)
    {
        if (item is null)
            return;
        var from = Days.IndexOf(item);
        var to = from + by;
        if (from < 0 || to < 0 || to >= Days.Count)
            return;
        Days.Move(from, to);
        Commit();
        FillTieBreakDays();
    }

    [RelayCommand] private void IncrementIndividual() => IndividualCount++;
    [RelayCommand] private void DecrementIndividual() => IndividualCount = Math.Max(0, IndividualCount - 1);
    [RelayCommand] private void IncrementTeamResults() => TeamResultCount++;
    [RelayCommand] private void DecrementTeamResults() => TeamResultCount = Math.Max(0, TeamResultCount - 1);

    // ── The document

    private void ResolvePlaceholders()
    {
        var name = !string.IsNullOrWhiteSpace(_info?.Name) ? _info!.Name : _session.CurrentEvent?.Name;
        CompetitionNamePlaceholder = name?.Trim() ?? string.Empty;
        SubtitlePlaceholder = _info?.Organisation?.Trim() ?? string.Empty;
        VenuePlaceholder = _info?.Venue?.Trim() ?? string.Empty;
        TitlePlaceholder = Localization.Get(SelectedDocument?.Value == TeamStandingDocumentKind.List
            ? "TeamStandings.ListTitle"
            : "TeamStandings.SummaryTitle");

        // The span of the counted days, else the competition's start.
        var counted = Days.Where(d => d.Counted).Select(d => d.DayId).ToHashSet();
        var dates = _days.Where(d => counted.Contains(d.Id) && d.Date is not null).Select(d => d.Date!.Value).OrderBy(d => d).ToList();
        DateTextPlaceholder = dates.Count >= 2
            ? $"{dates[0]:dd.MM.yyyy} - {dates[^1]:dd.MM.yyyy}"
            : dates.Count == 1
                ? dates[0].ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                : _info?.StartDate is { } start ? start.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : string.Empty;
    }

    private TeamStandingsHeader Header() => new(
        Subtitle: Resolved(Subtitle, SubtitlePlaceholder),
        CompetitionName: Resolved(CompetitionName, CompetitionNamePlaceholder),
        Title: (Title ?? string.Empty).Trim(),
        DateText: Resolved(DateText, DateTextPlaceholder),
        CompetitionType: (CompetitionType ?? string.Empty).Trim(),
        Venue: Resolved(Venue, VenuePlaceholder));

    private static string Resolved(string? typed, string placeholder) =>
        string.IsNullOrWhiteSpace(typed) ? placeholder : typed.Trim();

    private void RefreshDocument()
    {
        var standing = SelectedStanding?.Standing;
        var result = standing is null ? TeamStandingResult.Empty : _builder.Build(standing, _data);
        ShowWarnings(result);
        HasTeamDays = standing is not null && GivesTeamResults(standing);
        if (standing is null)
            ShowDocument(null);
        else if (standing.Document == TeamStandingDocumentKind.List)
            ShowList(TeamStandingsDocumentBuilder.BuildList(standing, result, Header(), _data.Officials, CreateLabels(Localization)));
        else
            ShowDocument(TeamStandingsDocumentBuilder.BuildSummary(standing, result, Header(), _data.Officials, CreateLabels(Localization)));
    }

    // A counted day on which one of the standing's groups gives team results (a relay, a team rogaine).
    private bool GivesTeamResults(TeamStanding standing)
    {
        var groups = standing.GroupIds.ToHashSet();
        var counted = standing.Days.Where(d => d.Counted).Select(d => d.DayId).ToHashSet();
        return _data.Days.Where(d => counted.Contains(d.DayId))
            .SelectMany(d => d.Sections)
            .Any(s => groups.Contains(s.GroupId) && s.Competitors != CompetitorModel.Individual);
    }

    private void ShowWarnings(TeamStandingResult result)
    {
        Warnings.Clear();
        var standing = SelectedStanding?.Standing;
        var max = standing?.MaxMembers ?? 0;
        var keptIn = standing?.OversizedInCompetition.ToHashSet() ?? [];
        foreach (var warning in result.Warnings)
        {
            var item = warning.Kind switch
            {
                TeamStandingWarningKind.GroupWithoutRule => new TeamStandingWarningItemViewModel(string.Format(CultureInfo.CurrentCulture,
                    Localization.Get("TeamStandings.Warning.GroupWithoutRule"), warning.Subject, warning.DayNumber), string.Empty, false),
                _ => new TeamStandingWarningItemViewModel(string.Format(CultureInfo.CurrentCulture,
                    Localization.Get("TeamStandings.Warning.TooManyMembers"), warning.Subject, warning.Count, max),
                    warning.TeamId, !keptIn.Contains(warning.TeamId)),
            };
            if (item.HasToggle)
                item.PropertyChanged += OnWarningToggled;
            Warnings.Add(item);
        }
        OnPropertyChanged(nameof(HasWarnings));
    }

    // «поза конкурсом» ticked off keeps the oversized team in the ranking; the list is rebuilt after the click.
    private void OnWarningToggled(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TeamStandingWarningItemViewModel.OutOfCompetition)
            || sender is not TeamStandingWarningItemViewModel item
            || SelectedStanding?.Standing is not { } standing)
            return;
        standing.OversizedInCompetition.Remove(item.TeamId);
        if (!item.OutOfCompetition)
            standing.OversizedInCompetition.Add(item.TeamId);
        Dispatcher.UIThread.Post(() =>
        {
            RefreshDocument();
            Save();
        });
    }

    // The summary on the shared protocol preview (a new preview: one rebuild of the sheet's table).
    private void ShowDocument(ResultProtocolDocument? document)
    {
        var preview = new ProtocolPreviewViewModel();
        if (document is not null)
        {
            preview.IsLandscape = document.Orientation == ProtocolOrientation.Landscape;
            preview.ShowTableBorders = document.TableBorders;
            preview.FilterSummary = document.FilterSummary;
            preview.HasFilterSummary = document.FilterSummary.Length > 0;
            for (var i = 0; i < document.ColumnHeaders.Count; i++)
                preview.Columns.Add(new ProtocolPreviewColumn(i.ToString(CultureInfo.InvariantCulture),
                    document.ColumnHeaders[i], string.Empty,
                    i < document.ColumnBodyWrap.Count && document.ColumnBodyWrap[i],
                    i < document.ColumnShrinkPriority.Count ? document.ColumnShrinkPriority[i] : 1));

            var left = PreviewRowCap;
            foreach (var section in document.Sections)
            {
                var rows = section.Rows.Take(Math.Max(0, left))
                    .Select(r => new ProtocolPreviewRow(r.Cells, r.IsTeamHeader, r.BoldCells, r.IsSubRow))
                    .ToList();
                left -= rows.Count;
                preview.Sections.Add(new ProtocolPreviewSection(section.GroupName, section.DistanceText, rows));
            }
            preview.TruncatedNote = Truncated(document.Sections.Sum(s => s.Rows.Count));
            foreach (var official in document.Officials)
                preview.Officials.Add(official);
            ApplyFooter(preview, document.Footer);
        }
        preview.IsEmpty = preview.Columns.Count == 0 || preview.Sections.All(s => s.Rows.Count == 0);
        IsListDocument = false;
        ListPreviewNote = string.Empty;
        ListPreview = null;
        Preview = preview;
    }

    // The list on the «по сумі днів» preview table; the shared preview keeps the sheet's orientation and name line.
    private void ShowList(SummaryProtocolDocument document)
    {
        var left = PreviewRowCap;
        var sections = new List<SummaryProtocolSection>();
        foreach (var section in document.Sections)
        {
            if (left <= 0)
                break;
            var rows = section.Rows.Take(left).ToList();
            left -= rows.Count;
            sections.Add(new SummaryProtocolSection
            {
                GroupName = section.GroupName,
                Rows = rows,
                BoldRows = section.BoldRows.Where(r => r < rows.Count).ToList(),
            });
        }
        var preview = new ProtocolPreviewViewModel
        {
            IsLandscape = document.Orientation == ProtocolOrientation.Landscape,
            FilterSummary = document.FilterSummary,
            HasFilterSummary = document.FilterSummary.Length > 0,
            IsEmpty = sections.Count == 0,
        };
        IsListDocument = true;
        ListPreviewNote = Truncated(document.Sections.Sum(s => s.Rows.Count));
        ListPreview = new SummaryProtocolDocument
        {
            Orientation = document.Orientation,
            LeadingColumns = document.LeadingColumns,
            NameColumnIndex = document.NameColumnIndex,
            DayBands = document.DayBands,
            TotalColumnHeader = document.TotalColumnHeader,
            ColumnBodyWrap = document.ColumnBodyWrap,
            ColumnShrinkPriority = document.ColumnShrinkPriority,
            TableBorders = document.TableBorders,
            KeepSectionsTogether = document.KeepSectionsTogether,
            Officials = document.Officials,
            Footer = document.Footer,
            Sections = sections,
        };
        Preview = preview;
    }

    // «Перегляд показує перші N рядків із M…», or blank when the preview shows every row.
    private string Truncated(int total) => total > PreviewRowCap
        ? string.Format(CultureInfo.CurrentCulture, Localization.Get("Protocols.Preview.Truncated"), PreviewRowCap, total)
        : string.Empty;

    // The page footer as the .docx prints it; the preview numbers the pages after the label.
    private static void ApplyFooter(ProtocolPreviewViewModel preview, ProtocolFooter? footer)
    {
        preview.ShowFooter = footer is not null;
        if (footer is null)
            return;
        var generated = DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        preview.FooterSoftware = footer.SoftwareName;
        preview.FooterGenerated = footer.GeneratedLabel.Length > 0 ? $"{footer.GeneratedLabel}: {generated}" : generated;
        preview.FooterPage = footer.PageLabel;
    }

    /// <summary>
    /// Builds the selected standing's document from fresh data and returns the .docx bytes + a suggested file name, or
    /// null when there is nothing to export. The View runs the save dialog.
    /// </summary>
    public async Task<ProtocolExportResult?> GenerateWordAsync()
    {
        if (_session.CurrentEvent is null || SelectedStanding is null)
            return null;
        _data = await _busy.RunAsync(() => _editor.GetTeamStandingsDataAsync(_days.Select(d => d.Id).ToList()));
        RefreshDocument();
        if (SelectedStanding?.Standing is not { } standing)
            return null;
        var result = _builder.Build(standing, _data);
        var labels = CreateLabels(Localization);
        byte[] bytes;
        if (standing.Document == TeamStandingDocumentKind.List)
        {
            var list = TeamStandingsDocumentBuilder.BuildList(standing, result, Header(), _data.Officials, labels);
            bytes = await _busy.RunAsync(() => Task.FromResult(_listWriter.Write(list)));
        }
        else
        {
            var summary = TeamStandingsDocumentBuilder.BuildSummary(standing, result, Header(), _data.Officials, labels);
            bytes = await _busy.RunAsync(() => Task.FromResult(_writer.Write(summary)));
        }
        var counted = Days.Where(d => d.Counted).Select(d => d.DayId).ToHashSet();
        var lastDate = _days.Where(d => counted.Contains(d.Id)).Max(d => d.Date);
        var name = ExportFileName.Build(Localization,
            SelectedDocument?.Value == TeamStandingDocumentKind.List ? "TeamStandings.NamePart.List" : "TeamStandings.NamePart.Summary",
            _session.CurrentEvent?.Name, "docx", date: lastDate, qualifier: ExportFileName.Qualifier(SelectedStanding.Name));
        return new ProtocolExportResult(bytes, name);
    }

    public string ExportWordLabel => Localization.Get("TeamStandings.ExportWord");

    // The columns follow the standing's days: the sheet does not reorder them.
    public void MoveColumnByKey(string draggedKey, string targetKey, bool insertAfter)
    {
    }

    bool IProtocolPreviewHost.CanReorderColumns => false;

    /// <summary>The documents' captions in the current language (the page and the assistant).</summary>
    internal static TeamStandingsLabels CreateLabels(ILocalizationService localization) => new(
        SummaryTitle: localization.Get("TeamStandings.SummaryTitle"),
        ListTitle: localization.Get("TeamStandings.ListTitle"),
        ColSequence: localization.Get("TeamStandings.Col.Sequence"),
        ColTeam: localization.Get("TeamStandings.Col.Team"),
        ColPoints: localization.Get("TeamStandings.Col.Points"),
        ColPlace: localization.Get("TeamStandings.Col.Place"),
        ColMember: localization.Get("TeamStandings.Col.Member"),
        ColYear: localization.Get("TeamStandings.Col.Year"),
        ColTotal: localization.Get("TeamStandings.Col.Total"),
        Day: localization.Get("TeamStandings.DayLabel"),
        DayBand: localization.Get("SummaryProtocol.DayBand"),
        SubGroup: localization.Get("TeamStandings.Sub.Group"),
        SubPlace: localization.Get("TeamStandings.Sub.Place"),
        SubPoints: localization.Get("TeamStandings.Sub.Points"),
        TeamTotal: localization.Get("TeamStandings.TeamTotal"),
        ChiefJudge: localization.Get("Protocols.ChiefJudge"),
        ChiefSecretary: localization.Get("Protocols.ChiefSecretary"),
        Jury: localization.Get("Protocols.Jury"),
        FooterSoftwareName: localization.Get("Protocols.Footer.Software"),
        FooterGeneratedLabel: localization.Get("Protocols.Footer.Generated"),
        FooterPageLabel: localization.Get("Protocols.Footer.Page"));
}
