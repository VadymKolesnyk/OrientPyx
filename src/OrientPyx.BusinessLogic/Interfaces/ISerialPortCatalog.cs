namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// The computer's serial ports (a USB read-out station shows up as one). Implemented in DataAccess; the
/// SPORTident station dialogue (<see cref="Services.SportIdent.SportIdentStationReader"/>) only sees this.
/// </summary>
public interface ISerialPortCatalog
{
    /// <summary>The ports a station could be on: <c>COM3</c> on Windows, <c>/dev/cu.SLAB_USBtoUART</c> on macOS.</summary>
    IReadOnlyList<string> GetPortNames();

    /// <summary>
    /// Opens <paramref name="portName"/> at <paramref name="baudRate"/>, 8N1. Throws
    /// <see cref="UnauthorizedAccessException"/> when another program holds the port and
    /// <see cref="IOException"/> (or <see cref="FileNotFoundException"/>) when it is not there.
    /// </summary>
    ISerialTransport Open(string portName, int baudRate);
}

/// <summary>An open serial port.</summary>
public interface ISerialTransport : IDisposable
{
    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    /// <summary>
    /// Waits for bytes and copies what has arrived into <paramref name="buffer"/>; returns their count. Throws
    /// <see cref="IOException"/> once the port is gone (the station was unplugged).
    /// </summary>
    Task<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);
}
