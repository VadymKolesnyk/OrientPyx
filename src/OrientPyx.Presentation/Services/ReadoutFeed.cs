namespace OrientPyx.Presentation.Services;

/// <summary>
/// The read-out watch every page uses (<see cref="IFileReadoutPoller"/>): polls the read-out file as always and,
/// while it runs, attaches that file to the <see cref="StationReadoutService"/>, so with «Станція» chosen the cards
/// read straight from the USB station land in the same file — and show at once, the station kicking the poll.
/// </summary>
public sealed class ReadoutFeed : IFileReadoutPoller
{
    private readonly FileReadoutPoller _poller = new();
    private readonly StationReadoutService _station;
    private IDisposable? _attachment;

    public ReadoutFeed(StationReadoutService station) => _station = station;

    public void Start(string filePath, TimeSpan interval, Func<string, Task> onContent,
        Func<Task<string?>>? newFileContent = null)
    {
        _attachment?.Dispose();
        _poller.Start(filePath, interval, onContent, newFileContent);
        _attachment = _station.Attach(filePath, newFileContent, _poller.PollNow);
    }

    public void Stop()
    {
        _attachment?.Dispose();
        _attachment = null;
        _poller.Stop();
    }
}
