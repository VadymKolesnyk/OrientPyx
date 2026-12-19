using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// The folder side of «Автоекспорт» (DataAccess, this computer's files): writing an IOF XML file so that a reader never
/// sees half of it and an unchanged file is left alone, and running the program the user set after a write.
/// </summary>
public interface IAutoExportWriter
{
    /// <summary>
    /// Writes <paramref name="content"/> as <paramref name="fileName"/> in <paramref name="folder"/> (created when missing):
    /// into «&lt;name&gt;.tmp» in the same folder, then moved over the file. When the file already holds the same content
    /// (its <c>createTime</c> aside) nothing is written. A failure is an <see cref="AutoExportException"/>.
    /// </summary>
    Task<AutoExportFileResult> WriteAsync(string folder, string fileName, byte[] content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="program"/> with <paramref name="arguments"/> — no shell, each argument passed as it is — in
    /// <paramref name="workingDirectory"/>, and waits for it up to <paramref name="timeout"/> (then it is killed). Never
    /// throws for the program itself: one that cannot start or fails is in the result.
    /// </summary>
    Task<ExternalCommandResult> RunCommandAsync(string program, IReadOnlyList<string> arguments, string workingDirectory,
        TimeSpan timeout, CancellationToken cancellationToken = default);
}
