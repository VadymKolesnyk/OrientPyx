namespace OrientPyx.BusinessLogic.Models;

/// <summary>What a tick of the auto-export did to one file.</summary>
public enum AutoExportFileOutcome
{
    /// <summary>The content changed: the file was replaced (written next to it, then moved over it).</summary>
    Written,

    /// <summary>The same content as the file on disk (the creation time aside): left alone.</summary>
    Unchanged,
}

/// <summary>One file of a tick: its name, full path, what happened and its size.</summary>
public sealed record AutoExportFileResult(string FileName, string FullPath, AutoExportFileOutcome Outcome, long Bytes);

/// <summary>
/// A run of the program after a write: its exit code (null = it did not start or was stopped), the end of what it printed,
/// why it did not start, and whether it was stopped for running too long.
/// </summary>
public sealed record ExternalCommandResult(int? ExitCode, string Output, string? StartError = null, bool TimedOut = false)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>One run of the command in a tick; <see cref="FilePath"/> is the file it was given (null when its arguments
/// name no file — then it runs once a tick).</summary>
public sealed record AutoExportCommandRun(string? FilePath, ExternalCommandResult Result);

/// <summary>A tick of the auto-export: the files, then the command runs.</summary>
public sealed record AutoExportTickResult(IReadOnlyList<AutoExportFileResult> Files, IReadOnlyList<AutoExportCommandRun> Commands);

/// <summary>
/// The auto-export of the open competition: the settings it was started with and the day it writes (the day it was
/// started on; a multi-day ResultList adds the days of the competition's IOF settings). The localized «День» / «етап»
/// come with it (BusinessLogic has no strings).
/// </summary>
public sealed record AutoExportRun(AutoExportSettings Settings, Guid DayId, string DayLabel, string LegLabel)
{
    /// <summary>A localization key → its text (plugin column labels); null = no labels.</summary>
    public Func<string, string>? Text { get; init; }
}

/// <summary>Why a file could not be written — the auto-export's page and log say it in words.</summary>
public enum AutoExportFailureKind
{
    /// <summary>The folder does not exist and cannot be created (a missing drive, a network share gone).</summary>
    FolderUnavailable,

    /// <summary>No right to write there.</summary>
    AccessDenied,

    /// <summary>The disk is full.</summary>
    DiskFull,

    /// <summary>Another program holds the file (the next tick tries again).</summary>
    FileInUse,

    /// <summary>Any other write failure.</summary>
    WriteFailed,
}

/// <summary>A file of the auto-export could not be written; <see cref="Detail"/> is the system's message.</summary>
public sealed class AutoExportException(AutoExportFailureKind kind, string detail, Exception? inner = null)
    : Exception(detail, inner)
{
    public AutoExportFailureKind Kind { get; } = kind;

    public string Detail { get; } = detail;
}
