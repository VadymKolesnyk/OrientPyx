using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// Tells the read-outs that appeared in a watched file since the last tick from the ones already there (the file is
/// read whole every time). Rows are keyed by chip + read mark + occurrence, so a chip touched to the station again (a
/// new read mark, or a second identical row) counts as a new read. The first call only primes the tracker: what the
/// file held before the watch started is history. Not thread-safe — used on the poller's thread; a new watch takes a
/// new tracker.
/// </summary>
public sealed class NewReadTracker
{
    private const char Separator = '\x1F';

    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private bool _primed;

    /// <summary>False until the first call: the rows it gets are what the file already held.</summary>
    public bool IsPrimed => _primed;

    /// <summary>The chip numbers of the rows not seen on an earlier call, in file order.</summary>
    public IReadOnlyList<string> Extract(ChipReadData data) => Extract(data, commit: true);

    /// <summary>The same rows without marking them as seen, so rows whose import failed still count as new.</summary>
    public IReadOnlyList<string> Peek(ChipReadData data) => Extract(data, commit: false);

    private IReadOnlyList<string> Extract(ChipReadData data, bool commit)
    {
        var occurrence = new Dictionary<string, int>(StringComparer.Ordinal);
        var fresh = new List<string>();
        foreach (var record in data.Records)
        {
            var number = (record.ChipNumber ?? string.Empty).Trim();
            if (number.Length == 0)
                continue;
            var baseKey = number + Separator + record.ReadMark;
            var n = occurrence.TryGetValue(baseKey, out var seen) ? seen + 1 : 1;
            occurrence[baseKey] = n;
            var key = $"{baseKey}{Separator}{n}";
            if ((commit ? _seen.Add(key) : !_seen.Contains(key)) && _primed)
                fresh.Add(number);
        }

        if (commit)
            _primed = true;
        return fresh;
    }
}
