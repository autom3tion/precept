namespace Precept.Tests;

[TestSuite("Run watcher")]
[TestCategory("unit")]
public class RunWatcherTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-watcher").FullName, "dashboard.json");

    private static DashboardSession? Session(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return server.Store.Sessions.FirstOrDefault(s => s.Id == runId);
        }
    }

    private static string Kinds(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return string.Join(",", server.Store.Sessions.Single(s => s.Id == runId).Messages
                .Select(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("type").GetString()));
        }
    }

    private static string Text(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return string.Join("\n", server.Store.Sessions.Single(s => s.Id == runId).Messages.Select(m => Encoding.UTF8.GetString(m.Json)));
        }
    }

    [Test("A run in progress is connected to through the pipe its record names")]
    public async Task ARunInProgressIsFollowed()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("live");

        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        var connection = await run.AcceptAsync();
        connection.Post(new TestStartingMessage { TestId = "a", DisplayName = "A", ClassName = "C" });

        await Eventually.Until(() => Session(server, "live") is { Status: SessionStatus.Running } && Kinds(server, "live") == "testStarting", "the page sees the run live");
        await connection.CompleteAsync(TimeSpan.FromSeconds(2));
    }

    [Test("Tests that finished before the dashboard connected are shown with their logs")]
    public async Task EarlierResultsComeFromTheRecord()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("late");
        run.Append(FakeRun.Result("early", PreceptOutcome.Failed));

        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        var connection = await run.AcceptAsync();

        await Eventually.Until(() => Session(server, "late") is not null && Kinds(server, "late") == "testFinished", "the result on disk is in the session");
        Check.Contains("log of early", Text(server, "late"), "with the log the live snapshot does not carry");
        await connection.CompleteAsync(TimeSpan.FromSeconds(2));
    }

    [Test("A finished record is shown without any connection")]
    public async Task AFinishedRecordIsShown()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("done", withPipe: false);
        run.Append(FakeRun.Result("a"), FakeRun.Result("b", PreceptOutcome.Failed));
        run.Finish(passed: 1, failed: 1);

        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        Check.Equal(SessionStatus.Finished, Session(server, "done")?.Status, "a run that ended while nobody watched is still a run");
        Check.Equal("testFinished,testFinished,runFinished", Kinds(server, "done"), "with every result and its summary");
        Check.Contains("\"failed\":1", Text(server, "done"), "and the counts from the header");
    }

    [Test("A record is shown once, however often its folder is scanned")]
    public async Task ARecordIsShownOnce()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("once", withPipe: false);
        run.Append(FakeRun.Result("a"));
        run.Finish(passed: 1);
        server.Runs.Watch(run.Root);

        server.Runs.Scan();
        server.Runs.Scan();
        server.Runs.Scan();

        Check.Equal("testFinished,runFinished", Kinds(server, "once"), "three scans, one run");
    }

    [Test("A record still marked running whose process is gone is shown as ended without finishing")]
    public async Task ADeadRunIsShownAsEndedWithoutFinishing()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("crashed", withPipe: false, pid: int.MaxValue, pipeName: "precept-0000000000000001");
        run.Append(FakeRun.Result("a"));

        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        var session = Session(server, "crashed");
        Check.Equal(SessionStatus.Disconnected, session?.Status, "not running, and not finished");
        Check.Equal(RunWatcher.EndedWithoutFinishing, session?.Detail, "and the page says what happened");
        Check.Equal("testFinished", Kinds(server, "crashed"), "with the results it got to");
    }

    [Test("A record whose pipe nobody answers costs one connect timeout and shows nothing")]
    public async Task APipeNobodyAnswersCostsOneConnectTimeout()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("silent", withPipe: false, pipeName: "precept-0000000000000002");
        var started = DateTime.UtcNow;

        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        await Eventually.Until(() => !server.Runs.IsFollowing("silent"), "the attempt ends");

        Check.True(DateTime.UtcNow - started < RunWatcher.ConnectTimeout + TimeSpan.FromSeconds(3), "within its timeout");
        Check.True(Session(server, "silent") is null, "a run that could not be reached and has not ended is not shown yet");
    }

    [Test("A run that finished while it was being followed is not shown a second time from its record")]
    public async Task AFollowedRunIsNotImportedAgain()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("both");
        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        var connection = await run.AcceptAsync();
        connection.Post(new TestFinishedMessage { TestId = "a", DisplayName = "A", ClassName = "C", Outcome = PreceptOutcome.Passed });
        connection.Post(new RunFinishedMessage { Passed = 1 });
        await connection.CompleteAsync(TimeSpan.FromSeconds(2));
        await Eventually.Until(() => !server.Runs.IsFollowing("both"), "the conversation is over");

        run.Append(FakeRun.Result("a"));
        run.Finish(passed: 1);
        server.Runs.Scan();

        Check.Equal("testFinished,runFinished", Kinds(server, "both"), "what arrived live is what is shown");
    }

    [Test("A run that was being followed and then died is completed from its record")]
    public async Task AFollowedRunThatDiedIsCompletedFromItsRecord()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("died");
        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        var connection = await run.AcceptAsync();
        await connection.DisposeAsync();
        await Eventually.Until(() => !server.Runs.IsFollowing("died"), "the conversation is over");

        run.Append(FakeRun.Result("a"), FakeRun.Result("b"));
        run.Rewrite(header => header with { Pid = int.MaxValue });
        server.Runs.Scan();

        Check.Equal(RunWatcher.EndedWithoutFinishing, Session(server, "died")?.Detail, "the page says the run did not finish");
        Check.Equal("testFinished,testFinished", Kinds(server, "died"), "and shows what its record holds");
    }

    [Test("A run the dashboard refused for its protocol is not asked again, and is still shown when it ends")]
    public async Task ARefusedRunIsNotAskedAgain()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("newer");
        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        await run.Pipe!.Waiting.WaitAsync(TimeSpan.FromSeconds(10));
        var transport = run.Pipe.TryTake()!;
        var hello = new HelloMessage { RunId = "newer", Assembly = "Acme.Tests", Protocol = DashboardProtocol.Version + 1 };
        var handshake = await Precept.TestPlatform.Dashboard.DashboardConnection.OpenAsync(transport, hello, TimeSpan.FromSeconds(10), None);
        Check.Equal("protocol", handshake.Rejection?.Reason, "the run is told why");
        await Eventually.Until(() => !server.Runs.IsFollowing("newer"), "the conversation is over");

        server.Runs.Scan();
        await Task.Delay(300);
        Check.False(run.Pipe.Waiting.IsCompleted, "nobody connects a second time");

        run.Append(FakeRun.Result("a"));
        run.Finish(passed: 1);
        server.Runs.Scan();
        Check.Equal(SessionStatus.Finished, Session(server, "newer")?.Status, "its record can still be read");
    }

    [Test("A record in a format newer than this dashboard knows is left alone")]
    public async Task ANewerFormatIsLeftAlone()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("future", withPipe: false);
        run.Rewrite(header => header with { Format = RunRecord.FormatVersion + 1, State = RunRecordState.Finished });

        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        Check.True(Session(server, "future") is null, "a record this dashboard might misread is not read");
    }

    [Test("An artifact outside the run's own artifact folder is not served")]
    public async Task AnArtifactOutsideTheRunsFolderIsNotServed()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("files", withPipe: false);
        var inside = Path.GetFullPath(Path.Combine(run.Header.ArtifactDirectory, "a", "shot.png"));
        var outside = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".ssh", "id_ed25519");
        var climbing = Path.Combine(run.Header.ArtifactDirectory, "..", "..", "secret.txt");
        run.Append(FakeRun.Result("a", PreceptOutcome.Passed,
            new DashboardArtifact { Path = inside, Description = "Screenshot" },
            new DashboardArtifact { Path = outside, Description = "Not the run's" },
            new DashboardArtifact { Path = climbing, Description = "Not the run's either" }));
        run.Finish(passed: 1);

        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        string[] served;
        lock (server.Store.Gate)
        {
            served = [.. server.Store.Sessions.Single().ArtifactPaths];
        }

        Check.Equal(1, served.Length, "one file may be opened");
        Check.Equal(inside, served[0], "the one under the folder the run's header names");
        Check.False(Text(server, "files").Contains("id_ed25519", StringComparison.Ordinal), "and the others are not even offered to the page");
    }

    [Test("At its first look the dashboard shows only the newest runs a folder holds")]
    public async Task OnlyTheNewestRunsAreShownAtFirst()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        var root = Path.Combine(Directory.CreateTempSubdirectory("precept-many-runs").FullName, RunRecord.FolderName);
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        for (var i = 0; i < SessionStore.MaxSessions + 5; i++)
        {
            var index = i;
            var run = FakeRun.Create($"run{i:00}", withPipe: false, root: root);
            run.Rewrite(header => header with { StartTime = start.AddMinutes(index) });
            run.Finish(passed: 1);
        }

        // A watcher of its own, that has never looked: the server's has, the moment it started.
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [root], None);
        watcher.Scan();

        string[] shown;
        lock (server.Store.Gate)
        {
            shown = [.. server.Store.Sessions.Select(s => s.Id)];
        }

        Check.Equal(SessionStore.MaxSessions, shown.Length, "as many as the page keeps");
        Check.False(shown.Contains("run00"), "not the oldest");
        Check.True(shown.Contains($"run{SessionStore.MaxSessions + 4:00}"), "but the newest");
    }

    [Test("Stopping the dashboard ends its conversation, and the run can be followed again")]
    public async Task StoppingTheDashboardLetsTheRunBeFollowedAgain()
    {
        await using var run = FakeRun.Create("survivor");
        var first = await DashboardServer.StartAsync(0, TempFile(), None);
        first.Runs.Watch(run.Root);
        first.Runs.Scan();
        var connection = await run.AcceptAsync();

        await first.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await connection.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        await connection.DisposeAsync();

        await using var second = await DashboardServer.StartAsync(0, TempFile(), None);
        second.Runs.Watch(run.Root);
        second.Runs.Scan();
        var again = await run.AcceptAsync();

        await Eventually.Until(() => Session(second, "survivor") is { Status: SessionStatus.Running }, "a dashboard that restarts picks the run up");
        await again.CompleteAsync(TimeSpan.FromSeconds(2));
    }

    [Test("A record that cannot be made sense of does not hide the runs after it")]
    public async Task AMalformedRecordDoesNotHideTheOthers()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        var root = Path.Combine(Directory.CreateTempSubdirectory("precept-bad-record").FullName, RunRecord.FolderName);
        await using var bad = FakeRun.Create("bad", withPipe: false, root: root);
        bad.Rewrite(header => header with { StartTime = DateTimeOffset.UtcNow.AddHours(-1) });
        File.AppendAllText(Path.Combine(bad.Folder, RunRecord.ResultsFile), "{\"testId\":\"x\",\"artifacts\":null,\"messages\":null}\n{\"testId\":\"y\",\"artifacts\":[null]}\n");
        bad.Finish(passed: 2);
        await using var good = FakeRun.Create("good", withPipe: false, root: root);
        good.Append(FakeRun.Result("a"));
        good.Finish(passed: 1);

        server.Runs.Watch(root);
        server.Runs.Scan();
        server.Runs.Scan();

        Check.Equal(SessionStatus.Finished, Session(server, "good")?.Status, "the run after the odd one is shown");
        Check.Equal(SessionStatus.Finished, Session(server, "bad")?.Status, "and the odd one is shown as far as it can be read, not left looking live");
        Check.Equal("testFinished,testFinished,runFinished", Kinds(server, "bad"), "once");
    }

    [Test("A process that cannot be asked about does not stop the look at the other runs")]
    public async Task AFailingLivenessCheckDoesNotStopTheScan()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        var root = Path.Combine(Directory.CreateTempSubdirectory("precept-liveness").FullName, RunRecord.FolderName);
        await using var odd = FakeRun.Create("odd", withPipe: false, root: root);
        odd.Rewrite(header => header with { StartTime = DateTimeOffset.UtcNow.AddHours(-1) });
        await using var good = FakeRun.Create("good", withPipe: false, root: root);
        good.Finish(passed: 1);
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [root], None,
            _ => throw new System.ComponentModel.Win32Exception("Access is denied."));

        watcher.Scan();

        Check.Equal(SessionStatus.Finished, Session(server, "good")?.Status, "one record's process belonging to someone else is not everyone's problem");
    }

    [Test("A run whose pipe never answers is shown as ended after three tries, and is not asked again")]
    public async Task AnUnreachableRunIsGivenUpOn()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("unreachable", withPipe: false, pipeName: "precept-0000000000000003");
        run.Append(FakeRun.Result("a"));
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None);

        for (var attempt = 0; attempt < RunWatcher.ConnectTries; attempt++)
        {
            Check.True(Session(server, "unreachable") is null, "not given up on yet");
            watcher.Scan();
            await Eventually.Until(() => !watcher.IsFollowing("unreachable"), "the attempt ends");
        }

        watcher.Scan();
        Check.False(watcher.IsFollowing("unreachable"), "no fourth try: a process id is reused, and a record can outlive its run");
        Check.Equal(RunWatcher.EndedWithoutFinishing, Session(server, "unreachable")?.Detail, "it is shown as what it most likely is");

        run.Finish(passed: 1);
        watcher.Scan();
        Check.Equal(SessionStatus.Finished, Session(server, "unreachable")?.Status, "and if it finishes after all, the page says so");
    }

    [Test("A record with no process id is not taken for a live run")]
    public async Task ARecordWithNoProcessIsNotAlive()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("nopid", withPipe: false, pid: 0, pipeName: "precept-0000000000000004");

        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        Check.Equal(RunWatcher.EndedWithoutFinishing, Session(server, "nopid")?.Detail, "process 0 is the system's, not a run's");
    }

    [Test("A change to the project list makes the next look find its run folders again")]
    public async Task AChangedProjectListIsLookedAtAgain()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        var asked = 0;
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => { asked++; return []; }, None);

        watcher.Scan();
        watcher.Scan();
        Check.Equal(1, asked, "walking every project's bin is not done on every look");

        watcher.ProjectsChanged();
        watcher.Scan();
        Check.Equal(2, asked, "but a project that was just added is not kept waiting");
    }

    [Test("An artifact is only ever under a folder given in full")]
    public void ArtifactsNeedFullPaths()
    {
        var folder = Path.Combine(Path.GetTempPath(), "PreceptArtifacts");

        Check.True(RecordSessions.IsUnder(Path.Combine(folder, "a", "shot.png"), folder), "a file in the folder");
        Check.False(RecordSessions.IsUnder(Path.Combine(folder + "-other", "shot.png"), folder), "not a sibling whose name starts the same");
        Check.False(RecordSessions.IsUnder(Path.Combine("a", "shot.png"), "a"), "and never a relative pair, which would mean wherever the dashboard happened to start");
        Check.False(RecordSessions.IsUnder(Path.Combine(folder, "shot.png"), "PreceptArtifacts"), "or a relative folder");
    }

    [Test("A record's artifacts are served only from inside the app folder it was found in, links followed")]
    public void RecordArtifactsStayInTheAppFolder()
    {
        var home = Directory.CreateTempSubdirectory("precept-record-artifacts").FullName;
        var app = Directory.CreateDirectory(Path.Combine(home, "bin", "Debug", "net10.0")).FullName;
        var record = Directory.CreateDirectory(Path.Combine(app, RunRecord.FolderName, "abc")).FullName;
        var artifacts = Directory.CreateDirectory(Path.Combine(app, "PreceptArtifacts")).FullName;
        var shot = Path.Combine(artifacts, "shot.png");
        File.WriteAllBytes(shot, [1]);
        var secret = Path.Combine(home, "id_rsa");
        File.WriteAllBytes(secret, [2]);

        Check.True(RecordSessions.IsServable(shot, artifacts, record), "a screenshot in the app's own artifact folder");
        Check.False(RecordSessions.IsServable(secret, home, record), "not a header naming a folder above the app, such as the user's home");

        var planted = Path.Combine(artifacts, "planted.png");
        File.CreateSymbolicLink(planted, secret);
        Check.False(RecordSessions.IsServable(planted, artifacts, record), "not a link in the artifact folder that leads out of it");

        var linkedFolder = Path.Combine(app, "Linked");
        Directory.CreateSymbolicLink(linkedFolder, home);
        Check.False(RecordSessions.IsServable(Path.Combine(linkedFolder, "id_rsa"), linkedFolder, record), "and not an artifact folder that is itself a link out of the app");
    }

    [Test("A project's run folders are the one MSBuild names and any under its bin")]
    public void RootsOfAProject()
    {
        var project = Directory.CreateTempSubdirectory("precept-roots");
        var csproj = Path.Combine(project.FullName, "Acme.Tests.csproj");
        File.WriteAllText(csproj, "<Project />");
        var debug = Path.Combine(project.FullName, "bin", "Debug", "net10.0");
        var release = Directory.CreateDirectory(Path.Combine(project.FullName, "bin", "Release", "net10.0", RunRecord.FolderName)).FullName;
        var facts = new ProjectFacts("Acme.Tests", "1.2.3", "local", "", [], Path.Combine(debug, "Acme.Tests.dll"), ["net10.0"]);
        var view = new ProjectView("id", csproj, ProjectSource.Folder, ProjectState.Ready, null, facts, null, null);

        string[] roots = [.. RunWatcher.RootsOf(view)];

        Check.True(roots.Contains(Path.Combine(debug, RunRecord.FolderName)), "where MSBuild says the app is built, even before a first run made the folder");
        Check.True(roots.Contains(release), "and a Release run started from a terminal");
    }

    [Test("A pipe name is a run's only if it looks like one")]
    public void OnlyARunsPipeNameIsAPipeName()
    {
        Check.True(RunWatcher.IsPipeName("precept-0123456789abcdef"), "what a run writes");
        Check.False(RunWatcher.IsPipeName("/var/run/docker.sock"), "not a path to some other socket");
        Check.False(RunWatcher.IsPipeName("precept-0123456789ABCDEF"), "not a near miss");
        Check.False(RunWatcher.IsPipeName("precept-0123456789abcdef0"), "not a longer one");
        Check.False(RunWatcher.IsPipeName(""), "and not nothing");
    }

    [Test("A record naming something that is not a run's pipe is not connected to")]
    public async Task APipeNameThatIsNotARunsIsNotConnectedTo()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("elsewhere", withPipe: false, pipeName: Path.Combine(Path.GetTempPath(), "some-other.sock"));
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None);

        watcher.Scan();

        Check.False(watcher.IsFollowing("elsewhere"), "a record is a file; what it names is not taken on trust");
        Check.True(Session(server, "elsewhere") is null, "and nothing is shown for it while its process lives");
    }

    [Test("A pipe answered by a different run than its record names is hung up on")]
    public async Task AnAnswerFromAnotherRunIsHungUpOn()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("expected");
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None);
        watcher.Scan();

        await run.Pipe!.Waiting.WaitAsync(TimeSpan.FromSeconds(10));
        var transport = run.Pipe.TryTake()!;
        var hello = new HelloMessage { RunId = "someone-else", Assembly = "Acme.Tests", Protocol = DashboardProtocol.Version };
        var handshake = await Precept.TestPlatform.Dashboard.DashboardConnection.OpenAsync(transport, hello, TimeSpan.FromSeconds(10), None);
        await Eventually.Until(() => !watcher.IsFollowing("expected"), "the conversation is over");

        Check.True(handshake.Connection is null, "no stream for a run the record did not name");
        Check.Equal("run", handshake.Rejection?.Reason, "and it is told why");
        Check.True(Session(server, "someone-else") is null, "nothing is shown under the name it gave");
        Check.True(Session(server, "expected") is null, "or under the name it was meant to have");
    }

    [Test("A watcher that was hurried looks again within a fraction of a second, for a while")]
    public async Task AHurriedWatcherLooksSooner()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var stop = new CancellationTokenSource();
        var root = Path.Combine(Directory.CreateTempSubdirectory("precept-hurry").FullName, RunRecord.FolderName);
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [root], stop.Token);
        var loop = Task.Run(watcher.RunAsync);
        await Task.Delay(300);

        watcher.Hurry();
        await using var run = FakeRun.Create("quick", withPipe: false, root: root);
        run.Finish(passed: 1);
        var started = DateTime.UtcNow;

        await Eventually.Until(() => Session(server, "quick") is not null, "the run is seen");
        Check.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(1), "well inside the two seconds an unhurried look takes");

        await stop.CancelAsync();
        await loop;
    }

    [Test("A run the watcher sees is reported with its process id, so a launch can claim it")]
    public async Task ASeenRunIsReported()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        var seen = new List<(int Pid, string RunId)>();
        var when = new List<DateTimeOffset>();
        await using var live = FakeRun.Create("live", withPipe: false, pipeName: "precept-00000000000000aa");
        await using var done = FakeRun.Create("done", withPipe: false, root: live.Root);
        done.Finish(passed: 1);
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [live.Root], None) { RunSeen = (pid, id, startedAt) => { seen.Add((pid, id)); when.Add(startedAt); } };

        watcher.Scan();
        watcher.Scan();

        Check.True(seen.Contains((live.Header.Pid, "live")), "a run in progress");
        Check.True(seen.Contains((done.Header.Pid, "done")), "and one that had already ended when it was first seen");
        Check.Equal(2, seen.Count, "each once");
        Check.True(when.Contains(live.Header.StartTime), "with when the run says it started, which is what tells a run from an old record under the same process id");
    }

    private static RunStore Store() =>
        RunStore.TryOpen(Path.Combine(Directory.CreateTempSubdirectory("precept-watch-store").FullName, RunStore.FileName), out _)!;

    [Test("Runs that ended while the dashboard was closed are imported, and shown as history rather than as sessions")]
    public async Task RunsThatEndedWhileClosedAreImported()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        var changes = 0;
        await using var done = FakeRun.Create("done", withPipe: false);
        done.Append(FakeRun.Result("a"), FakeRun.Result("b", PreceptOutcome.Failed));
        done.Finish(passed: 1, failed: 1);
        done.Rewrite(header => header with { Failure = "[AfterSuite] threw" });
        await using var crashed = FakeRun.Create("crashed", withPipe: false, pid: int.MaxValue - 7, root: done.Root);
        crashed.Append(FakeRun.Result("a"));
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [done.Root], None, isAlive: _ => false)
        {
            History = history,
            HistoryChanged = (_, _) => changes++,
        };

        watcher.Scan();

        Check.True(history.Find("done") is { Finished: true, Passed: 1, Failed: 1 }, "the finished run is in the store with its counts");
        Check.Equal("[AfterSuite] threw", history.Find("done")!.Detail!, "and what failed it outside its tests");
        Check.Equal(2, history.Results("done").Count, "and every result");
        Check.True(history.Find("crashed") is { Finished: false, Detail: RunWatcher.EndedWithoutFinishing, Passed: 1 }, "the one that crashed is there too, saying so");
        Check.True(Session(server, "done") is null && Session(server, "crashed") is null, "neither is put on the page as a run of this sitting");
        Check.Equal(2, changes, "and the pages are told history changed, once per run");
    }

    [Test("A record that is already in the store is not read again")]
    public async Task ARecordAlreadyStoredIsNotReadAgain()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        await using var done = FakeRun.Create("done", withPipe: false);
        done.Append(FakeRun.Result("a"));
        done.Finish(passed: 1);
        new RunWatcher(server.Store, server.Hub, server.Projects, () => [done.Root], None) { History = history }.Scan();

        // A second dashboard start: the record has grown since, which it cannot have for a run that
        // finished, so a difference shows a second read.
        done.Append(FakeRun.Result("b"));
        var changes = 0;
        new RunWatcher(server.Store, server.Hub, server.Projects, () => [done.Root], None) { History = history, HistoryChanged = (_, _) => changes++ }.Scan();

        Check.Equal(1, history.Results("done").Count, "what was imported is what is kept");
        Check.Equal(0, changes, "and nothing was announced");
    }

    [Test("A run that ends while the dashboard is open is shown and stored")]
    public async Task ARunThatEndsWhileOpenIsShownAndStored()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();

        // No pipe: a run that cannot be followed is left alone until its record says it is over.
        await using var run = FakeRun.Create("late", withPipe: false);
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None) { History = history };
        watcher.Scan();
        Check.False(history.Contains("late"), "a run still going is not history yet");

        run.Append(FakeRun.Result("a"));
        run.Rewrite(header => header with { Failure = "[AfterSuite] threw" });
        run.Finish(passed: 1);
        watcher.Scan();

        Check.Equal(SessionStatus.Finished, Session(server, "late")?.Status, "the page that was open sees it end");
        Check.True(history.Find("late") is { Finished: true, Detail: "[AfterSuite] threw" }, "and it is kept, with what failed it outside its tests");
    }

    [Test("A run followed live to its end gets, from its record, any result the connection missed")]
    public async Task AFollowedRunIsHealedFromItsRecord()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        await using var run = FakeRun.Create("live");
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None) { History = history };
        watcher.Scan();
        var connection = await run.AcceptAsync();
        connection.Post(new TestFinishedMessage { TestId = "a", DisplayName = "Test a", Outcome = PreceptOutcome.Passed });
        connection.Post(new RunFinishedMessage { EndTime = DateTimeOffset.UtcNow, Passed = 2 });
        await connection.CompleteAsync(TimeSpan.FromSeconds(5));
        await Eventually.Until(() => Session(server, "live")?.Status == SessionStatus.Finished, "the run was followed to its end");
        await Eventually.Until(() => !watcher.IsFollowing("live"), "and the conversation is over, so the next look reads its record");

        // "b" finished in the moment the dashboard was connecting: in the run's record, in no message.
        run.Append(FakeRun.Result("a"), FakeRun.Result("b"));
        run.Finish(passed: 2);
        watcher.Scan();

        Check.Equal("testFinished,runFinished,testFinished", Kinds(server, "live"), "the missing result reaches the pages, after what they already had");
        Check.Equal(2, history.Results("live").Count, "and the store holds the record's two, not the connection's one");
    }

    [Test("A record written by a newer Precept is listed, with no results")]
    public async Task ANewerRecordIsListedNotRead()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        await using var run = FakeRun.Create("future", withPipe: false);
        run.Append(FakeRun.Result("a"));
        run.Finish(passed: 1);
        run.Rewrite(header => header with { Format = RunRecord.FormatVersion + 1 });
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None) { History = history };

        watcher.Scan();

        Check.True(history.Find("future") is { Finished: false, Detail: StoredRuns.NewerPrecept }, "it is listed, and says what to do");
        Check.Equal(0, history.Results("future").Count, "its results may mean something else by the same words, so none are read");
    }

    [Test("With no store the newest runs are still shown from their records")]
    public async Task WithoutAStoreRecordsAreShown()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var done = FakeRun.Create("done", withPipe: false);
        done.Append(FakeRun.Result("a"));
        done.Finish(passed: 1);
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [done.Root], None);

        watcher.Scan();

        Check.Equal(SessionStatus.Finished, Session(server, "done")?.Status, "a dashboard that could not open its history still shows what the records hold");
    }

    [Test("An import says whose run it was, so that project's card can show it")]
    public async Task AnImportNamesItsProject()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        var projects = new List<string>();
        await using var done = FakeRun.Create("done", withPipe: false);
        var csproj = Path.Combine(Directory.CreateTempSubdirectory("precept-watch-project").FullName, "Acme.Tests.csproj");
        done.Rewrite(header => header with { ProjectPath = csproj });
        done.Finish(passed: 1);
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [done.Root], None) { History = history, HistoryChanged = (_, project) => projects.Add(project) };

        watcher.Scan();

        Check.Equal(csproj, projects.Single(), "a run that ended while the dashboard was closed is newer than what the card was started with");
    }

    [Test("A run stored as crashed is corrected when a later dashboard finds its record finished")]
    public async Task AStoredCrashIsCorrected()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        await using var run = FakeRun.Create("slow", withPipe: false);
        run.Append(FakeRun.Result("a"));
        new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None, isAlive: _ => false) { History = history }.Scan();
        Check.True(history.Find("slow") is { Finished: false }, "its process looked gone, so it was kept as a run that did not finish");

        // It was alive after all, in a place this dashboard could not see, and went on to its end.
        run.Append(FakeRun.Result("b"));
        run.Finish(passed: 2);
        new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None) { History = history }.Scan();

        Check.True(history.Find("slow") is { Finished: true, Passed: 2 }, "what was kept is replaced by how the run really ended");
        Check.Equal(2, history.Results("slow").Count, "with every result");
    }

    [Test("A record older than the retention is not imported")]
    public async Task ARecordPastRetentionIsNotImported()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        await using var run = FakeRun.Create("ancient", withPipe: false);
        run.Finish(passed: 1);
        run.Rewrite(header => header with { StartTime = DateTimeOffset.UtcNow.AddDays(-200), EndTime = DateTimeOffset.UtcNow.AddDays(-200) });

        new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None) { History = history }.Scan();

        Check.False(history.Contains("ancient"), "a run the next prune would drop is not brought back by every start");
        Check.True(Session(server, "ancient") is null, "and is not put on the page instead");
    }

    [Test("Old runs found after the first look go to history, not onto the page")]
    public async Task OldRunsFoundLaterAreNotPutOnThePage()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        await using var old = FakeRun.Create("old", withPipe: false);
        old.Append(FakeRun.Result("a"));
        old.Finish(passed: 1);
        var roots = new List<string>();
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [.. roots], None) { History = history };
        watcher.Scan();

        // A folder added later, or a project whose output folder MSBuild has only now named.
        watcher.Watch(old.Root);
        watcher.Scan();

        Check.True(history.Contains("old"), "the run is kept");
        Check.True(Session(server, "old") is null, "and a run of another sitting is not pushed at every open page, whenever it is found");
    }
}
