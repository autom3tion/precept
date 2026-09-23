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
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

internal sealed class DashboardServer : IAsyncDisposable
{
    // New routes are private by default: only what is listed here answers without the cookie.
    // Endpoint routing folds "/ui/" onto the same handler as "/ui", so a middleware that compared
    // the path against "/ui" let a trailing slash through with no cookie at all - matching this
    // list instead of the other way round means an unlisted route, present or future, is closed
    // until someone opens it on purpose.
    private static readonly HashSet<string> PublicPaths = new(StringComparer.OrdinalIgnoreCase)
    {
        "/runs", // its own token
        "/", // the key exchange, or the locked page
        "/app.css", // what locked.html and index.html both load
        "/app.js",
        "/projects.js", // Task 7's file; static code holds no data
    };

    private readonly WebApplication _app;
    private readonly string _addressFile;
    private readonly ProjectsHub _projects;

    private DashboardServer(WebApplication app, DashboardAddress address, string addressFile, SessionStore store, ProjectsHub projects)
    {
        _app = app;
        _projects = projects;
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

        // The lambda, not hub.Broadcast directly: a broadcast the catalog raises is not already under
        // the gate the way a broadcast from inside the socket loops is, and every page broadcast needs
        // it - the same lock a page's replay is taken under, so a page opening mid-change never misses
        // a message or sees one twice.
        Action<byte[]> broadcastProjects = payload =>
        {
            lock (store.Gate)
            {
                hub.Broadcast(payload);
            }
        };

        var catalog = new ProjectCatalog(
            CatalogFile.PathBeside(addressFile),
            (projectPath, ct) => ProjectInspector.InspectAsync(projectPath, ct),
            changed: view => broadcastProjects(UiMessages.Project(view)),
            removed: id => broadcastProjects(UiMessages.ProjectRemoved(id)));
        var lister = new TestLister(new ProcessRunner(), () => Path.Combine(Path.GetTempPath(), $"precept-tests-{Guid.NewGuid():N}.json"));
        var projects = new ProjectsHub(catalog, broadcastProjects, lister, store.Gate, new ProcessRunner(), addressFile);
        hub.Projects = projects;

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
        // the machine, so every route needs the cookie the key exchange sets, except the public
        // ones above - checked here, before routing, so a path routing would fold onto a private
        // endpoint (a trailing slash on "/ui", different casing) never reaches it uncounted.
        app.Use(async (context, requestNext) =>
        {
            var path = context.Request.Path.Value ?? "/";
            if (!PublicPaths.Contains(path) && !PageKey.Allows(context, key))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await requestNext(context);
        });

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.Map("/runs", context => RunEndpoint.HandleAsync(context, token, store, hub, projects, stopping));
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

        // Started only now, so a folder with hundreds of candidates never delays the address file
        // that a run is waiting to poll. StartAsync never throws on a catalog it could not read or
        // write - it records the problem on the catalog instead - so this only guards a genuine bug.
        _ = StartCatalogAsync(catalog, stopping);

        return new DashboardServer(app, address, addressFile, store, projects);
    }

    private static async Task StartCatalogAsync(ProjectCatalog catalog, CancellationToken stopping)
    {
        try
        {
            await catalog.StartAsync(stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            await Console.Error.WriteLineAsync($"[Precept] The project catalog failed to start: {ex.Message}").ConfigureAwait(false);
        }
    }

    public Task WaitForShutdownAsync(CancellationToken cancellationToken) => _app.WaitForShutdownAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        // The file goes first, so no run tries to connect to a dashboard that is on its way out.
        DashboardAddressFile.Delete(_addressFile, Environment.ProcessId);

        // Before the stop, so a launched run is killed while its socket is still open rather than left
        // to notice a dashboard that has gone. Both the launcher and the lister refuse, or kill at once,
        // anything a page command starts after this, so nothing can start behind it.
        var stopped = _projects.KillProcesses();
        if (stopped > 0)
        {
            await Console.Out.WriteLineAsync($"Stopped {stopped} {(stopped == 1 ? "run" : "runs")} started from the dashboard.").ConfigureAwait(false);
        }

        // Open sockets are long requests; ApplicationStopping ends them, and the timeout bounds the rest.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await _app.StopAsync(timeout.Token).ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
