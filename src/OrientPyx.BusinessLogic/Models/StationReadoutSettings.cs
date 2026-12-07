namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// Where SPORTident read-out comes from on this computer: a file SPORTident Reader writes (<see cref="FromStation"/>
/// false), or a USB read-out station on <see cref="PortName"/> that the app reads itself and writes into the same
/// read-out file. App-level (app.db = this installation). Applies only while «Тип відмітки» is SPORTident — another
/// timing system always reads its file.
/// </summary>
public sealed record StationReadoutSettings(bool FromStation, string PortName)
{
    public static StationReadoutSettings Default { get; } = new(false, string.Empty);
}
