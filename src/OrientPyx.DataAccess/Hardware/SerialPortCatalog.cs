using System.IO;
using System.IO.Ports;
using System.Runtime.Versioning;
using System.Threading.Channels;
using Microsoft.Win32;
using OrientPyx.BusinessLogic.Interfaces;

namespace OrientPyx.DataAccess.Hardware;

/// <summary>
/// <see cref="ISerialPortCatalog"/> over <see cref="SerialPort"/>. On macOS the ports are the <c>/dev/cu.*</c>
/// devices — the call-out side, which opens without waiting for a carrier, unlike <c>/dev/tty.*</c> — minus the
/// built-in Bluetooth and debug ones that are never a station. A SPORTident station is told by its USB id
/// (VID 10C4 / PID 800A): on Windows from the USB device the COM port belongs to (Bluetooth serial links, modems
/// and the like are left out), on Linux from sysfs, on macOS by the Silicon Labs device name.
/// </summary>
public sealed class SerialPortCatalog : ISerialPortCatalog
{
    private static readonly string[] MacSystemPorts = ["/dev/cu.Bluetooth-Incoming-Port", "/dev/cu.debug-console"];

    // The USB id every SPORTident USB device enumerates with (a Silicon Labs CP210x bridge with SPORTident's own PID).
    private const string SportIdentVendor = "10c4";
    private const string SportIdentProduct = "800a";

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

    public IReadOnlyList<string> GetStationPortNames()
    {
        var present = GetPortNames();
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // The USB tree also keeps stations plugged in before (phantoms): only the ports present now count.
                var stations = WindowsStationPorts();
                return present.Where(p => stations.Contains(p)).ToList();
            }
            if (OperatingSystem.IsMacOS())
            {
                // The Silicon Labs driver names the port SLAB_USBtoUART; macOS's own one usbserial-<serial number>.
                return present.Where(p => p.Contains("SLAB_USBtoUART", StringComparison.OrdinalIgnoreCase)
                    || p.Contains("usbserial", StringComparison.OrdinalIgnoreCase)).ToList();
            }
            return present.Where(IsSportIdentOnLinux).ToList();
        }
        catch
        {
            return [];
        }
    }

    // HKLM\SYSTEM\CurrentControlSet\Enum\USB\VID_10C4&PID_800A\<serial>\Device Parameters\PortName = COM7.
    [SupportedOSPlatform("windows")]
    private static HashSet<string> WindowsStationPorts()
    {
        var ports = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var usb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB");
        if (usb is null)
            return ports;

        var id = $"VID_{SportIdentVendor}&PID_{SportIdentProduct}";
        foreach (var deviceName in usb.GetSubKeyNames().Where(n => n.StartsWith(id, StringComparison.OrdinalIgnoreCase)))
        {
            using var device = usb.OpenSubKey(deviceName);
            if (device is null)
                continue;
            foreach (var instance in device.GetSubKeyNames())
            {
                try
                {
                    using var parameters = device.OpenSubKey(instance + @"\Device Parameters");
                    if (parameters?.GetValue("PortName") is string port && port.Length > 0)
                        ports.Add(port);
                }
                catch
                {
                    // An instance this user may not read: not a port to offer.
                }
            }
        }
        return ports;
    }

    // /sys/class/tty/ttyUSB0 links to the port's node under /sys/devices; the USB device with idVendor / idProduct is
    // one of its parents.
    private static bool IsSportIdentOnLinux(string port)
    {
        var node = new DirectoryInfo(Path.Combine("/sys/class/tty", Path.GetFileName(port)))
            .ResolveLinkTarget(returnFinalTarget: true)?.FullName;
        for (var dir = node; !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            var vendor = Path.Combine(dir, "idVendor");
            if (File.Exists(vendor))
                return File.ReadAllText(vendor).Trim().Equals(SportIdentVendor, StringComparison.OrdinalIgnoreCase)
                    && File.ReadAllText(Path.Combine(dir, "idProduct")).Trim().Equals(SportIdentProduct, StringComparison.OrdinalIgnoreCase);
        }
        return false;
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
