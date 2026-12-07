using System.IO;
using System.IO.Ports;
using System.Threading.Channels;
using OrientPyx.BusinessLogic.Interfaces;

namespace OrientPyx.DataAccess.Hardware;

/// <summary>
/// <see cref="ISerialPortCatalog"/> over <see cref="SerialPort"/>. On macOS the ports are the <c>/dev/cu.*</c>
/// devices — the call-out side, which opens without waiting for a carrier, unlike <c>/dev/tty.*</c> — minus the
/// built-in Bluetooth and debug ones that are never a station.
/// </summary>
public sealed class SerialPortCatalog : ISerialPortCatalog
{
    private static readonly string[] MacSystemPorts = ["/dev/cu.Bluetooth-Incoming-Port", "/dev/cu.debug-console"];

    public IReadOnlyList<string> GetPortNames()
    {
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                return Directory.GetFiles("/dev", "cu.*")
                    .Where(p => !MacSystemPorts.Contains(p, StringComparer.OrdinalIgnoreCase))
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            return SerialPort.GetPortNames().Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch
        {
            return [];
        }
    }

    public ISerialTransport Open(string portName, int baudRate) => new SerialPortTransport(portName, baudRate);
}

/// <summary>
/// An open <see cref="SerialPort"/>. Reads run on one background thread with a short read timeout and hand the bytes
/// over through a channel: <see cref="Stream.ReadAsync(Memory{byte}, CancellationToken)"/> on a serial port ignores
/// cancellation on Windows, and a reader blocked in it could never be stopped.
/// </summary>
internal sealed class SerialPortTransport : ISerialTransport
{
    private readonly SerialPort _port;
    private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Thread _reader;
    private volatile bool _closed;
    private byte[]? _pending;
    private int _pendingOffset;

    public SerialPortTransport(string portName, int baudRate)
    {
        _port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            ReadTimeout = 200,
            WriteTimeout = 2000
        };
        _port.Open();
        _port.DiscardInBuffer();
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "SPORTident station" };
        _reader.Start();
    }

    public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_closed)
            throw new IOException("The station port is closed.");
        _port.Write(data.ToArray(), 0, data.Length);
        return Task.CompletedTask;
    }

    public async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (_pending is null)
        {
            _pending = await _incoming.Reader.ReadAsync(cancellationToken);
            _pendingOffset = 0;
        }

        var count = Math.Min(buffer.Length, _pending.Length - _pendingOffset);
        _pending.AsMemory(_pendingOffset, count).CopyTo(buffer);
        _pendingOffset += count;
        if (_pendingOffset >= _pending.Length)
            _pending = null;
        return count;
    }

    private void ReadLoop()
    {
        var buffer = new byte[256];
        try
        {
            while (!_closed)
            {
                int read;
                try
                {
                    read = _port.Read(buffer, 0, buffer.Length);
                }
                catch (TimeoutException)
                {
                    continue;
                }
                if (read > 0)
                    _incoming.Writer.TryWrite(buffer.AsSpan(0, read).ToArray());
            }
            _incoming.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            // Unplugged (or closed under us): the next ReadAsync throws, and the reader reconnects.
            _incoming.Writer.TryComplete(ex as IOException ?? new IOException("The station port failed.", ex));
        }
    }

    public void Dispose()
    {
        if (_closed)
            return;
        _closed = true;
        try { _port.Close(); } catch { /* already gone */ }
        _reader.Join(TimeSpan.FromSeconds(1));
        _port.Dispose();
        _incoming.Writer.TryComplete();
    }
}
