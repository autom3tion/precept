using System.Buffers.Text;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Precept.Dashboard;

internal sealed class DashboardServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _addressFile;

    private DashboardServer(WebApplication app, DashboardAddress address, string addressFile, SessionStore store)
    {
        _app = app;
        _addressFile = addressFile;
        Address = address;
        Store = store;
    }

    public static string Version =>
        typeof(DashboardServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    public DashboardAddress Address { get; }

    public SessionStore Store { get; }

    /// <summary>Starts on <paramref name="port"/> (0 for any free one) and announces itself in <paramref name="addressFile"/>.</summary>
    public static async Task<DashboardServer> StartAsync(int port, string addressFile, CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, port));

        var app = builder.Build();
        var stopping = app.Lifetime.ApplicationStopping;
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var key = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var store = new SessionStore();
        var hub = new UiHub(store, stopping);

        // Assigned once Kestrel has bound. Nothing can request /ui before then: the port is not
        // known to anyone until the address file below is written.
        var boundPort = 0;

        // Refuses every request before any endpoint sees it, browser or run alike. Without this, a
        // page on another origin can rebind its hostname to 127.0.0.1 and the Host header alone would
        // pass every other check here: the origin check only looks at the Origin header, and a rebound
        // request still carries this dashboard's own port.
        app.Use(async (context, requestNext) =>
        {
            var host = context.Request.Headers.Host.ToString();
            if (host != $"127.0.0.1:{boundPort}" && host != $"localhost:{boundPort}")
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            await requestNext(context);
        });

        // The dashboard builds and runs code as its user; loopback is reachable by every account on
        // the machine, so /ui and every /api route need the cookie the key exchange sets, not just
        // the Origin check above. /runs is unchanged: a run authenticates with its own token.
        app.Use(async (context, requestNext) =>
        {
            var path = context.Request.Path;
            if ((path == "/ui" || path.StartsWithSegments("/api")) && !PageKey.Allows(context, key))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await requestNext(context);
        });

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.Map("/runs", context => RunEndpoint.HandleAsync(context, token, store, hub, stopping));
        app.Map("/ui", context => hub.HandleAsync(context, boundPort));
        app.MapGet("/api/sessions", () =>
        {
            SessionView[] views;
            lock (store.Gate)
            {
                views = [.. store.Sessions.Select(s => s.View())];
            }

            return Results.Json(views, DashboardProtocol.Json);
        });
        StaticAssets.Map(app, key);

        await app.StartAsync(cancellationToken).ConfigureAwait(false);

        boundPort = new Uri(app.Services.GetRequiredService<IServer>().Features
            .GetRequiredFeature<IServerAddressesFeature>().Addresses.First()).Port;

        var address = new DashboardAddress(boundPort, token, DashboardProtocol.Version, Environment.ProcessId, Version, key);

        try
        {
            DashboardAddressFile.Write(addressFile, address);
        }
        catch
        {
            await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new DashboardServer(app, address, addressFile, store);
    }

    public Task WaitForShutdownAsync(CancellationToken cancellationToken) => _app.WaitForShutdownAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        // The file goes first, so no run tries to connect to a dashboard that is on its way out.
        DashboardAddressFile.Delete(_addressFile, Environment.ProcessId);

        // Open sockets are long requests; ApplicationStopping ends them, and the timeout bounds the rest.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await _app.StopAsync(timeout.Token).ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
