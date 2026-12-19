using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.DataAccess.Network;
using OrientPyx.DataAccess.Online;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The shared plumbing of the live outputs (plan stage 0.4): <see cref="HttpOutput"/> turns a failed request into the
/// plain-language reason the pages log, <see cref="LocalPortBinder"/> moves past a port another program holds.
/// </summary>
public sealed class OutputFoundationTests
{
    [Theory]
    [InlineData(401, PublishFailureKind.Unauthorized)]
    [InlineData(403, PublishFailureKind.Unauthorized)]
    [InlineData(500, PublishFailureKind.ServerError)]
    [InlineData(503, PublishFailureKind.ServerError)]
    [InlineData(400, PublishFailureKind.BadRequest)]
    [InlineData(404, PublishFailureKind.BadRequest)]
    [InlineData(302, PublishFailureKind.Unknown)]
    public void StatusFailure_ClassifiesTheAnswer(int status, PublishFailureKind kind)
    {
        var failure = HttpOutput.StatusFailure(status, "results", " boom ");
        Assert.Equal(kind, failure.Kind);
        Assert.Equal($"HTTP {status} [results]: boom", failure.Detail);
        Assert.EndsWith("…", HttpOutput.StatusFailure(500, "x", new string('a', 400)).Detail);
    }

    [Fact]
    public async Task SendAsync_ClassifiesTransportFailures_AndKeepsAStopAStop()
    {
        async Task<Exception> FailWith(Exception thrown, CancellationToken ct = default)
        {
            using var http = new HttpClient(new Throwing(thrown));
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.invalid/");
            return await Assert.ThrowsAnyAsync<Exception>(() => HttpOutput.SendAsync(http, request, ct));
        }

        var noDns = Assert.IsType<PublishException>(await FailWith(
            new HttpRequestException("send failed", new SocketException((int)SocketError.HostNotFound))));
        Assert.Equal(PublishFailureKind.NoDns, noDns.Kind);
        Assert.Contains("send failed", noDns.Detail);

        var refused = Assert.IsType<PublishException>(await FailWith(
            new HttpRequestException("send failed", new SocketException((int)SocketError.ConnectionRefused))));
        Assert.Equal(PublishFailureKind.NoConnection, refused.Kind);

        // HttpClient's own timeout is a cancellation nobody asked for.
        var timeout = Assert.IsType<PublishException>(await FailWith(new TaskCanceledException("timed out")));
        Assert.Equal(PublishFailureKind.Timeout, timeout.Kind);

        // A stop asked through the token is not a network failure.
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.IsAssignableFrom<OperationCanceledException>(await FailWith(new TaskCanceledException("stopped"), stop.Token));
    }

    [Fact]
    public async Task LocalPortBinder_MovesPastATakenPort()
    {
        var holder = new TcpListener(IPAddress.Loopback, 0);
        holder.Start();
        try
        {
            var taken = ((IPEndPoint)holder.LocalEndpoint).Port;
            Assert.NotEqual(taken, LocalPortBinder.FirstFree(IPAddress.Loopback, taken, 5));

            var (app, port) = await LocalPortBinder.StartAsync(Build, taken, 5, CancellationToken.None);
            await using (app)
            {
                Assert.InRange(port, taken + 1, taken + 4);
                await app.StopAsync();
            }

            var (any, anyPort) = await LocalPortBinder.StartAsync(Build, 0, 5, CancellationToken.None);
            await using (any)
            {
                Assert.True(anyPort > 0);
                Assert.Equal(anyPort, LocalPortBinder.BoundPort(any));
                await any.StopAsync();
            }

            var none = await Assert.ThrowsAsync<InvalidOperationException>(() => LocalPortBinder.StartAsync(Build, taken, 1, CancellationToken.None));
            Assert.IsAssignableFrom<IOException>(none.InnerException);
        }
        finally
        {
            holder.Stop();
        }

        static WebApplication Build(int port)
        {
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.Logging.ClearProviders();
            builder.WebHost.UseKestrelCore();
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
            var app = builder.Build();
            app.Run(_ => Task.CompletedTask);
            return app;
        }
    }

    private sealed class Throwing(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromException<HttpResponseMessage>(exception);
        }
    }
}
