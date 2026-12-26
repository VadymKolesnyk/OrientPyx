using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.AutoExport;

/// <summary>
/// <see cref="IAutoExportService"/>: the run's ResultList (with the days of the competition's «Кілька днів», the summary
/// included) and StartList (the run's day) from <see cref="IIofExportService"/>, written by <see cref="IAutoExportWriter"/>;
/// after a write the user's program — once per written file when its arguments name it, else once — and again on the
/// next tick after it failed (an upload that did not get through is retried, though nothing changed).
/// </summary>
public sealed class AutoExportService(
    IIofExportService iof,
    ICompetitionEditorService editor,
    IAutoExportWriter writer,
    IActivityLog log) : IAutoExportService
{
    /// <summary>How long the program after a write may run before it is stopped (a hung upload must not stall the loop).</summary>
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(2);

    // The command targets (a file path, or the folder for a command naming no file) whose last run failed.
    private readonly HashSet<string> _retry = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _retryGate = new();

    public async Task<AutoExportTickResult> ExportAsync(AutoExportRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        var settings = run.Settings.Normalized();
        var files = new List<AutoExportFileResult>();
        if (settings.WriteResults)
            files.Add(await WriteAsync(run, settings, IofListKind.ResultList, await ResultDaysAsync(run, cancellationToken),
                cancellationToken));
        if (settings.WriteStartList)
            files.Add(await WriteAsync(run, settings, IofListKind.StartList, [run.DayId], cancellationToken));

        var commands = new List<AutoExportCommandRun>();
        if (settings.HasCommand)
        {
            if (AutoExportCommandLine.NamesFile(settings.CommandArguments))
            {
                foreach (var file in files.Where(f => Due(f.FullPath, f.Outcome == AutoExportFileOutcome.Written)))
                    commands.Add(await RunCommandAsync(settings, file.FullPath, file.FullPath, cancellationToken));
            }
            else if (Due(settings.Folder, files.Any(f => f.Outcome == AutoExportFileOutcome.Written)))
            {
                commands.Add(await RunCommandAsync(settings, settings.Folder, null, cancellationToken));
            }
        }
        return new AutoExportTickResult(files, commands);
    }

    private async Task<AutoExportFileResult> WriteAsync(AutoExportRun run, AutoExportSettings settings, IofListKind kind,
        IReadOnlyList<Guid> dayIds, CancellationToken ct)
    {
        var content = await iof.BuildAsync(new IofExportRequest(kind, dayIds, run.DayLabel) { LegLabel = run.LegLabel, Text = run.Text }, ct);
        return await writer.WriteAsync(settings.Folder, settings.FileName(kind), content, ct);
    }

    // The run's day; with «Кілька днів» in the competition's IOF settings, its ticked days (none ticked = all) and the
    // run's day, in day order.
    private async Task<IReadOnlyList<Guid>> ResultDaysAsync(AutoExportRun run, CancellationToken ct)
    {
        var saved = await editor.GetIofExportSettingsAsync(ct);
        if (saved is not { MultiDay: true })
            return [run.DayId];
        var days = await editor.GetDaysAsync(ct);
        if (days.Count < 2)
            return [run.DayId];
        var ticked = saved.DayIds.Count == 0 ? null : saved.DayIds.ToHashSet();
        return days
            .Where(d => d.Id == run.DayId || ticked is null || ticked.Contains(d.Id))
            .OrderBy(d => d.Number)
            .Select(d => d.Id)
            .ToList();
    }

    // A command runs for a target after a write there, or again after its last run there failed.
    private bool Due(string target, bool written)
    {
        lock (_retryGate)
            return written || _retry.Contains(target);
    }

    private async Task<AutoExportCommandRun> RunCommandAsync(AutoExportSettings settings, string target, string? filePath,
        CancellationToken ct)
    {
        var arguments = AutoExportCommandLine.Expand(settings.CommandArguments, filePath);
        var result = await writer.RunCommandAsync(settings.CommandPath, arguments, settings.Folder, CommandTimeout, ct);
        lock (_retryGate)
        {
            if (result.Succeeded)
                _retry.Remove(target);
            else
                _retry.Add(target);
        }

        // Every run, with its outcome: «did the upload run?» is answered from events/logs.
        var what = $"Auto-export: command «{settings.CommandPath}» {string.Join(" ", arguments.Select(Quote))}";
        if (result.StartError is not null)
            log.Info($"{what} did not start: {result.StartError}");
        else if (result.TimedOut)
            log.Info($"{what} stopped after {CommandTimeout.TotalSeconds:0} s");
        else
            log.Info($"{what} exited with {result.ExitCode}{(result.Output.Length > 0 ? $": {result.Output}" : string.Empty)}");
        return new AutoExportCommandRun(filePath, result);
    }

    private static string Quote(string argument) => argument.Contains(' ') ? $"\"{argument}\"" : argument;
}
