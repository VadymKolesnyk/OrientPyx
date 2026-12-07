using System.IO;
using System.Text;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.SportIdent;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// Read-out straight from a USB SPORTident station. Every read-out watch (the finish, «Чіпи», the chip-scanning
/// dialog) attaches its read-out file here when it starts (<see cref="ReadoutFeed"/>); while one is attached and
/// this computer is set to read from the station («Тип відмітки» SPORTident + «Станція» + a port), the station port
/// is open and every card is appended to the file of the watch attached last, as a Config+ row — the file the watch
/// itself polls, so everything after the file stays exactly as with SPORTident Reader. One station, one port: the
/// newest watch gets the cards; when it detaches, the one before it gets them again.
/// </summary>
public sealed class StationReadoutService
{
    private readonly SportIdentStationReader _reader;
    private readonly IAppSettingsService _settings;
    private readonly IActivityLog _log;
    private readonly Lock _gate = new();
    private readonly List<Attachment> _attached = [];

    private ReadoutType _readoutType = ReadoutType.SportIdent;
    private StationReadoutSettings _station = StationReadoutSettings.Default;
    private bool _loaded;
    private CancellationTokenSource? _run;
    private string? _runPort;

    public StationReadoutService(SportIdentStationReader reader, IAppSettingsService settings, IActivityLog log)
    {
        _reader = reader;
        _settings = settings;
        _log = log;
    }

    /// <summary>The station link's latest state; null while the station is not in use.</summary>
    public SiStationStatus? Status { get; private set; }

    /// <summary>Raised on any thread when <see cref="Status"/> changes.</summary>
    public event Action<SiStationStatus?>? StatusChanged;

    /// <summary>The saved choice; valid once <see cref="LoadAsync"/> ran.</summary>
    public StationReadoutSettings Settings => _station;

    public ReadoutType ReadoutType => _readoutType;

    /// <summary>True when cards come from the station rather than from a file another program writes.</summary>
    public bool IsStationMode => _readoutType == ReadoutType.SportIdent && _station.FromStation;

    /// <summary>Reads the saved settings (once; <see cref="RefreshAsync"/> re-reads) and applies them.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (_loaded)
            return;
        await RefreshAsync(cancellationToken);
    }

    /// <summary>Re-reads «Тип відмітки» and the station choice (after a Settings change) and applies them.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var type = await _settings.GetReadoutTypeAsync(cancellationToken);
        var station = await _settings.GetStationReadoutAsync(cancellationToken);
        lock (_gate)
        {
            _readoutType = type;
            _station = station;
            _loaded = true;
        }
        Reconcile();
    }

    /// <summary>Saves the station choice and starts / stops / moves the station link to match.</summary>
    public async Task SaveAsync(StationReadoutSettings settings, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            _station = settings;
        Reconcile();
        await _settings.SaveStationReadoutAsync(settings, cancellationToken);
    }

    /// <summary>
    /// Attaches a watch on <paramref name="filePath"/>: from now on station cards go to it. <paramref name="newFileHeader"/>
    /// seeds a file that does not exist yet; <paramref name="cardWritten"/> runs after each card was appended (the
    /// watch reads the file at once). Dispose the result to detach.
    /// </summary>
    public IDisposable Attach(string filePath, Func<Task<string?>>? newFileHeader, Action cardWritten)
    {
        var attachment = new Attachment(this, filePath, newFileHeader, cardWritten);
        lock (_gate)
            _attached.Add(attachment);
        if (_loaded)
            Reconcile();
        else
            LoadAsync().Forget();
        return attachment;
    }

    private void Detach(Attachment attachment)
    {
        lock (_gate)
            _attached.Remove(attachment);
        Reconcile();
    }

    // Opens, moves or closes the station link to match the attached watches and the settings.
    private void Reconcile()
    {
        CancellationTokenSource? stop = null;
        string? startPort = null;
        CancellationToken startToken = default;
        lock (_gate)
        {
            var port = IsStationMode && _attached.Count > 0 && _station.PortName.Length > 0 ? _station.PortName : null;
            if (port == _runPort)
                return;

            stop = _run;
            _run = null;
            _runPort = port;
            if (port is not null)
            {
                _run = new CancellationTokenSource();
                startPort = port;
                startToken = _run.Token;
            }
        }

        stop?.Cancel();
        stop?.Dispose();
        if (startPort is null)
        {
            SetStatus(null);
            return;
        }

        _log.Action($"SPORTident station: reading from port {startPort}");
        Task.Run(() => _reader.RunAsync(startPort, WriteCardAsync, OnStatus, startToken), startToken).Forget();
    }

    private void OnStatus(SiStationStatus status)
    {
        var previous = Status;
        SetStatus(status);
        if (status.State is SiStationState.Ready or SiStationState.Reading or SiStationState.Connecting)
        {
            if (status.State == SiStationState.Ready && previous?.State is not (SiStationState.Ready or SiStationState.Reading))
                _log.Info($"SPORTident station connected: {status.Station?.Model} #{status.Station?.SerialNumber}");
            return;
        }
        // A problem: log it once, not on every reconnect attempt.
        if (previous?.State != status.State)
            _log.Info($"SPORTident station: {status.State}{(status.Card is { } c ? $" (card {c})" : string.Empty)}");
    }

    private void SetStatus(SiStationStatus? status)
    {
        Status = status;
        StatusChanged?.Invoke(status);
    }

    // Appends the card to the newest watch's file. Throws when it can't, so the station is not acknowledged and
    // the runner inserts the card again.
    private async Task WriteCardAsync(SiCardRead card, CancellationToken cancellationToken)
    {
        Attachment target;
        lock (_gate)
            target = _attached.Count > 0 ? _attached[^1] : throw new InvalidOperationException("No read-out is running.");

        string? header = null;
        if (target.NewFileHeader is not null)
            header = await target.NewFileHeader();
        FileReadoutPoller.EnsureFileExists(target.FilePath, header);

        var number = CountDataRows(target.FilePath) + 1;
        var row = SportIdentConfigPlusRowWriter.Row(card, number);
        await using (var stream = new FileStream(target.FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(row);
            await stream.WriteAsync(bytes, cancellationToken);
        }

        _log.Action($"SPORTident station: card {card.CardNumber} written to {Path.GetFileName(target.FilePath)}");
        target.CardWritten();
    }

    // The «No» of the next row: the data rows already in the file (lines after the header).
    private static int CountDataRows(string path)
    {
        try
        {
            var lines = 0;
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            while (reader.ReadLine() is { } line)
                if (line.Length > 0)
                    lines++;
            return Math.Max(0, lines - 1);
        }
        catch
        {
            return 0;
        }
    }

    private sealed class Attachment(StationReadoutService owner, string filePath, Func<Task<string?>>? newFileHeader, Action cardWritten)
        : IDisposable
    {
        private int _disposed;

        public string FilePath { get; } = filePath;
        public Func<Task<string?>>? NewFileHeader { get; } = newFileHeader;
        public Action CardWritten { get; } = cardWritten;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Detach(this);
        }
    }
}
