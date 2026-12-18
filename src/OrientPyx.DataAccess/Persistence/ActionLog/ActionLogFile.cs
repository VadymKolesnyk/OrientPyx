using System.Globalization;
using System.Text;
using System.Text.Json;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Persistence.ActionLog;

/// <summary>
/// The competition's action log («Довідка → Журнал дій»): <c>action-log.jsonl</c> in the competition folder, one JSON
/// line per committed write to <c>event.db</c> (<see cref="ActionLogEntry"/>). Appended by
/// <see cref="Undo.UndoRecorder"/> in the process that owns the database, so a host logs its stations' writes too; it
/// travels with the folder (archives, renames). Best-effort: a failed append or a broken line never breaks a write
/// or the reading.
/// </summary>
internal static class ActionLogFile
{
    public const string FileName = "action-log.jsonl";

    /// <summary>Rows kept per write; a larger write (an import) keeps its first ones and its <c>Total</c>.</summary>
    internal const int MaxChangesPerEntry = 500;

    /// <summary>Longest value kept (punch lists are cut).</summary>
    internal const int MaxValueLength = 300;

    /// <summary>Longest JSON value (a settings row) kept whole: the log shows what changed inside it, so it must parse.</summary>
    internal const int MaxJsonLength = 64_000;

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static string PathFor(string eventFolderPath) => Path.Combine(eventFolderPath, FileName);

    public static void Append(string eventFolderPath, ActionLogEntry entry)
    {
        if (entry.Changes.Count == 0)
            return;
        try
        {
            var line = JsonSerializer.Serialize(entry, Json) + "\n";
            lock (Gate)
                File.AppendAllText(PathFor(eventFolderPath), line, Encoding.UTF8);
        }
        catch
        {
            // The log must never fail a write that is already committed.
        }
    }

    /// <summary>The newest <paramref name="maxEntries"/> entries, oldest first; unreadable lines are skipped.</summary>
    public static IReadOnlyList<ActionLogEntry> Read(string eventFolderPath, int maxEntries, CancellationToken cancellationToken)
    {
        var path = PathFor(eventFolderPath);
        if (maxEntries <= 0 || !File.Exists(path))
            return [];

        var newest = new Queue<string>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (line.Length == 0)
                    continue;
                newest.Enqueue(line);
                if (newest.Count > maxEntries)
                    newest.Dequeue();
            }
        }
        catch (IOException)
        {
            return [];
        }

        var entries = new List<ActionLogEntry>(newest.Count);
        foreach (var line in newest)
        {
            try
            {
                if (JsonSerializer.Deserialize<ActionLogEntry>(line, Json) is { } entry)
                    entries.Add(entry);
            }
            catch (JsonException)
            {
                // A line cut by a crash mid-append: skip it.
            }
        }
        return entries;
    }

    /// <summary>A model value as invariant text (null stays null); long text is cut.</summary>
    public static string? Format(object? value)
    {
        var text = value switch
        {
            null => null,
            string s => s,
            Guid g => g.ToString("D"),
            DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            TimeSpan t => t.ToString(t.Days > 0 ? @"d\.hh\:mm\:ss" : @"hh\:mm\:ss", CultureInfo.InvariantCulture),
            bool b => b ? "true" : "false",
            byte[] bytes => $"({bytes.Length} B)",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        };
        var limit = text is ['{' or '[', ..] ? MaxJsonLength : MaxValueLength;
        if (text is not null && text.Length > limit)
            text = text[..limit] + "…";
        return text;
    }
}
