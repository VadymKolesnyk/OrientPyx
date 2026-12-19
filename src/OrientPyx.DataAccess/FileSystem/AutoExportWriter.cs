using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.FileSystem;

/// <summary>
/// <see cref="IAutoExportWriter"/>: a file goes to «&lt;name&gt;.tmp» beside it and is then moved over it, so LiveResults Client or
/// a sync program never reads half a file. A move is no write, and LiveResults Client watches its folder only for writes
/// to «*.xml», so the moved file's write time is then set to now; LiveResults deletes a file once read, and the next tick
/// writes it again. A file whose content (the IOF <c>createTime</c> aside) is already on disk is left alone — otherwise
/// every tick would look like a new file to them. The hash of what is on disk is kept with the
/// file's time and size, so an unchanged file is not read again on every tick.
/// </summary>
public sealed partial class AutoExportWriter : IAutoExportWriter
{
    // A reader (LiveResults, an FTP client) may hold the file for a moment: the move is tried a few times.
    private const int MoveAttempts = 4;
    private static readonly TimeSpan MoveRetryDelay = TimeSpan.FromMilliseconds(250);

    // The end of a program's output kept for the log.
    private const int OutputLimit = 600;

    private readonly ConcurrentDictionary<string, DiskStamp> _known = new(StringComparer.OrdinalIgnoreCase);

    public async Task<AutoExportFileResult> WriteAsync(string folder, string fileName, byte[] content,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (string.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder))
            throw new AutoExportException(AutoExportFailureKind.FolderUnavailable, folder);

        var path = Path.GetFullPath(Path.Combine(folder, fileName));
        var temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(folder);
            var hash = Hash(content);
            if (await SameOnDiskAsync(path, hash, cancellationToken))
                return new AutoExportFileResult(fileName, path, AutoExportFileOutcome.Unchanged, content.LongLength);

            await File.WriteAllBytesAsync(temp, content, cancellationToken);
            await MoveOverAsync(temp, path, cancellationToken);
            if (Touch(path) is { } written)
                _known[path] = new DiskStamp(written, content.LongLength, hash);
            return new AutoExportFileResult(fileName, path, AutoExportFileOutcome.Written, content.LongLength);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            throw new AutoExportException(KindOf(ex), ex.Message, ex);
        }
        catch (OperationCanceledException)
        {
            TryDelete(temp);
            throw;
        }
    }

    public async Task<ExternalCommandResult> RunCommandAsync(string program, IReadOnlyList<string> arguments,
        string workingDirectory, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var info = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (Directory.Exists(workingDirectory))
            info.WorkingDirectory = workingDirectory;
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        var output = new StringBuilder();
        void Append(object? sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Data))
                return;
            lock (output)
            {
                if (output.Length > 0)
                    output.Append(' ');
                output.Append(e.Data.Trim());
                if (output.Length > OutputLimit * 2)
                    output.Remove(0, output.Length - OutputLimit);
            }
        }
        string Output()
        {
            lock (output)
                return output.Length <= OutputLimit ? output.ToString() : "…" + output.ToString(output.Length - OutputLimit, OutputLimit);
        }

        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += Append;
        process.ErrorDataReceived += Append;
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new ExternalCommandResult(null, string.Empty, ex.Message);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            return new ExternalCommandResult(null, Output(), TimedOut: true);
        }
        // The output events may still be on their way after the exit.
        process.WaitForExit();
        return new ExternalCommandResult(process.ExitCode, Output());
    }

    // True when the file holds the content of this hash: from the stamp of the last write/read when the file is as it
    // was then, else read and hashed again (it was changed or deleted by someone else, or the app started anew).
    private async Task<bool> SameOnDiskAsync(string path, string hash, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            _known.TryRemove(path, out _);
            return false;
        }
        if (_known.TryGetValue(path, out var stamp) && stamp.Time == info.LastWriteTimeUtc && stamp.Length == info.Length)
            return stamp.Hash == hash;

        byte[] existing;
        await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                         FileShare.ReadWrite | FileShare.Delete, 81920, useAsync: true))
        {
            existing = new byte[stream.Length];
            await stream.ReadExactlyAsync(existing, ct);
        }
        var onDisk = Hash(existing);
        _known[path] = new DiskStamp(info.LastWriteTimeUtc, info.Length, onDisk);
        return onDisk == hash;
    }

    private static async Task MoveOverAsync(string temp, string path, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(temp, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < MoveAttempts && (ex is UnauthorizedAccessException || IsInUse(ex)))
            {
                await Task.Delay(MoveRetryDelay, ct);
            }
        }
    }

    // Sets the moved file's write time to now, which raises the change a folder watcher waits for. Null when a reader
    // already took the file away (LiveResults deletes it once read).
    private static DateTime? Touch(string path)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The content's hash without the IOF creation time (the root's createTime changes on every build).
    private static string Hash(byte[] content)
    {
        var text = Encoding.UTF8.GetString(content);
        var stable = CreateTime().Replace(text, string.Empty, 1);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stable)));
    }

    [GeneratedRegex("\\screateTime=\"[^\"]*\"")]
    private static partial Regex CreateTime();

    private static AutoExportFailureKind KindOf(Exception ex) => ex switch
    {
        DirectoryNotFoundException or DriveNotFoundException => AutoExportFailureKind.FolderUnavailable,
        UnauthorizedAccessException => AutoExportFailureKind.AccessDenied,
        _ when IsDiskFull(ex) => AutoExportFailureKind.DiskFull,
        _ when IsInUse(ex) => AutoExportFailureKind.FileInUse,
        _ => AutoExportFailureKind.WriteFailed,
    };

    // ERROR_DISK_FULL / ERROR_HANDLE_DISK_FULL on Windows, ENOSPC elsewhere.
    private static bool IsDiskFull(Exception ex) =>
        OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 112 or 39 : ex.HResult == 28;

    // ERROR_SHARING_VIOLATION / ERROR_LOCK_VIOLATION (Windows; elsewhere a reader never blocks a rename).
    private static bool IsInUse(Exception ex) =>
        ex is IOException && OperatingSystem.IsWindows() && (ex.HResult & 0xFFFF) is 32 or 33;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception)
        {
            // Best effort: a stale .tmp is replaced by the next write.
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // Already gone.
        }
    }

    private sealed record DiskStamp(DateTime Time, long Length, string Hash);
}
