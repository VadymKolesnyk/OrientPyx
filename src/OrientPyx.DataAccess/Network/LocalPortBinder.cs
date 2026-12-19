using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace OrientPyx.DataAccess.Network;

/// <summary>
/// Puts an in-process Kestrel server on a local port: the first free port of a range, the port Kestrel picked for 0,
/// and a quick probe for a port to remember. Shared by the network host («Спільна робота»), the assistant's MCP server
/// and the MeOS-style API.
/// </summary>
public static class LocalPortBinder
{
    /// <summary>
    /// Builds and starts a server on the first port of <paramref name="wantedPort"/> … + <paramref name="range"/> − 1
    /// that binds (0 = any free port, a single attempt) and returns it with its port. A port taken by another program
    /// (Kestrel's <see cref="IOException"/>) moves on to the next one; none free ⇒ <see cref="InvalidOperationException"/>.
    /// </summary>
    public static async Task<(WebApplication App, int Port)> StartAsync(
        Func<int, WebApplication> build, int wantedPort, int range, CancellationToken cancellationToken)
    {
        Exception? last = null;
        var attempts = wantedPort == 0 ? 1 : Math.Max(1, range);
        for (var i = 0; i < attempts; i++)
        {
            var port = wantedPort == 0 ? 0 : wantedPort + i;
            var app = build(port);
            try
            {
                await app.StartAsync(cancellationToken);
                return (app, port != 0 ? port : BoundPort(app));
            }
            catch (IOException ex)
            {
                last = ex;
                await app.DisposeAsync();
            }
        }
        throw new InvalidOperationException($"No free port from {wantedPort} to {wantedPort + attempts - 1}.", last);
    }

    /// <summary>The port a started server listens on (the one Kestrel chose when asked for 0).</summary>
    public static int BoundPort(WebApplication app)
    {
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses;
        foreach (var address in addresses ?? [])
            if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
                return uri.Port;
        throw new InvalidOperationException("Kestrel reported no bound address.");
    }

    /// <summary>The first port of <paramref name="from"/> … + <paramref name="range"/> − 1 free on
    /// <paramref name="address"/> right now, else null. Only a hint: another program may take it before the server starts.</summary>
    public static int? FirstFree(IPAddress address, int from, int range)
    {
        for (var port = from; port < from + range; port++)
        {
            try
            {
                var probe = new TcpListener(address, port);
                probe.Start();
                probe.Stop();
                return port;
            }
            catch (SocketException)
            {
            }
        }
        return null;
    }
}
