using OrientPyx.BusinessLogic.Services.Text;
using System.IO;
using System.Text;
using OrientPyx.BusinessLogic.Services.Undo;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// Default <see cref="IFileReadoutPoller"/>. Runs a single background loop (a
/// <see cref="CancellationTokenSource"/> plus <c>Task.Delay</c>, the same shape as the grids'
/// debounced save) that reads the file and awaits the callback, then waits the interval. No timer,
/// no hosted service, no extra dependency.
/// </summary>
public sealed class FileReadoutPoller : IFileReadoutPoller
{
    private CancellationTokenSource? _cts;
    private SemaphoreSlim? _kick;

    public void Start(string filePath, TimeSpan interval, Func<string, Task> onContent,
        Func<Task<string?>>? newFileContent = null)
    {
        ArgumentNullException.ThrowIfNull(onContent);

        Stop();

        // Floor the interval so a 0 (or tiny) value can't spin the loop.
        if (interval < TimeSpan.FromSeconds(1))
            interval = TimeSpan.FromSeconds(1);

        var cts = new CancellationTokenSource();
        var kick = new SemaphoreSlim(0, 1);
        _cts = cts;
        _kick = kick;
        _ = RunAsync(filePath, interval, onContent, newFileContent, kick, cts.Token);
    }

    /// <summary>
    /// Reads the file now instead of at the end of the current interval — after the station reader appended a card,
    /// so it shows at once. No-op when nothing is watched or a read is already due.
    /// </summary>
    public void PollNow()
    {
        try
        {
            if (_kick is { CurrentCount: 0 } kick)
                kick.Release();
        }
        catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException)
        {
            // Already kicked, or the watch just stopped.
        }
    }

    /// <summary>
    /// Creates the file (and any missing parent folders) so the SI software can write to it and the poll
    /// has something to read, seeded with <paramref name="content"/> — the header row the timing software
    /// writes only into a file it creates itself (SPORTident ReaderUI appends to an existing file without
    /// one, and a header-keyed parser then reads nothing). An existing <b>empty</b> file is seeded too: that
    /// is what an earlier start left behind before the reader was pointed at it. A file with content is
    /// never touched. Best-effort: a failure just means the loop reads nothing until the file appears.
    /// </summary>
    public static void EnsureFileExists(string filePath, string? content = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return;
            if (File.Exists(filePath) && (content is null || new FileInfo(filePath).Length > 0))
                return;

            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            // UTF-8 with BOM, exactly as ReaderUI writes its own files (the parsers strip it).
            File.WriteAllText(filePath, content ?? string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }
        catch
        {
            // Could not create it (bad path, permissions); the poll will simply find nothing to read.
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _kick = null;
    }

    private static async Task RunAsync(
        string filePath,
        TimeSpan interval,
        Func<string, Task> onContent,
        Func<Task<string?>>? newFileContent,
        SemaphoreSlim kick,
        CancellationToken token)
    {
        // A background process never joins the undo step of the action that started it.
        using var noUndo = UndoScope.Suppress();
        try
        {
            string? seed = null;
            if (newFileContent is not null)
            {
                try { seed = await newFileContent(); }
                catch (OperationCanceledException) { throw; }
                catch { /* no seed — the file is still created, just empty */ }
            }
            EnsureFileExists(filePath, seed);

            string? previous = null;
            while (!token.IsCancellationRequested)
            {
                var raw = await TryReadAsync(filePath, token);
                var content = raw is null ? null : CompleteLines(raw, previous);
                previous = raw;
                if (content is not null)
                    await onContent(content);

                // Wait the interval, or less when PollNow kicks the loop.
                await kick.WaitAsync(interval, token);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped (or replaced) — expected.
        }
        catch
        {
            // The loop must never crash the app; a failing read/callback just ends this watch.
        }
    }

    /// <summary>
    /// The part of a read-out file that is safe to import: everything up to its last line break. A last line without
    /// one may be a record the timing software is writing at this very moment — on macOS / Linux nothing locks the file
    /// while it writes, so a read can land mid-record — and importing it would store a chip with half its punches. That
    /// tail is held back until the next tick shows the same content again (a writer that ends its last record without
    /// a line break still gets it read, one tick later). Null when nothing complete is there yet.
    /// </summary>
    public static string? CompleteLines(string current, string? previous)
    {
        if (current.Length == 0 || current.EndsWith('\n') || current == previous)
            return current;
        var lastBreak = current.LastIndexOf('\n');
        return lastBreak < 0 ? null : current[..(lastBreak + 1)];
    }

    // Reads the file allowing concurrent writers (the SI software keeps the log open), so we never
    // fight it for a lock. We share read AND write so an open that keeps the file with FileShare.Read
    // doesn't lock us out. Some writers, though, briefly hold the file *exclusively* (FileShare.None)
    // while flushing a record — that open throws an IOException and would drop the whole tick. So we
    // retry the open a few times with a short backoff inside the tick before giving up; a still-locked
    // or missing file then yields null and the loop retries next tick.
    private const int OpenAttempts = 5;
    private static readonly TimeSpan OpenRetryDelay = TimeSpan.FromMilliseconds(100);

    private static async Task<string?> TryReadAsync(string filePath, CancellationToken token)
    {
        for (var attempt = 0; attempt < OpenAttempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(
                    filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var buffer = new MemoryStream();
                await stream.CopyToAsync(buffer, token);
                // A readout file has no in-band encoding: SPORTident exports are UTF-8, Sport Time is
                // windows-1251. Decode via the shared reader so either format reads correctly regardless
                // of which timing system the operator selected.
                return CsvEncodingReader.Decode(buffer.ToArray());
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (IOException) when (attempt < OpenAttempts - 1)
            {
                // Most likely a transient exclusive lock while the writer flushes — wait and retry.
                await Task.Delay(OpenRetryDelay, token);
            }
            catch
            {
                return null;
            }
        }

        return null;
    }
}
