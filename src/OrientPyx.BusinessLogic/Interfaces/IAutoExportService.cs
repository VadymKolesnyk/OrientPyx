using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// One tick of «Онлайн-результати → Автоекспорт»: the IOF XML files of the run's day (<see cref="IIofExportService"/> — the same
/// content as «Результати й спліти (IOF XML)» / «Стартовий протокол (IOF XML)»), written into the folder through
/// <see cref="IAutoExportWriter"/>, then the program after a write. Works on the open competition, like the IOF pages.
/// </summary>
public interface IAutoExportService
{
    /// <summary>
    /// Builds and writes the files the run asks for. A file that cannot be written throws (an
    /// <see cref="AutoExportException"/>); the command never does — its failure is in the result, it runs again on the next
    /// tick (even with nothing new to write) and every run goes to the activity log.
    /// </summary>
    Task<AutoExportTickResult> ExportAsync(AutoExportRun run, CancellationToken cancellationToken = default);
}
