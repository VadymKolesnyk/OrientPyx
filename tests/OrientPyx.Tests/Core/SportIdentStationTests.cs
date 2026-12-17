using System.Threading.Channels;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.SportIdent;

namespace OrientPyx.Tests.Core;

/// <summary>
/// Read-out straight from a USB SPORTident station: the protocol (CRC, frames), card decoding, the Config+ row the
/// station writes into the read-out file (read back by the same parser as a SPORTident Reader file), and the station
/// dialogue against a fake port.
/// </summary>
public sealed class SportIdentStationTests
{
    // The 0x83 reply of the BSM8-USB #596491 (firmware 657, Readout, extended protocol + handshake), as captured.
    private const string Bsm8SystemReply =
        "02 83 83 00 0a 00 00 09 1a 0b f7 36 35 37 1a 03 19 91 98 80 20 ae 4b 08 4e fa 28 1a 03 19 00 36 ee 80 00 00 18 04 " +
        "ff 01 00 00 00 00 00 00 00 00 00 00 4d 70 ff ff ff 00 43 c1 00 00 00 2d 00 00 00 00 ff 00 ff eb 00 24 fe 9e ff ff " +
        "19 99 05 1e 7f f8 85 0c 05 01 00 00 00 00 ff ff ff ff 00 00 00 00 ff ff ff 00 30 30 30 35 7d 20 38 00 00 00 00 00 " +
        "ff ff ff ff 28 05 0a 37 05 1a 03 1b 00 92 bc 00 0e 12 00 3c c6 ed 03";

    // Saturday 5 December 2026, 14:00 — the read-out moment of the synthetic cards.
    private static readonly DateTimeOffset ReadAt = new(2026, 12, 5, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Crc_MatchesKnownFrames()
    {
        Assert.Equal(0xBF17, SiProtocol.Crc([0x83, 0x02, 0x00, 0x80]));
        // The captured station reply carries its own CRC: the reader must accept it.
        var reader = new SiFrameReader();
        reader.Append(Hex(Bsm8SystemReply));
        var frame = reader.Next();
        Assert.NotNull(frame);
        Assert.Equal(SiProtocol.GetSystemValue, frame.Command);
        Assert.Equal(0x83, frame.Data.Length);
    }

    [Fact]
    public void FrameReader_JoinsChunks_AndSkipsNoise()
    {
        var frame = Response(SiProtocol.Si8Detected, [0x00, 0x0a, 0x0f, 0x7b, 0xf4, 0x9a]);
        var stream = new byte[] { 0xFF, 0x06, 0x02, 0x15 }.Concat(frame).Concat(frame).ToArray();

        var reader = new SiFrameReader();
        var frames = new List<SiFrame>();
        foreach (var chunk in stream.Chunk(3))
        {
            reader.Append(chunk);
            while (reader.Next() is { } f)
                frames.Add(f);
        }

        Assert.Equal(2, frames.Count);
        Assert.All(frames, f => Assert.Equal(8_123_546, SiCardDecoder.NumberInDetectEvent(f.Command, f.Data)));
    }

    [Fact]
    public void Siac_DecodesAndRoundTripsThroughTheConfigPlusParser()
    {
        var card = SiCardDecoder.Decode(SiCardKind.Siac, SiacMemory(), ReadAt);

        Assert.Equal(8_123_546, card.CardNumber);
        Assert.Equal([31, 32, 300], card.Punches.Select(p => p.Code));

        var file = SportIdentCsvReadoutParser.ConfigPlusHeader + "\r\n" + SportIdentConfigPlusRowWriter.Row(card, 1);
        var parser = new SportIdentCsvReadoutParser();
        Assert.True(parser.CanParse(file));
        var record = Assert.Single(parser.Parse(file).Records);

        Assert.Equal("8123546", record.ChipNumber);
        Assert.Equal(new DateTime(2026, 12, 5, 10, 0, 0), record.StartTime?.DateTime);
        Assert.Equal(new DateTime(2026, 12, 5, 13, 5, 0), record.FinishTime?.DateTime);
        Assert.Equal(["31", "32", "300"], record.Punches.Select(p => p.ControlCode));
        Assert.Equal(new DateTime(2026, 12, 5, 12, 20, 0), record.Punches[2].Time?.DateTime);
        // A course that started on Friday evening keeps its day.
        Assert.Equal(new DateTime(2026, 12, 4, 23, 50, 0), SiacPunchOnFriday(parser));
    }

    [Fact]
    public void Si5_HasNoPmFlag_SoTimesResolveToTheLatestMomentBeforeTheReadOut()
    {
        var memory = new byte[128];
        memory[4] = 0x30; memory[5] = 0x39; memory[6] = 2;     // series 2 → 212345
        Put16(memory, 19, 36000);                              // start 10:00 (12 h clock)
        Put16(memory, 21, 37800);                              // finish 10:30
        Put16(memory, 25, 0xEEEE);                             // no check
        memory[23] = 3;                                        // two punches
        memory[33] = 31; Put16(memory, 34, 36600);             // 10:10
        memory[36] = 32; Put16(memory, 37, 37200);             // 10:20

        var at11 = new DateTimeOffset(2026, 12, 5, 11, 0, 0, TimeSpan.Zero);
        var morning = SiCardDecoder.DecodeSi5(memory, at11);
        Assert.Equal(212345, morning.CardNumber);
        Assert.Equal([31, 32], morning.Punches.Select(p => p.Code));
        Assert.Equal(("10:00:00", "Sa"), SportIdentConfigPlusRowWriter.TimeOfDay(morning.Start!.Value, at11));

        var evening = at11.AddHours(12); // read at 23:00 — the same 12 h readings were the evening ones
        Assert.Equal(("22:30:00", "Sa"), SportIdentConfigPlusRowWriter.TimeOfDay(morning.Finish!.Value, evening));
        var nextMorning = at11.AddHours(-10); // read at 01:00 Saturday — the evening before
        Assert.Equal(("22:10:00", "Fr"), SportIdentConfigPlusRowWriter.TimeOfDay(morning.Punches[0], nextMorning));
    }

    [Fact]
    public async Task Station_ReadsAnInsertedCard_KeepsIt_ThenAcknowledges()
    {
        var station = new FakeStation();
        var reader = new SportIdentStationReader(station, () => ReadAt) { RetryDelay = TimeSpan.FromMilliseconds(50) };
        var cards = Channel.CreateUnbounded<SiCardRead>();
        var states = new List<SiStationState>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var run = reader.RunAsync(FakeStation.PortName, (card, _) => cards.Writer.WriteAsync(card).AsTask(),
            s => { lock (states) states.Add(s.State); }, cts.Token);

        await station.Connected.Task.WaitAsync(cts.Token);
        station.Insert(SiProtocol.Si8Detected, 8_123_546);
        var card = await cards.Reader.ReadAsync(cts.Token);
        await station.Acked.Task.WaitAsync(cts.Token);
        cts.Cancel();
        await run;

        Assert.Equal(8_123_546, card.CardNumber);
        Assert.Equal(3, card.Punches.Count);
        // Header block, then only the one punch block three punches need.
        Assert.Equal([0, 4], station.BlocksRead);
        lock (states)
        {
            Assert.Contains(SiStationState.Ready, states);
            Assert.Contains(SiStationState.Reading, states);
        }
    }

    [Fact]
    public async Task Station_CardTakenOutMidRead_IsNotAcknowledged()
    {
        var station = new FakeStation { RemoveCardOnBlock = 4 };
        var reader = new SportIdentStationReader(station, () => ReadAt);
        var removed = new TaskCompletionSource();
        var kept = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var run = reader.RunAsync(FakeStation.PortName, (_, _) => { kept++; return Task.CompletedTask; },
            s => { if (s.State == SiStationState.CardRemovedEarly) removed.TrySetResult(); }, cts.Token);

        await station.Connected.Task.WaitAsync(cts.Token);
        station.Insert(SiProtocol.Si8Detected, 8_123_546);
        await removed.Task.WaitAsync(cts.Token);
        cts.Cancel();
        await run;

        Assert.Equal(0, kept);
        Assert.False(station.Acked.Task.IsCompleted);
    }

    [Fact]
    public async Task Station_NotInReadoutMode_IsReported()
    {
        var station = new FakeStation { Mode = 0x02 };
        var reader = new SportIdentStationReader(station, () => ReadAt) { RetryDelay = TimeSpan.FromSeconds(30) };
        var seen = new TaskCompletionSource<SiStationStatus>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var run = reader.RunAsync(FakeStation.PortName, (_, _) => Task.CompletedTask,
            s => { if (s.State != SiStationState.Connecting) seen.TrySetResult(s); }, cts.Token);
        var status = await seen.Task.WaitAsync(cts.Token);
        cts.Cancel();
        await run;

        Assert.Equal(SiStationState.WrongMode, status.State);
        Assert.Equal("BSM8-USB", status.Station?.Model);
        Assert.Equal(596491L, status.Station?.SerialNumber);
    }

    // --- Card memory

    // An SIAC 8 123 546: check, start 10:00 (Sa, AM), finish 13:05 (Sa, PM), punches 31 / 32 / 300 (code high bit).
    private static byte[] SiacMemory()
    {
        var memory = new byte[256];
        memory[22] = 3;
        memory[24] = 0x0F; memory[25] = 0x7B; memory[26] = 0xF4; memory[27] = 0x9A;
        Record(memory, 8, 0, DayOfWeek.Saturday, false, 35000);
        Record(memory, 12, 0, DayOfWeek.Saturday, false, 36000);
        Record(memory, 16, 0, DayOfWeek.Saturday, true, 3900);
        Record(memory, 128, 31, DayOfWeek.Saturday, false, 36300);
        Record(memory, 132, 32, DayOfWeek.Saturday, false, 43200 - 600);
        Record(memory, 136, 300, DayOfWeek.Saturday, true, 1200);
        return memory;
    }

    private static DateTime? SiacPunchOnFriday(SportIdentCsvReadoutParser parser)
    {
        var memory = SiacMemory();
        Record(memory, 128, 31, DayOfWeek.Friday, true, 42600); // 23:50 Friday
        var card = SiCardDecoder.Decode(SiCardKind.Siac, memory, ReadAt);
        var file = SportIdentCsvReadoutParser.ConfigPlusHeader + "\r\n" + SportIdentConfigPlusRowWriter.Row(card, 1);
        return parser.Parse(file).Records[0].Punches[0].Time?.DateTime;
    }

    private static void Record(byte[] memory, int offset, int code, DayOfWeek dow, bool pm, int seconds)
    {
        memory[offset] = (byte)(((code >> 8) << 6) | ((int)dow << 1) | (pm ? 1 : 0));
        memory[offset + 1] = (byte)code;
        Put16(memory, offset + 2, seconds);
    }

    private static void Put16(byte[] memory, int offset, int value)
    {
        memory[offset] = (byte)(value >> 8);
        memory[offset + 1] = (byte)value;
    }

    private static byte[] Hex(string text) =>
        text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Convert.ToByte(h, 16)).ToArray();

    // A frame as the station sends it (no wake-up byte).
    private static byte[] Response(byte command, byte[] data) => SiProtocol.Frame(command, data)[1..];

    /// <summary>A BSM8 on a fake port: answers the system-data and block reads with <see cref="SiacMemory"/>.</summary>
    private sealed class FakeStation : ISerialPortCatalog, ISerialTransport
    {
        public const string PortName = "/dev/cu.FAKE";
        private readonly Channel<byte[]> _toHost = Channel.CreateUnbounded<byte[]>();
        private readonly byte[] _memory = SiacMemory();

        public byte Mode { get; init; } = 0x05;
        public int? RemoveCardOnBlock { get; init; }
        public List<int> BlocksRead { get; } = [];
        public TaskCompletionSource Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Acked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string> GetPortNames() => [PortName];
        public IReadOnlyList<string> GetStationPortNames() => [PortName];
        public ISerialTransport Open(string portName, int baudRate) => this;

        public void Insert(byte command, long number) =>
            Send(command, [0x00, 0x0a, 0x0F, (byte)(number >> 16), (byte)(number >> 8), (byte)number]);

        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            var bytes = data.ToArray();
            if (bytes is [SiProtocol.Ack])
            {
                Acked.TrySetResult();
                return Task.CompletedTask;
            }

            var start = Array.IndexOf(bytes, SiProtocol.Stx);
            var command = bytes[start + 1];
            var parameters = bytes.AsSpan(start + 3, bytes[start + 2]).ToArray();
            switch (command)
            {
                case SiProtocol.GetSystemValue:
                    var reply = Hex(Bsm8SystemReply);
                    var data83 = reply[3..^3];
                    data83[3 + 0x71] = Mode;
                    Send(SiProtocol.GetSystemValue, data83);
                    Connected.TrySetResult();
                    break;
                case SiProtocol.ReadSi8:
                    var block = parameters[0];
                    BlocksRead.Add(block);
                    if (block == RemoveCardOnBlock)
                    {
                        Send(SiProtocol.CardRemoved, [0x00, 0x0a, 0x0F, 0x7B, 0xF4, 0x9A]);
                        break;
                    }
                    // Block 0 is the header; block 4 holds punches 1–32 (offset 128 of the joined memory).
                    var source = block == 0 ? 0 : 128;
                    Send(SiProtocol.ReadSi8, [0x00, 0x0a, block, .. _memory.AsSpan(source, 128)]);
                    break;
            }
            return Task.CompletedTask;
        }

        public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var bytes = await _toHost.Reader.ReadAsync(cancellationToken);
            bytes.CopyTo(buffer);
            return bytes.Length;
        }

        private void Send(byte command, byte[] data) => _toHost.Writer.TryWrite(Response(command, data));

        public void Dispose() { }
    }
}
