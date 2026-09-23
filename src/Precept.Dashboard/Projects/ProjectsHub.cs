namespace Precept.Dashboard.Projects;

/// <summary>
/// The catalog's side of the page connection: what a newly opened page is replayed, what a page's
/// project commands do, and what a run's hello and finish teach the catalog. Kept separate from
/// <see cref="UiHub"/> so the catalog's shape never has to leak into the socket plumbing.
/// </summary>
internal sealed class ProjectsHub(ProjectCatalog catalog, Action<byte[]> broadcast, TestLister lister, Lock gate)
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

    /// <summary>
    /// A newly opened page's catch-up: the folders, then every known project, then each project's
    /// tests and build output, then why the catalog could not be read or saved, if either happened. Order matters to the page, not to the wire.
    /// </summary>
    public IEnumerable<byte[]> Replay()
    {
        yield return UiMessages.Folders(catalog.Folders, null);

        var projects = catalog.Projects;
        foreach (var project in projects)
        {
            yield return UiMessages.Project(project);
        }

        foreach (var payload in ListingReplay(projects))
        {
            yield return payload;
        }

        if (catalog.LoadProblem is { } loadProblem)
        {
            yield return UiMessages.CatalogProblem(loadProblem);
        }

        if (catalog.SaveProblem is { } saveProblem)
        {
            yield return UiMessages.CatalogProblem(saveProblem);
        }
    }

    private List<byte[]> ListingReplay(IReadOnlyList<ProjectView> projects)
    {
        List<byte[]> payloads = [];

        // Called with the gate held already; Lock is re-entrant, so taking it again costs nothing, and
        // it keeps this correct for a caller that does not hold it.
        lock (gate)
        {
            foreach (var project in projects)
            {
                if (!_listings.TryGetValue(project.Id, out var state))
                {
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
    public async Task HandleAsync(UiCommand command, CancellationToken ct)
    {
        switch (command.Kind)
        {
            case "addFolder" when !string.IsNullOrEmpty(command.Path):
                // The rest of what the scan found arrives through the catalog's own changed callback;
                // this is only the note (a refusal, or the candidate cap) the command itself earns.
                var note = await catalog.AddFolderAsync(command.Path, ct);
                broadcast(UiMessages.Folders(catalog.Folders, note));
                break;

            case "removeFolder" when !string.IsNullOrEmpty(command.Path):
                catalog.RemoveFolder(command.Path);
                broadcast(UiMessages.Folders(catalog.Folders, null));
                break;

            case "refresh":
                await catalog.RefreshAsync(ct);
                break;

            case "removeProject" when !string.IsNullOrEmpty(command.Id):
                catalog.RemoveProject(command.Id);
                break;

            case "openProject" when !string.IsNullOrEmpty(command.Id):
                await ListAsync(command.Id, onlyIfStale: true, ct);
                break;

            case "refreshProject" when !string.IsNullOrEmpty(command.Id):
                await ListAsync(command.Id, onlyIfStale: false, ct);
                break;
        }
    }

    /// <summary>
    /// Builds the project and lists its tests, streaming the output to the pages as it goes. At most
    /// one listing runs per project; a request while one runs is dropped, since it would build the same
    /// files again.
    /// </summary>
    private async Task ListAsync(string id, bool onlyIfStale, CancellationToken ct)
    {
        if (catalog.Find(id) is not { Facts: { } facts } project)
        {
            return;
        }

        TestListing? previous;
        lock (gate)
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
        lock (gate)
        {
            state = _listings.TryGetValue(id, out var known) ? known : _listings[id] = new ListingState();
            if (state.Busy)
            {
                return;
            }

            state.Busy = true;
            state.Output.Clear();
            broadcast(UiMessages.Tests(id, null, busy: true));
            broadcast(UiMessages.Output(id, [], reset: true));
        }

        var pending = new List<string>();
        var listing = previous;
        try
        {
            var work = lister.ListAsync(project.Path, facts, previous, line => { lock (pending) { pending.Add(line); } }, ct);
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
            lock (gate)
            {
                state.Busy = false;
                state.Listing = listing;
                broadcast(UiMessages.Tests(id, listing, busy: false));
            }
        }

        if (listing is not null)
        {
            catalog.SetTestCount(id, listing.Tests.Count);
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

            lock (gate)
            {
                foreach (var line in lines)
                {
                    state.Output.Enqueue(line);
                }

                while (state.Output.Count > MaxOutputLines)
                {
                    state.Output.Dequeue();
                }

                broadcast(UiMessages.Output(id, lines, reset: false));
            }
        }
    }

    /// <summary>Ends every build and listing this hub started; the dashboard's shutdown calls it.</summary>
    public void KillProcesses() => lister.KillAll();

    /// <summary>A run that connects is a project the catalog now knows, whether or not any folder covers it.</summary>
    public void OnHello(HelloMessage hello) => catalog.Learn(hello.ProjectPath);

    /// <summary>What the project card's "last run" shows next.</summary>
    public void OnRunFinished(HelloMessage hello, RunFinishedMessage summary) =>
        catalog.RecordRun(hello.ProjectPath, new LastRun(summary.Passed, summary.Failed, summary.Skipped + summary.Inconclusive, summary.EndTime));

    private sealed class ListingState
    {
        public TestListing? Listing { get; set; }

        public bool Busy { get; set; }

        public Queue<string> Output { get; } = new();
    }
}
