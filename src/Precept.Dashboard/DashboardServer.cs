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
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Precept.Dashboard.History;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

internal sealed class DashboardServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _addressFile;
    private readonly ProjectsHub _projects;
    private readonly CancellationTokenSource _stopping;
    private readonly RunStore? _history;

    private DashboardServer(WebApplication app, DashboardAddress address, string addressFile, SessionStore store, UiHub hub, ProjectsHub projects, RunWatcher runs, int viewerPort, CancellationTokenSource stopping, RunStore? history)
    {
        _history = history;
        _app = app;
        _stopping = stopping;
        ViewerPort = viewerPort;
        _projects = projects;
        _addressFile = addressFile;
        Address = address;
        Store = store;
        Hub = hub;
        Runs = runs;
        OpenFile = BrowserOpenFile.PathBeside(addressFile);
    }

    public static string Version =>
        typeof(DashboardServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    public DashboardAddress Address { get; }

    /// <summary>The port Playwright's trace viewer is served on; see <see cref="TraceViewer"/>.</summary>
    public int ViewerPort { get; }

    public SessionStore Store { get; }

    /// <summary>The open pages, for whatever serves a run's connection.</summary>
    internal UiHub Hub { get; }

    internal ProjectsHub Projects => _projects;

    /// <summary>Every address the server is listening on: the dashboard's and the trace viewer's, and nothing else.</summary>
    internal IReadOnlyCollection<string> ListeningOn =>
        [.. _app.Services.GetRequiredService<IServer>().Features.GetRequiredFeature<IServerAddressesFeature>().Addresses];

    /// <summary>The run store, or null when it could not be opened.</summary>
    internal RunStore? History => _history;

    /// <summary>Finds runs from their records; see <see cref="RunWatcher"/>.</summary>
    internal RunWatcher Runs { get; }

    /// <summary>The owner-only page that forwards a browser to the keyed link; see <see cref="BrowserOpenFile"/>.</summary>
    public string OpenFile { get; }

    /// <summary>Starts on <paramref name="port"/> (0 for any free one) and announces itself in <paramref name="addressFile"/>.</summary>
    public static async Task<DashboardServer> StartAsync(int port, string addressFile, CancellationToken cancellationToken)
    {
        // The content root is the tool's own folder, and every configuration source is dropped: the
        // builder otherwise reads appsettings.json from wherever the tool was started and Kestrel
        // variables from the environment, and a "Kestrel:Endpoints" entry in either adds a listener
        // of its own — one a cloned repository's file could put on 0.0.0.0. Nothing here is configured.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Configuration.Sources.Clear();
        builder.Logging.ClearProviders();
        ListenOptions? dashboardListen = null;
        ListenOptions? viewerListen = null;
        builder.WebHost.UseKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, port, listen => dashboardListen = listen);
            options.Listen(IPAddress.Loopback, 0, listen => viewerListen = listen);
        });

        var app = builder.Build();

        // Every socket loop, page command and catalog search ends on this, not on the host's
        // ApplicationStopping: that fires the moment Ctrl+C is pressed, and DisposeAsync has to
        // withdraw the address and stop launched runs while their sockets are still open.
        var shutdown = new CancellationTokenSource();
        var stopping = shutdown.Token;
        var key = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var store = new SessionStore();
        var hub = new UiHub(store, stopping);

        // Before anything that reads it. A dashboard whose history cannot be opened still follows
        // runs: it says why here, and on the page, and keeps nothing.
        var history = RunStore.TryOpen(RunStore.PathBeside(addressFile), out var historyProblem);
        if (historyProblem is not null)
        {
            await Console.Error.WriteLineAsync($"[Precept] {historyProblem}").ConfigureAwait(false);
        }
        var viewer = new TraceViewer(TimeProvider.System);

        // Assigned right below, before the catalog is started: nothing can remove a project until then.
        ProjectsHub? projects = null;

        // Assigned further down, for the same reason. A project that appears or is read afresh has
        // run folders the watcher does not know yet.
        RunWatcher? watcher = null;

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
            changed: view =>
            {
                broadcastProjects(UiMessages.Project(view));
                watcher?.ProjectsChanged();
            },
            removed: id => projects!.ProjectRemoved(id),
            foldersChanged: () => projects!.FoldersChanged(),
            latestRun: history is null ? null : history.LatestOf);
        var lister = new TestLister(new ProcessRunner(), () => Path.Combine(Path.GetTempPath(), $"precept-tests-{Guid.NewGuid():N}.json"));
        var variables = new VariableStore(DashboardVariables.PathBeside(addressFile));
        if (variables.LoadProblem is { } variablesProblem)
        {
            await Console.Error.WriteLineAsync($"[Precept] {variablesProblem}").ConfigureAwait(false);
        }

        projects = new ProjectsHub(catalog, broadcastProjects, lister, store.Gate, new ProcessRunner(), stopping, variables);
        hub.Projects = projects;
        var historyHub = new HistoryHub(history, historyProblem, id => catalog.Find(id)?.Path, broadcastProjects);
        hub.History = historyHub;
        watcher = new RunWatcher(store, hub, projects, () => [.. catalog.Listed.SelectMany(RunWatcher.RootsOf)], stopping)
        {
            RunSeen = projects.OnRunSeen,
            History = history,

            // The card too, not only the list: the catalog read each project's latest run when it
            // started, which is before the first look imports a run that ended while the dashboard
            // was closed.
            HistoryChanged = (runId, project) =>
            {
                historyHub.Changed(runId);
                try
                {
                    if (project.Length > 0 && history?.LatestOf(project) is { } latest)
                    {
                        catalog.RecordRun(project, latest);
                    }
                }
                catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
                {
                    // The card keeps what it had; the run itself is in history.
                }
            },
        };

        // A launched app's run folder is watched from before it starts, and looked at often for a
        // while: MSBuild may name the app only at launch, and the page is waiting for this run.
        var launchWatcher = watcher;
        projects.RunStarting = folder =>
        {
            launchWatcher.Watch(folder);
            launchWatcher.Hurry();
        };

        // Assigned once Kestrel has bound. Nothing can request /ui before then: the port is not
        // known to anyone until the address file below is written.
        var boundPort = 0;
        var viewerPort = 0;

        // Refuses every request before any endpoint sees it, browser or run alike. Without this, a
        // page on another origin can rebind its hostname to 127.0.0.1 and the Host header alone would
        // pass every other check here: the origin check only looks at the Origin header, and a rebound
        // request still carries this dashboard's own port.
        app.Use(async (context, requestNext) =>
        {
            var host = context.Request.Headers.Host.ToString();
            var local = context.Connection.LocalPort;
            if ((local != boundPort && local != viewerPort) || (host != $"127.0.0.1:{local}" && host != $"localhost:{local}"))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            // Branched off before the key and every route, so the viewer's port answers nothing of the
            // dashboard's and the dashboard's answers nothing of the viewer's.
            if (local == viewerPort)
            {
                await viewer.HandleAsync(context);
                return;
            }

            await requestNext(context);
        });

        // The dashboard builds and runs code as its user; loopback is reachable by every account on
        // the machine, so every route needs the key, except the page's own files - checked here,
        // before routing, so a path routing would fold onto a private endpoint (a trailing slash on
        // "/ui", different casing) never reaches it uncounted.
        app.Use(async (context, requestNext) =>
        {
            var path = context.Request.Path.Value ?? "/";
            if (!StaticAssets.IsPublic(path) && !PageKey.Allows(context, key))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            await requestNext(context);
        });

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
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

        // A browser cannot read why a WebSocket handshake failed, so a page whose socket will not open
        // asks here: a refusal means its key is not this dashboard's (one restarted on the same port
        // has a new key), and the page stops retrying and says how to get in.
        app.MapGet("/api/key", () => Results.NoContent());

        // The key is checked above like every other /api route.
        app.MapGet("/api/artifact", (HttpContext context, string? run, string? path) =>
            ArtifactEndpoint.Serve(context, store, history, run, path));
        app.MapPost("/api/trace", (string? run, string? path) =>
            ArtifactEndpoint.IssueTrace(store, history, viewer, viewerPort, run, path));

        // The key is checked above like every other /api route. Over HTTP rather than the page's
        // socket: a command there is capped at UiHub.MaxCommandBytes, and JSON writes every '<' of an
        // XML file as six characters. Reading a file saves nothing, so a stray request changes nothing.
        app.MapPost("/api/variables-file", VariablesImportEndpoint.HandleAsync);
        app.MapPost("/api/shared-string/open", SharedStringEndpoint.OpenAsync);
        app.MapPost("/api/shared-string/make", context => SharedStringEndpoint.MakeAsync(context, catalog.Find, variables));

        StaticAssets.Map(app);

        await app.StartAsync(cancellationToken).ConfigureAwait(false);

        // Kestrel writes the port it bound back onto the listen options; the addresses feature lists
        // both ports with nothing to say which is which.
        viewerPort = viewerListen!.IPEndPoint!.Port;
        boundPort = dashboardListen!.IPEndPoint!.Port;

        var address = new DashboardAddress(boundPort, DashboardProtocol.Version, Environment.ProcessId, Version, key);

        try
        {
            DashboardAddressFile.Write(addressFile, address);
            BrowserOpenFile.Write(BrowserOpenFile.PathBeside(addressFile), address);
        }
        catch
        {
            // The open file may be what failed, after the address file was already announced.
            DashboardAddressFile.Delete(addressFile, Environment.ProcessId);
            await shutdown.CancelAsync().ConfigureAwait(false);
            await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            shutdown.Dispose();
            history?.Dispose();
            throw;
        }

        // Started only now, so a folder with hundreds of candidates never delays the address file
        // that a run is waiting to poll. StartAsync never throws on a catalog it could not read or
        // write - it records the problem on the catalog instead - so this only guards a genuine bug.
        _ = StartCatalogAsync(catalog, stopping);

        // On a thread of its own: the first look walks every listed project's output and reads the
        // records it finds, before its first await, and a dashboard that is otherwise ready should
        // not wait for that to open its page.
        _ = Task.Run(watcher.RunAsync);
        _ = PruneDailyAsync(historyHub, stopping);

        return new DashboardServer(app, address, addressFile, store, hub, projects, watcher, viewerPort, shutdown, history);
    }

    /// <summary>
    /// Drops runs past their retention when the dashboard starts and once a day after: a dashboard
    /// left running for weeks must not keep everything it ever saw.
    /// </summary>
    private static async Task PruneDailyAsync(HistoryHub history, CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                history.Prune(DateTimeOffset.UtcNow);
                await Task.Delay(TimeSpan.FromDays(1), stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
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

    /// <summary>
    /// Waits for Ctrl+C, or <paramref name="cancellationToken"/>, and stops nothing: the stop is
    /// <see cref="DisposeAsync"/>'s, which does it in the order a run needs.
    /// </summary>
    /// <remarks>
    /// Not the host's own <c>WaitForShutdownAsync</c>, which stops the host before it returns and so
    /// closed every socket before the address file was withdrawn and launched runs were stopped.
    /// </remarks>
    public async Task WaitForShutdownAsync(CancellationToken cancellationToken)
    {
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _app.Lifetime.ApplicationStopping);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = either.Token.Register(() => stopped.TrySetResult());
        await stopped.Task.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        // The files go first, so a second start does not find a dashboard that is on its way out. The
        // open file is checked against the address file, which says whether a newer dashboard has
        // taken both over since.
        if (DashboardAddressFile.TryRead(_addressFile, _ => true) is { } current && current.Pid == Environment.ProcessId)
        {
            BrowserOpenFile.Delete(OpenFile);
        }

        DashboardAddressFile.Delete(_addressFile, Environment.ProcessId);

        // Before the stop, so a launched run is killed while its socket is still open rather than left
        // to notice a dashboard that has gone. Both the launcher and the lister refuse, or kill at once,
        // anything a page command starts after this, so nothing can start behind it.
        var stopped = _projects.KillProcesses();
        if (stopped > 0)
        {
            await Console.Out.WriteLineAsync($"Stopped {stopped} {(stopped == 1 ? "run" : "runs")} started from the dashboard.").ConfigureAwait(false);
        }

        // Only now do the sockets close: open sockets are long requests, this ends them, and the
        // timeout bounds the rest.
        await _stopping.CancelAsync().ConfigureAwait(false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await _app.StopAsync(timeout.Token).ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        _stopping.Dispose();

        // Last: the watcher and the pages have stopped, so nothing is mid-write.
        _history?.Dispose();
    }
}
