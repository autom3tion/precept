# The Switch Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A real run stops looking for the dashboard and listens instead; the dashboard finds it from its record; and everything that existed only so a run could dial in is removed.

**Architecture:** `DashboardFeed` keeps everything it does once connected and loses its connecting: where it polled an address file and dialled a socket, it now asks an `IRunListener` whether a client is waiting. The framework opens a `RunPipe` per run and writes its name into `run.json`. The dashboard's `RunWatcher`, built in plan 2, already follows such a run. A launch is matched to its run by process id, so `PRECEPT_DASHBOARD_LAUNCH` goes. Then the dial-in path is deleted: the `/runs` endpoint, the token, the locator, `Dashboard:Enabled` and "learned from a run".

**Tech Stack:** .NET 10, System.IO.Pipes, ASP.NET Core (existing), Blazor WebAssembly page (two text changes).

**Spec:** `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md`

**This is plan 3 of 4 for that spec.**

| Plan | Covers | State |
|---|---|---|
| 1. Run record | The record, the option renames, the macOS spike | Done |
| 2. Run pipe | Framing, the run's listener, the dashboard's channel, conversation and watcher | Done |
| 3. This one | The feed listens; the launcher matches by process id; the dial-in path is removed | Now |
| 4. History | The run store, the Runs tab, the full rewrite of `docs/site/dashboard.md` | After plan 3 |

**Before merging this plan's work:** the pipe has been probed on macOS only. The Windows and Linux cells in the spec's section 9 still say "not run". After this plan every local run opens a pipe, so those probes stop being a formality. The plan can be implemented without them; it should not be released without them.

## Global Constraints

- A run never looks for the dashboard: no file is polled, no socket dialled, nothing about the dashboard is read from the environment or from settings.
- A run opens a pipe on every local run request and none when `IsContinuousIntegration` is true, and none for `--list-tests` or a discovery request.
- A pipe that cannot be opened costs the run one warning. A run never waits for a dashboard: not at its start, and at its end only for a handshake already in flight, bounded by `DashboardFeed.HandshakeTimeout`.
- The run prints nothing when a dashboard connects. It prints one warning, once per run, if a dashboard refuses it for its protocol.
- A launch is matched to its run by the process id in the run's record. No environment variable is passed to a launched run.
- `ProjectSource.Run` stays in the enum. A project list saved by an earlier build may hold entries with that source, and removing the value would make that file unreadable. Nothing creates such an entry any more, and the page no longer labels it.
- `PRECEPT_DASHBOARD_FILE` and `~/.precept/dashboard.json` stay, for the dashboard's own use: a second start finds the first. A run no longer reads either.
- `DashboardProtocol.Version` stays 1: the dashboard has never been released, so no older peer exists to misread the change.
- No new setting. No new package.
- The framework's own tests use `Check` from `tests/Precept.Tests/Assert.cs`.
- Comments explain why. `TreatWarningsAsErrors` is on, and a partly documented method fails the build (CS1573).
- Run a subset with `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.Name"`.
- Do not bump `VersionPrefix`. Commit messages follow Conventional Commits.

## Review Focus

1. **The pipe cannot be opened** (the temp folder is not writable, the path is too long). Expected: one warning, the run goes on, its record names no pipe. Pinned in Task 1, the end-to-end step, and by `RunPipe.TryOpen` returning null.
2. **Nobody ever connects.** Expected: the run's start and end are not slowed. Pinned in Task 1, `TheEndDoesNotWaitForADashboardThatNeverComes`.
3. **A dashboard connects, is refused, or drops, again and again.** Expected: the run says so once and keeps listening; no hot loop. Pinned in Task 1, `ARefusingDashboardIsNamedOnce` and `ALostDashboardCanComeBack`.
4. **Something that is not the run answers on the pipe a record names.** Expected: the dashboard hangs up and shows nothing for it. Pinned in Task 2, `AnAnswerFromAnotherRunIsHungUpOn` and `APipeNameThatIsNotARunsIsNotConnectedTo`.
5. **A launched run finishes before the dashboard has looked.** Expected: the page still links the launch to its run and shows its results. Pinned in Task 3, `AFastLaunchedRunIsStillLinked`.

---

## File Structure

| File | Change |
|---|---|
| `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs` | Loses the locator, the connector and every launched-run wait; takes an `IRunListener`. |
| `src/Precept.TestPlatform/PreceptTestFramework.cs` | Opens the pipe, names it in the record, hands it to the feed. |
| `src/Precept.Dashboard/RunConversation.cs` | Checks the run id it expected; later loses the token. |
| `src/Precept.Dashboard/RunWatcher.cs` | Validates a pipe's name; tells the projects of a run it has seen; can be hurried. |
| `src/Precept.Dashboard/Projects/RunLauncher.cs`, `ProjectsHub.cs`, `IProcessRunner.cs`, `ProcessRunner.cs` | A launch knows its process id and is linked by it. |
| Deleted | `RunEndpoint.cs`, `DashboardLocator.cs`, `PreceptDashboardSettings.cs`, `DashboardLocatorTests.cs`, `DashboardSettingsTests.cs`; `WebSocketTransport` and `WebSocketRunChannel` inside their files. |
| `tests/Precept.Tests/DashboardFakes.cs` | `FakeListener` and `TestRun`. |
| `docs/site/dashboard.md`, `eng/dashboard-benchmark.sh`, `.claude/CLAUDE.md` | Say what is now true. |

---

### Task 1: The feed listens

This task changes the run side and every test that builds a feed, together: once the feed cannot dial, a test that expected it to has to meet it the new way.

**Files:**
- Modify: `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs`
- Modify: `src/Precept.TestPlatform/PreceptTestFramework.cs`
- Modify: `tests/Precept.Tests/DashboardFakes.cs` (add `FakeListener`, `TestRun`)
- Modify: `tests/Precept.Tests/DashboardFeedTests.cs`, `DashboardServerTests.cs`, `DashboardLiveViewServerTests.cs`, `DashboardProjectsServerTests.cs`, `DashboardArtifactTests.cs`, and any other file `grep -rln "new DashboardFeed(\|DashboardLocator" tests` names

**Interfaces:**
- Consumes: `IRunListener` (`Task Waiting`, `IDashboardTransport? TryTake()`), `RunPipe.TryOpen(out string? error)`, `RunPipe.Name` (plan 2); `RunRecordWriter.HeaderFor`, `RunRecordHeader.Pipe` (plan 1); `FakeRun` (plan 2); `DashboardServer.Runs` with `Watch(string)` and `Scan()` (plan 2).
- Produces:
  - `internal DashboardFeed(HelloMessage hello, IRunListener listener, PreceptReportDiagnostic diagnostic, LiveViewRegistry? registry = null)`
  - `public static DashboardFeed? Create(PreceptSettings settings, string runId, string assemblyName, int testCount, PreceptReportDiagnostic diagnostic, LiveViewRegistry? registry, IRunListener? listener)`
  - `public void Start()` (the only way to start; `StartAsync` is gone)
  - Test helpers `FakeListener` and `TestRun`, used by Tasks 2 to 4

- [ ] **Step 1: Add the two test helpers**

In `tests/Precept.Tests/DashboardFakes.cs`, add at the end of the file:

```csharp
/// <summary>A listener a test feeds by hand: whatever is offered is what the feed finds waiting.</summary>
internal sealed class FakeListener : IRunListener
{
    private readonly Lock _gate = new();
    private readonly Queue<IDashboardTransport> _offered = new();
    private TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>How many clients the feed has taken.</summary>
    public int Taken { get; private set; }

    public bool Disposed { get; private set; }

    public Task Waiting
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Task;
            }
        }
    }

    public void Offer(IDashboardTransport transport)
    {
        lock (_gate)
        {
            _offered.Enqueue(transport);
            _waiting.TrySetResult();
        }
    }

    public IDashboardTransport? TryTake()
    {
        lock (_gate)
        {
            if (!_offered.TryDequeue(out var transport))
            {
                return null;
            }

            Taken++;
            if (_offered.Count == 0)
            {
                _waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            return transport;
        }
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// A run as a real one now is: a record in a runs folder, a pipe, and a feed behind it. The
/// dashboard under test is pointed at the folder and finds the run the way it finds any run.
/// </summary>
internal sealed class TestRun
{
    private readonly FakeRun _record;

    private TestRun(FakeRun record, DashboardFeed feed)
    {
        _record = record;
        Feed = feed;
    }

    public DashboardFeed Feed { get; }

    public string RunId => _record.Header.RunId;

    /// <param name="server">The dashboard that should find this run.</param>
    /// <param name="runId">The run's id, or a new one.</param>
    /// <param name="protocol">The protocol the run says it speaks.</param>
    /// <param name="projectPath">The project the run says it was built from.</param>
    /// <param name="registry">The run's live view sources, or none.</param>
    /// <param name="lines">Collects what the run would print.</param>
    /// <param name="connect">False to leave the meeting to the test, for a run that will be refused or that starts its own loop.</param>
    public static async Task<TestRun> StartAsync(
        DashboardServer server,
        string? runId = null,
        int protocol = DashboardProtocol.Version,
        string projectPath = "",
        LiveViewRegistry? registry = null,
        List<string>? lines = null,
        bool connect = true)
    {
        var record = FakeRun.Create(runId ?? Guid.NewGuid().ToString("N"));
        record.Rewrite(header => header with { ProjectPath = projectPath });

        var hello = new HelloMessage
        {
            RunId = record.Header.RunId,
            Assembly = "Acme.Tests",
            Protocol = protocol,
            Pid = record.Header.Pid,
            ProjectPath = projectPath,
        };

        var feed = new DashboardFeed(
            hello,
            record.Pipe!,
            (line, _, _) =>
            {
                if (lines is not null)
                {
                    lock (lines)
                    {
                        lines.Add(line);
                    }
                }

                return Task.CompletedTask;
            },
            registry);

        var run = new TestRun(record, feed);
        server.Runs.Watch(record.Root);
        server.Runs.Scan();
        if (connect)
        {
            await run.TickUntilAsync(() => feed.IsConnected, "the dashboard found the run and was welcomed by it");
        }

        return run;
    }

    /// <summary>Drives the feed's loop by hand until <paramref name="done"/>, as a test without the clock does.</summary>
    public async Task TickUntilAsync(Func<bool> done, string because)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline)
        {
            await Feed.TickAsync();
            await Task.Delay(10);
        }

        Check.True(done(), because);
    }

    /// <summary>Ends the run as a real one does: the feed says so, then the record does.</summary>
    public async Task CompleteAsync()
    {
        await Feed.CompleteAsync();
        _record.Finish();
    }
}
```

- [ ] **Step 2: Rewrite the feed tests' harness and the tests about connecting**

In `tests/Precept.Tests/DashboardFeedTests.cs`:

Replace the whole `private sealed class Harness { ... }` (from its declaration to its closing brace, including `Launched`, `Path`, `Announce`, `ConnectAsync` and `Welcoming`) with:

```csharp
    private sealed class Harness
    {
        public Harness(params FakeTransport[] transports)
            : this(null, transports)
        {
        }

        public Harness(LiveViewRegistry? registry, params FakeTransport[] transports)
        {
            Transports = new Queue<FakeTransport>(transports.Length == 0 ? [Welcoming()] : transports);
            Feed = new DashboardFeed(
                new HelloMessage { RunId = "run", Protocol = DashboardProtocol.Version },
                Listener,
                (line, _, _) =>
                {
                    lock (Lines)
                    {
                        Lines.Add(line);
                    }

                    return Task.CompletedTask;
                },
                registry);
        }

        public FakeListener Listener { get; } = new();

        public Queue<FakeTransport> Transports { get; }

        public FakeTransport Current { get; private set; } = null!;

        public DashboardFeed Feed { get; }

        /// <summary>How many dashboards the feed has taken from its listener.</summary>
        public int Connects => Listener.Taken;

        public List<string> Lines { get; } = [];

        /// <summary>A dashboard connects: the next transport is what the feed finds waiting.</summary>
        public void Offer()
        {
            Current = Transports.Dequeue();
            Listener.Offer(Current);
        }

        public async Task ConnectAsync()
        {
            Offer();
            await Feed.TickAsync();
            Check.True(Feed.IsConnected, "the feed welcomed the dashboard that connected");
        }

        public static FakeTransport Welcoming()
        {
            var transport = new FakeTransport();
            transport.Reply(new WelcomeMessage { Protocol = DashboardProtocol.Version });
            return transport;
        }
    }
```

Replace the test `GatedOnSettings` with:

```csharp
    [Test("A run on a build agent, or with no pipe to be reached on, has no feed")]
    public void GatedOnTheAgentAndThePipe()
    {
        static DashboardFeed? Create(PreceptSettings settings, IRunListener? listener) =>
            DashboardFeed.Create(settings, "run-abc", "Acme.Tests", 1, (_, _, _) => Task.CompletedTask, registry: null, listener);

        Check.True(Create(new PreceptSettings { IsContinuousIntegration = true }, new FakeListener()) is null, "a build agent is followed by nobody");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = false }, null) is null, "and a run whose pipe could not be opened has nothing to serve");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = false }, new FakeListener()) is not null, "a local run with a pipe does");
    }
```

Replace the test `JoinsWithTheToken` with:

```csharp
    [Test("A dashboard that connects is told what the run is, and the run prints nothing about it")]
    public async Task GreetsWhoeverConnects()
    {
        var harness = new Harness();

        await harness.ConnectAsync();

        Check.True(harness.Current.Sent[0] is HelloMessage { RunId: "run" }, "the hello goes first");
        Check.Equal(0, harness.Lines.Count, "being followed is not news to whoever reads the run's console");
        await harness.Feed.CompleteAsync();
    }
```

Replace the test `RefusalIsFinal` with:

```csharp
    [Test("A dashboard that refuses the run is named once, and the run keeps listening")]
    public async Task ARefusingDashboardIsNamedOnce()
    {
        static FakeTransport Refusing()
        {
            var transport = new FakeTransport();
            transport.Reply(new RejectedMessage { Reason = "protocol", Protocol = 7 });
            return transport;
        }

        var harness = new Harness(Refusing(), Refusing(), Harness.Welcoming());

        harness.Offer();
        await harness.Feed.TickAsync();
        harness.Offer();
        await harness.Feed.TickAsync();

        Check.False(harness.Feed.IsConnected, "a refused run streams nothing");
        Check.Equal(1, harness.Lines.Count(l => l.Contains("protocol 7", StringComparison.Ordinal)), "the console says which versions disagree, once, however often it is refused");

        await harness.ConnectAsync();
        await harness.Feed.CompleteAsync();
    }
```

Replace the test `FailedHandshakeIsRetried` with:

```csharp
    [Test("A client that connects and says nothing costs one handshake, and the next one is served")]
    public async Task ASilentClientIsNotTheEnd()
    {
        var closing = new FakeTransport();
        closing.Reply(null);
        var harness = new Harness(closing, Harness.Welcoming());

        harness.Offer();
        await harness.Feed.TickAsync();
        Check.False(harness.Feed.IsConnected, "the first client never answered the hello");
        Check.True(closing.Disposed, "and its end of the pipe was closed");

        await harness.ConnectAsync();
        Check.Equal(2, harness.Connects, "the run was still listening");
        await harness.Feed.CompleteAsync();
    }
```

Delete the test `FailedHandshakesStopAfterThree`: a run no longer chooses whom to try, so there is nothing to count.

Replace the test `ReconnectsAfterALoss` with:

```csharp
    [Test("A dashboard that was lost can come back")]
    public async Task ALostDashboardCanComeBack()
    {
        var harness = new Harness(Harness.Welcoming(), Harness.Welcoming());
        var context = Context("a");
        harness.Feed.AttemptStarted(context);
        await harness.ConnectAsync();

        harness.Current.FailSends = true;
        context.Log("into the void");

        // The first tick sends the line and the send fails. A later tick notices the closed connection.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (harness.Feed.IsConnected && DateTime.UtcNow < deadline)
        {
            await harness.Feed.TickAsync();
            await Task.Delay(10);
        }

        Check.False(harness.Feed.IsConnected, "the loss was noticed");

        await harness.ConnectAsync();
        Check.Equal(2, harness.Connects, "and a dashboard that connects again is served again");
        await harness.Feed.CompleteAsync();
    }
```

In the test `AttachRacingTheConnect` (titled "An attach racing the connect is never lost"), replace `harness.Announce();` with `harness.Offer();`.

Delete every test from the one titled "A launched run that ends before it connects still reaches the dashboard with every row and its summary" to the end of the file, and the `HarnessWithConnector` class after them. Those are thirteen tests about when a run waits to connect; a run no longer connects. Leave the test class's own closing brace, and add before it:

```csharp
    [Test("The end of a run does not wait for a dashboard that never comes")]
    public async Task TheEndDoesNotWaitForADashboardThatNeverComes()
    {
        var harness = new Harness();
        harness.Feed.Start();
        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), maxAttempts: 1);

        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.CompleteAsync();

        Check.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"the end took {stopwatch.ElapsedMilliseconds} ms");
        Check.Equal(0, harness.Connects, "nobody connected, and nobody was waited for");
    }

    [Test("A dashboard that connects mid-run is served by the feed's own loop, with nobody ticking it")]
    public async Task TheLoopServesWhoeverConnects()
    {
        var harness = new Harness();
        harness.Feed.Start();
        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);

        harness.Offer();

        await Eventually.Until(() => harness.Feed.IsConnected, "the loop woke for the client, not for a timer");
        await Eventually.Until(() => harness.Current.Sent.OfType<SnapshotMessage>().Any(), "and sent what had happened so far");
        await harness.Feed.CompleteAsync();
    }

    [Test("The run's end closes what it was listening on")]
    public async Task TheEndClosesTheListener()
    {
        var harness = new Harness();
        harness.Feed.Start();

        await harness.Feed.CompleteAsync();

        Check.True(harness.Listener.Disposed, "a run that is over is not reachable, and leaves nothing behind for a tool to try");
    }
```

Remove any `using` the file no longer needs if the build says so.

- [ ] **Step 3: Run the build to see it fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL. `DashboardFeed` has no constructor taking an `IRunListener`, and `Create` takes no listener.

- [ ] **Step 4: Make the feed listen**

In `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs`:

Delete the line `internal delegate Task<IDashboardTransport> DashboardConnector(DashboardAddress address, CancellationToken cancellationToken);`.

Replace the class's summary comment's first paragraph (the three lines beginning "Streams one run to a local dashboard, if one is running.") with:

```csharp
/// <summary>
/// Streams one run to whatever tool connects to it. The framework and the executor call it on test
/// threads; every such call is a dictionary update and a non-blocking write. One background loop
/// does the rest: taking a client that has connected, and sending new log lines twice a second.
/// The run never looks for anyone: it holds a listener, and a run nobody connects to pays for an
/// idle pipe and nothing else.
/// </summary>
```

Delete the constants `PollInterval`, `LaunchedConnectTimeout` (with its comment) and `MaxFailedConnects` (with its comment). Keep `LogInterval`, `HandshakeTimeout`, `ShutdownGrace` and the size limits.

Replace the fields `_locator` and `_connect` with one field, and the fields `_refused` and `_failedConnects` with two:

```csharp
    private readonly IRunListener _listener;
```

```csharp
    // Set when the loop itself failed: nothing a tool does may reach a test, so it stops serving.
    private bool _gaveUp;
    private bool _refusalReported;
```

Replace the comment above `_connectAbort` with:

```csharp
    // Separate from _stop so that a run's end can stop the loop's clock without abandoning a
    // handshake already in flight: the tool on the other end may already hold this run's hello, and
    // abandoning it there shows a run that then never says another word.
```

Replace the constructor, `Create`, `Start` and `StartAsync` with:

```csharp
    internal DashboardFeed(
        HelloMessage hello,
        IRunListener listener,
        PreceptReportDiagnostic diagnostic,
        LiveViewRegistry? registry = null)
    {
        _hello = hello;
        _listener = listener;
        _diagnostic = diagnostic;
        _registry = registry;
    }

    /// <summary>A feed for this run, or <see langword="null"/> on a build agent or with nothing to be reached on.</summary>
    /// <param name="settings">The run's settings: whether this is a build agent.</param>
    /// <param name="runId">The run's one id, the same the run record is written under.</param>
    /// <param name="assemblyName">The test assembly, as the page names the run.</param>
    /// <param name="testCount">How many tests the run selected.</param>
    /// <param name="diagnostic">Where the feed's own lines go.</param>
    /// <param name="registry">The live view sources, or none.</param>
    /// <param name="listener">What a tool connects to, or null when the run could open none. The feed owns it from here.</param>
    public static DashboardFeed? Create(
        PreceptSettings settings,
        string runId,
        string assemblyName,
        int testCount,
        PreceptReportDiagnostic diagnostic,
        LiveViewRegistry? registry,
        IRunListener? listener)
    {
        if (settings.IsContinuousIntegration || listener is null)
        {
            return null;
        }

        var hello = new HelloMessage
        {
            Protocol = DashboardProtocol.Version,
            PreceptVersion = typeof(DashboardFeed).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "",
            RunId = runId,
            Assembly = assemblyName,
            Environment = settings.Environment,
            Pid = System.Environment.ProcessId,
            TestCount = testCount,
            MaxParallelism = settings.MaxParallelism > 0 ? settings.MaxParallelism : System.Environment.ProcessorCount,
            StartTime = DateTimeOffset.UtcNow,
            ProjectPath = RunOrigin.ProjectPath(),
        };

        return new DashboardFeed(hello, listener, diagnostic, registry);
    }

    public bool IsConnected => Volatile.Read(ref _connection) is not null;

    /// <summary>The connection this feed currently considers live, for tests that need the actual instance.</summary>
    internal DashboardConnection? Connection => Volatile.Read(ref _connection);

    /// <summary>Starts serving whoever connects, in the background. Never waits for anyone.</summary>
    public void Start() => _loop = Task.Run(LoopAsync);
```

(The two properties `IsConnected` and `Connection` are already there; keep one copy of each.)

Replace `CompleteAsync`, `CompleteCoreAsync` and `ReachLaunchingDashboardAsync` with:

```csharp
    public async Task CompleteAsync()
    {
        try
        {
            await CompleteCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                // Whether or not anyone ever connected: a run that is over answers nobody.
                await _listener.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Closing a pipe the system already took is not a reason to fail a run's end.
            }

            // Nothing reads either token once the loop has ended and the end has been sent.
            _connectAbort.Dispose();
            _stop.Dispose();
        }
    }

    private async Task CompleteCoreAsync()
    {
        // A handshake already in flight is let finish rather than abandoned. Its own limit bounds the
        // wait, and a run nobody is connecting to does not wait at all: the loop is then only waiting
        // on the listener, and stops at once.
        _connectAbort.CancelAfter(HandshakeTimeout);

        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        // A test thread can break the feed after the loop's last tick. The loop is gone, so the break
        // is handled here: the connection is ended with its one line, and no summary follows it.
        if (_broken && !_brokenHandled)
        {
            _brokenHandled = true;
            await EndConnectionAsync(_brokenReason ?? "unknown error").ConfigureAwait(false);
            return;
        }

        DashboardConnection? connection;
        lock (_gate)
        {
            connection = _connection;
            _connection = null;
        }

        _registry?.Connect(null);

        if (connection is null)
        {
            return;
        }

        FlushLogs(connection);
        connection.Post(new RunFinishedMessage
        {
            EndTime = DateTimeOffset.UtcNow,
            Passed = _passed,
            Failed = _failed,
            Skipped = _skipped,
            Inconclusive = _inconclusive,
        });

        await connection.CompleteAsync(ShutdownGrace).ConfigureAwait(false);
    }
```

Replace `TickAsync` (both overloads) with:

```csharp
    /// <summary>
    /// One pass of the loop: notice a broken feed or a lost connection, take a client that has
    /// connected, or send new log lines. Internal so the tests can drive it without waiting on the clock.
    /// </summary>
    internal Task TickAsync() => TickAsync(_connectAbort.Token);

    private async Task TickAsync(CancellationToken connectToken)
    {
        if (_broken)
        {
            if (!_brokenHandled)
            {
                _brokenHandled = true;
                await EndConnectionAsync(_brokenReason ?? "unknown error").ConfigureAwait(false);
            }

            return;
        }

        try
        {
            var connection = Volatile.Read(ref _connection);

            if (connection is { Closed.IsCompleted: true })
            {
                lock (_gate)
                {
                    _connection = null;
                }

                _registry?.Connect(null);
                await connection.DisposeAsync().ConfigureAwait(false);
                connection = null;
            }

            if (connection is not null)
            {
                FlushLogs(connection);
                return;
            }

            if (!_gaveUp && _listener.TryTake() is { } transport)
            {
                await ConnectAsync(transport, connectToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Nothing a tool does may reach a test. Say so once, close whatever is open, and stop serving.
            _gaveUp = true;
            await EndConnectionAsync(ex.Message).ConfigureAwait(false);
        }
    }
```

In `EndConnectionAsync`, delete the line `_locator.Forget();` and the braces around the `DisposeAsync` call become:

```csharp
        if (connection is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
        }
```

Replace `LoopAsync` with:

```csharp
    private async Task LoopAsync()
    {
        // A feed that broke or gave up serves nobody; waiting on the listener then would spin, since a
        // client it will not take stays waiting.
        while (!_stop.IsCancellationRequested && !_gaveUp && !(_broken && _brokenHandled))
        {
            await TickAsync().ConfigureAwait(false);

            try
            {
                if (IsConnected)
                {
                    await Task.Delay(LogInterval, _stop.Token).ConfigureAwait(false);
                }
                else
                {
                    // No timer: with nobody connected there is nothing to do until somebody is.
                    await _listener.Waiting.WaitAsync(_stop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
```

Replace `ConnectAsync`, `ConnectFailed` and `Refusal` with:

```csharp
    private async Task ConnectAsync(IDashboardTransport transport, CancellationToken cancellationToken)
    {
        var handshake = await DashboardConnection
            .OpenAsync(transport, _hello, HandshakeTimeout, cancellationToken)
            .ConfigureAwait(false);

        if (handshake.Rejection is { } rejection)
        {
            // Not final, as it was when the run chose whom to dial: another tool, or this one
            // updated, may connect later. Said once, because a tool that keeps trying would say it for ever.
            if (!_refusalReported)
            {
                _refusalReported = true;
                await _diagnostic(Refusal(rejection), PreceptReportSeverity.Warning, CancellationToken.None).ConfigureAwait(false);
            }

            return;
        }

        // A client that connected and never answered. OpenAsync has closed its end; the run listens on.
        if (handshake.Connection is not { } connection)
        {
            return;
        }

        // Under the gate so no test event lands between the snapshot and the connection going live: the
        // page must never see a test finish before it has seen it start. The registry is connected first,
        // inside the same gate: an Attach that runs concurrently either saw no sink yet — and is in the
        // snapshot built below — or saw this one and posts through the gate, after the snapshot.
        lock (_gate)
        {
            _connection = connection;
            _registry?.Connect(new LiveViewSink(this, connection));
            foreach (var chunk in BuildSnapshot())
            {
                connection.Post(chunk);
            }
        }

        // Only now: the dashboard sends the current watches right after welcome, and the registry must be
        // connected to act on them.
        connection.StartReceiving(message => HandleFromDashboard(connection, message));
    }

    private string Refusal(RejectedMessage rejection)
    {
        if (rejection.Reason != "protocol")
        {
            return $"[Precept] A dashboard tried to follow this run and refused it ({rejection.Reason}). The run carries on without it.";
        }

        var fix = rejection.Protocol < _hello.Protocol
            ? "Update the tool: dotnet tool update --global Precept.Dashboard."
            : "Update this project's Precept packages.";

        return $"[Precept] A dashboard tried to follow this run but speaks protocol {rejection.Protocol} and this run speaks {_hello.Protocol}. " +
               $"{fix} The run carries on without it.";
    }
```

- [ ] **Step 5: The framework opens the pipe and names it in the record**

In `src/Precept.TestPlatform/PreceptTestFramework.cs`, in `RunAsync`, replace the three lines that make the run id, start the record and start the dashboard with:

```csharp
        // One id for the run, wherever it is written down: the record on disk and the live feed
        // describe the same run, and whatever reads both matches them by it.
        var runId = Guid.NewGuid().ToString("N");

        // The pipe before the record, because the record is where a tool learns the pipe's name.
        var pipe = await OpenPipeAsync().ConfigureAwait(false);
        _record = await StartRecordAsync(runId, selected.Length, pipe?.Name).ConfigureAwait(false);
        _dashboard = await StartDashboardAsync(runId, selected.Length, pipe).ConfigureAwait(false);
```

Replace `StartRecordAsync`'s signature and the line that builds the header:

```csharp
    private async Task<RunRecordWriter?> StartRecordAsync(string runId, int testCount, string? pipeName)
```

```csharp
            var header = RunRecordWriter.HeaderFor(_settings, runId, _testAssembly.GetName().Name ?? "tests", testCount, DateTimeOffset.UtcNow) with { Pipe = pipeName };
```

Replace `StartDashboardAsync` (its summary comment included) with:

```csharp
    /// <summary>
    /// Opens what a tool on this machine connects to in order to follow the run. None on a build
    /// agent, and none when the system refuses: a run that cannot be followed is still a run.
    /// </summary>
    private async Task<RunPipe?> OpenPipeAsync()
    {
        if (_settings.IsContinuousIntegration)
        {
            return null;
        }

        var pipe = RunPipe.TryOpen(out var error);
        if (pipe is null)
        {
            await ReportAsync($"[Precept] This run cannot be followed live: {error}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }

        return pipe;
    }

    /// <summary>
    /// Starts serving whoever connects to the run's pipe, for a run and never for a discovery
    /// request. Nothing here waits for anyone: the run does not know, and does not ask, whether a
    /// dashboard exists.
    /// </summary>
    private async Task<DashboardFeed?> StartDashboardAsync(string runId, int testCount, RunPipe? pipe)
    {
        try
        {
            var feed = DashboardFeed.Create(
                _settings,
                runId,
                _testAssembly.GetName().Name ?? "tests",
                testCount,
                ReportAsync,
                _services.GetService<LiveViewRegistry>(),
                pipe);

            feed?.Start();
            return feed;
        }
        catch (Exception ex)
        {
            // The one feed entry point outside the feed's own guards. An exception here would leave
            // ExecuteRequestAsync, which the platform treats as a crash, for a run nobody was following.
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            await ReportAsync($"[Precept] The run's live feed could not start: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
            return null;
        }
    }
```

- [ ] **Step 6: Move every other test that built a dialling feed onto `TestRun`**

Run: `grep -rln "new DashboardFeed(\|DashboardLocator\|WebSocketTransport" tests/Precept.Tests`
For every file it names except `DashboardFeedTests.cs` (done), `DashboardLocatorTests.cs` (deleted in Task 4) and `DashboardFakes.cs`:

The rule. A private `Feed(...)` helper that built a `DashboardFeed` with a `DashboardLocator` is deleted. Where a test did this:

```csharp
        var feed = Feed(file, lines);
        await feed.TickAsync();
```

it now does this, and `file` stays only if the test still needs it to start the server:

```csharp
        var run = await TestRun.StartAsync(server, lines: lines);
        var feed = run.Feed;
```

Where a test called `feed.Start()` and then waited for `feed.IsConnected`, it passes `connect: false`, then calls `run.Feed.Start()` and waits as before. Every `await feed.CompleteAsync()` on such a feed becomes `await run.CompleteAsync()`, so the record ends when the feed does. Pass `runId:`, `registry:` and `projectPath:` where the old helper set the hello's `RunId`, took a registry, or set `ProjectPath`.

The exceptions, by test:

- `DashboardServerTests.WrongTokenIsRefused`: delete. A run presents no token; a pipe only its owner can open is what keeps others out.
- `DashboardServerTests.NewerProtocolIsShown`: replace its body with:

```csharp
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        var lines = new List<string>();
        var run = await TestRun.StartAsync(server, protocol: DashboardProtocol.Version + 1, lines: lines, connect: false);

        await run.TickUntilAsync(
            () => { lock (lines) { return lines.Any(l => l.Contains("dotnet tool update", StringComparison.Ordinal)); } },
            "the run's console says which side to update");

        var view = Views(server).Single();
        Check.Equal(SessionStatus.Rejected, view.Status, "the run is shown as refused");
        Check.Contains("dotnet tool update", view.Detail ?? "", "the page says to update the tool");
        Check.False(run.Feed.IsConnected, "and nothing is streamed");
```

- `DashboardServerTests.RunStreamsToAnOpenPage`: the check that the run printed one line containing "Streaming" becomes a check that it printed nothing:

```csharp
        lock (lines)
        {
            Check.Equal(0, lines.Count, "a run that is followed says nothing about it");
        }
```

- `DashboardServerTests.ForeignRunOriginIsRefused` (titled "A browser page cannot pretend to be a run") and `ReconnectKeepsTheSessionRunning`, with its `JoinAsync` helper: leave them. They dial `/runs` by hand, which still exists until Task 4.
- `DashboardProjectsServerTests.RunIsLearned`: leave it for now; `/runs` is gone from it once it uses `TestRun`, but a hello still teaches the catalog until Task 4. Move it onto `TestRun` with `projectPath: csproj` like `ReplayEndsWithReplayed`.
- `DashboardLiveViewServerTests`, the test titled "A run that reconnects is sent what the pages are still watching": its second feed for the same run id becomes a second `TestRun.StartAsync(server, runId: "run-1", registry: second, connect: false)` started only after the first run's `CompleteAsync` has returned.
- `DashboardArtifactTests.RunAsync`: becomes

```csharp
    private static async Task<string> RunAsync(DashboardServer server, params string[] artifacts)
    {
        var run = await TestRun.StartAsync(server);
        run.Feed.TestFinished(
            Report("a", PreceptOutcome.Failed) with { Artifacts = [.. artifacts.Select(p => new PreceptArtifact(p, "Screenshot"))] },
            1);
        await run.CompleteAsync();

        await Eventually.Until(
            () =>
            {
                lock (server.Store.Gate)
                {
                    return server.Store.Sessions.Any(s => s.Id == run.RunId && s.Status == SessionStatus.Finished);
                }
            },
            "the run finished");
        return run.RunId;
    }
```

and its callers drop the address file argument.

- [ ] **Step 7: Build and run everything that touches a feed**

Run: `dotnet build Precept.slnx`
Expected: Build succeeded, 0 warnings.

Run: `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.DashboardFeedTests"`
Expected: PASS. 36 tests before this task; 14 are deleted and 3 added, so 25.

Run: `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.DashboardServerTests or class:*.DashboardLiveViewServerTests or class:*.DashboardProjectsServerTests or class:*.DashboardUxServerTests or class:*.DashboardArtifactTests"`
Expected: PASS, one fewer than before (`WrongTokenIsRefused`).

- [ ] **Step 8: Check a real run end to end**

```bash
rm -rf tests/Precept.Tests/bin/Debug/net10.0/PreceptRuns
tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunRecordTests"
cat tests/Precept.Tests/bin/Debug/net10.0/PreceptRuns/*/run.json
ls "$TMPDIR" | grep -c "CoreFxPipe_precept-" || true
```

Expected: `run.json` has `"pipe":"precept-` followed by 16 hexadecimal characters and `"state":"finished"`. The run printed nothing about a dashboard. The socket count is the same before and after the run: a run that ends cleanly leaves no socket file.

```bash
PRECEPT_ISCONTINUOUSINTEGRATION=true tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunRecordTests"
ls -t tests/Precept.Tests/bin/Debug/net10.0/PreceptRuns | head -1 | xargs -I{} cat tests/Precept.Tests/bin/Debug/net10.0/PreceptRuns/{}/run.json
```

Expected: the newest `run.json` has no `"pipe"` at all. A build agent opens none.

```bash
tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --list-tests > /dev/null
```

Expected: no new folder under `PreceptRuns`, and no new socket file.

- [ ] **Step 9: Run the whole suite and commit**

Run: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`
Expected: PASS, no failures.

```bash
git add src/Precept.TestPlatform tests/Precept.Tests
git commit -m "feat: a run listens for the dashboard instead of looking for it"
```

---

### Task 2: The dashboard checks what answered

**Files:**
- Modify: `src/Precept.Dashboard/RunConversation.cs` (`ServeAsync`)
- Modify: `src/Precept.Dashboard/RunWatcher.cs` (`Handle`, `FollowAsync`)
- Test: `tests/Precept.Tests/RunWatcherTests.cs`, `tests/Precept.Tests/RunConversationTests.cs`

**Interfaces:**
- Consumes: `RunConversation.ServeAsync`, `RunWatcher`, `FakeRun` (plan 2).
- Produces:
  - `RunConversation.ServeAsync(..., Func<IReadOnlyList<TestFinishedMessage>>? catchUp = null, string? expectedRunId = null)`
  - `RunWatcher.IsPipeName(string name)` (`internal static`)

- [ ] **Step 1: Write the failing tests**

In `tests/Precept.Tests/RunWatcherTests.cs`, add inside the class:

```csharp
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
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `'RunWatcher' does not contain a definition for 'IsPipeName'`.

- [ ] **Step 3: Check the run id in the conversation**

In `src/Precept.Dashboard/RunConversation.cs`:

Add a parameter to `ServeAsync` after `catchUp`, and its documentation after the `catchUp` param tag:

```csharp
        Func<IReadOnlyList<TestFinishedMessage>>? catchUp = null,
        string? expectedRunId = null)
```

```csharp
    /// <param name="expectedRunId">
    /// The run a record said would answer, or null when anyone may. A record is a file: it can name a
    /// pipe that some other run holds, and what was read from that record must not be shown as theirs.
    /// </param>
```

Directly after the token check (the `if (token is not null && ...)` block), add:

```csharp
        if (expectedRunId is not null && !string.Equals(hello.RunId, expectedRunId, StringComparison.Ordinal))
        {
            await RejectAsync(channel, new RejectedMessage { Reason = "run", Protocol = DashboardProtocol.Version }, lifetime.Token).ConfigureAwait(false);
            return;
        }
```

- [ ] **Step 4: Validate the name and pass the expected id**

In `src/Precept.Dashboard/RunWatcher.cs`:

Add after `RootsOf`:

```csharp
    /// <summary>
    /// Whether <paramref name="name"/> is what a run names its pipe. On Unix a pipe "name" that is a
    /// rooted path is used as the path of a socket, so an unchecked one would have the dashboard
    /// connect to whatever a record cared to point at.
    /// </summary>
    internal static bool IsPipeName(string name) =>
        name.Length == 24
        && name.StartsWith("precept-", StringComparison.Ordinal)
        && name.AsSpan(8).IndexOfAnyExcept("0123456789abcdef") < 0;
```

In `Handle`, replace:

```csharp
        if (header.Pipe is not { Length: > 0 } pipe)
        {
            return;
        }
```

with:

```csharp
        if (header.Pipe is not { Length: > 0 } pipe || !IsPipeName(pipe))
        {
            return;
        }
```

In `FollowAsync`, add the expected run id as the last argument of the `RunConversation.ServeAsync` call:

```csharp
                    () => [.. RunRecord.ReadResults(folder).Select(result => RecordSessions.Finished(result, header))],
                    expectedRunId: header.RunId).ConfigureAwait(false);
```

- [ ] **Step 5: Run the tests**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj && tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunWatcherTests or class:*.RunConversationTests"`
Expected: PASS. The watcher tests that name a pipe by hand (`precept-0000000000000001` and so on) already use valid names.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.Dashboard/RunConversation.cs src/Precept.Dashboard/RunWatcher.cs tests/Precept.Tests/RunWatcherTests.cs
git commit -m "feat: the dashboard checks that the run it reached is the run its record names"
```

---

### Task 3: A launch is linked to its run by process id

**Files:**
- Modify: `src/Precept.Dashboard/Projects/IProcessRunner.cs`, `ProcessRunner.cs`
- Modify: `src/Precept.Dashboard/Projects/RunLauncher.cs`
- Modify: `src/Precept.Dashboard/Projects/ProjectsHub.cs`
- Modify: `src/Precept.Dashboard/RunWatcher.cs`, `src/Precept.Dashboard/DashboardServer.cs`
- Modify: `tests/Precept.Tests/RunLauncherTests.cs`, `TestListerTests.cs`, `DashboardUxServerTests.cs` (fake processes get an `Id`)
- Test: `tests/Precept.Tests/RunLauncherTests.cs`, `tests/Precept.Tests/RunWatcherTests.cs`

**Interfaces:**
- Consumes: `RunWatcher.Watch(string)`, `RunRecord.FolderName`.
- Produces:
  - `IRunningProcess.Id` (`int`)
  - `RunLauncher(IProcessRunner runner, Func<string, ProjectView?> findProject, Func<string, TestListing?> listingFor, Action<LaunchView> changed, Action<string, IReadOnlyList<string>, bool> output, Action<string> runStarting)`: no address file; `runStarting` is given the run folder (`<output>/PreceptRuns`) just before the app starts
  - `RunLauncher.OnRunSeen(int pid, string runId, DateTimeOffset startedAt)`, replacing `OnRunConnected`
  - `ProjectsHub.OnRunSeen(int pid, string runId, DateTimeOffset startedAt)` and `ProjectsHub.RunStarting` (`Action<string>?`, set by the server)
  - `RunWatcher.Hurry()`, and `RunWatcher.HurryInterval`, `HurryFor`

- [ ] **Step 1: Write the failing tests**

In `tests/Precept.Tests/RunLauncherTests.cs`:

Give the fake process an id. In `HeldRunner`, change `Start` so each process gets the next id, and add the property to `Held`:

```csharp
        private int _nextId = 1000;
```

```csharp
            var process = new Held(spec.Arguments.FirstOrDefault() == "build", Interlocked.Increment(ref _nextId));
```

```csharp
        public sealed class Held(bool isBuild, int id) : IRunningProcess
        {
            private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public int Id { get; } = id;
```

Change the `Launcher` helper to the new constructor, collecting the run folders announced:

```csharp
    private static (RunLauncher Launcher, HeldRunner Runner, List<LaunchView> Changes) Launcher(ProjectView? project = null, TestListing? listing = null, List<string>? folders = null)
    {
        var runner = new HeldRunner();
        var changes = new List<LaunchView>();
        var launcher = new RunLauncher(runner,
            id => id == "p1" ? project ?? Ready : null, id => id == "p1" ? listing ?? Listing : null,
            v => { lock (changes) { changes.Add(v); } }, (_, _, _) => { },
            folder => { if (folders is not null) { lock (folders) { folders.Add(folder); } } });
        return (launcher, runner, changes);
    }
```

In `SuiteRun`, replace the two checks on `app.Environment` with:

```csharp
        Check.Equal(0, app.Environment.Count, "nothing about the dashboard is handed to the run");
```

and change that test's title to `"A suite run builds, then starts the app with a class filter and the environment"`.

Replace the tests `RunLinked` and `FirstRunKeepsTheLaunch` with:

```csharp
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
```

In `tests/Precept.Tests/RunWatcherTests.cs`, add:

```csharp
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
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL. `IRunningProcess` has no `Id`, `RunLauncher` has no such constructor, `RunWatcher` has no `Hurry` or `RunSeen`.

- [ ] **Step 3: A process knows its id**

In `src/Precept.Dashboard/Projects/IProcessRunner.cs`, add to `IRunningProcess`:

```csharp
    /// <summary>The operating system's id for the process, which a run started by it writes in its record.</summary>
    int Id { get; }
```

In `src/Precept.Dashboard/Projects/ProcessRunner.cs`, in the `Running` class, add the property and set it once the process has started, directly after the `_process.Start();` call succeeds:

```csharp
        public int Id { get; private set; }
```

```csharp
                _process.Start();
                Id = _process.Id;
```

In `tests/Precept.Tests/TestListerTests.cs` (the `Done` and `Hanging` classes) and `tests/Precept.Tests/DashboardUxServerTests.cs` (the `Done` class and any other `IRunningProcess` the build names), add:

```csharp
            public int Id => 0;
```

- [ ] **Step 4: The launcher matches by process id and passes nothing to the run**

In `src/Precept.Dashboard/Projects/RunLauncher.cs`:

Replace the class's constructor parameters:

```csharp
internal sealed class RunLauncher(
    IProcessRunner runner,
    Func<string, ProjectView?> findProject,
    Func<string, TestListing?> listingFor,
    Action<LaunchView> changed,
    Action<string, IReadOnlyList<string>, bool> output,
    Action<string> runStarting)
```

Delete the `LaunchVariable` constant and the comment above it.

Replace `OnRunConnected` with:

```csharp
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
```

In `RunAsync`, replace the `variables` dictionary and the `StepAsync` call that starts the app with:

```csharp
            // Said before the app starts, so whoever watches for runs is already looking where this
            // one will write its record. Nothing is said to the run itself: it does not know what started it.
            runStarting(Path.Combine(Path.GetDirectoryName(app)!, RunRecord.FolderName));

            // No limit of the dashboard's own: the run has its RunTimeoutMinutes, and a long suite is not a hang.
            var code = await StepAsync(launch, new ProcessSpec("dotnet", arguments, folder, NoVariables), limit: null, collect: null, becomes: LaunchState.Running, isApp: true);
```

Add the field near the other statics:

```csharp
    private static readonly IReadOnlyDictionary<string, string> NoVariables = new Dictionary<string, string>();

    // The run stamps its start with its own clock reading, a moment after the process began.
    private static readonly TimeSpan StartSlack = TimeSpan.FromSeconds(5);
```

Give `StepAsync` the new parameter and record the id under the lock, where the process is started. Its signature becomes:

```csharp
    private async Task<int?> StepAsync(Launch launch, ProcessSpec spec, TimeSpan? limit, Action<string>? collect, LaunchState? becomes, bool isApp = false)
```

and directly after `launch.Process = process;`:

```csharp
            if (isApp)
            {
                launch.AppProcessId = process.Id;
                launch.AppStartedAt = DateTimeOffset.UtcNow;
            }
```

In the nested `Launch` class, add:

```csharp
        /// <summary>The app's process, kept after it exits: its run may be seen only then.</summary>
        public int? AppProcessId { get; set; }

        public DateTimeOffset? AppStartedAt { get; set; }
```

`RunRecord` is in the `Precept.Dashboard` namespace, which code in `Precept.Dashboard.Projects` sees without a `using`.

- [ ] **Step 5: The hub and the watcher carry it**

In `src/Precept.Dashboard/Projects/ProjectsHub.cs`:

Remove the `addressFile` parameter from the constructor and the comment above it, and change the line that creates the launcher:

```csharp
    public ProjectsHub(ProjectCatalog catalog, Action<byte[]> broadcast, TestLister lister, Lock gate, IProcessRunner runner, CancellationToken stopping)
```

```csharp
        _launcher = new RunLauncher(runner, catalog.Find, ListingFor, LaunchChanged, AppendOutput, folder => RunStarting?.Invoke(folder));
```

Add after the constructor:

```csharp
    /// <summary>Told the run folder of an app about to start. Set once, by whoever watches for runs.</summary>
    public Action<string>? RunStarting { get; set; }

    /// <summary>A run was seen under this process id; one the dashboard launched is linked to its launch.</summary>
    public void OnRunSeen(int pid, string runId, DateTimeOffset startedAt) => _launcher.OnRunSeen(pid, runId, startedAt);
```

Replace `OnHello` with a version that no longer links a launch (the catalog still learns until Task 4):

```csharp
    /// <summary>A run that connects is a project the catalog now knows, whether or not any folder covers it.</summary>
    public void OnHello(HelloMessage hello) => _catalog.Learn(hello.ProjectPath);
```

In `src/Precept.Dashboard/RunWatcher.cs`:

Add the constants beside `ScanInterval`:

```csharp
    // A run the dashboard just started is one its page is waiting for: its record appears within
    // moments, and two seconds is a long time to show "Starting…" for a run that is already going.
    public static readonly TimeSpan HurryInterval = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan HurryFor = TimeSpan.FromSeconds(30);
```

Add the fields:

```csharp
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    private long _hurryUntil;
```

Add after `ProjectsChanged`:

```csharp
    /// <summary>Told of every run the first time it is seen, with the process id and start time its record names.</summary>
    public Action<int, string, DateTimeOffset>? RunSeen { get; init; }

    /// <summary>
    /// Looks every tenth of a second for the next half minute, instead of every two seconds, and
    /// ends the wait it is in now: called mid-delay, a hurried look two seconds away would be late.
    /// </summary>
    public void Hurry()
    {
        Interlocked.Exchange(ref _hurryUntil, Environment.TickCount64 + (long)HurryFor.TotalMilliseconds);
        Volatile.Read(ref _woken).TrySetResult();
    }
```

Add one more field, which `Hurry` completes to wake the loop:

```csharp
    private TaskCompletionSource _woken = new(TaskCreationOptions.RunContinuationsAsynchronously);
```

In `RunAsync`, replace the `try` block around the delay with one that ends early when woken:

```csharp
            try
            {
                var woken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref _woken, woken);
                var hurried = Environment.TickCount64 < Interlocked.Read(ref _hurryUntil);
                await Task.WhenAny(Task.Delay(hurried ? HurryInterval : ScanInterval, stopping), woken.Task).ConfigureAwait(false);
                stopping.ThrowIfCancellationRequested();
            }
```

In `ScanOnce`, in the loop that handles each found record, report it before handling it. Replace:

```csharp
            try
            {
                Handle(folder, header);
            }
```

with:

```csharp
            try
            {
                bool first;
                lock (_gate)
                {
                    first = _reported.Add(header.RunId);
                }

                if (first)
                {
                    RunSeen?.Invoke(header.Pid, header.RunId, header.StartTime);
                }

                Handle(folder, header);
            }
```

In `src/Precept.Dashboard/DashboardServer.cs`:

Change the line that creates the hub to drop the address file:

```csharp
        projects = new ProjectsHub(catalog, broadcastProjects, lister, store.Gate, new ProcessRunner(), stopping);
```

Change the line that creates the watcher to report what it sees, and after it wire the launcher's announcement:

```csharp
        watcher = new RunWatcher(store, hub, projects, () => [.. catalog.Listed.SelectMany(RunWatcher.RootsOf)], stopping)
        {
            RunSeen = projects.OnRunSeen,
        };

        // A launched app's run folder is watched from before it starts, and looked at often for a
        // while: MSBuild may name the app only at launch, and the page is waiting for this run.
        var launchWatcher = watcher;
        projects.RunStarting = folder =>
        {
            launchWatcher.Watch(folder);
            launchWatcher.Hurry();
        };
```

- [ ] **Step 6: Run the tests**

Run: `dotnet build Precept.slnx`
Expected: Build succeeded. Fix any other caller of the two changed constructors the build names (tests that build a `ProjectsHub` directly drop the address file argument).

Run: `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunLauncherTests or class:*.RunWatcherTests or class:*.TestListerTests or class:*.DashboardUxServerTests or class:*.DashboardProjectsServerTests"`
Expected: PASS.

- [ ] **Step 7: Commit**

```bash
git add src/Precept.Dashboard tests/Precept.Tests
git commit -m "feat: a launch is linked to its run by process id, with nothing handed to the run"
```

---

### Task 4: Remove the dial-in path

Nothing dials any more. This task deletes what existed for it. There is no new behaviour, so the tests here are the ones that would be left asserting something false, changed or deleted, and one that pins what must now be absent.

**Files:**
- Delete: `src/Precept.Dashboard/RunEndpoint.cs`, `src/Precept.TestPlatform/Dashboard/DashboardLocator.cs`, `src/Precept.Core/Configuration/PreceptDashboardSettings.cs`, `tests/Precept.Tests/DashboardLocatorTests.cs`, `tests/Precept.Tests/DashboardSettingsTests.cs`
- Modify: `src/Precept.TestPlatform/Dashboard/IDashboardTransport.cs`, `RunOrigin.cs`; `src/Precept.Core/Dashboard/DashboardMessages.cs`, `DashboardAddress.cs`; `src/Precept.Core/Configuration/PreceptSettings.cs`
- Modify: `src/Precept.Dashboard/IRunChannel.cs`, `RunConversation.cs`, `RunWatcher.cs`, `DashboardServer.cs`, `DashboardCommand.cs`, `Projects/ProjectsHub.cs`, `Projects/ProjectCatalog.cs`
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectCard.razor`, `ProjectPageView.razor`
- Modify: `src/Precept.Templates/templates/precept-web/precept.json`, `precept-web-reqnroll/precept.json`, `tests/Precept.Tests/precept.json`, `tests/Precept.Tests/Precept.Tests.csproj`
- Modify: tests named below; regenerate `docs/site/precept.schema.json` and `docs/site/settings-reference.md`

**Interfaces:**
- Consumes: everything Tasks 1 to 3 produced.
- Produces:
  - `RunConversation.ServeAsync(IRunChannel channel, SessionStore store, UiHub hub, ProjectsHub projects, CancellationToken stopping, Func<IReadOnlyList<TestFinishedMessage>>? catchUp = null, string? expectedRunId = null)`: no token
  - `DashboardAddress(int Port, int Protocol, int Pid, string Version, string Key = "")`: no token, no `RunsUri`
  - `HelloMessage` without `Token` and `LaunchId`

- [ ] **Step 1: Write the test that pins the absence, and move the one test worth keeping**

In `tests/Precept.Tests/DashboardServerTests.cs`:

Delete the test titled "A browser page cannot pretend to be a run", the test `ReconnectKeepsTheSessionRunning` and the `JoinAsync` helper. Add:

```csharp
    [Test("The dashboard has no door for a run to knock on")]
    public async Task NothingAnswersWhereRunsUsedToDial()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var http = DashboardTestPage.Http(server);

        using var response = await http.GetAsync($"http://127.0.0.1:{server.Address.Port}/runs");

        Check.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode, "a run is found from its record and reached on its pipe; nothing listens for one");
        Check.False(File.ReadAllText(file).Contains("token", StringComparison.OrdinalIgnoreCase), "and the address file carries no token for one to present");
    }
```

`DashboardTestPage.Http(server)` already sends the page key, so the 404 is the route being absent, not the key being refused.

In `tests/Precept.Tests/RunConversationTests.cs`, add the test that replaces `ReconnectKeepsTheSessionRunning`. It guards the same rule, where a second connection can now really happen:

```csharp
    [Test("A run reached a second time stays running when the first connection ends")]
    public async Task AnOlderConnectionEndingDoesNotEndTheRun()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;

        var (firstRun, firstServed) = await MeetAsync(server, pipe);
        var first = await DashboardConnection.OpenAsync(firstRun, Hello("twice"), Soon, None);
        var (secondRun, secondServed) = await MeetAsync(server, pipe);
        var second = await DashboardConnection.OpenAsync(secondRun, Hello("twice"), Soon, None);

        await first.Connection!.DisposeAsync();
        await firstServed.WaitAsync(Soon);

        Check.Equal(SessionStatus.Running, Status(server, "twice"), "the newer connection owns the session; the older one's end says nothing about the run");

        await second.Connection!.DisposeAsync();
        await secondServed.WaitAsync(Soon);
        Check.Equal(SessionStatus.Disconnected, Status(server, "twice"), "and when that one ends, the run is shown as lost");
    }
```

In every call to `RunConversation.ServeAsync` in the tests, remove the `token: null` argument.

- [ ] **Step 2: Run the build to see it fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, on the `ServeAsync` calls that no longer pass a token.

- [ ] **Step 3: Delete the endpoint, the token and the socket channel**

Delete `src/Precept.Dashboard/RunEndpoint.cs`.

In `src/Precept.Dashboard/IRunChannel.cs`, delete the `WebSocketRunChannel` class and the `using System.Net.WebSockets;` line. Change the interface's summary to:

```csharp
/// <summary>
/// A connection to one run, as the dashboard sees it: the pipe the dashboard connected to. An
/// interface so the conversation can be tested with no pipe.
/// </summary>
```

In `src/Precept.Dashboard/RunConversation.cs`: remove the `token` parameter and its param tag; delete the `if (token is not null && ...)` block and the `TokenMatches` method; replace both `hello with { Token = "" }` by `hello`; in `IsTheEnd` drop `WebSocketException`; remove the `using` lines the build then reports as unused (`System.Net.WebSockets`, `System.Security.Cryptography`, `System.Text`). In the comment about the close coming after the sender drains, replace the last sentence with "The close comes only after that, so nothing the run is still owed is cut off."

In `src/Precept.Dashboard/RunLink.cs`, drop `WebSocketException` from the `catch` filter and the `using System.Net.WebSockets;` line.

In `src/Precept.Dashboard/RunWatcher.cs`, remove `token: null,` from the `ServeAsync` call.

In `src/Precept.Dashboard/DashboardServer.cs`:
- delete the `PublicPaths` set and its comment, and in the key check replace `!PublicPaths.Contains(path) && !StaticAssets.IsPublic(path)` with `!StaticAssets.IsPublic(path)`. Above that `app.Use`, the comment's phrase "except the public ones above" becomes "except the page's own files";
- delete the line `app.Map("/runs", ...)`;
- delete the line `var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));`;
- change the address to `new DashboardAddress(boundPort, DashboardProtocol.Version, Environment.ProcessId, Version, key)`;
- in `DisposeAsync`, the first comment's opening sentence becomes "The files go first, so a second start does not find a dashboard that is on its way out."

In `src/Precept.Core/Dashboard/DashboardAddress.cs`:
- the record becomes `internal sealed record DashboardAddress(int Port, int Protocol, int Pid, string Version, string Key = "")`, and the `RunsUri` property is deleted;
- in `TryRead`, the validity check becomes `if (address is null || address.Port <= 0)`.

In `src/Precept.Core/Dashboard/DashboardMessages.cs`, in `HelloMessage`: delete the `Token` and `LaunchId` properties with their comments, and change the record's summary to `/// <summary>The first thing a run says to whoever connected to it.</summary>`.

In `src/Precept.Core/Dashboard/OwnerOnlyFile.cs`, the summary's "since they carry tokens, test names and paths" becomes "since they carry the page key, test names and paths".

- [ ] **Step 4: Delete the run's dialling**

Delete `src/Precept.TestPlatform/Dashboard/DashboardLocator.cs` and `tests/Precept.Tests/DashboardLocatorTests.cs`.

In `src/Precept.TestPlatform/Dashboard/IDashboardTransport.cs`, delete the `WebSocketTransport` class and the `using System.Net.WebSockets;` line. Change the interface's summary and the `CloseAsync` comment:

```csharp
/// <summary>A connection to a tool following the run, as the feed sees it. An interface so it can be tested with no pipe.</summary>
```

```csharp
    /// <summary>Ends the conversation from this side. Whoever is reading sees the stream end.</summary>
```

In `src/Precept.TestPlatform/Dashboard/RunOrigin.cs`, delete `LaunchVariable` and `LaunchId`, and change the summary to:

```csharp
/// <summary>
/// What a run says about where it came from: the project it was built from, so a tool can tell
/// which project a run belongs to.
/// </summary>
```

In `tests/Precept.Tests/RunOriginTests.cs`, delete the test `LaunchIdFromVariable`.

In `src/Precept.TestPlatform/Dashboard/DashboardConnection.cs`, in `CompleteAsync`'s comments, the text speaks of a socket's close frame and reply. Replace the summary's second and third sentences with "Closing ends the stream, and the reader running on it ends with it." and the comment inside `if (_receiveStarted)` with:

```csharp
            // The transport is closed while the reader is still on it, which is what ends the reader:
            // a pipe has no reply to wait for, and the wait below is only for the reader to notice.
```

- [ ] **Step 5: Delete the setting**

Delete `src/Precept.Core/Configuration/PreceptDashboardSettings.cs` and `tests/Precept.Tests/DashboardSettingsTests.cs`.

In `src/Precept.Core/Configuration/PreceptSettings.cs`, delete the `Dashboard` property and its comment (near line 104).

In `src/Precept.Templates/templates/precept-web/precept.json` and `precept-web-reqnroll/precept.json`, delete the block and the blank line after it:

```json
  "Dashboard": {
    "Enabled": true
  },
```

Replace the contents of `tests/Precept.Tests/precept.json` with:

```json
{
}
```

If nothing else is in that file and the suite passes without it, delete the file and the item that copies it in `tests/Precept.Tests/Precept.Tests.csproj` instead. In that project file, the comment's last sentence ("The settings file is copied for the same reason: the suite states Dashboard:Enabled itself...") is deleted either way.

Run: `eng/schema.sh`
Expected: `docs/site/precept.schema.json` and `docs/site/settings-reference.md` lose their `Dashboard` section. Run `eng/schema.sh --check` afterwards; it exits 0.

- [ ] **Step 6: Delete "learned from a run"**

In `src/Precept.Dashboard/Projects/ProjectsHub.cs`, delete `OnHello`. In `src/Precept.Dashboard/RunConversation.cs`, delete the call `projects.OnHello(hello);` and the comment above it.

In `src/Precept.Dashboard/Projects/ProjectCatalog.cs`, delete the `Learn` method. The class summary's "found under folders the user added, or learned from runs that..." becomes "found under folders the user added." (finish the sentence as the rest of it requires). Leave `ProjectSource.Run` in the enum, and add above that member in `src/Precept.Dashboard.Shared/Projects/ProjectView.cs`:

```csharp
    /// <summary>
    /// Added because it ran, by a build of the dashboard that learned projects from runs. Nothing
    /// adds one now; the value stays so a project list saved then can still be read.
    /// </summary>
```

In `src/Precept.Dashboard.Client/Catalog/ProjectCard.razor`, the `meta` line becomes:

```razor
    var meta = new[] { Project.Facts?.PreceptVersion is { } v ? $"Precept {v}" : null }.OfType<string>().ToList();
```

In `src/Precept.Dashboard.Client/Catalog/ProjectPageView.razor`, the notice becomes:

```razor
                    <div class="notice">Live status is unavailable. The run may use a Precept from before runs kept a record. Output shows everything.</div>
```

In `src/Precept.Dashboard/DashboardCommand.cs`, the hint becomes:

```csharp
                $"Set {DashboardAddressFile.PathVariable} to a file you can write.");
```

In `tests/Precept.Tests/DashboardProjectsServerTests.cs`, delete the test `RunIsLearned`.

- [ ] **Step 7: Fix what the build names**

Run: `dotnet build Precept.slnx`
Fix each remaining error by the rule that fits:

- a `HelloMessage` built with `Token = ...` or `LaunchId = ...` loses that initializer (`DashboardConnectionTests`, `DashboardProtocolTests`, `TestRun`, `FakeRun`);
- a check on `HelloMessage { Token: ... }` checks the remaining property only;
- a `new DashboardAddress(port, token, protocol, pid, version)` drops the token argument (`DashboardAddressFileTests`, `DashboardCommandTests`, and any other);
- `server.Address with { Token = ... }` and `server.Address.Token`/`RunsUri` are in tests deleted above; if one remains, the test asserted on the dial-in and is deleted with a line in the commit message;
- a test asserting that the address file is refused without a token is changed to assert on the port.

Run: `dotnet build Precept.slnx`
Expected: Build succeeded, 0 warnings.

Run: `grep -rnE "PRECEPT_DASHBOARD_LAUNCH|Dashboard:Enabled|DASHBOARD__ENABLED|RunsUri|DashboardLocator|WebSocketTransport|WebSocketRunChannel|LaunchId|OnRunConnected|\.Learn\(" src tests eng --include='*.cs' --include='*.razor' --include='*.json' --include='*.csproj' --include='*.sh' | grep -v "/bin/\|/obj/\|ReportPortal"`
Expected: only `eng/dashboard-benchmark.sh`, which Task 5 changes, and the client's own `LaunchId` in `ProjectPage.cs` (the page's name for a launch, unrelated to the removed variable).

- [ ] **Step 8: Run the whole suite**

Run: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`
Expected: PASS, no failures.

Run: `eng/schema.sh --check && eng/set-version.sh --check`
Expected: both exit 0.

Run: `eng/verify-packages.sh`
Expected: passes. It scaffolds both templates, whose `precept.json` changed, and starts the packed dashboard.

- [ ] **Step 9: Commit**

```bash
git add -A src tests docs/site/precept.schema.json docs/site/settings-reference.md
git commit -m "refactor: remove the path by which a run dialled the dashboard

The /runs endpoint, the run token, the address file's use by a run, the
Dashboard:Enabled setting, PRECEPT_DASHBOARD_LAUNCH and projects learned
from runs are gone. Nothing shipped with them."
```

---

### Task 5: Say what is now true

**Files:**
- Modify: `docs/site/dashboard.md`
- Modify: `eng/dashboard-benchmark.sh`
- Modify: `.claude/CLAUDE.md`
- Modify: `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md` (status line)

**Interfaces:**
- Consumes: the behaviour of Tasks 1 to 4.
- Produces: documentation only.

The full restructuring of `dashboard.md` belongs to plan 4, with the Runs tab. This task changes only what Tasks 1 to 4 made false.

- [ ] **Step 1: Correct `docs/site/dashboard.md`**

Make these replacements. Each is identified by how the passage begins today.

"...Leave the dashboard running, then run your tests as usual. Your test project needs no changes: a local run looks for the dashboard and connects to it." becomes:

```markdown
Leave the dashboard running, then run your tests as usual. Your test project needs no changes and
knows nothing about the dashboard: every local run leaves a small record beside its built app, and
the dashboard finds the runs of the projects on its list. See [Projects](#projects) for how a
project gets on the list.
```

"A run that starts before the dashboard does is picked up within two seconds, and the page shows what that run has done so far. Logs of tests that finished before it joined are not shown; the TRX report has them." becomes:

```markdown
A run is picked up within two seconds of starting, whether the dashboard was already open or not,
and the page shows everything the run has done so far, logs included. When the dashboard starts it
also shows the latest runs of your listed projects, up to 20, even if they ended while it was closed.
```

Under "Adding projects", delete the whole bullet that begins "**Run a project.**", and after the remaining bullet add:

```markdown
A run of a project that is not on the list is not shown. Add the project's folder first.
```

In the "What a card shows" table, delete the row for "learned from a run".

Under "What you see", the sentence "Before the first run the tab says "No runs yet". Start one from **Projects**, or run your tests as usual." gains a second paragraph:

```markdown
If you ran tests and nothing appeared, the project is not on the list yet. See
[When a run does not appear](#when-a-run-does-not-appear).
```

Under "Running", "A run started here connects to the dashboard before its first test, so the page misses nothing. See [What it costs a run](#what-it-costs-a-run)." becomes:

```markdown
The page follows a run started here from its first test. See [What it costs a run](#what-it-costs-a-run).
```

Under "Where it keeps the list", "It sits beside `dashboard.json`, so `PRECEPT_DASHBOARD_FILE` moves it too." stays as it is.

Delete the whole section "## Switch it off for a project".

Replace the whole section "## What it costs a run", up to but not including "## Security", with:

```markdown
## What it costs a run

- **Every local run:** one small record file, written as tests finish, and one idle pipe that only
  your account can open. See [the run record](artifacts-and-logging.md#the-run-record).
- **Dashboard following the run:** the run's events, and a batch of new log lines twice a second.
- **On a build agent:** the record, and no pipe.

A run never looks for the dashboard and never waits for it. If the dashboard falls behind, the run
drops events rather than slowing down, and the page says how many it missed.

**Watching:** frames only for the pages you are looking at. Thumbnails update once a second and the
open test up to 15 times a second. A hidden or closed tab stops every stream.

No pictures are recorded. For a lasting record use the Web module's
[trace and video settings](browsers.md#what-a-test-records).

```

Under "Security", replace the paragraph that begins "The dashboard listens on `127.0.0.1` only." and the bullet "**Runs** must present the token." with:

```markdown
The dashboard listens on `127.0.0.1` only. When it starts it writes its port and the page key to
`~/.precept/dashboard.json`, which only you can read.

- **Runs** are not reached over the network at all. The dashboard connects to a run through a pipe
  that only your account can open, and it finds the pipe's name in the run's record.
```

Under "Security", "To keep the file somewhere else, set `PRECEPT_DASHBOARD_FILE` to an absolute path. Set it both where you start the dashboard and where you run the tests." becomes:

```markdown
To keep the file somewhere else, set `PRECEPT_DASHBOARD_FILE` to an absolute path where you start
the dashboard. A run does not read it.
```

Replace the first table under "## When a run does not appear" (the one headed "The run prints") with:

```markdown
| What you see | What to do |
| --- | --- |
| The run is not in **Live runs** at all | Add the project's folder under **Projects**. The dashboard only looks at the runs of projects on its list. |
| The run appears only when it has finished | The run could not open its pipe. Its console says "This run cannot be followed live" and why. |
| The run prints `A dashboard tried to follow this run but speaks protocol N` | Update whichever is older. The message says which: `dotnet tool update --global Precept.Dashboard`, or the project's Precept packages. |
| A run shows "The run ended without finishing" | Its process stopped before the run ended, or was killed. The page shows the tests it got to. |
| A running test has no picture | The test is not using Chromium, the session was opened outside a test, or the dashboard tab is hidden. |
| A run on a build agent is not shown | A run on a build agent opens no pipe and is not followed. |
```

In the last table, the row "Live status is unavailable" becomes:

```markdown
| Live status is unavailable | The run uses a Precept from before runs kept a record. **Output** still shows everything. Update the project's Precept packages. |
```

Run: `dotnet run --project eng/DocsBuilder`
Expected: exits 0. A link to a heading that no longer exists fails the build; fix the link, not the check.

Run: `grep -rn "switch-it-off\|Dashboard:Enabled\|DASHBOARD__ENABLED\|learned from a run\|present the token" docs/site`
Expected: no output.

- [ ] **Step 2: Fix the benchmark**

The benchmark compared runs against "the dashboard switched off", by a setting that no longer exists, and its dashboard followed runs that dialled in. Now the nearest thing to "off" is a run that opens no pipe, and the dashboard follows a run only if its project is listed.

In `eng/dashboard-benchmark.sh`:

Replace both uses of `PRECEPT_DASHBOARD__ENABLED=false` with `PRECEPT_ISCONTINUOUSINTEGRATION=true`.

Change the header comment's last line and the baseline's label:

```bash
# the dashboard. Runs the 8-browser suite five times per condition and compares medians against a
# run that opens no pipe, as a run on a build agent does.
```

```bash
echo "baseline: no pipe (as on a build agent)"
```

and the report line `printf '%-40s %7.2fs  [%.2f-%.2f]\n' "switched off (baseline)" ...` to say `"no pipe (baseline)"`.

After the line that exports `PRECEPT_DASHBOARD_FILE`, list the benchmark's project for the dashboard that the script starts. Open `src/Precept.Dashboard/Projects/CatalogFile.cs` first and match the file name and the JSON property names to what `CatalogFile` reads and writes; then add, with those names:

```bash
# The dashboard follows the runs of listed projects only. Its list is the file beside the address
# file; this lists the benchmark's own folder, so the dashboard finds the runs timed below.
bench_folder="$(cd "$root/Benchmark.Tests" && pwd)"
printf '{"folders":["%s"],"projects":[]}\n' "$bench_folder" > "$work/dashboard-projects.json"
```

In the line for condition 2, replace `sleep 2` with `sleep 20` and add a comment above it:

```bash
# Long enough for the dashboard to read the project with MSBuild and find its run folder.
```

Run: `bash -n eng/dashboard-benchmark.sh`
Expected: no output (the script parses).

Run: `eng/dashboard-benchmark.sh`
Expected: it prints a table with PASS on the three limited conditions, and the viewer lines report frames. It needs a Chromium browser and several minutes. If it cannot be run where this plan is executed, say so in the hand-off; do not report the script as verified from `bash -n` alone.

- [ ] **Step 3: Rewrite the two CLAUDE.md paragraphs the switch made false**

In `.claude/CLAUDE.md`, in the "Load-bearing details" list:

In the bullet that begins "**Where the container is built.**", nothing changes.

Replace the whole bullet that begins "**The dashboard feed is not a reporter.**" with:

```markdown
- **The dashboard feed is not a reporter, and the run never looks for the dashboard.** `DashboardFeed` is called by `PreceptTestFramework` beside the reporting dispatcher and by the executor through `ITestAttemptObserver`. It cannot be an `IPreceptReporter`: the dispatcher does not exist when `Reporting:Enabled` is false, a reporter's events do not carry the `PreceptTestContext` whose `MessageCount` the live log polls, and every event would be queued twice. The tool connects to the run, never the reverse: `RunAsync` opens a `RunPipe` (none on a build agent, none for a discovery request), writes its name into the run's record, and the feed takes whoever has connected when its loop next wakes — which is on the listener, not on a timer, so a run nobody follows does nothing at all. A dashboard that is refused for its protocol is named once and the run keeps listening, because another tool may connect later; the run prints nothing when one is welcomed. `_connectAbort` is a separate token from `_stop`, so the end of a run waits for a handshake in flight, for at most `HandshakeTimeout`, instead of leaving the tool a hello with no run behind it; a run nobody is connecting to does not wait at all. The protocol records are internal in `Precept.Core` under `Precept.Dashboard`, shared with the tool by `InternalsVisibleTo` and compiled into the page from source; `DashboardProtocol.Version` goes up only for a change an older peer would misread. Frames go the other way from events: a page's `watch` reaches `WatchBoard`, which merges every page's watches into one mode per session, and the run's `LiveViewRegistry` starts an `IPreceptFrameSource` only then. Both hops keep one latest-frame slot per stream, send events before frames, and a source awaits `onFrame`, which is what paces the Chromium screencast. The server's shutdown token is its own, not `ApplicationStopping`, and `DashboardServer.WaitForShutdownAsync` stops nothing: Ctrl+C fires `ApplicationStopping` at once, and the host's own `WaitForShutdownAsync` stops the host before returning, which closed every socket before `DisposeAsync` withdrew the address file and killed the runs the dashboard launched.
```

In the bullet that begins "**The dashboard can reach a run, as well as be reached by one**", replace its first two sentences (up to and including "...for one whose pipe the dashboard connected to.") with:

```markdown
- **The dashboard reaches a run; a run never reaches the dashboard.** `RunConversation` is the handshake, storing and broadcasting of one run's connection, written against `IRunChannel` so it can be tested with no pipe; `PipeRunChannel` is the one real channel.
```

and at the end of that bullet add:

```markdown
 A record is a file, so the watcher does not take its word: a pipe name must be `precept-` and sixteen hex characters before it is connected to (on Unix a rooted "name" is a socket path), and `RunConversation` hangs up on a hello whose run id is not the one the record named.
```

In the bullet that begins "**The dashboard runs projects, so its page needs a key.**", replace the sentences from "A run the dashboard starts gets `PRECEPT_DASHBOARD_LAUNCH`;" through "...so a child run a test starts cannot take the view over." with:

```markdown
A run the dashboard starts is handed nothing: `RunLauncher` keeps the app's process id, tells the watcher where the app's record will be before it starts it, and the first run whose record names that process id owns the launch — a child run a test starts has another process, so it cannot take the view over, and a run that ended before anyone looked is still matched.
```

In "Things that bite", if a bullet mentions `Dashboard:Enabled` or the dashboard address file being read by a run, correct it the same way.

- [ ] **Step 4: Mark the spec**

In `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md`, replace the status line at the top with:

```markdown
Status: **implemented through plan 3 of 4** (the record, the pipe, the switch). The run store and
the Runs tab (sections 6.3 and 6.4) are plan 4. Date: 2026-10-12.
```

- [ ] **Step 5: Final checks and commit**

Run: `dotnet build Precept.slnx && dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`
Expected: Build succeeded with 0 warnings; the suite passes.

Run: `dotnet run --project eng/DocsBuilder && eng/schema.sh --check && eng/set-version.sh --check`
Expected: all exit 0.

```bash
git add docs/site/dashboard.md eng/dashboard-benchmark.sh .claude/CLAUDE.md docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md
git commit -m "docs: the dashboard finds runs, and runs know nothing of it"
```
