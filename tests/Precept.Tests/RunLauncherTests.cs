namespace Precept.Tests;

[TestSuite("Run launcher")]
[TestCategory("unit")]
public class RunLauncherTests
{
    private sealed class HeldRunner : IProcessRunner
    {
        private readonly List<(ProcessSpec Spec, Held Process)> _started = [];
        private int _nextId = 1000;

        /// <summary>Lines a process prints the moment it starts.</summary>
        public Func<ProcessSpec, IEnumerable<string>> Output { get; set; } = _ => [];

        public List<(ProcessSpec Spec, Held Process)> Started
        {
            get
            {
                lock (_started)
                {
                    return [.. _started];
                }
            }
        }

        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine)
        {
            var process = new Held(spec.Arguments.FirstOrDefault() == "build", Interlocked.Increment(ref _nextId));
            lock (_started)
            {
                _started.Add((spec, process));
            }

            foreach (var line in Output(spec))
            {
                onLine(line);
            }

            return process;
        }

        public sealed class Held(bool isBuild, int id) : IRunningProcess
        {
            private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public int Id { get; } = id;

            public bool IsBuild { get; } = isBuild;

            public bool Killed { get; private set; }

            public Task<int> Exited => _exit.Task;

            public void Exit(int code) => _exit.TrySetResult(code);

            public void Kill()
            {
                Killed = true;
                _exit.TrySetResult(-1);
            }
        }
    }

    private static readonly ProjectView Ready = new("p1", "/src/Acme/Acme.Tests.csproj", ProjectSource.Folder, ProjectState.Ready, null,
        new ProjectFacts("Acme.Tests", "0.13.0", "local", "default", ["local", "staging"], "/src/Acme/bin/Debug/net10.0/Acme.Tests.dll", ["net10.0"]), null, 2);

    private static readonly TestListing Listing = new(
        [new("t1", "Pays", "Checkout", "Acme.Checkout", ["smoke"], null, null, 1), new("t2", "Refunds", "Checkout", "Acme.Checkout", ["smoke", "slow"], null, null, 1),
         new("t3", "Signs in", "Login", "Acme.Login", [], null, null, 1)],
        "0.13.0", false, false, null, DateTimeOffset.UtcNow);

    private static (RunLauncher Launcher, HeldRunner Runner, List<LaunchView> Changes) Launcher(ProjectView? project = null, TestListing? listing = null, List<string>? folders = null,
        Func<string, string, ResolvedVariables>? variables = null)
    {
        var runner = new HeldRunner();
        var changes = new List<LaunchView>();
        var launcher = new RunLauncher(runner,
            id => id == "p1" ? project ?? Ready : null, id => id == "p1" ? listing ?? Listing : null,
            v => { lock (changes) { changes.Add(v); } }, (_, _, _) => { },
            folder => { if (folders is not null) { lock (folders) { folders.Add(folder); } } },
            variables);
        return (launcher, runner, changes);
    }

    private static bool Saw(List<LaunchView> changes, Func<LaunchView, bool> match)
    {
        lock (changes)
        {
            return changes.Any(match);
        }
    }

    [Test("A suite run builds, then starts the app with a class filter and the environment")]
    public async Task SuiteRun()
    {
        var (launcher, runner, changes) = Launcher();

        Check.True(launcher.Start(new RunRequest("p1", "staging", "suite", ["Acme.Checkout"], null)) is null, "accepted");
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "the app started");

        var app = runner.Started[1].Spec;
        Check.Equal(Ready.Facts!.TargetPath, app.Arguments[0], "the built app");
        Check.True(Pair(app, "--precept-environment", "staging"), "the picked environment");
        Check.True(Pair(app, "--precept-filter", "class:\"Acme.Checkout\""), "the suite");
        Check.True(Pair(app, "--results-directory", Path.Combine(Path.GetDirectoryName(Ready.Facts.TargetPath)!, "TestResults")), "results beside the app, not in the project folder");
        Check.Equal(0, app.Environment.Count, "nothing about the dashboard is handed to the run");
        Check.Equal(ProjectBuild.Folder(Ready.Path), app.WorkingDirectory, "in the project folder");
        await Eventually.Until(() => Saw(changes, c => c.State == LaunchState.Running), "the page is told it runs");
    }

    [Test("The app is handed the environment's variables and the build none; the page is told their names only")]
    public async Task VariablesReachTheAppOnly()
    {
        var asked = new List<(string Project, string Environment)>();
        var (launcher, runner, _) = Launcher(variables: (path, environment) =>
        {
            asked.Add((path, environment));
            return new ResolvedVariables(new Dictionary<string, string> { ["PRECEPT_API__TOKEN"] = "s3cret", ["PRECEPT_WEB__HEADLESS"] = "false" }, null);
        });

        Check.True(launcher.Start(new RunRequest("p1", null, "all", null, null)) is null, "accepted");
        Check.Equal(("/src/Acme/Acme.Tests.csproj", "local"), asked.Single(), "asked once, for the default environment by name");
        Check.Equal("PRECEPT_API__TOKEN,PRECEPT_WEB__HEADLESS", string.Join(",", launcher.Current("p1")!.Variables!), "the launch names them");
        Check.False(JsonSerializer.Serialize(launcher.Current("p1")!, DashboardProtocol.Json).Contains("s3cret", StringComparison.Ordinal), "and never says what they hold");

        await Eventually.Until(() => runner.Started.Count == 1, "building");
        Check.Equal(0, runner.Started[0].Spec.Environment.Count, "the build gets none");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "the app started");
        Check.Equal("s3cret", runner.Started[1].Spec.Environment["PRECEPT_API__TOKEN"], "the app gets them");
        Check.Equal(1, asked.Count, "read once, at the press of Run");
    }

    [Test("A run handed variables is told the environment they are for, even the default")]
    public async Task VariablesNameTheirEnvironment()
    {
        var (launcher, runner, _) = Launcher(variables: (_, _) => new ResolvedVariables(new Dictionary<string, string> { ["TOKEN"] = "s3cret" }, null));

        Check.True(launcher.Start(new RunRequest("p1", null, "all", null, null)) is null, "accepted");
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "the app started");

        Check.True(Pair(runner.Started[1].Spec, "--precept-environment", "local"), "precept.json may have changed since, and these are local's credentials");
    }

    [Test("A launch whose variables cannot be handed over does not start")]
    public void VariablesRefuseLaunch()
    {
        var (launcher, runner, _) = Launcher(variables: (_, _) => new ResolvedVariables(new Dictionary<string, string>(), "DOTNET_STARTUP_HOOKS cannot be set here."));

        Check.Equal("DOTNET_STARTUP_HOOKS cannot be set here.", launcher.Start(new RunRequest("p1", "staging", "all", null, null)), "refused with the reason");
        Check.True(launcher.Current("p1") is null, "no launch");
        Check.Equal(0, runner.Started.Count, "nothing built");
    }

    [Test("A launch names what it was asked to run, so a page that did not click Run can say it too")]
    public void ScopeLabel()
    {
        static string ScopeOf(RunRequest request, TestListing? listing = null)
        {
            var (launcher, _, _) = Launcher(listing: listing);
            Check.True(launcher.Start(request) is null, $"accepted: {request.Scope}");
            return launcher.Current("p1")!.Scope;
        }

        Check.Equal("All tests", ScopeOf(new RunRequest("p1", null, "all", null, null)), "all");
        Check.Equal("Checkout", ScopeOf(new RunRequest("p1", null, "suite", ["Acme.Checkout"], null)), "a suite by its listed name");
        Check.Equal("Refunds", ScopeOf(new RunRequest("p1", null, "tests", null, ["t2"])), "one test by its name");
        Check.Equal("2 tests", ScopeOf(new RunRequest("p1", null, "tests", null, ["t1", "t2"])), "several tests by count");
        Check.Equal("2 suites", ScopeOf(new RunRequest("p1", null, "suite", ["Acme.Checkout", "Acme.Login"], null)), "several suites by count");
        Check.Equal("@smoke", ScopeOf(new RunRequest("p1", null, "tag", null, null) { Tags = ["smoke"] }), "a tag");
        Check.Equal("@smoke, No tag", ScopeOf(new RunRequest("p1", null, "tag", null, null) { Tags = ["smoke", ""] }), "a few tags by name");
        Check.Equal("@smoke · Checkout", ScopeOf(new RunRequest("p1", null, "tag", ["Acme.Checkout"], null) { Tags = ["smoke"] }), "a tag within a suite");

        var unnamed = Listing with { Tests = [new("t1", "Pays", "", "Acme.Checkout", [], null, null, 1)] };
        Check.Equal("Acme.Checkout", ScopeOf(new RunRequest("p1", null, "suite", ["Acme.Checkout"], null), unnamed), "a suite with no name by its class");
    }

    [Test("Several suites run as one filter over their classes")]
    public async Task SeveralSuitesRun()
    {
        var app = await StartedApp(new RunRequest("p1", null, "suite", ["Acme.Checkout", "Acme.Login", "Acme.Login"], null));
        Check.True(Pair(app, "--precept-filter", "class:\"Acme.Checkout\" or class:\"Acme.Login\""), "either class, each once");
    }

    [Test("Tags run as one filter, and the empty tag stands for the tests that have none")]
    public async Task TagsRun()
    {
        var app = await StartedApp(new RunRequest("p1", null, "tag", null, null) { Tags = ["smoke", ""] });
        var filter = app.Arguments[app.Arguments.ToList().IndexOf("--precept-filter") + 1];
        Check.Equal("tag:\"smoke\" or not tag:*", filter, "the filter");

        // What the run will do with it: the filter selects exactly the tests the page showed under those tags.
        var expression = TestFilterExpression.Parse(filter);
        Check.True(expression.Matches(new TestFilterSubject("Pays", "Checkout", "Acme.Checkout", ["smoke"])), "a smoke test");
        Check.True(expression.Matches(new TestFilterSubject("Signs in", "Login", "Acme.Login", [])), "an untagged test");
        Check.False(expression.Matches(new TestFilterSubject("Waits", "Checkout", "Acme.Checkout", ["slow"])), "a test with only another tag");
    }

    [Test("A tag run that names a suite runs that tag within the suite, the untagged included")]
    public async Task TagWithinSuiteRun()
    {
        var app = await StartedApp(new RunRequest("p1", null, "tag", ["Acme.Checkout"], null) { Tags = ["slow"] });
        Check.True(Pair(app, "--precept-filter", "tag:\"slow\" and class:\"Acme.Checkout\""), "the tag within the class");

        app = await StartedApp(new RunRequest("p1", null, "tag", ["Acme.Login"], null) { Tags = [""] });
        var filter = app.Arguments[app.Arguments.ToList().IndexOf("--precept-filter") + 1];
        Check.Equal("not tag:* and class:\"Acme.Login\"", filter, "the untagged within the class");
        var expression = TestFilterExpression.Parse(filter);
        Check.True(expression.Matches(new TestFilterSubject("Signs in", "Login", "Acme.Login", [])), "an untagged test of the class");
        Check.False(expression.Matches(new TestFilterSubject("Pays", "Checkout", "Acme.Checkout", [])), "an untagged test of another class");
    }

    private static async Task<ProcessSpec> StartedApp(RunRequest request)
    {
        var (launcher, runner, _) = Launcher();
        Check.True(launcher.Start(request) is null, "accepted");
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "the app started");
        return runner.Started[1].Spec;
    }

    [Test("The default environment is not passed, so the run resolves it the way a terminal run would")]
    public async Task DefaultEnvironmentNotPassed()
    {
        var (launcher, runner, _) = Launcher();

        launcher.Start(new RunRequest("p1", "local", "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");

        Check.False(runner.Started[1].Spec.Arguments.Contains("--precept-environment"), "no override");
        Check.False(runner.Started[1].Spec.Arguments.Contains("--precept-filter"), "and no filter for all tests");
    }

    [Test("One test runs through an ids file, which is deleted once the run ends")]
    public async Task OneTestRun()
    {
        var (launcher, runner, changes) = Launcher();

        launcher.Start(new RunRequest("p1", null, "tests", null, ["t2"]));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");

        var args = runner.Started[1].Spec.Arguments.ToList();
        var file = args[args.IndexOf("--precept-tests-file") + 1];
        Check.Equal("t2", File.ReadAllText(file).Trim(), "exactly that test");

        runner.Started[1].Process.Exit(0);
        await Eventually.Until(() => Saw(changes, c => c.State == LaunchState.Finished), "finished");
        Check.False(File.Exists(file), "the ids file is gone");
    }

    [Test("A picked test whose id spans lines reaches the runner whole")]
    public async Task MultilineIdRun()
    {
        const string Id = "Acme.Row(\"one\ntwo\")";
        var (launcher, runner, _) = Launcher(listing: Listing with { Tests = [new(Id, "Row", "Rows", "Acme", [], null, null, 1)] });

        launcher.Start(new RunRequest("p1", null, "tests", null, [Id]));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");

        var args = runner.Started[1].Spec.Arguments.ToList();
        Check.Equal(Id, TestIdsFile.Read(args[args.IndexOf("--precept-tests-file") + 1]).Single(), "one id, not two lines");
        runner.Started[1].Process.Exit(0);
    }

    [Test("An older Precept, listed by name only, runs picked tests by a name filter rather than an ids file")]
    public async Task NamesOnlyTestRun()
    {
        var older = new TestListing(
            [new("Pays", "Pays", "Acme.Tests", "", [], null, null, 1), new("Says \"hi\"", "Says \"hi\"", "Acme.Tests", "", [], null, null, 1)],
            "0.12.0", true, false, null, DateTimeOffset.UtcNow);
        var (launcher, runner, _) = Launcher(listing: older);

        Check.True(launcher.Start(new RunRequest("p1", null, "tests", null, ["Pays", "Says \"hi\""])) is null, "accepted");
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");

        var app = runner.Started[1].Spec;
        Check.True(Pair(app, "--precept-filter", "name:\"Pays\" or name:\"Says ?hi?\""), "each by name, a quote matched by '?'");
        Check.False(app.Arguments.Contains("--precept-tests-file"), "no option the older runner refuses");
        var expression = TestFilterExpression.Parse(app.Arguments[app.Arguments.ToList().IndexOf("--precept-filter") + 1]);
        Check.True(expression.Matches(new TestFilterSubject("Says \"hi\"", "Acme.Tests", "Acme.Tests", [])), "the quoted name still matches");
        Check.False(expression.Matches(new TestFilterSubject("Refunds", "Acme.Tests", "Acme.Tests", [])), "a test not picked");
        runner.Started[1].Process.Exit(0);
    }

    [Test("Anything not in the catalog or the listing is refused, and nothing starts")]
    public void Refusals()
    {
        var (launcher, runner, _) = Launcher();

        Check.True(launcher.Start(new RunRequest("nope", null, "all", null, null)) is not null, "unknown project");
        Check.True(launcher.Start(new RunRequest("p1", "prod", "all", null, null)) is not null, "unknown environment");
        Check.True(launcher.Start(new RunRequest("p1", null, "suite", ["Evil.Class"], null)) is not null, "unknown class");
        Check.True(launcher.Start(new RunRequest("p1", null, "suite", null, null)) is not null, "no class");
        Check.True(launcher.Start(new RunRequest("p1", null, "suite", ["Acme.Checkout", "Evil.Class"], null)) is not null, "one unknown class among known ones");
        Check.True(launcher.Start(new RunRequest("p1", null, "tag", null, null) { Tags = ["nightly"] }) is not null, "unknown tag");
        Check.True(launcher.Start(new RunRequest("p1", null, "tag", null, null) { Tags = [] }) is not null, "no tags");
        Check.True(launcher.Start(new RunRequest("p1", null, "tag", null, null)) is not null, "no tag list");
        Check.True(launcher.Start(new RunRequest("p1", null, "tag", ["Acme.Login"], null) { Tags = ["smoke"] }) is not null, "a suite without that tag");
        Check.True(launcher.Start(new RunRequest("p1", null, "tag", ["Acme.Checkout"], null) { Tags = ["smoke", "slow"] }) is not null, "a suite with several tags");
        Check.True(launcher.Start(new RunRequest("p1", null, "tests", null, ["t9"])) is not null, "unknown test");
        Check.True(launcher.Start(new RunRequest("p1", null, "tests", null, [])) is not null, "no tests");
        Check.True(launcher.Start(new RunRequest("p1", null, "tests", null, null)) is not null, "no test list");
        Check.True(launcher.Start(new RunRequest("p1", null, "rm -rf", null, null)) is not null, "unknown scope");
        Check.Equal(0, runner.Started.Count, "nothing was started");
    }

    [Test("A project that is not ready is refused")]
    public void NotReadyRefused()
    {
        var (launcher, runner, _) = Launcher(Ready with { State = ProjectState.Inspecting });

        Check.True(launcher.Start(new RunRequest("p1", null, "all", null, null)) is not null, "refused");
        Check.Equal(0, runner.Started.Count, "nothing was started");
    }

    [Test("A project runs one launch at a time")]
    public async Task OnePerProject()
    {
        var (launcher, runner, _) = Launcher();

        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");

        Check.True(launcher.Start(new RunRequest("p1", null, "all", null, null)) is not null, "a second run is refused");
    }

    [Test("A failed build fails the launch and starts no app")]
    public async Task BuildFails()
    {
        var (launcher, runner, changes) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");

        runner.Started[0].Process.Exit(1);

        await Eventually.Until(() => launcher.Current("p1")?.State == LaunchState.Failed, "failed");
        Check.Equal("The build failed.", launcher.Current("p1")!.Reason!, "says why");
        Check.Equal(1, runner.Started.Count, "no app");
        Check.True(Saw(changes, c => c.State == LaunchState.Failed), "the page is told");
    }

    [Test("A run that exits with failed tests is finished, with its exit code")]
    public async Task FinishedWithExitCode()
    {
        var (launcher, runner, _) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");

        runner.Started[1].Process.Exit(2);

        await Eventually.Until(() => launcher.Current("p1")?.State == LaunchState.Finished, "finished");
        Check.Equal(2, launcher.Current("p1")!.ExitCode!.Value, "the exit code");
    }

    [Test("Stop during the build ends it, and the project can run again")]
    public async Task StopDuringBuild()
    {
        var (launcher, runner, changes) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");

        launcher.Stop("p1");

        await Eventually.Until(() => Saw(changes, c => c.State == LaunchState.Stopped), "stopped");
        Check.True(runner.Started[0].Process.Killed, "the build was killed");
        Check.Equal(1, runner.Started.Count, "and the app never started");
        Check.True(launcher.Start(new RunRequest("p1", null, "all", null, null)) is null, "a new run is accepted");
    }

    [Test("Stop during the run kills the app and ends the launch as stopped")]
    public async Task StopDuringRun()
    {
        var (launcher, runner, _) = Launcher();
        launcher.Start(new RunRequest("p1", null, "tests", null, ["t1"]));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");
        var args = runner.Started[1].Spec.Arguments.ToList();
        var file = args[args.IndexOf("--precept-tests-file") + 1];

        launcher.Stop("p1");

        await Eventually.Until(() => launcher.Current("p1")?.State == LaunchState.Stopped, "stopped");
        Check.True(runner.Started[1].Process.Killed, "the app was killed");
        Check.True(launcher.Current("p1")!.ExitCode is null, "a killed run has no exit code worth showing");
        Check.False(File.Exists(file), "the ids file is gone");
    }

    [Test("A multi-target project runs the app MSBuild names for its first framework")]
    public async Task MultiTargetAsksMsBuild()
    {
        var project = Ready with { Facts = Ready.Facts! with { TargetPath = "", TargetFrameworks = ["net10.0", "net9.0"] } };
        var (launcher, runner, _) = Launcher(project);
        runner.Output = spec => spec.Arguments[0] == "msbuild" ? ["", "/src/Acme/bin/Debug/net10.0/Acme.Tests.dll"] : [];

        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "asking MSBuild");
        Check.True(runner.Started[1].Spec.Arguments.Contains("-p:TargetFramework=net10.0"), "for the first framework");
        runner.Started[1].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 3, "running");

        Check.Equal("/src/Acme/bin/Debug/net10.0/Acme.Tests.dll", runner.Started[2].Spec.Arguments[0], "the app it named");
    }

    [Test("A run seen under the launched process's id is linked to its launch")]
    public async Task RunLinked()
    {
        var (launcher, runner, changes) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");
        var pid = runner.Started[1].Process.Id;

        launcher.OnRunSeen(pid, "run-42", DateTimeOffset.UtcNow);

        Check.Equal("run-42", launcher.Current("p1")!.RunId!, "the page can follow the run");
        Check.True(Saw(changes, c => c.RunId == "run-42"), "and is told");
    }

    [Test("A run under another process id does not take the launch, and neither does a second claim on it")]
    public async Task OnlyTheLaunchedProcessIsTheLaunch()
    {
        var (launcher, runner, _) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        var buildPid = runner.Started[0].Process.Id;
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");
        var pid = runner.Started[1].Process.Id;

        launcher.OnRunSeen(pid + 500, "child-run", DateTimeOffset.UtcNow);
        launcher.OnRunSeen(buildPid, "the-build", DateTimeOffset.UtcNow);
        launcher.OnRunSeen(pid, "last-weeks-run", DateTimeOffset.UtcNow.AddDays(-7));
        Check.True(launcher.Current("p1")!.RunId is null, "not a run a test started, not anything else on the machine, and not an old record whose process id the system has handed out again");

        launcher.OnRunSeen(pid, "run-42", DateTimeOffset.UtcNow);
        launcher.OnRunSeen(pid, "an-impostor", DateTimeOffset.UtcNow);

        Check.Equal("run-42", launcher.Current("p1")!.RunId!, "the first run under the launched process keeps the launch");
    }

    [Test("A run that is seen only after it has exited is still linked to its launch")]
    public async Task AFastLaunchedRunIsStillLinked()
    {
        var (launcher, runner, _) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");
        var pid = runner.Started[1].Process.Id;
        runner.Started[1].Process.Exit(0);
        await Eventually.Until(() => launcher.Current("p1")!.State == LaunchState.Finished, "the run is over before anyone looked");

        launcher.OnRunSeen(pid, "run-42", DateTimeOffset.UtcNow);

        Check.Equal("run-42", launcher.Current("p1")!.RunId!, "a suite of three fast tests is over in a moment, and its results still belong to the launch");
    }

    [Test("Before the app starts, the launcher says where its record will be")]
    public async Task TheRunFolderIsAnnounced()
    {
        var folders = new List<string>();
        var (launcher, runner, _) = Launcher(folders: folders);
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");
        Check.Equal(0, folders.Count, "nothing to watch while it builds");
        runner.Started[0].Process.Exit(0);
        await Eventually.Until(() => runner.Started.Count == 2, "running");

        lock (folders)
        {
            Check.Equal(Path.Combine(Path.GetDirectoryName(Ready.Facts!.TargetPath)!, "PreceptRuns"), folders.Single(), "beside the app it is about to start");
        }
    }

    [Test("Closing the dashboard stops what it started")]
    public async Task StopAllOnShutdown()
    {
        var (launcher, runner, _) = Launcher();
        launcher.Start(new RunRequest("p1", null, "all", null, null));
        await Eventually.Until(() => runner.Started.Count == 1, "building");

        Check.Equal(1, launcher.StopAll(), "one launch stopped");

        Check.True(runner.Started[0].Process.Killed, "killed");
        Check.True(launcher.Start(new RunRequest("p1", null, "all", null, null)) is not null, "and nothing starts after");
    }

    [Test("The hub refuses a run while the project is being listed, and lists nothing while a launch builds")]
    public async Task HubKeepsListingAndLaunchApart()
    {
        var home = Directory.CreateTempSubdirectory("precept-launcher");
        try
        {
            var project = Path.Combine(home.FullName, "Acme.Tests.csproj");
            File.WriteAllText(project, "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
            var catalog = new ProjectCatalog(
                Path.Combine(home.FullName, CatalogFile.FileName),
                (_, _) => Task.FromResult(Ready.Facts!),
                _ => { },
                _ => { });
            await catalog.AddFolderAsync(Path.GetDirectoryName(project)!, CancellationToken.None);
            await Eventually.Until(() => catalog.Projects.SingleOrDefault()?.State == ProjectState.Ready, "the project is inspected");
            var id = catalog.Projects.Single().Id;

            var runner = new HeldRunner();
            var sent = new List<byte[]>();
            var hub = new ProjectsHub(catalog, b => { lock (sent) { sent.Add(b); } }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);

            // A listing holds the build open.
            var listing = hub.HandleAsync(new UiCommand("refreshProject", null, null, null, null, null, id), CancellationToken.None);
            await Eventually.Until(() => runner.Started.Count == 1, "the listing builds");
            await hub.HandleAsync(Run(id), CancellationToken.None);
            Check.Equal(1, runner.Started.Count, "no launch build beside it");
            Check.True(Messages(sent).Any(m => m.GetProperty("kind").GetString() == "launchRefused" &&
                                               m.GetProperty("reason").GetString() == "The project is being listed."), "the page is told why");

            runner.Started[0].Process.Kill();
            await listing;

            // A launch holds the build open.
            await hub.HandleAsync(Run(id), CancellationToken.None);
            await Eventually.Until(() => runner.Started.Count == 2, "the launch builds");
            await hub.HandleAsync(new UiCommand("refreshProject", null, null, null, null, null, id), CancellationToken.None);
            Check.Equal(2, runner.Started.Count, "no listing build beside it");
            await Eventually.Until(() => Messages(sent).Any(m => m.GetProperty("kind").GetString() == "launch"), "the page hears of the launch");

            hub.KillProcesses();
        }
        finally
        {
            home.Delete(recursive: true);
        }

        static UiCommand Run(string id) => new("run", null, null, null, null, null, id) { Scope = "all" };

        static List<JsonElement> Messages(List<byte[]> sent)
        {
            lock (sent)
            {
                return [.. sent.Select(b => JsonDocument.Parse(b).RootElement)];
            }
        }
    }

    [Test("A page that opens during a launch is replayed it, though the project was never listed")]
    public async Task HubReplaysLaunchOfUnlistedProject()
    {
        var home = Directory.CreateTempSubdirectory("precept-launcher");
        try
        {
            var project = Path.Combine(home.FullName, "Acme.Tests.csproj");
            File.WriteAllText(project, "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
            var catalog = new ProjectCatalog(
                Path.Combine(home.FullName, CatalogFile.FileName),
                (_, _) => Task.FromResult(Ready.Facts!),
                _ => { },
                _ => { });
            await catalog.AddFolderAsync(Path.GetDirectoryName(project)!, CancellationToken.None);
            await Eventually.Until(() => catalog.Projects.SingleOrDefault()?.State == ProjectState.Ready, "the project is inspected");
            var id = catalog.Projects.Single().Id;

            var runner = new HeldRunner();
            var hub = new ProjectsHub(catalog, _ => { }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);

            await hub.HandleAsync(new UiCommand("run", null, null, null, null, null, id) { Scope = "all" }, CancellationToken.None);
            await Eventually.Until(() => runner.Started.Count == 1, "the launch builds");

            var launches = hub.Replay()
                .Select(b => JsonDocument.Parse(b).RootElement)
                .Where(m => m.GetProperty("kind").GetString() == "launch")
                .ToList();
            Check.Equal(1, launches.Count, "the launch is replayed");
            Check.Equal(id, launches[0].GetProperty("id").GetString()!, "for its project");
            Check.Equal("building", launches[0].GetProperty("launch").GetProperty("state").GetString()!, "as it stands");

            hub.KillProcesses();
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    [Test("Removing a project, its folder, or its project file stops the project's launch")]
    public async Task RemovalStopsTheLaunch()
    {
        foreach (var removal in new[] { "project", "folder", "file" })
        {
            var home = Directory.CreateTempSubdirectory("precept-launcher");
            try
            {
                var folder = Directory.CreateDirectory(Path.Combine(home.FullName, "src")).FullName;
                var project = Path.Combine(folder, "Acme.Tests.csproj");
                File.WriteAllText(project, "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");

                // The same wiring the server makes: the catalog's removals go through the hub.
                ProjectsHub? hub = null;
                var catalog = new ProjectCatalog(
                    Path.Combine(home.FullName, CatalogFile.FileName),
                    (_, _) => Task.FromResult(Ready.Facts!),
                    _ => { },
                    id => hub!.ProjectRemoved(id));
                var runner = new HeldRunner();
                var sent = new List<byte[]>();
                hub = new ProjectsHub(catalog, b => { lock (sent) { sent.Add(b); } }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);

                await hub.HandleAsync(new UiCommand("addFolder", null, null, null, null, folder, null), CancellationToken.None);
                await Eventually.Until(() => catalog.Projects.SingleOrDefault()?.State == ProjectState.Ready, "the project is inspected");
                var id = catalog.Projects.Single().Id;
                await hub.HandleAsync(new UiCommand("run", null, null, null, null, null, id) { Scope = "all" }, CancellationToken.None);
                await Eventually.Until(() => runner.Started.Count == 1, "the launch builds");

                switch (removal)
                {
                    case "project":
                        await hub.HandleAsync(new UiCommand("removeProject", null, null, null, null, null, id), CancellationToken.None);
                        break;
                    case "folder":
                        await hub.HandleAsync(new UiCommand("removeFolder", null, null, null, null, folder, null), CancellationToken.None);
                        break;
                    default:
                        File.Delete(project);
                        await hub.HandleAsync(new UiCommand("refresh", null, null, null, null, null, null), CancellationToken.None);
                        break;
                }

                Check.True(runner.Started[0].Process.Killed, $"removing the {removal} killed the build");
                Check.True(Messages(sent).Any(m => m.GetProperty("kind").GetString() == "projectRemoved"), $"and the page was told the {removal} went");
                await Eventually.Until(
                    () => Messages(sent).Any(m => m.GetProperty("kind").GetString() == "launch" &&
                                                  m.GetProperty("launch").GetProperty("state").GetString() == "stopped"),
                    $"the launch ended as stopped after removing the {removal}");

                hub.KillProcesses();
            }
            finally
            {
                home.Delete(recursive: true);
            }
        }

        static List<JsonElement> Messages(List<byte[]> sent)
        {
            lock (sent)
            {
                return [.. sent.Select(b => JsonDocument.Parse(b).RootElement)];
            }
        }
    }

    private static bool Pair(ProcessSpec spec, string option, string value)
    {
        var args = spec.Arguments.ToList();
        var at = args.IndexOf(option);
        return at >= 0 && at + 1 < args.Count && args[at + 1] == value;
    }
}
