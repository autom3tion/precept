using System.Collections.Concurrent;

namespace Precept.Dashboard.Projects;

/// <summary>
/// The catalog's side of the page connection: what a newly opened page is replayed, what a page's
/// project commands do, and what a run's hello and finish teach the catalog. Kept separate from
/// <see cref="UiHub"/> so the catalog's shape never has to leak into the socket plumbing.
/// </summary>
internal sealed class ProjectsHub
{
    /// <summary>How much of a project's build and list output is kept for a page that opens later.</summary>
    public const int MaxOutputLines = 5000;

    // How often a listing's output goes to the pages: a build prints thousands of lines, and a message
    // per line would cost the pages more than the build.
    private static readonly TimeSpan OutputInterval = TimeSpan.FromMilliseconds(200);

    // Guarded by the gate every page broadcast and replay is taken under, which the constructor is
    // handed. A line recorded here and broadcast under that same lock is either in a page's replay or
    // in its live stream, never both and never neither.
    private readonly Dictionary<string, ListingState> _listings = new(StringComparer.Ordinal);

    private readonly ProjectCatalog _catalog;
    private readonly Action<byte[]> _broadcast;
    private readonly TestLister _lister;
    private readonly Lock _gate;
    private readonly RunLauncher _launcher;

    // One preview per page: a new preview for a page cancels whatever that page had running.
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _previews = new();

    // addressFile is this dashboard's own, which every launched run is pointed at.
    public ProjectsHub(ProjectCatalog catalog, Action<byte[]> broadcast, TestLister lister, Lock gate, IProcessRunner runner, string addressFile)
    {
        _catalog = catalog;
        _broadcast = broadcast;
        _lister = lister;
        _gate = gate;
        _launcher = new RunLauncher(runner, addressFile, catalog.Find, ListingFor, LaunchChanged, AppendOutput);
    }

    /// <summary>
    /// A newly opened page's catch-up: the folders, then every known project, then each project's
    /// tests and build output, then why the catalog could not be read or saved, if either happened. Order matters to the page, not to the wire.
    /// </summary>
    public IEnumerable<byte[]> Replay()
    {
        yield return UiMessages.Folders(_catalog.Folders, null);

        var projects = _catalog.Projects;
        foreach (var project in projects)
        {
            yield return UiMessages.Project(project);
        }

        foreach (var payload in ListingReplay(projects))
        {
            yield return payload;
        }

        if (_catalog.LoadProblem is { } loadProblem)
        {
            yield return UiMessages.CatalogProblem(loadProblem);
        }

        if (_catalog.SaveProblem is { } saveProblem)
        {
            yield return UiMessages.CatalogProblem(saveProblem);
        }
    }

    private List<byte[]> ListingReplay(IReadOnlyList<ProjectView> projects)
    {
        List<byte[]> payloads = [];

        // Called with the gate held already; Lock is re-entrant, so taking it again costs nothing, and
        // it keeps this correct for a caller that does not hold it.
        lock (_gate)
        {
            foreach (var project in projects)
            {
                if (!_listings.TryGetValue(project.Id, out var state))
                {
                    // A launch is the launcher's, not the listing's: a project with no listing state
                    // can still have one the page must be shown.
                    if (_launcher.Current(project.Id) is { } unlisted)
                    {
                        payloads.Add(UiMessages.Launch(project.Id, unlisted));
                    }

                    continue;
                }

                if (state.Listing is { } listing)
                {
                    payloads.Add(UiMessages.Tests(project.Id, listing, busy: false));
                }

                if (state.Busy)
                {
                    payloads.Add(UiMessages.Tests(project.Id, null, busy: true));
                }

                if (_launcher.Current(project.Id) is { } launch)
                {
                    payloads.Add(UiMessages.Launch(project.Id, launch));
                }

                if (state.Output.Count > 0)
                {
                    payloads.Add(UiMessages.Output(project.Id, [.. state.Output], reset: true));
                }
            }
        }

        return payloads;
    }

    /// <summary>
    /// Runs one page command. Callers run this off the socket's read loop: a folder scan or an MSBuild
    /// inspection can take seconds, and the loop must keep reading so a page that fell silent is still
    /// noticed as closed.
    /// </summary>
    public Task HandleAsync(UiCommand command, CancellationToken ct) => HandleAsync(command, UiPage.None, ct);

    public async Task HandleAsync(UiCommand command, UiPage page, CancellationToken ct)
    {
        switch (command.Kind)
        {
            case "suggestFolders" when command.Path is not null:
                page.Send(UiMessages.FolderSuggestions(command.Path, FolderBrowser.Suggest(command.Path)));
                break;

            case "previewFolder" when !string.IsNullOrEmpty(command.PreviewId):
                await PreviewAsync(page, command.PreviewId, command.Path, ct);
                break;

            case "addFolder" when !string.IsNullOrEmpty(command.Path):
                // The rest of what the scan found arrives through the catalog's own changed callback;
                // this is only the note (a refusal, or the candidate cap) the command itself earns.
                var note = await _catalog.AddFolderAsync(command.Path, ct);
                _broadcast(UiMessages.Folders(_catalog.Folders, note));
                break;

            case "removeFolder" when !string.IsNullOrEmpty(command.Path):
                _catalog.RemoveFolder(command.Path);
                _broadcast(UiMessages.Folders(_catalog.Folders, null));
                break;

            case "refresh":
                await _catalog.RefreshAsync(ct);
                break;

            case "removeProject" when !string.IsNullOrEmpty(command.Id):
                _catalog.RemoveProject(command.Id);
                break;

            case "openProject" when !string.IsNullOrEmpty(command.Id):
                await ListAsync(command.Id, onlyIfStale: true, ct);
                break;

            case "refreshProject" when !string.IsNullOrEmpty(command.Id):
                await ListAsync(command.Id, onlyIfStale: false, ct);
                break;

            case "run" when !string.IsNullOrEmpty(command.Id):
                Launch(command.Id, command);
                break;

            case "stop" when !string.IsNullOrEmpty(command.Id):
                _launcher.Stop(command.Id);
                break;
        }
    }

    /// <summary>
    /// One preview per page: a new path cancels the search for the old one, so a slow folder typed past
    /// never keeps reading the disk. Found projects are sent in batches, so a big folder is a handful of
    /// messages rather than one per project.
    /// </summary>
    private async Task PreviewAsync(UiPage page, string previewId, string? path, CancellationToken ct)
    {
        var mine = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (_previews.TryGetValue(page.Id, out var old))
        {
            await old.CancelAsync();
        }
        _previews[page.Id] = mine;
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        var batch = new List<PreviewedProject>();
        var lastSent = Environment.TickCount64;
        void Flush()
        {
            List<PreviewedProject> send;
            lock (batch)
            {
                if (batch.Count == 0) return;
                send = [.. batch];
                batch.Clear();
            }
            page.Send(UiMessages.FolderPreviewFound(previewId, send));
            lastSent = Environment.TickCount64;
        }

        try
        {
            var result = await FolderBrowser.PreviewAsync(path, found =>
            {
                lock (batch) batch.Add(found);
                if (Environment.TickCount64 - lastSent >= 150) Flush();
            }, mine.Token);
            Flush();
            page.Send(UiMessages.FolderPreviewDone(previewId, result));
        }
        catch (OperationCanceledException)
        {
            // Superseded or the page closed; the page ignores anything for an old previewId anyway.
        }
        finally
        {
            _previews.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(page.Id, mine));
            mine.Dispose();
        }
    }

    /// <summary>A page's preview search is abandoned when the page itself disconnects.</summary>
    public void PageClosed(Guid page)
    {
        if (_previews.TryRemove(page, out var preview))
        {
            preview.Cancel();
        }
    }

    /// <summary>
    /// Builds the project and lists its tests, streaming the output to the pages as it goes. At most
    /// one listing runs per project; a request while one runs is dropped, since it would build the same
    /// files again.
    /// </summary>
    private async Task ListAsync(string id, bool onlyIfStale, CancellationToken ct)
    {
        if (_catalog.Find(id) is not { Facts: { } facts } project)
        {
            return;
        }

        TestListing? previous;
        lock (_gate)
        {
            previous = _listings.GetValueOrDefault(id)?.Listing;
        }

        // On the thread pool and outside the gate: it walks the project folder, which must hold up
        // neither a page's read loop nor every page waiting on the gate.
        if (onlyIfStale && previous is not null && !await Task.Run(() => TestLister.IsStale(project.Path, previous), ct))
        {
            return;
        }

        ListingState state;
        lock (_gate)
        {
            state = StateFor(id);

            // A launch's build writes the same bin and obj folders, and two builds of one project at
            // once fail each other. Checked under the same gate a launch is started under.
            if (state.Busy || _launcher.Current(id) is { State: RunLauncher.Building or RunLauncher.Running })
            {
                return;
            }

            state.Busy = true;
            _broadcast(UiMessages.Tests(id, null, busy: true));
            AppendOutput(id, [], true);
        }

        var pending = new List<string>();
        var listing = previous;
        try
        {
            var work = _lister.ListAsync(project.Path, facts, previous, line => { lock (pending) { pending.Add(line); } }, ct);
            while (!work.IsCompleted)
            {
                await Task.WhenAny(work, Task.Delay(OutputInterval, CancellationToken.None));
                Flush();
            }

            listing = await work;
        }
        finally
        {
            Flush();
            lock (_gate)
            {
                state.Busy = false;
                state.Listing = listing;
                _broadcast(UiMessages.Tests(id, listing, busy: false));
            }
        }

        if (listing is not null)
        {
            _catalog.SetTestCount(id, listing.Tests.Count);
        }

        void Flush()
        {
            string[] lines;
            lock (pending)
            {
                if (pending.Count == 0)
                {
                    return;
                }

                lines = [.. pending];
                pending.Clear();
            }

            AppendOutput(id, lines, false);
        }
    }

    /// <summary>
    /// Starts a run, or tells the pages why not. Under the gate, so a listing cannot start between the
    /// check that none is running and the launch's own build.
    /// </summary>
    private void Launch(string id, UiCommand command)
    {
        string? refused;
        lock (_gate)
        {
            refused = StateFor(id).Busy
                ? "The project is being listed."
                : _launcher.Start(new RunRequest(id, command.Environment, command.Scope ?? "", command.ClassName, command.TestIds));
        }

        if (refused is not null)
        {
            lock (_gate)
            {
                _broadcast(UiMessages.LaunchRefused(id, refused));
            }
        }
    }

    private TestListing? ListingFor(string id)
    {
        lock (_gate)
        {
            return _listings.GetValueOrDefault(id)?.Listing;
        }
    }

    private void LaunchChanged(LaunchView view)
    {
        // The launcher raises outside its lock, so two changes can reach here in either order. Sending
        // what is current now, under the gate, means the last message a page gets is the latest state.
        lock (_gate)
        {
            if (_launcher.Current(view.ProjectId) is { } current)
            {
                _broadcast(UiMessages.Launch(view.ProjectId, current));
            }
        }
    }

    /// <summary>Records a project's build, list or run output for later pages, and sends it to the open ones.</summary>
    private void AppendOutput(string id, IReadOnlyList<string> lines, bool reset)
    {
        lock (_gate)
        {
            var state = StateFor(id);
            if (reset)
            {
                state.Output.Clear();
            }

            foreach (var line in lines)
            {
                state.Output.Enqueue(line);
            }

            while (state.Output.Count > MaxOutputLines)
            {
                state.Output.Dequeue();
            }

            _broadcast(UiMessages.Output(id, lines, reset));
        }
    }

    // Called with the gate held.
    private ListingState StateFor(string id) =>
        _listings.TryGetValue(id, out var known) ? known : _listings[id] = new ListingState();

    /// <summary>
    /// Stops every launch, then ends every build and listing, and refuses new ones; the dashboard's
    /// shutdown calls it. Returns how many launched runs were stopped.
    /// </summary>
    public int KillProcesses()
    {
        var stopped = _launcher.StopAll();
        _lister.KillAll();
        return stopped;
    }

    /// <summary>
    /// The catalog dropped a project: the user removed it or its folder, or its project file is gone.
    /// Its launch is stopped with it, because the card that held the Stop button is gone from the page.
    /// </summary>
    public void ProjectRemoved(string id)
    {
        _launcher.Stop(id);
        _broadcast(UiMessages.ProjectRemoved(id));
    }

    /// <summary>
    /// A run that connects is a project the catalog now knows, whether or not any folder covers it; one
    /// the dashboard launched is linked to its launch, so the page can follow it.
    /// </summary>
    public void OnHello(HelloMessage hello)
    {
        _catalog.Learn(hello.ProjectPath);
        if (!string.IsNullOrEmpty(hello.LaunchId))
        {
            _launcher.OnRunConnected(hello.LaunchId, hello.RunId);
        }
    }

    /// <summary>What the project card's "last run" shows next.</summary>
    public void OnRunFinished(HelloMessage hello, RunFinishedMessage summary) =>
        _catalog.RecordRun(hello.ProjectPath, new LastRun(summary.Passed, summary.Failed, summary.Skipped + summary.Inconclusive, summary.EndTime));

    private sealed class ListingState
    {
        public TestListing? Listing { get; set; }

        public bool Busy { get; set; }

        public Queue<string> Output { get; } = new();
    }
}
