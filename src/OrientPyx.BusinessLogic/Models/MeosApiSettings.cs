namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// «API для табло» of this computer (app.db): the MeOS-style HTTP API a scoreboard, a speaker's screen or a program made
/// for MeOS reads the open competition from. Off by default; port 2009 as in MeOS (the next free of 20 when taken);
/// the local network or this computer only; an optional password (blank = none, as in MeOS).
/// </summary>
public sealed class MeosApiSettings
{
    /// <summary>MeOS's port, so its clients work unchanged.</summary>
    public const int DefaultPort = 2009;

    public bool Enabled { get; set; }

    public int Port { get; set; } = DefaultPort;

    /// <summary>Listen on every network interface (true) or on this computer only.</summary>
    public bool LanAccess { get; set; } = true;

    /// <summary>The <c>pwd</c> a request must carry (query parameter or header); blank = no password.</summary>
    public string Password { get; set; } = string.Empty;

    /// <summary>A copy with the port in range and the password trimmed.</summary>
    public MeosApiSettings Normalized() => new()
    {
        Enabled = Enabled,
        Port = Port is >= 1 and <= 65535 ? Port : DefaultPort,
        LanAccess = LanAccess,
        Password = (Password ?? string.Empty).Trim(),
    };
}
