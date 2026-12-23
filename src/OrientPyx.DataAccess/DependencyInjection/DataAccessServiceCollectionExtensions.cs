using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.Store;
using OrientPyx.DataAccess.Documents;
using OrientPyx.DataAccess.FileSystem;
using OrientPyx.DataAccess.Network;
using OrientPyx.DataAccess.Network.Routing;
using OrientPyx.DataAccess.Network.Station;
using OrientPyx.DataAccess.Persistence;
using OrientPyx.DataAccess.Printing;

namespace OrientPyx.DataAccess.DependencyInjection;

public static class DataAccessServiceCollectionExtensions
{
    /// <summary>
    /// Registers the shared app database (./data/app.db), the per-event store/factory,
    /// and the events-folder scanner.
    /// </summary>
    public static IServiceCollection AddOrientPyxDataAccess(this IServiceCollection services)
    {
        services.AddDbContextFactory<AppDbContext>(options =>
            options.UseSqlite(AppDatabasePaths.GetAppConnectionString()));

        // The app store's writes to the points/ranks tables publish DataArea.AppData on the change bus.
        services.AddSingleton<AppStore>();
        services.AddSingleton<IAppStore>(sp => NotifyingAppStore.Create(
            sp.GetRequiredService<AppStore>(),
            sp.GetRequiredService<IDataChangeBus>(),
            sp.GetRequiredService<IWorkspaceMode>()));

        // The competitions folder: asked for on the first start, checked wherever it is changed.
        services.AddSingleton<IEventsFolderChoice, EventsFolderChoice>();

        // Per-launch diagnostic log under ./events/logs (actions + exceptions).
        services.AddSingleton<IActivityLog, FileActivityLog>();

        // Plugins (DLLs from the plugins folders), loaded on first use — after the app DB is migrated.
        services.AddSingleton<IPluginCatalog, Plugins.PluginCatalog>();

        // ── Competition data: every interface a station must get from the host is registered as a ROUTER over the
        // local implementation (under its class) and the remote one (built by the station on connect):
        //
        //   IEventStore          = NotifyingEventStore( Routing( EventStore | RemoteEventStore ) )
        //   IEventFolderScanner  = Routing( EventFolderScanner | Remote… )
        //   IEventCatalogService = Routing( EventCatalogService | Remote… )
        //   IEventFiles          = Routing( LocalEventFiles | Remote… )
        //   IEventArchiveService = Routing( EventArchiveService | Remote… )
        //   IResultsAppData      = Routing( LocalResultsAppData | Remote… )
        //
        // The router reads IWorkspaceMode.Role on every call, so the machine switches role without a restart. The
        // Notifying decorator is outermost, so writes coming in over the network (the host's dispatcher resolves
        // IEventStore from DI) publish on the host's bus too.
        services.AddSingleton<RemoteServices>();
        services.AddSingleton<IRemoteServices>(sp => sp.GetRequiredService<RemoteServices>());

        // EventStore opens per-competition databases on demand; it holds no shared state.
        // The local store sits under the undo guard (reads never join an undo step; writes register theirs in the
        // journal), so the guard works only where event.db lives — locally and on a host, stations' calls included:
        //   IEventStore = NotifyingEventStore( Routing( UndoStoreGuard(EventStore) | RemoteEventStore ) )
        services.AddSingleton<EventStore>();
        services.AddSingleton<IEventStore>(sp =>
        {
            var log = sp.GetRequiredService<IActivityLog>();
            Persistence.Undo.UndoRecorder.Log = log.Info;
            var workspace = sp.GetRequiredService<IWorkspaceMode>();
            Persistence.Undo.UndoRecorder.SelfOrigin = () => workspace.SelfOrigin;
            DatabaseMigrator.Log = log.Info;
            var guarded = new Lazy<IEventStore>(() => Persistence.Undo.UndoStoreGuard.Create(sp.GetRequiredService<EventStore>()));
            return NotifyingEventStore.Create(
                RoutingProxy<IEventStore>.Create(
                    sp.GetRequiredService<IWorkspaceMode>(),
                    () => guarded.Value,
                    () => sp.GetRequiredService<IRemoteServices>().EventStore),
                sp.GetRequiredService<IDataChangeBus>(),
                sp.GetRequiredService<IWorkspaceMode>());
        });

        services.AddSingleton<EventFolderScanner>();
        services.AddSingleton<IEventFolderScanner>(sp => RoutingProxy<IEventFolderScanner>.Create(
            sp.GetRequiredService<IWorkspaceMode>(),
            () => sp.GetRequiredService<EventFolderScanner>(),
            () => sp.GetRequiredService<IRemoteServices>().FolderScanner));

        services.AddSingleton<IEventCatalogService>(sp => RoutingProxy<IEventCatalogService>.Create(
            sp.GetRequiredService<IWorkspaceMode>(),
            () => sp.GetRequiredService<EventCatalogService>(),
            () => sp.GetRequiredService<IRemoteServices>().Catalog));

        // The competition folder's files (day folders, imported XML) and this machine's local paths.
        services.AddSingleton<LocalEventFiles>();
        services.AddSingleton<IEventFiles>(sp => RoutingProxy<IEventFiles>.Create(
            sp.GetRequiredService<IWorkspaceMode>(),
            () => sp.GetRequiredService<LocalEventFiles>(),
            () => sp.GetRequiredService<IRemoteServices>().EventFiles));

        // Zips/unzips a whole competition folder for the File → Export/Import Competition commands.
        services.AddSingleton<EventArchiveService>();
        services.AddSingleton<IEventArchiveService>(sp => RoutingProxy<IEventArchiveService>.Create(
            sp.GetRequiredService<IWorkspaceMode>(),
            () => sp.GetRequiredService<EventArchiveService>(),
            () => sp.GetRequiredService<IRemoteServices>().Archive));

        services.AddSingleton<IResultsAppData>(sp => RoutingProxy<IResultsAppData>.Create(
            sp.GetRequiredService<IWorkspaceMode>(),
            () => sp.GetRequiredService<LocalResultsAppData>(),
            () => sp.GetRequiredService<IRemoteServices>().ResultsAppData));

        // Reads .xlsx workbooks for the participant import (column mapping reuses the CSV path).
        services.AddSingleton<ISpreadsheetParser, XlsxParser>();

        // Writes .xlsx workbooks for the participants-table export (the CSV writer lives in BusinessLogic).
        services.AddSingleton<ITabularWriter, XlsxTabularWriter>();

        // Serial ports for the SPORTident read-out station (the protocol is SportIdentStationReader in BusinessLogic).
        services.AddSingleton<ISerialPortCatalog, Hardware.SerialPortCatalog>();

        // Split printouts to an installed system printer (GDI; Windows-only at runtime).
        services.AddSingleton<ISplitPrintService, SplitPrintService>();

        // Participant statement («відомість») printed on A4 to an installed system printer (GDI; Windows-only).
        services.AddSingleton<IStatementPrintService, StatementPrintService>();

        // Renders a results protocol to a Word (.docx) document (Open XML; the builder is in BusinessLogic).
        services.AddSingleton<IResultProtocolWriter, DocxResultProtocolWriter>();

        // Renders the multi-day summary protocol (two-tier banded header) to a Word (.docx) document.
        services.AddSingleton<ISummaryProtocolWriter, DocxSummaryProtocolWriter>();

        // Renders a day's splits to a UTF-8 HTML document (the builder is in BusinessLogic).
        services.AddSingleton<ISplitHtmlWriter, HtmlSplitWriter>();
        services.AddSingleton<IIofXmlWriter, IofXmlWriter>();
        // «Онлайн-результати → Автоекспорт»: this computer's folder and the program after a write (never routed).
        services.AddSingleton<IAutoExportWriter, AutoExportWriter>();

        // The files of the automatic backups («Файл → Резервні копії»), this computer's own folder.
        services.AddSingleton<IBackupFolder, BackupFolder>();

        // Renders an on-screen results monitor page (self-contained, auto-refresh + auto-scroll HTML).
        services.AddSingleton<IMonitorHtmlWriter, HtmlMonitorWriter>();

        // Publishes live results to Supabase (PostgREST). Transient: each running publish session needs its
        // own instance because the publisher remembers which metadata it has already uploaded.
        services.AddTransient<IResultPublisher, Online.SupabaseResultPublisher>();
        // MOP 2.0 POSTs (liveresultat / OResults); one per MopPublisher.
        services.AddTransient<IMopUploader, Online.MopUploader>();
        // «API для табло»: the MeOS-style HTTP API of this computer (per machine, never routed).
        services.AddSingleton<IMeosApiServer, MeosApi.MeosApiHttpServer>();

        // Network mode («Спільна робота»): host, station, discovery, diagnostics.
        services.AddOrientPyxNetwork();

        return services;
    }

    /// <summary>Ensures the shared app database exists and is up to date. Event databases are migrated on demand.</summary>
    public static void InitializeOrientPyxDatabase(this IServiceProvider services)
    {
        var factory = services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        using var appDb = factory.CreateDbContext();
        // Applies all pending migrations, creating the database on first run (an up-to-date one is only read).
        DatabaseMigrator.Log = services.GetRequiredService<IActivityLog>().Info;
        DatabaseMigrator.Migrate(appDb);

        // Seed the default sports ranks once (first run, or first run after the ranks table is added).
        var store = services.GetRequiredService<IAppStore>();
        store.SeedRanksIfEmptyAsync(DefaultRanks).GetAwaiter().GetResult();

        // Seed the default points rules once (the nine placement tables + the time-ratio formula).
        store.SeedPointsRulesIfEmptyAsync(DefaultPointsRules).GetAwaiter().GetResult();

        // Seed the default rank qualification table once (Додаток 90, кваліфікаційна таблиця).
        store.SeedRankQualificationIfEmptyAsync(DefaultRankQualification).GetAwaiter().GetResult();
    }

    /// <summary>
    /// The canonical Ukrainian-orienteering rank set seeded on first run (МСМК → б/р ю), each with its
    /// default points — «Таблиця оцінки спортивних результатів» of Додаток 90 (умови, п. 7): «третій юнацький», which
    /// the table does not name, counts as «без розряду (юнаки)». Editable afterwards on the Ranks page; this is only the
    /// starting list (migration RankRulesAppendix90 moved an older install's untouched 0,5 / 0,3 / 0,5 to these).
    /// </summary>
    private static readonly IReadOnlyList<SportRank> DefaultRanks =
    [
        new() { Name = "МСМК",  Points = 150, Order = 0 },
        new() { Name = "ЗМС",   Points = 150, Order = 1 },
        new() { Name = "МСУ",   Points = 100, Order = 2 },
        new() { Name = "КМСУ",  Points = 30,  Order = 3 },
        new() { Name = "I",     Points = 10,  Order = 4 },
        new() { Name = "II",    Points = 3,   Order = 5 },
        new() { Name = "III",   Points = 1,   Order = 6 },
        new() { Name = "I-ю",   Points = 3,   Order = 7 },
        new() { Name = "II-ю",  Points = 1,   Order = 8 },
        new() { Name = "III-ю", Points = 0.1, Order = 9 },
        new() { Name = "б/р",   Points = 0.3, Order = 10 },
        new() { Name = "б/р ю", Points = 0.1, Order = 11 },
    ];

    private static PointsRule Table(int order, string name, params int[] places) => new()
    {
        Name = name,
        Kind = PointsRuleKind.Table,
        TableJson = PointsTable.Serialize(places.Select(p => (decimal)p)),
        Order = order,
    };

    /// <summary>
    /// The default points rules seeded on first run: a time-ratio formula plus the nine canonical
    /// placement tables (Таб.1–Таб.9). Each table lists 1st-place points first. Editable afterwards on
    /// the Points page; this is only the starting list.
    /// </summary>
    private static readonly IReadOnlyList<PointsRule> DefaultPointsRules =
    [
        new()
        {
            Name = "100*(2-T_у/T_л)",
            Kind = PointsRuleKind.Formula,
            Formula = "100*(2 - T_у/T_л)",
            Order = 0,
        },
        Table(1, "45 42 40 38 36…",
            45, 42, 40, 38, 36, 35, 34, 33, 32, 31, 30, 29, 28, 27, 26,
            25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11,
            10, 9, 8, 7, 6, 5, 4, 3, 2, 1),
        Table(2, "35 32 30 28 26…",
            35, 32, 30, 28, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16,
            15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1),
        Table(3, "25 22 20 18 16…",
            25, 22, 20, 18, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6,
            5, 4, 3, 2, 1),
        Table(4, "126 111 99 90 81…",
            126, 111, 99, 90, 81, 72, 63, 54, 45, 36, 27, 18, 9),
        Table(5, "96 81 69 60 51…",
            96, 81, 69, 60, 51, 42, 33, 24, 15, 6),
        Table(6, "66 51 39 30 21…",
            66, 51, 39, 30, 21, 12, 3),
        Table(7, "50 48 47 46 45…",
            50, 48, 47, 46, 45, 44, 43, 42, 41, 40, 39, 38, 37, 36, 35,
            34, 33, 32, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20,
            19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1),
        Table(8, "140 128 120 112 104…",
            140, 128, 120, 112, 104, 100, 96, 92, 88, 84, 80, 76, 72, 68, 64,
            60, 56, 52, 48, 44, 40, 36, 32, 28, 24, 20, 16, 12, 8, 4),
        Table(9, "28 27 26 25 24…",
            28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14,
            13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1),
    ];

    // One qualification-table row. Cells are КМС/I/II/III/III-junior for the time half then the points
    // half; 0 means "not attainable at this rank" and is stored as null.
    private static RankQualificationRow Qual(
        int order, int rank,
        int tKms, int tFirst, int tSecond, int tThird, int tThirdJ,
        int pKms, int pFirst, int pSecond, int pThird, int pThirdJ) => new()
    {
        Order = order,
        Rank = rank,
        TimeKms = N(tKms), TimeFirst = N(tFirst), TimeSecond = N(tSecond), TimeThird = N(tThird), TimeThirdJunior = N(tThirdJ),
        PointsKms = N(pKms), PointsFirst = N(pFirst), PointsSecond = N(pSecond), PointsThird = N(pThird), PointsThirdJunior = N(pThirdJ),
    };

    private static int? N(int v) => v == 0 ? null : v;

    /// <summary>
    /// The canonical rank qualification table (Додаток 90) seeded on first run. Rows are course-rank
    /// thresholds (high to low); time cells are the max % of the leader's time, points cells the min % of
    /// the leader's score. Editable afterwards on the Ranks page. The 250-rank III-junior time cell is 209
    /// (the official text prints 109, an evident typo among its ~204/170 neighbours).
    /// </summary>
    private static readonly IReadOnlyList<RankQualificationRow> DefaultRankQualification =
    [
        //        rank | КМС  I    II   III  IIIю |КМС  I    II   III  IIIю
        Qual(0,  1200,  131, 147, 174, 209, 0,    74,  66,  54,  49,  0),
        Qual(1,  1100,  129, 144, 170, 204, 0,    76,  68,  56,  50,  0),
        Qual(2,  1000,  126, 141, 166, 199, 0,    78,  70,  58,  51,  0),
        Qual(3,   800,  123, 138, 162, 194, 0,    82,  72,  60,  52,  0),
        Qual(4,   630,  120, 135, 158, 189, 0,    84,  74,  62,  53,  0),
        Qual(5,   500,  117, 132, 154, 184, 224,  86,  76,  64,  54,  46),
        Qual(6,   400,  114, 129, 150, 179, 219,  88,  78,  66,  55,  47),
        Qual(7,   320,  111, 126, 146, 174, 214,  90,  80,  68,  56,  48),
        Qual(8,   250,  108, 123, 142, 170, 209,  92,  82,  70,  57,  49),
        Qual(9,   200,  105, 120, 138, 166, 204,  94,  84,  72,  58,  50),
        Qual(10,  160,  102, 117, 135, 162, 199,  97,  86,  74,  60,  51),
        Qual(11,  120,  100, 114, 132, 158, 194,  100, 88,  76,  62,  52),
        Qual(12,  100,  0,   111, 129, 154, 189,  0,   90,  78,  64,  53),
        Qual(13,   80,  0,   108, 126, 150, 184,  0,   92,  80,  66,  54),
        Qual(14,   63,  0,   105, 123, 146, 179,  0,   94,  82,  68,  55),
        Qual(15,   50,  0,   102, 120, 142, 174,  0,   97,  84,  70,  56),
        Qual(16,   36,  0,   100, 117, 138, 170,  0,   100, 86,  72,  57),
        Qual(17,   32,  0,   0,   114, 135, 166,  0,   0,   88,  74,  58),
        Qual(18,   25,  0,   0,   111, 132, 162,  0,   0,   90,  76,  60),
        Qual(19,   20,  0,   0,   108, 129, 158,  0,   0,   92,  78,  62),
        Qual(20,   16,  0,   0,   105, 126, 154,  0,   0,   95,  80,  64),
        Qual(21,   13,  0,   0,   102, 123, 150,  0,   0,   97,  82,  66),
        Qual(22,   10,  0,   0,   100, 120, 146,  0,   0,   0,   84,  68),
        Qual(23,    8,  0,   0,   0,   117, 142,  0,   0,   0,   86,  70),
        Qual(24,    6,  0,   0,   0,   114, 138,  0,   0,   0,   88,  72),
        Qual(25,    5,  0,   0,   0,   111, 135,  0,   0,   0,   90,  74),
        Qual(26,    4,  0,   0,   0,   108, 132,  0,   0,   0,   94,  78),
        Qual(27,    3,  0,   0,   0,   105, 129,  0,   0,   0,   0,   80),
        Qual(28,    2,  0,   0,   0,   0,   123,  0,   0,   0,   0,   82),
        Qual(29,    1,  0,   0,   0,   0,   114,  0,   0,   0,   0,   88),
    ];
}
