namespace OrientPyx.Presentation.Services;

/// <summary>
/// One fill-handle write over many cells (<c>SheetTable.Fill</c>). The table opens it round the writes; a page whose
/// check of a written value runs later, per row — a chip another runner holds, a start number already taken — joins
/// the batch while the value is written (<see cref="Current"/>, synchronously, like <see cref="Undo.UndoGesture"/>),
/// refuses such a value without asking (<see cref="Skip"/>) and leaves when its check is done. Once the table has
/// closed the batch and the last joined check has left, everything skipped is reported once — one toast for the whole
/// fill instead of a question per row. UI thread only.
/// </summary>
public sealed class SheetFillBatch
{
    private static SheetFillBatch? _current;

    private readonly List<string> _skipped = [];
    private Action<IReadOnlyList<string>>? _report;
    private int _pending;
    private bool _closed;
    private bool _done;

    private SheetFillBatch()
    {
    }

    /// <summary>The fill whose values are being written right now, or null outside one.</summary>
    public static SheetFillBatch? Current => _current;

    /// <summary>Opens a batch for the writes made until the returned scope is disposed.</summary>
    public static IDisposable Begin()
    {
        var batch = new SheetFillBatch();
        var previous = _current;
        _current = batch;
        return new Scope(batch, previous);
    }

    /// <summary>
    /// A check of a value this fill wrote, finished later: call now, while the value is written, and
    /// <see cref="Leave"/> when the check is done. <paramref name="report"/> shows what was skipped (the first one given
    /// is used).
    /// </summary>
    public void Join(Action<IReadOnlyList<string>> report)
    {
        _report ??= report;
        _pending++;
    }

    /// <summary>A value refused instead of asked about — already described for the report («чіп 2001003 — Бігун 20»).</summary>
    public void Skip(string description) => _skipped.Add(description);

    /// <summary>A joined check is done; the last one after the close reports.</summary>
    public void Leave()
    {
        _pending--;
        Finish();
    }

    /// <summary>Joins <see cref="Current"/> (if any) for a check that <paramref name="check"/> runs, and leaves it when the
    /// check ends, however it ends.</summary>
    public static Task Track(Action<IReadOnlyList<string>> report, Func<SheetFillBatch?, Task> check)
    {
        var batch = _current;
        batch?.Join(report);
        return Run(batch, check);
    }

    private static async Task Run(SheetFillBatch? batch, Func<SheetFillBatch?, Task> check)
    {
        try
        {
            await check(batch);
        }
        finally
        {
            batch?.Leave();
        }
    }

    private void Finish()
    {
        if (_done || !_closed || _pending > 0)
            return;
        _done = true;
        if (_skipped.Count > 0)
            _report?.Invoke(_skipped);
    }

    private sealed class Scope(SheetFillBatch batch, SheetFillBatch? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            if (ReferenceEquals(_current, batch))
                _current = previous;
            batch._closed = true;
            batch.Finish();
        }
    }
}
