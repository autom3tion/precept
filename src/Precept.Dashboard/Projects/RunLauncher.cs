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
/// Builds a project and runs its tests, one launch per project at a time. Every argument comes from
/// the catalog's facts or the project's listing, never from the page: a request only picks among them.
/// <c>changed</c> and <c>output</c> are raised outside the launcher's lock, so a handler may call back in.
/// <c>variablesFor</c> is asked for the variables a run of a project file on an environment is
/// handed; none when it is not given.
/// </summary>
internal sealed class RunLauncher(
    IProcessRunner runner,
    Func<string, ProjectView?> findProject,
    Func<string, TestListing?> listingFor,
    Action<LaunchView> changed,
    Action<string, IReadOnlyList<string>, bool> output,
    Action<string> runStarting,
    Func<string, string, ResolvedVariables>? variablesFor = null)
{
    // The run stamps its start with its own clock reading, a moment after the process began.
    private static readonly TimeSpan StartSlack = TimeSpan.FromSeconds(5);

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
        if (findProject(request.ProjectId) is not { State: ProjectState.Ready, Facts: { } facts } project)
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

                // A Precept from before --precept-tests-file refuses the option, and its listing has names for ids,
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

        // Read once, at the press of Run: a set edited while the project builds is the next run's, not this one's.
        var variables = variablesFor?.Invoke(project.Path, request.Environment ?? facts.DefaultEnvironment) ?? ResolvedVariables.None;
        if (variables.Problem is { } problem)
        {
            return problem;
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
            // run of the same project would, variables and all. Said when the run is handed variables:
            // the default is the one last read, and a precept.json changed since would send one
            // environment's credentials to another.
            var chosen = variables.Variables.Count > 0 ? request.Environment ?? facts.DefaultEnvironment
                : request.Environment is { } picked && picked != facts.DefaultEnvironment ? picked
                : null;
            launch = new Launch(
                Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)),
                request.ProjectId,
                project.Path,
                facts,
                chosen,
                filter,
                testIds,
                scope,
                DateTimeOffset.UtcNow,
                variables.Variables);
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

    /// <summary>
    /// A run was seen whose record names this process id: if it is the app a launch started, the page
    /// follows that run's session from here.
    /// </summary>
    /// <remarks>
    /// The process id is what ties them, with nothing handed to the run. A test that starts a Precept
    /// run of its own gives it another process, so that child can never take the page's view away
    /// from the run the user asked for; and the first run seen under the id keeps it. A launch that
    /// already ended is still matched: a suite of a few fast tests is over before anyone has looked.
    /// The run's own start time is what tells it from an older record that names the same id.
    /// </remarks>
    public void OnRunSeen(int pid, string runId, DateTimeOffset startedAt)
    {
        Launch? found;
        lock (_gate)
        {
            // Not before the app was started: process ids are handed out again, and the folder still
            // holds the records of earlier runs, any of which may name the id this app was just given.
            found = _launches.Values.FirstOrDefault(launch =>
                launch.AppProcessId == pid && launch.AppStartedAt is { } appStarted && startedAt >= appStarted - StartSlack);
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

                Finish(launch, LaunchState.Failed, null, built is null && timedOut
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
                Finish(launch, LaunchState.Failed, null, "MSBuild did not name the built app, so it cannot be run.");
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
                WriteIds(idsFile, ids);
                arguments.AddRange(["--precept-tests-file", idsFile]);
            }

            // Beside the app, like the run record: the platform creates this folder even when no report
            // is asked for, and an empty one does not belong among the project's sources. Named here
            // because the default is not beside the app for every way of starting it.
            var output = Path.GetDirectoryName(app)!;
            arguments.AddRange(["--results-directory", Path.Combine(output, "TestResults")]);

            // Said before the app starts, so whoever watches for runs is already looking where this
            // one will write its record. Nothing is said to the run itself: it does not know what started it.
            runStarting(Path.Combine(output, RunRecord.FolderName));

            // No limit of the dashboard's own: the run has its RunTimeoutMinutes, and a long suite is not a hang.
            // The variables go to the app alone. The build gets none, so a secret never reaches MSBuild,
            // a binary log or a build server that outlives the launch.
            var code = await StepAsync(launch, new ProcessSpec("dotnet", arguments, folder, launch.Variables), limit: null, collect: null, becomes: LaunchState.Running, isApp: true);

            // Gone before the page hears the launch ended, so an ended launch never has a file left behind.
            DeleteIdsFile();

            // A non-zero exit is usually failed tests, which the page reads from the run itself.
            Finish(launch, LaunchState.Finished, code, null);
        }
        catch (Exception ex)
        {
            DeleteIdsFile();
            Finish(launch, LaunchState.Failed, null, ex.Message);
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
    private static void WriteIds(string path, IReadOnlyList<string> ids) =>
        OwnerOnlyFile.Write(path, stream =>
        {
            using var writer = new StreamWriter(stream);
            foreach (var id in ids)
            {
                writer.WriteLine(id);
            }
        });

    /// <summary>
    /// Runs one process of the launch and returns its exit code, or null when it was stopped, killed
    /// for running past <paramref name="limit"/>, or never started because the launch was stopped first.
    /// </summary>
    private async Task<int?> StepAsync(Launch launch, ProcessSpec spec, TimeSpan? limit, Action<string>? collect, LaunchState? becomes, bool isApp = false)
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
            if (isApp)
            {
                launch.AppProcessId = process.Id;
                launch.AppStartedAt = DateTimeOffset.UtcNow;
            }

            if (becomes is { } next)
            {
                launch.State = next;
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

    private void Finish(Launch launch, LaunchState state, int? exitCode, string? reason)
    {
        Flush(launch);
        lock (_gate)
        {
            // A stop wins over whatever the kill made the process report.
            if (launch.Stopping)
            {
                launch.State = LaunchState.Stopped;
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
        DateTimeOffset startedAt,
        IReadOnlyDictionary<string, string> variables)
    {
        private readonly List<string> _pending = [];

        public IReadOnlyDictionary<string, string> Variables { get; } = variables;

        public string Id { get; } = id;

        public string ProjectId { get; } = projectId;

        public string ProjectPath { get; } = projectPath;

        public ProjectFacts Facts { get; } = facts;

        public string? Environment { get; } = environment;

        public string? Filter { get; } = filter;

        public IReadOnlyList<string>? TestIds { get; } = testIds;

        public LaunchState State { get; set; } = LaunchState.Building;

        public string? RunId { get; set; }

        public int? ExitCode { get; set; }

        public string? Reason { get; set; }

        public bool Stopping { get; set; }

        public bool TimedOut { get; set; }

        public IRunningProcess? Process { get; set; }

        /// <summary>The app's process, kept after it exits: its run may be seen only then.</summary>
        public int? AppProcessId { get; set; }

        public DateTimeOffset? AppStartedAt { get; set; }

        public bool IsActive => State is LaunchState.Building or LaunchState.Running;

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

        // The names only: the page shows that a run had variables, never what they held.
        public LaunchView View() => new(Id, ProjectId, State, RunId, ExitCode, Reason, startedAt, scope)
        {
            Variables = Variables.Count == 0 ? null : [.. Variables.Keys.Order(StringComparer.OrdinalIgnoreCase)],
        };
    }
}
