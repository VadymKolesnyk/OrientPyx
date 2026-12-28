using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Disciplines.Plugins;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.Network;
using OrientPyx.BusinessLogic.Services.Store;
using OrientPyx.BusinessLogic.Services.Undo;

namespace OrientPyx.BusinessLogic.DependencyInjection;

public static class BusinessLogicServiceCollectionExtensions
{
    /// <summary>Registers business-logic services.</summary>
    public static IServiceCollection AddOrientPyxBusinessLogic(this IServiceCollection services)
    {
        // Network mode («Спільна робота»): the role of this instance (local / host / station) and the change bus every
        // write publishes on. DataAccess wraps IEventStore & co. in routers that read the role on every call.
        services.AddSingleton<WorkspaceMode>();
        services.AddSingleton<IWorkspaceMode>(sp => sp.GetRequiredService<WorkspaceMode>());
        services.AddSingleton<IDataChangeBus, DataChangeBus>();

        // The two services the UI calls directly are wrapped so their (synchronously completing) SQLite work and
        // result computation run on the thread pool, never on the UI thread — see UiThreadOffload.
        services.AddSingleton<AppSettingsService>();
        services.AddSingleton<IAppSettingsService>(sp => UiOffloadProxy<IAppSettingsService>.Create(sp.GetRequiredService<AppSettingsService>()));
        // Registered under its class: DataAccess exposes IEventCatalogService through a router (local | remote).
        services.AddSingleton<EventCatalogService>();
        // The results' app-data (points rules, ranks) — local reader; DataAccess routes the interface.
        services.AddSingleton<LocalResultsAppData>();
        // Keeps each competition's copy of its points rules in step (CompetitionInfo.PointsRulesJson).
        services.AddSingleton<PointsRuleCopySync>();
        // … and of its plugins' names (CompetitionInfo.PluginsJson).
        services.AddSingleton(sp => new PluginNameCopySync(sp.GetRequiredService<IEventStore>(), sp.GetService<IPluginCatalog>()));
        services.AddSingleton<ISessionService, SessionService>();
        services.AddSingleton<CompetitionEditorService>();
        services.AddSingleton<ICompetitionEditorService>(sp => UiOffloadProxy<ICompetitionEditorService>.Create(sp.GetRequiredService<CompetitionEditorService>()));
        services.AddSingleton<IEventSharedDataService, EventSharedDataService>();

        // Undo / redo (Ctrl+Z / Ctrl+Y): reverts a journalled step of the session's competition. Called from the UI, so
        // it goes through the same UI-thread offload as the editor.
        services.AddSingleton<EditHistoryService>();
        services.AddSingleton<IEditHistoryService>(sp => UiOffloadProxy<IEditHistoryService>.Create(sp.GetRequiredService<EditHistoryService>()));

        // Competition-type strategies (Open/Closed): one class per discipline, resolved by enum.
        // Add a new discipline by adding a strategy class + a registration line here — nothing else.
        services.AddSingleton<IDisciplineStrategy, SetCourseStrategy>();
        services.AddSingleton<IDisciplineStrategy, ScoreByCountStrategy>();
        services.AddSingleton<IDisciplineStrategy, ScoreByTimeStrategy>();
        services.AddSingleton<IDisciplineStrategy, RogaineStrategy>();
        services.AddSingleton<IDisciplineStrategy, MixedStrategy>();
        services.AddSingleton<IDisciplineStrategy, ScatterStrategy>();
        services.AddSingleton<IDisciplineStrategy, RelayStrategy>();
        // Plugin disciplines (from IPluginCatalog, loaded in DataAccess) are added after the built-ins.
        services.AddSingleton<PluginRuntimeErrors>();
        services.AddSingleton<IDisciplineStrategyProvider>(sp => new DisciplineStrategyProvider(
            sp.GetServices<IDisciplineStrategy>(),
            sp.GetRequiredService<ICourseDistanceCalculator>(),
            sp.GetService<IPluginCatalog>(),
            sp.GetRequiredService<PluginRuntimeErrors>(),
            sp.GetService<IActivityLog>()));

        // IOF XML import (shared by control-point and course/group imports)
        services.AddSingleton<IIofXmlParser, IofXmlParser>();

        // UOF participant import (the Ukrainian registration export)
        services.AddSingleton<IUofXmlParser, UofXmlParser>();

        // CSV participant import (arbitrary delimited file, columns mapped to our fields in the UI)
        services.AddSingleton<ICsvParser, CsvParser>();

        // Tabular export writers (one per format) — the participants table's view can be saved out.
        // The CSV writer is pure text; the .xlsx writer needs a library and is registered in DataAccess.
        services.AddSingleton<ITabularWriter, CsvTabularWriter>();

        // Combined course-name splitting (e.g. "ЧЖ55" → "Ч55", "Ж55") for the import splitter dialog.
        services.AddSingleton<ICourseNameSplitter, CourseNameSplitter>();

        // Chip-readout file parsing (shared: rental-chip import + finish read-out timing). One
        // implementation per timing-system file format; the selector picks the one matching the app-level
        // «тип відмітки» (ReadoutType) setting. Register a new format's parser here + add it to the selector.
        services.AddSingleton<SportIdentCsvReadoutParser>();
        services.AddSingleton<SportTimeCsvReadoutParser>();
        services.AddSingleton<IReadoutParser>(sp => sp.GetRequiredService<SportIdentCsvReadoutParser>());
        services.AddSingleton<IReadoutParserSelector, ReadoutParserSelector>();
        // What a file dropped onto the window is (by its content).
        services.AddSingleton<ImportFileRecognizer>();
        // Read-out straight from a USB SPORTident station (writes into the same read-out file the parser reads).
        services.AddSingleton(sp => new Services.SportIdent.SportIdentStationReader(sp.GetRequiredService<ISerialPortCatalog>()));

        // Course-length calculation (shared: group import today, distance display later)
        services.AddSingleton<ICourseDistanceCalculator, CourseDistanceCalculator>();

        // Start-entry fee calculation (the «Стартові внески» columns on the participants table)
        services.AddSingleton<IEntryFeeCalculator, EntryFeeCalculator>();

        // Results-protocol builder (layer-neutral: raw day results → renderable document). The .docx
        // writer that renders the document needs a library and is registered in DataAccess.
        services.AddSingleton<IResultProtocolBuilder, ResultProtocolBuilder>();

        // Participant-statement («відомість») builder: a flat participant list (sorted by chip, own chips bold)
        // → renderable document, reusing the results-protocol .docx writer + preview (same ResultProtocolDocument
        // model). The .docx writer + the A4 printer that render it are registered in DataAccess.
        services.AddSingleton<IStatementBuilder, StatementBuilder>();

        // Start-protocol builder (layer-neutral: raw day start data → renderable document, by-group or
        // by-minute). Reuses the results-protocol .docx writer (same ResultProtocolDocument model).
        services.AddSingleton<IStartProtocolBuilder, StartProtocolBuilder>();

        // Multi-day summary («Підсумковий залік») builder: aggregates each participant across the counted
        // days and ranks the group per the chosen mode. The two-tier .docx writer is in DataAccess.
        services.AddSingleton<ISummaryProtocolBuilder, SummaryProtocolBuilder>();
        services.AddSingleton<ITeamStandingsBuilder, TeamStandingsBuilder>();

        // Winners («Друк переможців») printout builder: collects the top prize places per group (ties kept whole)
        // from the same computed results, for both a single day and the multi-day summary (reusing the summary
        // ranking). The thermal printer that renders it is in DataAccess (ISplitPrintService).
        services.AddSingleton<IWinnersPrintBuilder, WinnersPrintBuilder>();

        // Split (splits) export builder (layer-neutral: raw day splits → renderable document). The HTML
        // writer that renders the document is registered in DataAccess.
        services.AddSingleton<ISplitExportBuilder, SplitExportBuilder>();
        services.AddSingleton<IIofExportBuilder, IofExportBuilder>();
        // The IOF XML file in one call (page, assistant, live outputs); over the routed editor, so not routed itself.
        services.AddSingleton<IIofExportService, IofExportService>();
        // MOP 2.0 (liveresultat / OResults): one publisher per run — it remembers what the server has.
        services.AddTransient<Services.Mop.MopPublisher>();
        // «Онлайн-результати → Автоекспорт»: the IOF files of a tick into this computer's folder (the writer is DataAccess).
        services.AddSingleton<IAutoExportService, Services.AutoExport.AutoExportService>();

        // One backup of one competition (the scheduling is Presentation's AutoBackupService).
        services.AddSingleton<Services.AutoBackup.AutoBackupEngine>();
        // «API для табло» (MeOS-style API): the answers, cached per data change; the HTTP server is DataAccess.
        services.AddSingleton<Services.MeosApi.MeosApiResponder>();

        // Start draw (жеребкування): assigns a start time per competitor (random + "not consecutive").
        services.AddSingleton<IStartDrawService, StartDrawService>();

        return services;
    }
}
