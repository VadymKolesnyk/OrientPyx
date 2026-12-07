namespace OrientPyx.BusinessLogic.Services.SportIdent;

/// <summary>
/// The SPORTident extended serial protocol: framing and CRC. A frame is
/// <c>STX cmd len data[len] crc_hi crc_lo ETX</c>; the CRC covers <c>cmd len data</c>. Extended commands
/// (code ≥ 0x80) carry no DLE stuffing, so a frame is located by its length byte alone.
/// </summary>
public static class SiProtocol
{
    public const byte Wakeup = 0xFF;
    public const byte Stx = 0x02;
    public const byte Etx = 0x03;
    public const byte Ack = 0x06;
    public const byte Nak = 0x15;

    /// <summary>Read the station's system memory: params <c>address, length</c>.</summary>
    public const byte GetSystemValue = 0x83;
    /// <summary>Talk to the station itself (param <see cref="MasterDirect"/>), not a remote one behind it.</summary>
    public const byte SetMasterSlave = 0xF0;
    public const byte MasterDirect = 0x4D;

    /// <summary>Card inserted: SI5, SI6, SI8 and newer (SI9/10/11/SIAC/pCard). <see cref="CardRemoved"/>: taken out.</summary>
    public const byte Si5Detected = 0xE5;
    public const byte Si6Detected = 0xE6;
    public const byte Si8Detected = 0xE8;
    public const byte CardRemoved = 0xE7;

    /// <summary>Read an SI5 (no params); an SI6 block; an SI8-and-newer block (param = block number).</summary>
    public const byte ReadSi5 = 0xB1;
    public const byte ReadSi6 = 0xE1;
    public const byte ReadSi8 = 0xEF;

    /// <summary>
    /// The SPORTident CRC16: the first two bytes seed the register, the rest is shifted in word by word
    /// (big-endian) through the polynomial 0x8005, followed by one zero word (or a zero byte that completes an
    /// odd tail). Fewer than two bytes give 0; exactly two give those bytes.
    /// </summary>
    public static ushort Crc(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return 0;
        int crc = (data[0] << 8) | data[1];
        if (data.Length == 2)
            return (ushort)crc;

        for (var i = 2; ; i += 2)
        {
            int word;
            if (i < data.Length)
                word = (data[i] << 8) | (i + 1 < data.Length ? data[i + 1] : 0);
            else
                word = 0;

            for (var bit = 0; bit < 16; bit++)
            {
                var carry = (crc & 0x8000) != 0;
                crc = (crc << 1) & 0xFFFF;
                if ((word & 0x8000) != 0)
                    crc++;
                if (carry)
                    crc ^= 0x8005;
                word = (word << 1) & 0xFFFF;
            }

            if (i + 1 >= data.Length)
                break;
        }

        return (ushort)crc;
    }

    /// <summary>A command frame, preceded by a wake-up byte (the station ignores it when awake).</summary>
    public static byte[] Frame(byte command, params byte[] parameters)
    {
        var frame = new byte[parameters.Length + 7];
        frame[0] = Wakeup;
        frame[1] = Stx;
        frame[2] = command;
        frame[3] = (byte)parameters.Length;
        parameters.CopyTo(frame, 4);
        var crc = Crc(frame.AsSpan(2, parameters.Length + 2));
        frame[^3] = (byte)(crc >> 8);
        frame[^2] = (byte)crc;
        frame[^1] = Etx;
        return frame;
    }
}

/// <summary>A received frame: the command and its data (station code first, as the station sends it).</summary>
public sealed record SiFrame(byte Command, byte[] Data);

/// <summary>
/// Cuts frames out of the byte stream from a station. Bytes arrive in arbitrary chunks, so they are buffered until
/// a whole frame is there; anything that is not a valid frame (a stray ACK, a wake-up byte, a frame with a bad CRC)
/// is skipped one byte at a time until the stream lines up again.
/// </summary>
public sealed class SiFrameReader
{
    private readonly List<byte> _buffer = [];

    public void Append(ReadOnlySpan<byte> bytes)
    {
        foreach (var b in bytes)
            _buffer.Add(b);
    }

    /// <summary>The next complete frame, or null when more bytes are needed.</summary>
    public SiFrame? Next()
    {
        while (true)
        {
            var stx = _buffer.IndexOf(SiProtocol.Stx);
            if (stx < 0)
            {
                _buffer.Clear();
                return null;
            }
            if (stx > 0)
                _buffer.RemoveRange(0, stx);

            if (_buffer.Count < 3)
                return null;
            var length = _buffer[2];
            var total = length + 6;
            if (_buffer.Count < total)
                return null;

            var frame = _buffer.GetRange(0, total).ToArray();
            var body = frame.AsSpan(1, length + 2);
            var crc = (ushort)((frame[length + 3] << 8) | frame[length + 4]);
            if (frame[total - 1] == SiProtocol.Etx && SiProtocol.Crc(body) == crc)
            {
                _buffer.RemoveRange(0, total);
                return new SiFrame(frame[1], frame.AsSpan(3, length).ToArray());
            }

            // Not a frame after all (an STX value inside other bytes) — drop it and look for the next.
            _buffer.RemoveAt(0);
        }
    }
}
