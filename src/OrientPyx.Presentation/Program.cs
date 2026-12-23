using System.Text;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.DataAccess.Persistence;
using OrientPyx.Presentation.Services;
using Velopack;

namespace OrientPyx.Presentation;

internal static class Program
{
    // Resolved lazily: the data root can be redirected (installed builds) before the first crash is logged.
    private static string CrashLogPath => Path.Combine(AppDatabasePaths.BaseDirectory, "crash.log");

    /// <summary>
    /// The per-launch activity log, set once DI is built (see <c>App</c>). Crashes are also routed
    /// here so they land in the events-folder log alongside user actions. Null before startup.
    /// </summary>
    internal static IActivityLog? ActivityLog { get; set; }

    /// <summary>
    /// Set true by Velopack's first-run hook (the very first launch after an install). The UI
    /// reads this once it is up (see <c>App</c>) to show the one-time <see cref="WelcomeWindow"/>.
    /// </summary>
    internal static bool IsFirstRun { get; private set; }

    /// <summary>
    /// The version Velopack has just updated this app to — set by its restart hook on the launch that follows
    /// «Завантажити й перезапустити». The UI then shows «OrientPyx оновлено» with a link to that version's changes
    /// (see <c>App</c>). Null on every other launch, the first run after an install included.
    /// </summary>
    internal static string? UpdatedToVersion { get; private set; }

    /// <summary>
    /// The competition archive (<c>.opyx</c>) this launch was asked to open — set when the user double-clicks
    /// one in Explorer. The UI imports it once it is up (see <c>App</c>). Null on a normal launch.
    /// </summary>
    internal static string? StartupArchivePath { get; private set; }

    // Avalonia configuration; don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called.
    [STAThread]
    public static void Main(string[] args)
    {
        // «OrientPyx --mcp-bridge» (the assistant's stdio bridge, started by a chat client such as Claude Desktop): first
        // of all — before Velopack (its hooks never run with this argument) and before anything could print — so that
        // nothing but JSON-RPC reaches stdout. It opens no database, no window, writes no last session (plan М8).
        if (Array.IndexOf(args, DataAccess.Mcp.McpBridge.Argument) >= 0)
        {
            Console.SetOut(Console.Error);
            Environment.Exit(DataAccess.Mcp.McpBridge.Run(McpEndpointPaths()));
            return;
        }

        StartupTimeline.Start();

        // Velopack install/update/uninstall hooks. MUST run first: on those code paths it does its work
        // and exits the process before the UI is ever built. On a normal launch it returns immediately.
        // OnFirstRun fires on the first launch right after an install, OnRestarted on the relaunch after an update —
        // we just record them here (no UI exists yet) and surface the welcome / «оновлено» window once the UI is up.
        var velopack = VelopackApp.Build()
            .OnFirstRun(_ => IsFirstRun = true)
            .OnRestarted(version => UpdatedToVersion = version.ToString());
        // The (Windows-only) install/uninstall hooks also (un)register the .opyx file association. An update does not:
        // the relaunch decides like any launch (RedirectDataRootIfInstalled), so it never takes the archives from a copy
        // the user pointed them at.
        if (OperatingSystem.IsWindows())
        {
            velopack = velopack
                .OnAfterInstallFastCallback(_ => FileAssociation.Register(Environment.ProcessPath))
                .OnBeforeUninstallFastCallback(_ =>
                {
                    FileAssociation.Unregister();
                    WindowsToasts.Unregister(); // the finish alerts' Windows notification app id (HKCU)
                });
        }
        velopack.Run();

        StartupArchivePath = FileAssociation.FindArchiveArgument(args);

        // Installed builds keep competition data in a stable per-user folder so it survives auto-updates
        // (which replace the application directory wholesale). No-op for an in-place dev/xcopy build.
        RedirectDataRootIfInstalled();

        // Capture any crash (background threads, finalizers) to a file and surface it to the
        // user, so UI-only failures aren't lost when there's no console attached.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            HandleCrash("AppDomain.UnhandledException", e.ExceptionObject as Exception);

        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            HandleCrash("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        StartupTimeline.Mark("data root resolved");
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            HandleCrash("Main", ex);
            throw;
        }
    }

    /// <summary>
    /// When running as a Velopack-installed app, redirect data/events/logs to a stable per-user folder
    /// so they survive updates and an uninstall (Windows: <c>%LocalAppData%\OrientPyx-data</c>; macOS:
    /// <c>~/Library/Application Support/OrientPyx/data-root</c>). On Windows Velopack lays the app out as <c>&lt;root&gt;\current\OrientPyx.exe</c>
    /// with <c>&lt;root&gt;\Update.exe</c> one level up; on macOS the whole app is the bundle
    /// <c>OrientPyx.app/Contents/MacOS/</c> holding <c>OrientPyx</c> and <c>UpdateMac</c> side by side. The presence
    /// of that updater is our "installed" signal (see <see cref="IsVelopackInstallLayout"/>). A plain build (no
    /// updater) is left untouched so <c>dotnet run</c> writes next to the exe.
    ///
    /// CRITICAL: every auto-update replaces the whole <c>current</c> folder, so anything written under it
    /// (competition data, the app DB, logs) is destroyed on the next update. Early installed builds wrote
    /// their <c>events</c>/<c>data</c> straight into <c>current</c>; if that data is still there we rescue
    /// it into <c>data-root</c> before anything opens the databases (see <see cref="RescueDataFromInstallDir"/>).
    /// </summary>
    /// <summary>What the data-root redirection did before the activity log existed; App logs these once it does.</summary>
    internal static List<string> StartupNotes { get; } = [];

    /// <summary>
    /// Where a running window writes its discovery file (<c>mcp-endpoint.json</c>), computed like
    /// <see cref="RedirectDataRootIfInstalled"/> but without any of its side effects (no move, no rescue, no file
    /// association): the installed data root (and the pre-0.7.17 one, still in use while a file was open), else the
    /// folder of the exe.
    /// </summary>
    internal static IReadOnlyList<string> McpEndpointPaths()
    {
        var roots = new List<string>();
        try
        {
            var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (IsVelopackInstallLayout(appDir))
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (OperatingSystem.IsWindows())
                {
                    roots.Add(Path.Combine(localAppData, "OrientPyx-data"));
                    roots.Add(Path.Combine(localAppData, "OrientPyx", "data-root"));
                }
                else
                {
                    roots.Add(Path.Combine(localAppData, "OrientPyx", "data-root"));
                }
            }
            else
            {
                roots.Add(AppContext.BaseDirectory);
            }
        }
        catch
        {
            roots.Add(AppContext.BaseDirectory);
        }
        return roots.Select(DataAccess.Mcp.McpEndpointFile.PathIn).ToList();
    }

    private static void RedirectDataRootIfInstalled()
    {
        try
        {
            // AppContext.BaseDirectory ends with a trailing separator (...\current\). Directory.GetParent
            // on a trailing-slash path returns that same directory (...\current), NOT its parent, so we must
            // trim the separator first to reach ...\OrientPyx where Velopack's Update.exe lives. Missing this
            // made the "installed" check always fail, leaving data in the update-volatile install folder.
            var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!IsVelopackInstallLayout(appDir))
                return;

            // The whole program folder (Windows: the parent of «current», macOS: the .app bundle).
            var installDirectory = OperatingSystem.IsMacOS()
                ? Path.GetFullPath(Path.Combine(appDir, "..", ".."))
                : Directory.GetParent(appDir)?.FullName ?? appDir;
            AppDatabasePaths.UseInstallDirectory(installDirectory);

            // A launch takes .opyx only when no existing program opens it (an install made before the association
            // existed, a deleted copy, an unplugged flash drive) or it is this copy already; another copy keeps it until
            // «Налаштування → Файли .opyx → Відкривати цією програмою». Dev builds never register.
            if (OperatingSystem.IsWindows() && ArchiveAssociation.ClaimsOnLaunch(FileAssociation.CurrentHandler(), installDirectory))
                FileAssociation.Register(Environment.ProcessPath);

            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string root;
            if (OperatingSystem.IsWindows())
            {
                // The data root must live OUTSIDE the Velopack install folder %LocalAppData%\OrientPyx: an
                // uninstall deletes that folder whole. Builds up to 0.7.16 kept it at OrientPyx\data-root —
                // move it out once (a rename on the same volume); if a file is open (another instance), keep
                // using it in place this launch and retry next time.
                var legacy = Path.Combine(localAppData, "OrientPyx", "data-root");
                root = AppDatabasePaths.MoveLegacyDataRoot(legacy, Path.Combine(localAppData, "OrientPyx-data"), StartupNotes.Add);
                AppDatabasePaths.UseLegacyDataRoots(legacy);
            }
            else
            {
                // macOS: outside the .app bundle already (deleting the app leaves it).
                root = Path.Combine(localAppData, "OrientPyx", "data-root");
            }

            // Rescue any data an earlier build left inside the (update-volatile) install folder BEFORE we
            // point the app at data-root — otherwise the next update wipes it, as happened for existing users.
            RescueDataFromInstallDir(appDir, root);

            AppDatabasePaths.UseDataRoot(root);
        }
        catch
        {
            // Best-effort: if detection fails, fall back to the default (next to the exe).
        }
    }

    /// <summary>True when <paramref name="appDir"/> (the folder holding the running exe, no trailing separator)
    /// sits inside a Velopack install: <c>Update.exe</c> one level up on Windows, <c>UpdateMac</c> beside the exe
    /// inside the <c>.app</c> bundle on macOS. Both layouts are replaced wholesale by an update.</summary>
    private static bool IsVelopackInstallLayout(string appDir)
    {
        if (OperatingSystem.IsMacOS())
            return File.Exists(Path.Combine(appDir, "UpdateMac"));

        var updateExe = Path.Combine(Directory.GetParent(appDir)?.FullName ?? appDir, "Update.exe");
        return File.Exists(updateExe);
    }

    /// <summary>
    /// One-time rescue: moves <c>events</c>/<c>data</c> that an earlier installed build wrote inside the
    /// install folder (<paramref name="appDir"/>, i.e. <c>...\current</c>) into the stable
    /// <paramref name="dataRoot"/>. Only runs when data-root does not already have that folder, so it never
    /// clobbers newer data. Best-effort and copy-based (a cross-folder move can fail if a file is locked);
    /// the source is left in place — the next update removes it anyway.
    /// </summary>
    private static void RescueDataFromInstallDir(string appDir, string dataRoot)
    {
        foreach (var folder in new[] { AppDatabasePaths.DefaultEventsFolderName, AppDatabasePaths.DefaultDataFolderName })
        {
            try
            {
                var source = Path.Combine(appDir, folder);
                var destination = Path.Combine(dataRoot, folder);

                // Nothing to rescue, or the destination already exists (data-root wins) — skip.
                if (!Directory.Exists(source) || Directory.Exists(destination))
                    continue;

                // An empty leftover folder (just a stray "logs" subdir, no real data) isn't worth rescuing.
                if (!DirectoryHasFiles(source))
                    continue;

                CopyDirectory(source, destination);
            }
            catch
            {
                // Best-effort per folder: a failure to rescue one must not block startup.
            }
        }
    }

    /// <summary>True if the directory tree contains at least one file (not just empty sub-folders).</summary>
    private static bool DirectoryHasFiles(string path)
    {
        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Any();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Recursively copies a directory tree. Creates <paramref name="destination"/> if missing.</summary>
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: false);

        foreach (var dir in Directory.EnumerateDirectories(source))
            CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    /// <summary>
    /// Logs a crash and shows a user-facing crash dialog. Best-effort and re-entrancy-guarded:
    /// it must never throw (a failure here would mask the original crash) and must not loop if
    /// showing the dialog itself crashes.
    /// </summary>
    internal static void HandleCrash(string source, Exception? ex)
    {
        // A failure some fire-and-forget caller never awaited, already logged where it was caught (BusyService): the
        // finalizer brings it back here. It was handled — no second log entry, no crash dialog.
        if (source == "UnobservedTaskException" && BackgroundTaskErrors.IsLogged(ex))
            return;

        // A refused write to a day the user closed for editing is an expected outcome, not a crash: the
        // UI blocks these up front, so reaching here means a background path (an optimistic row delete,
        // a poller tick) hit the business-layer guard. Log it and carry on — never show a crash dialog.
        if (ex is OrientPyx.BusinessLogic.Models.DayLockedException
            || ex?.InnerException is OrientPyx.BusinessLogic.Models.DayLockedException)
        {
            LogCrash(source, ex);
            return;
        }

        // A station that lost its host: every background path (a debounced save, a preview refresh, a poller tick)
        // ends in HostUnreachableException while the connection is down. The offline banner already says so and
        // the station reconnects by itself — log it, never show a crash dialog for it.
        if (IsHostUnreachable(ex))
        {
            LogCrash(source, ex);
            return;
        }

        LogCrash(source, ex);

        if (_showingCrashDialog)
            return;
        _showingCrashDialog = true;

        try
        {
            ShowCrashDialog(source, ex?.Message);
        }
        catch
        {
            // Showing the dialog failed; release the guard so the next crash can still try.
            _showingCrashDialog = false;
        }
    }

    private static bool _showingCrashDialog;

    // True for a HostUnreachableException anywhere in the chain (an AggregateException from an unobserved task
    // wraps it; a busy-service rethrow may nest it once more).
    private static bool IsHostUnreachable(Exception? ex)
    {
        for (var depth = 0; ex is not null && depth < 8; depth++)
        {
            if (ex is OrientPyx.BusinessLogic.Models.Network.HostUnreachableException)
                return true;
            if (ex is AggregateException aggregate && aggregate.InnerExceptions.Any(IsHostUnreachable))
                return true;
            ex = ex.InnerException;
        }
        return false;
    }

    /// <summary>
    /// Appends a full crash report to crash.log next to the executable. Best-effort:
    /// never throws.
    /// </summary>
    private static void LogCrash(string source, Exception? ex)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("==================================================");
            sb.AppendLine($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] CRASH via {source}");
            sb.AppendLine(ex?.ToString() ?? "(no exception object)");
            sb.AppendLine();

            File.AppendAllText(CrashLogPath, sb.ToString());
        }
        catch
        {
            // swallow — logging must never throw
        }

        // Also record it in the events-folder activity log, if it's up yet.
        try
        {
            if (ex is not null)
                ActivityLog?.Error($"CRASH via {source}", ex);
        }
        catch
        {
            // swallow — logging must never throw
        }
    }

    /// <summary>
    /// Shows the crash window. If called off the UI thread (background/finalizer crash) it
    /// marshals to the dispatcher when one is still alive; otherwise it does nothing (the file
    /// log is the fallback). Never throws.
    /// </summary>
    private static void ShowCrashDialog(string source, string? message)
    {
        void Show()
        {
            var window = new CrashWindow(source, message, CrashLogPath);
            // Clear the guard once this dialog closes so a later, unrelated crash shows its own
            // dialog instead of being only logged. The guard exists to avoid stacking/looping
            // dialogs while one is already open, not to suppress every crash after the first.
            window.Closed += (_, _) => _showingCrashDialog = false;
            window.Show();
        }

        try
        {
            if (Dispatcher.UIThread.CheckAccess())
                Show();
            else
                Dispatcher.UIThread.Post(Show);
        }
        catch
        {
            // No live dispatcher (e.g. crash before/after the UI loop) — file log remains.
        }
    }
}
