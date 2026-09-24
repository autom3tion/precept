using System.Security.Cryptography;

namespace Precept.Dashboard.Projects;

/// <summary>
/// What a page asks to run. <see cref="Scope"/> is "all", "suite" (<see cref="ClassNames"/>), "tag"
/// (<see cref="Tags"/>, where an empty name stands for the tests with no tag) or "tests" (<see cref="TestIds"/>).
/// Several suites or tags run every test in any of them. A tag run that also names classes runs that
/// one tag within those classes: a suite's share of a tag.
/// </summary>
internal sealed record RunRequest(string ProjectId, string? Environment, string Scope, IReadOnlyList<string>? ClassNames, IReadOnlyList<string>? TestIds)
{
    public IReadOnlyList<string>? Tags { get; init; }
}

/// <summary>
/// A run the dashboard started, as the page sees it. <see cref="State"/> is "building", "running",
/// "finished", "failed" or "stopped"; <see cref="RunId"/> is set once the run connects. <see cref="Scope"/>
/// names what was asked to run ("All tests", a suite, a test), so a page that did not click Run can still say.
/// </summary>
internal sealed record LaunchView(string Id, string ProjectId, string State, string? RunId, int? ExitCode, string? Reason, DateTimeOffset StartedAt, string Scope);

/// <summary>
/// Builds a project and runs its tests, one launch per project at a time. Every argument comes from
/// the catalog's facts or the project's listing, never from the page: a request only picks among them.
/// <c>changed</c> and <c>output</c> are raised outside the launcher's lock, so a handler may call back in.
/// </summary>
internal sealed class RunLauncher(
    IProcessRunner runner,
    string addressFile,
    Func<string, ProjectView?> findProject,
    Func<string, TestListing?> listingFor,
    Action<LaunchView> changed,
    Action<string, IReadOnlyList<string>, bool> output)
{
    public const string Building = "building";
    public const string Running = "running";
    public const string Finished = "finished";
    public const string Failed = "failed";
    public const string Stopped = "stopped";

    // Twin of RunOrigin.LaunchVariable in Precept.TestPlatform, which the dashboard does not reference.
    public const string LaunchVariable = "PRECEPT_DASHBOARD_LAUNCH";

    // How often a launch's output goes to the pages; the same pace as a listing's, for the same reason.
    private static readonly TimeSpan OutputInterval = TimeSpan.FromMilliseconds(200);

    // Bounded: a tree that will not die must not hold a launch in "building" for ever.
    private static readonly TimeSpan KillGrace = TimeSpan.FromSeconds(10);

    private readonly Lock _gate = new();

    // The latest launch of each project, finished or not: a page that opens later is shown how it ended.
    private readonly Dictionary<string, Launch> _launches = new(StringComparer.Ordinal);
    private bool _closed;

    /// <summary>Starts a launch and returns null, or returns why it was refused and starts nothing.</summary>
    public string? Start(RunRequest request)
    {
        if (findProject(request.ProjectId) is not { State: ProjectCatalog.Ready, Facts: { } facts } project)
        {
            return "The project is not ready to run.";
        }

        if (request.Environment is { } environment && !facts.Environments.Contains(environment, StringComparer.Ordinal))
        {
            return "The project has no such environment.";
        }

        var listing = listingFor(request.ProjectId);
        string? filter = null;
        IReadOnlyList<string>? testIds = null;
        string scope;
        switch (request.Scope)
        {
            case "all":
                scope = "All tests";
                break;

            case "suite":
                if (request.ClassNames is not { Count: > 0 } classNames || listing is null ||
                    !classNames.All(name => listing.Tests.Any(test => test.ClassName == name)))
                {
                    return "The suite is not in the project's list of tests.";
                }

                string[] classes = [.. classNames.Distinct(StringComparer.Ordinal)];
                // Run by class rather than by the listed ids, so a test added since the listing runs too.
                filter = string.Join(" or ", classes.Select(name => Quoted("class", name)));
                scope = SuitesLabel(listing, classes);
                break;

            case "tag":
                if (request.Tags is not { Count: > 0 } tagNames || listing is null ||
                    !tagNames.All(tag => listing.Tests.Any(test => HasTag(test, tag))))
                {
                    return "The tag is not in the project's list of tests.";
                }

                // A quoted operand is taken verbatim up to the next quote, and nothing escapes one.
                if (tagNames.Any(tag => tag.Contains('"', StringComparison.Ordinal)))
                {
                    return "A tag with a double quote in it cannot be run by tag.";
                }

                string[] tags = [.. tagNames.Distinct(StringComparer.Ordinal)];
                filter = string.Join(" or ", tags.Select(TagFilter));
                scope = tags.Length <= 3 ? string.Join(", ", tags.Select(TagLabel)) : $"{tags.Length} tags";

                if (request.ClassNames is { Count: > 0 } within)
                {
                    if (tags.Length != 1 || !within.All(name => listing.Tests.Any(test => test.ClassName == name && HasTag(test, tags[0]))))
                    {
                        return "The suite has no test with that tag.";
                    }

                    string[] inClasses = [.. within.Distinct(StringComparer.Ordinal)];
                    var classFilter = string.Join(" or ", inClasses.Select(name => Quoted("class", name)));
                    filter = $"{filter} and {(inClasses.Length == 1 ? classFilter : $"({classFilter})")}";
                    scope = $"{scope} · {SuitesLabel(listing, inClasses)}";
                }

                break;

            case "tests":
                if (request.TestIds is not { Count: > 0 } ids || listing is null)
                {
                    return "Pick at least one test.";
                }

                var known = listing.Tests.Select(test => test.Id).ToHashSet(StringComparer.Ordinal);
                if (!ids.All(known.Contains))
                {
                    return "A test is not in the project's list of tests.";
                }

                testIds = [.. ids.Distinct(StringComparer.Ordinal)];
                scope = testIds.Count == 1 ? listing.Tests.First(test => test.Id == testIds[0]).Name : $"{testIds.Count} tests";

                // A Precept from before --precept-tests refuses the option, and its listing has names for ids,
                // so it is asked by name. A '"' cannot be quoted and a '?' matches it; tests sharing the name run too.
                if (listing.NamesOnly)
                {
                    filter = string.Join(" or ", testIds.Select(name => Quoted("name", name.Replace('"', '?'))));
                    testIds = null;
                }

                break;

            default:
                return "Unknown run scope.";
        }

        Launch launch;
        lock (_gate)
        {
            if (_closed)
            {
                return "The dashboard is stopping.";
            }

            if (_launches.TryGetValue(request.ProjectId, out var current) && current.IsActive)
            {
                return "The project is already running.";
            }

            // Left out when it is the default, so the run resolves its environment the way a terminal
            // run of the same project would, variables and all.
            var chosen = request.Environment is { } picked && picked != facts.DefaultEnvironment ? picked : null;
            launch = new Launch(
                Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)),
                request.ProjectId,
                project.Path,
                facts,
                chosen,
                filter,
                testIds,
                scope,
                DateTimeOffset.UtcNow);
            _launches[request.ProjectId] = launch;
        }

        output(launch.ProjectId, [], true);
        Raise(launch);

        // Off the caller's thread: the page command that called this may be holding the pages' gate.
        _ = Task.Run(() => RunAsync(launch));
        return null;
    }

    /// <summary>Kills whatever the project's launch is running, the build or the app; it ends as stopped once that exits.</summary>
    public void Stop(string projectId)
    {
        IRunningProcess? process;
        lock (_gate)
        {
            if (!_launches.TryGetValue(projectId, out var launch) || !launch.IsActive)
            {
                return;
            }

            launch.Stopping = true;
            process = launch.Process;
        }

        // Null between two steps; the next step sees Stopping and never starts.
        process?.Kill();
    }

    /// <summary>A run said hello with a launch id: the page follows that run's session from here, unless another run got there first.</summary>
    public void OnRunConnected(string launchId, string runId)
    {
        Launch? found;
        lock (_gate)
        {
            found = _launches.Values.FirstOrDefault(launch => launch.Id == launchId);

            // The first run to connect is the launch's. A test that starts a Precept run of its own
            // passes the launch variable on to it, and that child must not take the page's view away
            // from the run the user asked for.
            if (found is null || found.RunId is not null)
            {
                return;
            }

            found.RunId = runId;
        }

        Raise(found);
    }

    public LaunchView? Current(string projectId)
    {
        lock (_gate)
        {
            return _launches.TryGetValue(projectId, out var launch) ? launch.View() : null;
        }
    }

    /// <summary>
    /// Kills every launch still building or running, and refuses any from now on. The dashboard's
    /// shutdown calls this: a launched run outliving the dashboard would run on with nobody watching.
    /// Returns how many it stopped.
    /// </summary>
    public int StopAll()
    {
        List<IRunningProcess> processes = [];
        var stopped = 0;
        lock (_gate)
        {
            _closed = true;
            foreach (var launch in _launches.Values.Where(launch => launch.IsActive))
            {
                stopped++;
                launch.Stopping = true;
                if (launch.Process is { } process)
                {
                    processes.Add(process);
                }
            }
        }

        foreach (var process in processes)
        {
            process.Kill();
        }

        return stopped;
    }

    private async Task RunAsync(Launch launch)
    {
        string? idsFile = null;
        try
        {
            var built = await StepAsync(launch, ProjectBuild.Build(launch.ProjectPath), TestLister.BuildTimeout, collect: null, becomes: null);
            if (built is not 0)
            {
                bool timedOut;
                lock (_gate)
                {
                    timedOut = launch.TimedOut;
                }

                Finish(launch, Failed, null, built is null && timedOut
                    ? $"The build was cancelled after {(int)TestLister.BuildTimeout.TotalMinutes} minutes."
                    : "The build failed.");
                return;
            }

            var app = launch.Facts.TargetPath;
            if (string.IsNullOrEmpty(app) && launch.Facts.TargetFrameworks.Count > 0)
            {
                var lines = new List<string>();
                var asked = await StepAsync(
                    launch,
                    ProjectBuild.TargetPath(launch.ProjectPath, launch.Facts.TargetFrameworks[0]),
                    TestLister.ListTimeout,
                    line =>
                    {
                        lock (lines)
                        {
                            lines.Add(line);
                        }
                    },
                    becomes: null);

                lock (lines)
                {
                    app = asked == 0 ? ProjectBuild.ReadTargetPath(lines) : null;
                }
            }

            if (string.IsNullOrEmpty(app))
            {
                Finish(launch, Failed, null, "MSBuild did not name the built app, so it cannot be run.");
                return;
            }

            var folder = ProjectBuild.Folder(launch.ProjectPath);
            List<string> arguments = [app];
            if (launch.Environment is { } environment)
            {
                arguments.AddRange(["--precept-environment", environment]);
            }

            if (launch.Filter is { } filter)
            {
                // One argument: ArgumentList quotes it for the shell, and the filter's own quotes reach the parser.
                arguments.AddRange(["--precept-filter", filter]);
            }

            if (launch.TestIds is { } ids)
            {
                idsFile = Path.Combine(Path.GetTempPath(), $"precept-launch-{launch.Id}.txt");
                await WriteIdsAsync(idsFile, ids);
                arguments.AddRange(["--precept-tests", idsFile]);
            }

            arguments.AddRange(["--results-directory", Path.Combine(folder, "TestResults")]);

            var variables = new Dictionary<string, string>
            {
                [LaunchVariable] = launch.Id,
                [DashboardAddressFile.PathVariable] = addressFile,
            };

            // No limit of the dashboard's own: the run has its RunTimeoutMinutes, and a long suite is not a hang.
            var code = await StepAsync(launch, new ProcessSpec("dotnet", arguments, folder, variables), limit: null, collect: null, becomes: Running);

            // Gone before the page hears the launch ended, so an ended launch never has a file left behind.
            DeleteIdsFile();

            // A non-zero exit is usually failed tests, which the page reads from the run itself.
            Finish(launch, Finished, code, null);
        }
        catch (Exception ex)
        {
            DeleteIdsFile();
            Finish(launch, Failed, null, ex.Message);
        }

        void DeleteIdsFile()
        {
            if (idsFile is null)
            {
                return;
            }

            try
            {
                File.Delete(idsFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left in the temp folder, which the system cleans; nothing reads it again.
            }

            idsFile = null;
        }
    }

    /// <summary>The picked test ids, one per line, readable only by the user, like the address file.</summary>
    private static async Task WriteIdsAsync(string path, IReadOnlyList<string> ids)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using var writer = new StreamWriter(path, options);
        foreach (var id in ids)
        {
            await writer.WriteLineAsync(id);
        }
    }

    /// <summary>
    /// Runs one process of the launch and returns its exit code, or null when it was stopped, killed
    /// for running past <paramref name="limit"/>, or never started because the launch was stopped first.
    /// </summary>
    private async Task<int?> StepAsync(Launch launch, ProcessSpec spec, TimeSpan? limit, Action<string>? collect, string? becomes)
    {
        IRunningProcess process;
        lock (_gate)
        {
            // Started under the lock, so a Stop either finds this process to kill or has already
            // set the flag that keeps it from starting.
            if (launch.Stopping)
            {
                return null;
            }

            process = runner.Start(spec, line =>
            {
                collect?.Invoke(line);
                launch.Add(line);
            });
            launch.Process = process;
            if (becomes is not null)
            {
                launch.State = becomes;
            }
        }

        if (becomes is not null)
        {
            Flush(launch);
            Raise(launch);
        }

        var deadline = limit is { } within ? DateTime.UtcNow + within : DateTime.MaxValue;
        try
        {
            while (!process.Exited.IsCompleted)
            {
                await Task.WhenAny(process.Exited, Task.Delay(OutputInterval));
                Flush(launch);

                if (!process.Exited.IsCompleted && DateTime.UtcNow > deadline)
                {
                    lock (_gate)
                    {
                        launch.TimedOut = true;
                    }

                    process.Kill();
                    try
                    {
                        await process.Exited.WaitAsync(KillGrace);
                    }
                    catch (TimeoutException)
                    {
                    }

                    return null;
                }
            }

            var code = await process.Exited;
            lock (_gate)
            {
                return launch.Stopping ? null : code;
            }
        }
        finally
        {
            lock (_gate)
            {
                launch.Process = null;
            }
        }
    }

    private void Finish(Launch launch, string state, int? exitCode, string? reason)
    {
        Flush(launch);
        lock (_gate)
        {
            // A stop wins over whatever the kill made the process report.
            if (launch.Stopping)
            {
                launch.State = Stopped;
            }
            else
            {
                launch.State = state;
                launch.ExitCode = exitCode;
                launch.Reason = reason;
            }
        }

        Raise(launch);
    }

    private void Flush(Launch launch)
    {
        if (launch.TakeLines() is { Count: > 0 } lines)
        {
            output(launch.ProjectId, lines, false);
        }
    }

    private void Raise(Launch launch)
    {
        LaunchView view;
        lock (_gate)
        {
            view = launch.View();
        }

        changed(view);
    }

    private static bool HasTag(ListedTestView test, string tag) =>
        tag.Length == 0 ? test.Tags.Count == 0 : test.Tags.Contains(tag, StringComparer.Ordinal);

    private static string TagFilter(string tag) => tag.Length == 0 ? "not tag:*" : Quoted("tag", tag);

    private static string TagLabel(string tag) => tag.Length == 0 ? "No tag" : $"@{tag.TrimStart('@')}";

    // Named as the page names its rows: a suite whose name spans classes is still one suite.
    private static string SuitesLabel(TestListing listing, IEnumerable<string> classes)
    {
        string[] suites = [.. classes.Select(name => listing.Tests.First(test => test.ClassName == name))
            .Select(test => test.Suite is { Length: > 0 } suite ? suite : test.ClassName).Distinct(StringComparer.Ordinal)];
        return suites.Length == 1 ? suites[0] : $"{suites.Length} suites";
    }

    // Quoted so a generic class's name, with its commas and spaces, stays one operand.
    private static string Quoted(string predicate, string value) => $"{predicate}:\"{value}\"";

    /// <summary>One launch. Everything but the pending output is read and written under the launcher's lock.</summary>
    private sealed class Launch(
        string id,
        string projectId,
        string projectPath,
        ProjectFacts facts,
        string? environment,
        string? filter,
        IReadOnlyList<string>? testIds,
        string scope,
        DateTimeOffset startedAt)
    {
        private readonly List<string> _pending = [];

        public string Id { get; } = id;

        public string ProjectId { get; } = projectId;

        public string ProjectPath { get; } = projectPath;

        public ProjectFacts Facts { get; } = facts;

        public string? Environment { get; } = environment;

        public string? Filter { get; } = filter;

        public IReadOnlyList<string>? TestIds { get; } = testIds;

        public string State { get; set; } = Building;

        public string? RunId { get; set; }

        public int? ExitCode { get; set; }

        public string? Reason { get; set; }

        public bool Stopping { get; set; }

        public bool TimedOut { get; set; }

        public IRunningProcess? Process { get; set; }

        public bool IsActive => State is Building or Running;

        public void Add(string line)
        {
            lock (_pending)
            {
                _pending.Add(line);
            }
        }

        public List<string> TakeLines()
        {
            lock (_pending)
            {
                List<string> lines = [.. _pending];
                _pending.Clear();
                return lines;
            }
        }

        public LaunchView View() => new(Id, ProjectId, State, RunId, ExitCode, Reason, startedAt, scope);
    }
}
