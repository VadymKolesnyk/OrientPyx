using System.Collections;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// Fire-and-forget UI work — a page reload on <c>SessionChanged</c>, a dashboard refresh tick, the day picker switching
/// the session's day. <see cref="Forget"/> observes the task, so a failure is never left to the finalizer, where it was
/// reported a second time as «CRASH via UnobservedTaskException» (with a crash dialog) after
/// <see cref="BusyService"/> had already logged it. The failure is written to the activity log unless that already
/// happened (<see cref="MarkLogged"/>) and shown as a toast — without it the page just stayed empty or stale. The
/// same message is toasted at most once per <see cref="ToastQuiet"/>, so a failing refresh timer can't flood the
/// screen. Wired once at start-up (<see cref="Configure"/>); unconfigured (tests), a failure is only observed.
/// </summary>
public static class BackgroundTaskErrors
{
    private const string LoggedKey = "OrientPyx.AlreadyLogged";
    private const int MaxMessageLength = 160;
    private static readonly TimeSpan ToastQuiet = TimeSpan.FromSeconds(30);
    private static readonly Lock Gate = new();

    private static IActivityLog? _log;
    private static IToastService? _toasts;
    private static ILocalizationService? _localization;
    private static string? _lastToast;
    private static DateTime _lastToastAt;

    public static void Configure(IActivityLog log, IToastService toasts, ILocalizationService localization)
    {
        _log = log;
        _toasts = toasts;
        _localization = localization;
    }

    /// <summary>Notes that <paramref name="exception"/> is already in the activity log, so no later observer (this
    /// class, the unobserved-task handler) writes it again.</summary>
    public static void MarkLogged(Exception exception)
    {
        try
        {
            exception.Data[LoggedKey] = true;
        }
        catch (NotSupportedException)
        {
            // A read-only Data dictionary: the worst case is one more log line.
        }
    }

    /// <summary>True when every exception inside <paramref name="exception"/> is already in the activity log.</summary>
    public static bool IsLogged(Exception? exception) => exception switch
    {
        null => false,
        AggregateException aggregate => aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(IsLogged),
        _ => exception.Data is IDictionary data && data.Contains(LoggedKey),
    };

    /// <summary>Lets <paramref name="task"/> run on without awaiting it, but never unobserved: a failure is logged
    /// (once) and shown to the user; a cancellation is ignored.</summary>
    public static void Forget(this Task task)
    {
        if (task.IsCompletedSuccessfully)
            return;
        task.ContinueWith(static t => Report(t.Exception!), CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static void Report(AggregateException aggregate)
    {
        var exception = aggregate.InnerExceptions.Count == 1 ? aggregate.InnerExceptions[0] : aggregate;
        if (exception is OperationCanceledException)
            return;
        if (!IsLogged(exception))
        {
            _log?.Error("Background UI work failed", exception);
            MarkLogged(exception);
        }

        if (_toasts is null || _localization is null)
            return;
        var detail = Shorten(exception.GetBaseException().Message);
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            if (detail == _lastToast && now - _lastToastAt < ToastQuiet)
                return;
            _lastToast = detail;
            _lastToastAt = now;
        }
        _toasts.Show(
            _localization.Get("BackgroundError.Toast.Title"),
            string.Format(_localization.Get("BackgroundError.Toast.Message"), detail));
    }

    // The first line of the message, cut to fit a toast (an SQLite message ends in a long help URL).
    private static string Shorten(string message)
    {
        var line = message.Split('\n', 2)[0].Trim();
        return line.Length <= MaxMessageLength ? line : line[..MaxMessageLength].TrimEnd() + "…";
    }
}
