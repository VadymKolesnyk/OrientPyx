using System.Text;
using OrientPyx.BusinessLogic.Interfaces;

namespace OrientPyx.BusinessLogic.Services.SportIdent;

/// <summary>What the station link is doing, for the status line beside the port picker.</summary>
public enum SiStationState
{
    /// <summary>Opening the port and asking the station for its set-up.</summary>
    Connecting,
    /// <summary>Connected, in read-out mode, waiting for a card.</summary>
    Ready,
    /// <summary>A card is in the station and being read.</summary>
    Reading,
    /// <summary>No such port: the station is not plugged in, or its driver is missing.</summary>
    PortMissing,
    /// <summary>Another program (SPORTident Reader, Config+) holds the port.</summary>
    PortBusy,
    /// <summary>The port opened but nothing answered as a SPORTident station.</summary>
    NoResponse,
    /// <summary>The station is not in «Readout» mode.</summary>
    WrongMode,
    /// <summary>The station is not set to the extended protocol with handshake (and no auto-send).</summary>
    WrongProtocol,
    /// <summary>The station went away (unplugged); reconnecting.</summary>
    Disconnected,
    /// <summary>The card was taken out before it was read in full; it has to be inserted again.</summary>
    CardRemovedEarly,
    /// <summary>A card family the reader cannot decode (tCard, fCard).</summary>
    UnsupportedCard,
    /// <summary>A card read failed (no answer, a broken block); it has to be inserted again.</summary>
    CardError
}

/// <summary>The station on the port: model, serial number and firmware.</summary>
public sealed record SiStationInfo(string Model, long SerialNumber, string Firmware);

/// <summary>The link's state, the station once known, and the card it is about.</summary>
public sealed record SiStationStatus(SiStationState State, SiStationInfo? Station = null, long? Card = null);

/// <summary>
/// The dialogue with a SPORTident read-out station (BSM7 / BSM8 and alike) over a serial port: connects (38400,
/// else 4800 baud), checks the station is in read-out mode with the extended protocol and handshake, then for
/// every inserted card reads its memory, hands the decoded card to the caller and — only once the caller has kept
/// it — sends the ACK that makes the station beep. A lost port is reopened every <see cref="RetryDelay"/> until
/// the run is cancelled. Pure protocol over <see cref="ISerialPortCatalog"/>, so it is tested with a fake port.
/// </summary>
public sealed class SportIdentStationReader
{
    private static readonly int[] BaudRates = [38400, 4800];
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromSeconds(3);

    // System memory offsets (command 0x83 from address 0).
    private const int SystemDataLength = 0x80;
    private const int ModelOffset = 0x0B;
    private const int ModeOffset = 0x71;
    private const int ProtocolOffset = 0x74;
    private const byte ReadoutMode = 0x05;
    private const byte ExtendedProtocol = 0x01;
    private const byte AutoSend = 0x02;
    private const byte Handshake = 0x04;

    private readonly ISerialPortCatalog _ports;
    private readonly Func<DateTimeOffset> _clock;

    public SportIdentStationReader(ISerialPortCatalog ports, Func<DateTimeOffset>? clock = null)
    {
        _ports = ports;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>How long to wait before reopening a lost or unusable port.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Reads cards from the station on <paramref name="portName"/> until <paramref name="cancellationToken"/> fires.
    /// <paramref name="onCard"/> must keep the card (write it out) before returning; when it throws, the station is
    /// not acknowledged, does not beep, and the runner inserts the card again. Never throws but on cancellation.
    /// </summary>
    public async Task RunAsync(
        string portName,
        Func<SiCardRead, CancellationToken, Task> onCard,
        Action<SiStationStatus> onStatus,
        CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            onStatus(new SiStationStatus(SiStationState.Connecting));
            SiStationStatus failure;
            try
            {
                using var link = await ConnectAsync(portName, cancellationToken);
                onStatus(new SiStationStatus(SiStationState.Ready, link.Station));
                await ServeAsync(link, onCard, onStatus, cancellationToken);
                failure = new SiStationStatus(SiStationState.Disconnected, link.Station);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (StationProblem problem)
            {
                failure = problem.Status;
            }
            catch (UnauthorizedAccessException)
            {
                failure = new SiStationStatus(SiStationState.PortBusy);
            }
            catch (FileNotFoundException)
            {
                failure = new SiStationStatus(SiStationState.PortMissing);
            }
            catch (Exception)
            {
                // An I/O error opening or using the port: the station was unplugged (or never there).
                failure = new SiStationStatus(SiStationState.Disconnected);
            }

            onStatus(failure);
            try
            {
                await Task.Delay(RetryDelay, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    // --- Connecting

    private async Task<Link> ConnectAsync(string portName, CancellationToken cancellationToken)
    {
        if (!_ports.GetPortNames().Contains(portName, StringComparer.OrdinalIgnoreCase))
            throw new StationProblem(new SiStationStatus(SiStationState.PortMissing));

        foreach (var baud in BaudRates)
        {
            var link = new Link(_ports.Open(portName, baud));
            try
            {
                await link.SendAsync(SiProtocol.Frame(SiProtocol.SetMasterSlave, SiProtocol.MasterDirect), cancellationToken);
                await link.SendAsync(SiProtocol.Frame(SiProtocol.GetSystemValue, 0x00, SystemDataLength), cancellationToken);
                var reply = await link.ReceiveAsync(f => f.Command == SiProtocol.GetSystemValue, ConnectTimeout, cancellationToken);
                if (reply is not null && reply.Data.Length >= 3 + ProtocolOffset + 1)
                {
                    link.Station = CheckSetup(reply.Data.AsSpan(3));
                    return link;
                }
            }
            catch
            {
                link.Dispose();
                throw;
            }
            link.Dispose();
        }

        throw new StationProblem(new SiStationStatus(SiStationState.NoResponse));
    }

    // Reads the station's identity and refuses a set-up the read-out dialogue cannot work with.
    private static SiStationInfo CheckSetup(ReadOnlySpan<byte> system)
    {
        var serial = ((long)system[0] << 24) | ((long)system[1] << 16) | ((long)system[2] << 8) | system[3];
        var firmware = Encoding.ASCII.GetString(system.Slice(5, 3)).Trim('\0', ' ');
        var station = new SiStationInfo(ModelName((system[ModelOffset] << 8) | system[ModelOffset + 1]), serial, firmware);

        if (system[ModeOffset] != ReadoutMode)
            throw new StationProblem(new SiStationStatus(SiStationState.WrongMode, station));
        var protocol = system[ProtocolOffset];
        if ((protocol & ExtendedProtocol) == 0 || (protocol & AutoSend) != 0 || (protocol & Handshake) == 0)
            throw new StationProblem(new SiStationStatus(SiStationState.WrongProtocol, station));
        return station;
    }

    /// <summary>The station model from its system-data model id; the generic name for one not listed.</summary>
    public static string ModelName(int modelId) => modelId switch
    {
        0x8188 => "BSM7-RS232",
        0x9197 => "BSM7-USB",
        0x9198 => "BSM8-USB",
        0x8187 or 0x8197 => "BSF7",
        0x8198 => "BSF8",
        _ => "SPORTident"
    };

    // --- Serving cards

    private async Task ServeAsync(
        Link link,
        Func<SiCardRead, CancellationToken, Task> onCard,
        Action<SiStationStatus> onStatus,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            var frame = await link.ReceiveAsync(
                f => f.Command is SiProtocol.Si5Detected or SiProtocol.Si6Detected or SiProtocol.Si8Detected,
                Timeout.InfiniteTimeSpan, cancellationToken);
            if (frame is null)
                continue;

            var number = SiCardDecoder.NumberInDetectEvent(frame.Command, frame.Data);
            onStatus(new SiStationStatus(SiStationState.Reading, link.Station, number));
            SiCardRead? card;
            try
            {
                card = await ReadCardAsync(link, frame.Command, number, cancellationToken);
            }
            catch (CardRemoved)
            {
                onStatus(new SiStationStatus(SiStationState.CardRemovedEarly, link.Station, number));
                continue;
            }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or ReplyMissing)
            {
                onStatus(new SiStationStatus(SiStationState.CardError, link.Station, number));
                continue;
            }

            if (card is null)
            {
                onStatus(new SiStationStatus(SiStationState.UnsupportedCard, link.Station, number));
                continue;
            }

            try
            {
                await onCard(card, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Not kept — no beep, so the runner inserts the card again.
                onStatus(new SiStationStatus(SiStationState.CardError, link.Station, card.CardNumber));
                continue;
            }

            await link.SendAsync([SiProtocol.Ack], cancellationToken);
            onStatus(new SiStationStatus(SiStationState.Ready, link.Station, card.CardNumber));
        }
    }

    private async Task<SiCardRead?> ReadCardAsync(Link link, byte detect, long number, CancellationToken cancellationToken)
    {
        if (detect == SiProtocol.Si5Detected)
        {
            var reply = await link.RequestAsync(SiProtocol.ReadSi5, [], cancellationToken);
            return SiCardDecoder.DecodeSi5(Tail(reply.Data), _clock());
        }

        SiCardKind? kind = detect == SiProtocol.Si6Detected ? SiCardKind.Si6 : SiCardDecoder.KindOfNewCard(number);
        if (kind is not { } k)
            return null;

        var command = k == SiCardKind.Si6 ? SiProtocol.ReadSi6 : SiProtocol.ReadSi8;
        var layout = SiCardLayout.For(k);
        var data = new List<byte>();
        foreach (var block in layout.HeaderBlocks)
            data.AddRange(await ReadBlockAsync(link, command, block, cancellationToken));
        var count = SiCardDecoder.PunchCount(k, data.ToArray());
        foreach (var block in layout.PunchBlocksFor(count))
            data.AddRange(await ReadBlockAsync(link, command, block, cancellationToken));

        return SiCardDecoder.Decode(k, data.ToArray(), _clock());
    }

    private static async Task<byte[]> ReadBlockAsync(Link link, byte command, int block, CancellationToken cancellationToken)
    {
        var reply = await link.RequestAsync(command, [(byte)block], cancellationToken);
        return Tail(reply.Data);
    }

    // A card reply is the station code (and the block number), then 128 bytes of memory.
    private static byte[] Tail(byte[] data) =>
        data.Length >= SiCardLayout.BlockSize ? data[^SiCardLayout.BlockSize..] : throw new ReplyMissing();

    // --- The open port

    private sealed class Link(ISerialTransport transport) : IDisposable
    {
        private readonly SiFrameReader _reader = new();
        private readonly byte[] _buffer = new byte[512];

        public SiStationInfo? Station { get; set; }

        public Task SendAsync(byte[] bytes, CancellationToken cancellationToken) =>
            transport.WriteAsync(bytes, cancellationToken);

        /// <summary>Sends a card read command and waits for its reply; a removed card or no reply aborts the read.</summary>
        public async Task<SiFrame> RequestAsync(byte command, byte[] parameters, CancellationToken cancellationToken)
        {
            await SendAsync(SiProtocol.Frame(command, parameters), cancellationToken);
            var reply = await ReceiveAsync(f => f.Command == command || f.Command == SiProtocol.CardRemoved,
                ReplyTimeout, cancellationToken);
            if (reply is null)
                throw new ReplyMissing();
            if (reply.Command == SiProtocol.CardRemoved)
                throw new CardRemoved();
            return reply;
        }

        /// <summary>The next frame matching <paramref name="wanted"/> (others are skipped), or null after <paramref name="timeout"/>.</summary>
        public async Task<SiFrame?> ReceiveAsync(Func<SiFrame, bool> wanted, TimeSpan timeout, CancellationToken cancellationToken)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeout != Timeout.InfiniteTimeSpan)
                limit.CancelAfter(timeout);
            try
            {
                while (true)
                {
                    while (_reader.Next() is { } frame)
                        if (wanted(frame))
                            return frame;

                    var read = await transport.ReadAsync(_buffer, limit.Token);
                    _reader.Append(_buffer.AsSpan(0, read));
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }

        public void Dispose() => transport.Dispose();
    }

    private sealed class StationProblem(SiStationStatus status) : Exception
    {
        public SiStationStatus Status { get; } = status;
    }

    private sealed class CardRemoved : Exception;

    private sealed class ReplyMissing : Exception;
}
