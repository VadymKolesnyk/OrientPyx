using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.DependencyInjection;
using OrientPyx.DataAccess.DependencyInjection;
using OrientPyx.DataAccess.Mcp;
using OrientPyx.Localization.DependencyInjection;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.DependencyInjection;

public static class PresentationServiceCollectionExtensions
{
    /// <summary>Builds the application service provider, wiring every layer.</summary>
    public static IServiceProvider BuildApplicationServices()
    {
        var services = new ServiceCollection();

        // Layers
        services.AddOrientPyxLocalization();
        services.AddOrientPyxBusinessLogic();
        services.AddOrientPyxDataAccess();

        // Presentation services
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IUiScaleService, UiScaleService>();
        services.AddSingleton<IBusyService, BusyService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IXmlImportFlow, XmlImportFlow>();
        services.AddSingleton<IParticipantImportFlow, ParticipantImportFlow>();
        services.AddSingleton<ICsvImportFlow, CsvImportFlow>();
        services.AddSingleton<IParticipantExportFlow, ParticipantExportFlow>();
        services.AddSingleton<IStartOrderFlow, StartOrderFlow>();
        services.AddSingleton<IExportFileSaver, ExportFileSaver>();
        services.AddSingleton<BusinessLogic.Interfaces.IPrintToPdfPrompt, PrintToPdfPrompt>();
        services.AddSingleton<IStatementFlow, StatementFlow>();
        services.AddSingleton<IWinnersPrintFlow, WinnersPrintFlow>();
        services.AddSingleton<IEventArchiveFlow, EventArchiveFlow>();
        services.AddSingleton<ResultsDebugSnapshot>();
        services.AddSingleton<StationReadoutService>();
        services.AddSingleton<ViewModels.Shared.ReadoutSourceViewModel>();
        // One per page: a feed watches one file, so a shared one let a page's start stop another page's reading.
        services.AddTransient<IFileReadoutPoller, ReadoutFeed>();
        services.AddSingleton<IBackgroundActivityService, BackgroundActivityService>();
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<IDesktopAlerts, DesktopAlerts>();
        services.AddSingleton<ITableLayoutStore, TableLayoutStore>();
        services.AddSingleton<IDayLockService, DayLockService>();
        services.AddSingleton<IUiPreferencesService, UiPreferencesService>();
        services.AddSingleton<IUpdateService, UpdateService>();
        services.AddSingleton<StartupUpdateCheck>();
        services.AddSingleton<IArchiveAssociation, ArchiveAssociation>();
        // Undo / redo (Ctrl+Z / Ctrl+Y): the per-page-and-day histories and the «Правка» menu.
        services.AddSingleton<Services.Undo.IUndoHistory, Services.Undo.UndoHistory>();
        services.AddSingleton<EditMenuViewModel>();

        // The assistant (local MCP server): core + server from DataAccess, the window's side here.
        services.AddOrientPyxMcp();
        services.AddSingleton<ViewModels.Shared.McpConfirmBarViewModel>();
        services.AddSingleton<Services.Mcp.McpActionJournal>();
        services.AddSingleton<Services.Mcp.McpUi>();
        services.AddSingleton<BusinessLogic.Interfaces.IMcpUi>(sp => sp.GetRequiredService<Services.Mcp.McpUi>());
        services.AddSingleton<McpSettingsViewModel>();
        // «API для табло» (the MeOS-style API): on / off by this computer's settings and the window's role.
        services.AddSingleton<MeosApiController>();
        // «Файл → Резервні копії»: automatic .opyx copies of the open competitions into this computer's folder.
        services.AddSingleton<AutoBackupService>();
        services.AddSingleton<BackupsViewModel>();

        // Root + gating view models
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<ShellViewModel>();
        services.AddSingleton<ViewModels.Shared.PluginNoticeViewModel>();
        // Network mode («Спільна робота»): the overlay page and the «немає зв'язку з хостом» banner.
        services.AddSingleton<NetworkViewModel>();
        services.AddSingleton<ViewModels.Shared.NetworkNoticeViewModel>();
        services.AddSingleton<EventSelectionViewModel>();
        services.AddSingleton<CreateEventViewModel>();

        // Page view models. Dashboard is a singleton like the other pages: the sidebar
        // (NavigationService) and the host (MainWindowViewModel, which wires its quick actions and
        // refreshes it on session change) must share one instance.
        services.AddSingleton<DashboardViewModel>();
        services.AddTransient<SettingsViewModel>();
        // «Про програму» — static info screen shown in a global overlay like Settings.
        services.AddSingleton<AboutViewModel>();

        // Competition info/days pages (opened from the "Competition" top menu)
        services.AddSingleton<CompetitionInfoViewModel>();
        services.AddSingleton<CompetitionDaysViewModel>();
        services.AddSingleton<ControlPointsViewModel>();
        services.AddSingleton<GroupsViewModel>();
        services.AddSingleton<ChipsViewModel>();
        services.AddSingleton<ChipReturnViewModel>();
        services.AddSingleton<FinishReadViewModel>();
        services.AddSingleton<AutoExportViewModel>();
        services.AddSingleton<ParticipantsViewModel>();
        services.AddSingleton<RegionsViewModel>();
        services.AddSingleton<RelayTeamsViewModel>();
        services.AddSingleton<TeamRankingsViewModel>();
        services.AddSingleton<ClubsViewModel>();
        services.AddSingleton<DusshViewModel>();
        services.AddSingleton<RanksViewModel>();
        services.AddSingleton<PointsViewModel>();
        services.AddSingleton<EntryFeesViewModel>();
        services.AddSingleton<ProtocolsViewModel>();
        services.AddSingleton<SummaryProtocolsViewModel>();
        services.AddSingleton<TeamStandingsViewModel>();
        services.AddSingleton<StartProtocolsViewModel>();
        services.AddSingleton<OnlineResultsViewModel>();
        services.AddSingleton<MopViewModel>();
        services.AddSingleton<MeosApiViewModel>();
        services.AddSingleton<MonitorResultsViewModel>();
        services.AddSingleton<SplitsExportViewModel>();
        services.AddSingleton<IofExportViewModel>();
        services.AddSingleton<MapCountsViewModel>();
        services.AddSingleton<DayReadinessViewModel>();
        services.AddSingleton<ActionLogViewModel>();
        services.AddSingleton<NumberVariantsViewModel>();
        services.AddSingleton<DrawMethodSwitchViewModel>();
        services.AddSingleton<DrawViewModel>();
        services.AddSingleton<ClassicDrawViewModel>();
        services.AddSingleton<MassStartDrawViewModel>();
        services.AddSingleton<PluginsViewModel>();
        services.AddSingleton<PluginSettingsViewModel>();
        services.AddSingleton<PluginReportViewModel>();

        return services.BuildServiceProvider();
    }
}
