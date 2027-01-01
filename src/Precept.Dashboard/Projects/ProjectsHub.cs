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
    private readonly VariableStore _variables;

    // The projects the pages have been told of. Guarded by _gate.
    private readonly HashSet<string> _announced = new(StringComparer.Ordinal);

    private readonly FolderPreviews _previews = new();
    private readonly FoldersBroadcast _folders;

    // variables: what runs are handed; held in memory only when not given.
    public ProjectsHub(ProjectCatalog catalog, Action<byte[]> broadcast, TestLister lister, Lock gate, IProcessRunner runner, CancellationToken stopping, VariableStore? variables = null)
    {
        _catalog = catalog;
        _variables = variables ?? new VariableStore(null);
        _broadcast = broadcast;
        _lister = lister;
        _gate = gate;
        _folders = new FoldersBroadcast(catalog, broadcast, stopping);
        _launcher = new RunLauncher(runner, catalog.Find, ListingFor, LaunchChanged, AppendOutput, folder => RunStarting?.Invoke(folder), _variables.Resolve);
    }

    /// <summary>
    /// The variables the dashboard holds, which every run it starts inherits; its own process's by
    /// default. A test sets it, because the machine running the suite has variables of its own.
    /// </summary>
    public Func<IReadOnlyDictionary<string, string>> InheritedVariables { get; set; } = ProcessVariables;

    private static IReadOnlyDictionary<string, string> ProcessVariables() =>
        Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(e => (string)e.Key, e => e.Value as string ?? "", StringComparer.Ordinal);

    /// <summary>Told the run folder of an app about to start. Set once, by whoever watches for runs.</summary>
    public Action<string>? RunStarting { get; set; }

    /// <summary>A run was seen under this process id; one the dashboard launched is linked to its launch.</summary>
    public void OnRunSeen(int pid, string runId, DateTimeOffset startedAt) => _launcher.OnRunSeen(pid, runId, startedAt);

    /// <summary>
    /// A newly opened page's catch-up: the folders, then every known project, then each project's
    /// tests and build output, then why the catalog could not be read or saved, if either happened. Order matters to the page, not to the wire.
    /// </summary>
    public IEnumerable<byte[]> Replay()
    {
        yield return UiMessages.Folders(_catalog.FolderViews, null);

        var projects = _catalog.Projects;
        foreach (var project in projects)
        {
            yield return UiMessages.Project(project);
        }

        foreach (var payload in ListingReplay(projects))
        {
            yield return payload;
        }

        // Only the projects that have any: a page takes a project it is told nothing about as having none.
        foreach (var project in projects.Where(project => _variables.Has(project.Path)))
        {
            yield return UiMessages.Variables(project.Id, _variables.View(project.Path));
        }

        if (_variables.LoadProblem is { } variablesProblem)
        {
            yield return UiMessages.CatalogProblem(variablesProblem);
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

            // An empty path is a question too: it asks for the home folder.
            case "browseFolder" when command.Path is not null:
                page.Send(UiMessages.FolderListing(command.Path, FolderBrowser.Browse(command.Path)));
                break;

            case "previewFolder" when !string.IsNullOrEmpty(command.PreviewId):
                await _previews.RunAsync(page, command.PreviewId, command.Path, ct);
                break;

            case "addFolder" when !string.IsNullOrEmpty(command.Path):
                // The rest of what the scan found arrives through the catalog's own changed callback;
                // this is only the note (a refusal, or the candidate cap) the command itself earns.
                var note = await AnsweredAsync(() => _catalog.AddFolderAsync(command.Path, ct), "Could not add the folder");
                _folders.SendNow(note);
                break;

            case "removeFolder" when !string.IsNullOrEmpty(command.Path):
                _catalog.RemoveFolder(command.Path);
                _folders.SendNow(null);
                break;

            case "rescanFolder" when !string.IsNullOrEmpty(command.Path):
                var rescanNote = await AnsweredAsync(() => _catalog.RescanFolderAsync(command.Path, ct), "Could not search the folder");
                _folders.SendNow(rescanNote);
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

            case "testSource" when !string.IsNullOrEmpty(command.Id) && !string.IsNullOrEmpty(command.TestId) && !string.IsNullOrEmpty(command.RequestId):
                page.Send(UiMessages.TestSourceResult(command.RequestId, await SourceAsync(command.Id, command.TestId, ct)));
                break;

            case "stop" when !string.IsNullOrEmpty(command.Id):
                _launcher.Stop(command.Id);
                break;

            case "setVariables" when !string.IsNullOrEmpty(command.Id) && command.Variables is not null:
                SaveVariables(page, command.Id, command.Environment, command.Variables, command.RequestId);
                break;

            case "projectSettings" when !string.IsNullOrEmpty(command.Id) && !string.IsNullOrEmpty(command.RequestId):
                page.Send(Settings(command.RequestId, command.Id, command.Environment));
                break;
        }
    }

    /// <summary>
    /// A project's settings on one of its environments, every layer of every key, for the page that
    /// asked. The environment must be one the project has, so the only files read are its own.
    /// </summary>
    private byte[] Settings(string requestId, string id, string? environment)
    {
        if (_catalog.Find(id) is not { Facts: { } facts } project)
        {
            return UiMessages.ProjectSettings(requestId, id, null, "The project is not ready.");
        }

        var picked = environment ?? facts.DefaultEnvironment;
        if (!facts.Environments.Contains(picked, StringComparer.Ordinal))
        {
            return UiMessages.ProjectSettings(requestId, id, null, "The project has no such environment.");
        }

        var view = ProjectSettings.Build(Path.GetDirectoryName(project.Path)!, picked, SettingsSchema.Default, InheritedVariables(), _variables.Layered(project.Path, picked));
        return UiMessages.ProjectSettings(requestId, id, view, null);
    }

    /// <summary>
    /// Saves one set of a project's variables and sends every page the project's sets as they now are,
    /// or tells the asking page why not. Only an environment the project has can be given a set, so a
    /// set never waits, unseen, for an overlay file that may never appear.
    /// </summary>
    private void SaveVariables(UiPage page, string id, string? environment, IReadOnlyList<VariableEdit> edits, string? requestId)
    {
        if (_catalog.Find(id) is not { Facts: { } facts } project)
        {
            page.Send(UiMessages.VariablesRefused(id, environment, "The project is not ready."));
            return;
        }

        var refused = environment is not null && !facts.Environments.Contains(environment, StringComparer.Ordinal)
            ? "The project has no such environment."
            : _variables.Save(project.Path, environment, edits);

        if (refused is not null)
        {
            page.Send(UiMessages.VariablesRefused(id, environment, refused));
            return;
        }

        lock (_gate)
        {
            _broadcast(UiMessages.Variables(id, _variables.View(project.Path), requestId));
        }
    }

    /// <summary>
    /// Every request gets an answer: the panel shows "loading" until one arrives, and asks again only
    /// when the connection changes. A dashboard that has just started has no listing yet, which is not
    /// the same as a test with no source location - the page asks again once the listing arrives.
    /// </summary>
    private async Task<SourceResult> SourceAsync(string id, string testId, CancellationToken ct)
    {
        if (_catalog.Find(id) is not { } project)
        {
            return new SourceResult(null, "This project is not in the list.");
        }

        if (ListingFor(id) is not { } listing)
        {
            return new SourceResult(null, "The tests are still being listed.");
        }

        var listed = listing.Tests.FirstOrDefault(t => t.Id == testId);
        var folder = Path.GetDirectoryName(project.Path)!;
        try
        {
            return await Task.Run(() => SourceReader.Read(folder, listed), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SourceResult(null, "The source could not be read.");
        }
    }

    /// <summary>
    /// A folder command that throws still answers with a note. The page shows its Add button busy until a
    /// <c>folders</c> message says how the command went, and a failure that was only logged left it busy
    /// for good. The exception still propagates, so the caller logs it as before.
    /// </summary>
    private async Task<string?> AnsweredAsync(Func<Task<string?>> command, string failed)
    {
        try
        {
            return await command();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _folders.SendNow($"{failed}: {ex.Message}");
            throw;
        }
    }

    /// <summary>A page disconnected: whatever it was previewing is abandoned. Never throws.</summary>
    public void PageClosed(Guid page) => _previews.PageClosed(page);

    /// <summary>The catalog's callback for any change to a folder's view.</summary>
    public void FoldersChanged() => _folders.Changed();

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
            if (state.Busy || _launcher.Current(id) is { IsActive: true })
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
                : _launcher.Start(new RunRequest(id, command.Environment, command.Scope ?? "", command.ClassNames, command.TestIds) { Tags = command.Tags });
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
    /// A project appeared, or what is known of it changed. One that appears brings its saved
    /// variables: they outlive its removal, and a page not told of them shows an empty set, which its
    /// next save would put in their place.
    /// </summary>
    public void ProjectChanged(ProjectView view)
    {
        lock (_gate)
        {
            _broadcast(UiMessages.Project(view));
            if (_announced.Add(view.Id) && _variables.Has(view.Path))
            {
                _broadcast(UiMessages.Variables(view.Id, _variables.View(view.Path)));
            }
        }
    }

    /// <summary>
    /// The catalog dropped a project: the user removed it or its folder, or its project file is gone.
    /// Its launch is stopped with it, because the card that held the Stop button is gone from the page.
    /// </summary>
    public void ProjectRemoved(string id)
    {
        _launcher.Stop(id);
        lock (_gate)
        {
            _announced.Remove(id);
            _broadcast(UiMessages.ProjectRemoved(id));
        }
    }

    /// <summary>What the project card's "last run" shows next.</summary>
    public void OnRunFinished(HelloMessage hello, RunFinishedMessage summary) =>
        _catalog.RecordRun(hello.ProjectPath, new LastRun(
            summary.Passed, summary.Failed, summary.Skipped + summary.Inconclusive, summary.EndTime,
            string.IsNullOrEmpty(hello.Environment) ? null : hello.Environment,
            hello.StartTime == default ? null : hello.StartTime,
            FailedOutsideTests: summary.Failure is not null));

    private sealed class ListingState
    {
        public TestListing? Listing { get; set; }

        public bool Busy { get; set; }

        public Queue<string> Output { get; } = new();
    }
}
