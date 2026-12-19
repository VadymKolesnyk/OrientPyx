using System.Net.Http;
using System.Net.Sockets;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Online;

/// <summary>
/// The HTTP plumbing of the online outputs (Supabase now, MOP next): one client shape for a field-day network and the
/// classification of a failed request into a <see cref="PublishException"/> the pages explain in plain language
/// («немає інтернету» instead of .NET's «An error occurred while sending the request»).
/// </summary>
public static class HttpOutput
{
    /// <summary>
    /// A client for a network that drops in and out. SocketsHttpHandler caches DNS results for the lifetime of a pooled
    /// connection, so after the Wi-Fi comes back a stale/failed resolution could otherwise be reused for a long time;
    /// recycling connections every two minutes bounds how long a bad DNS answer sticks. 15 s to connect, 30 s a request.
    /// </summary>
    public static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };
        return new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>
    /// Sends the request and returns the response, whatever its status (the caller reads and disposes it). A transport
    /// failure or the client's own timeout throws a classified <see cref="PublishException"/>; a stop asked through
    /// <paramref name="cancellationToken"/> stays an <see cref="OperationCanceledException"/> — not a network failure.
    /// </summary>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await http.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw; // the user stopped the output — not a network failure
        }
        catch (TaskCanceledException ex)
        {
            // HttpClient surfaces its own timeout as a cancellation that the token didn't ask for.
            throw new PublishException(PublishFailureKind.Timeout, Describe(ex), ex);
        }
        catch (HttpRequestException ex)
        {
            cancellationToken.ThrowIfCancellationRequested(); // a stop mid-request isn't a network failure
            throw new PublishException(Classify(ex), Describe(ex), ex);
        }
    }

    /// <summary>
    /// The failure of an answered request that was not a success: 401/403 = the credentials, 5xx = the server, another
    /// 4xx = the request (a schema mismatch). <paramref name="what"/> names the request in the detail («results»).
    /// </summary>
    public static PublishException StatusFailure(int statusCode, string what, string body)
    {
        var kind = statusCode switch
        {
            401 or 403 => PublishFailureKind.Unauthorized,
            >= 500 => PublishFailureKind.ServerError,
            >= 400 => PublishFailureKind.BadRequest,
            _ => PublishFailureKind.Unknown,
        };
        return new PublishException(kind, $"HTTP {statusCode} [{what}]: {Trim(body)}");
    }

    /// <summary>
    /// Maps a transport failure onto the coarse reason the UI explains in plain language. The useful signal is in the
    /// SocketException nested inside HttpRequestException — the outer Message is the useless
    /// «An error occurred while sending the request.»
    /// </summary>
    public static PublishFailureKind Classify(HttpRequestException ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e is SocketException socket)
            {
                return socket.SocketErrorCode switch
                {
                    SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain
                        => PublishFailureKind.NoDns,
                    SocketError.TimedOut => PublishFailureKind.Timeout,
                    _ => PublishFailureKind.NoConnection,
                };
            }

            if (e is System.Security.Authentication.AuthenticationException)
                return PublishFailureKind.NoConnection;
        }

        return PublishFailureKind.NoConnection;
    }

    /// <summary>Flattens the exception chain into one line — the inner messages are where the real cause lives.</summary>
    public static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            var m = e.Message.Trim();
            if (m.Length > 0 && !parts.Contains(m))
                parts.Add(m);
        }
        return string.Join(" → ", parts);
    }

    /// <summary>A server's answer cut to 300 characters for the log.</summary>
    public static string Trim(string body) =>
        body.Length <= 300 ? body.Trim() : body[..300].Trim() + "…";
}
