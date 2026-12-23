using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mcp;

namespace OrientPyx.BusinessLogic.Services.Mcp.Tools;

/// <summary>
/// «Файл → Резервні копії»: <c>get_backups</c> reads the state of the automatic backups of THIS computer and the copies of the
/// open competition; <c>backup_now</c> makes a marked «[вручну]» copy (a file into the backup folder — class File, like an
/// export). The backup settings are program settings and restoring a copy is an import over a competition: both are done only
/// in the program.
/// </summary>
public sealed class BackupTools(McpContext ctx) : IMcpToolHandler
{
    public IReadOnlyCollection<string> Tools { get; } = ["get_backups", "backup_now"];

    public Task<object?> InvokeAsync(string tool, McpArgs args, McpCall call, CancellationToken cancellationToken) => tool switch
    {
        "get_backups" => GetAsync(args, cancellationToken),
        "backup_now" => NowAsync(args, call, cancellationToken),
        _ => throw new McpToolException($"Unknown tool '{tool}'."),
    };

    private async Task<object?> GetAsync(McpArgs args, CancellationToken cancellationToken)
    {
        var competition = ctx.ReadCompetition(args);
        var settings = await ctx.Get<IAppSettingsService>().GetAutoBackupSettingsAsync(cancellationToken);
        var copies = settings.HasFolder
            ? ctx.Get<IBackupFolder>().List(settings.Folder, competition.Identifier).OrderByDescending(c => c.Time).ToList()
            : [];
        return new
        {
            competition = competition.Identifier,
            enabled = settings.IsActive,
            folder = settings.HasFolder ? settings.Folder : null,
            interval_minutes = settings.IntervalMinutes,
            keep_last = settings.KeepLast,
            on_day_close = settings.OnDayClose,
            on_exit = settings.OnExit,
            hourly = settings.Hourly,
            last_copy = copies.Count > 0 ? Time(copies[0].Time) : null,
            copy_count = copies.Count,
            copies = copies.Take(Math.Clamp(args.Int("limit") ?? 30, 1, 200)).Select(c => new
            {
                time = Time(c.Time),
                mark = Mark(c.Kind),
                day = c.DayNumber,
                size_bytes = c.Bytes,
                file = Path.GetFileName(c.Path),
            }).ToList(),
            role = ctx.Workspace.Role.ToString().ToLowerInvariant(),
            note = "Copies of this computer (a station keeps its own). Settings and restoring a copy are done only in OrientPyx: " +
                "«Файл → Резервні копії». The process line (running / failing) is in get_background_status.",
        };
    }

    private async Task<object?> NowAsync(McpArgs args, McpCall call, CancellationToken cancellationToken)
    {
        var competition = ctx.RequireCompetition(args);
        var settings = await ctx.Get<IAppSettingsService>().GetAutoBackupSettingsAsync(cancellationToken);
        if (!settings.HasFolder)
            throw new McpToolException("No backup folder is chosen. The user chooses it in OrientPyx: «Файл → Резервні копії» (the automatic copies stay off until they switch them on).");
        var summary = ChangeSummary.Of("Mcp.Change.BackupNow", $"Make a backup copy of {competition.Identifier} now", competition.Identifier);
        var write = new McpWrite("backup_now", McpToolClass.File, competition, null, summary, Undoable: false);
        return await ctx.Writer.RunAsync(write, async t =>
        {
            var outcome = await ctx.Ui.BackupNowAsync(t)
                ?? throw new McpToolException("The copy was not made (no backup folder or no competition open).");
            return new
            {
                competition = competition.Identifier,
                mark = "manual",
                file = outcome.Path is null ? null : Path.GetFileName(outcome.Path),
                path = outcome.Path,
                size_bytes = outcome.Bytes,
                pruned = outcome.Pruned,
                seconds = Math.Round(outcome.Elapsed.TotalSeconds, 1),
            };
        }, call, cancellationToken);
    }

    private static string Time(DateTime time) => time.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private static string Mark(BackupKind kind) => kind switch
    {
        BackupKind.DayClosed => "day_closed",
        BackupKind.Exit => "exit",
        BackupKind.Manual => "manual",
        BackupKind.BeforeClear => "before_clear",
        _ => "regular",
    };
}
