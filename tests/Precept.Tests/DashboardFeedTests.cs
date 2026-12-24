using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

[TestSuite("Dashboard feed")]
[TestCategory("unit")]
public class DashboardFeedTests
{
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

    [Test("A run on a build agent, one whose Dashboard setting is Never, or with no pipe to be reached on, has no feed")]
    public void GatedOnTheAgentAndThePipe()
    {
        static DashboardFeed? Create(PreceptSettings settings, IRunListener? listener) =>
            DashboardFeed.Create(settings, "run-abc", "Acme.Tests", 1, (_, _, _) => Task.CompletedTask, registry: null, listener);

        Check.True(Create(new PreceptSettings { IsContinuousIntegration = true }, new FakeListener()) is null, "a build agent is followed by nobody");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = false }, null) is null, "and a run whose pipe could not be opened has nothing to serve");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = false }, new FakeListener()) is not null, "a local run with a pipe does");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = false, Dashboard = PreceptDashboardMode.Never }, new FakeListener()) is null, "Dashboard: Never turns it off locally");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = true, Dashboard = PreceptDashboardMode.Always }, new FakeListener()) is not null, "and Always turns it on for an agent");
    }

    [Test("With no dashboard running, nothing is connected and nothing is said")]
    public async Task NoDashboard()
    {
        var harness = new Harness();

        await harness.Feed.TickAsync();

        Check.False(harness.Feed.IsConnected, "nothing to connect to");
        Check.Equal(0, harness.Connects, "no connection was attempted");
        Check.Equal(0, harness.Lines.Count, "a run with no dashboard prints nothing about one");
    }

    [Test("A dashboard that connects is told what the run is, and the run prints nothing about it")]
    public async Task GreetsWhoeverConnects()
    {
        var harness = new Harness();

        await harness.ConnectAsync();

        Check.True(harness.Current.Sent[0] is HelloMessage { RunId: "run" }, "the hello goes first");
        Check.Equal(0, harness.Lines.Count, "being followed is not news to whoever reads the run's console");
        await harness.Feed.CompleteAsync("[AfterSuite] threw");
        Check.True(harness.Current.Sent[^1] is RunFinishedMessage { Failure: "[AfterSuite] threw" }, "and the end says what failed the run outside its tests");
    }

    [Test("Joining late sends what has happened so far")]
    public async Task LateJoinSendsASnapshot()
    {
        var harness = new Harness();
        var running = Context("b");

        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), maxAttempts: 1);
        harness.Feed.TestStarting(Starting("b"), maxAttempts: 3);
        harness.Feed.AttemptStarted(running);
        running.Log("step one");

        await harness.ConnectAsync();
        await Eventually.Until(() => harness.Current.Sent.OfType<SnapshotMessage>().Any(), "the snapshot is sent");

        var snapshot = harness.Current.Sent.OfType<SnapshotMessage>().Single();
        Check.Equal(2, snapshot.Tests.Count, "both tests are in it");
        Check.True(snapshot.Tests.Any(t => t is { TestId: "a", State: DashboardTestState.Finished, Outcome: PreceptOutcome.Passed }), "the finished one with its verdict");
        Check.True(snapshot.Tests.Any(t => t is { TestId: "b", State: DashboardTestState.Running, MaxAttempts: 3 }), "the running one");
        Check.Equal("step one", string.Join("|", snapshot.Logs.Single(l => l.TestId == "b").Lines), "the running test's log so far");
        await harness.Feed.CompleteAsync();
    }

    [Test("Log lines are sent once each, as they are written")]
    public async Task LogLinesAreSentOnce()
    {
        var harness = new Harness();
        var context = Context("a");
        harness.Feed.AttemptStarted(context);
        await harness.ConnectAsync();

        context.Log("one");
        await harness.Feed.TickAsync();
        context.Log("two");
        await harness.Feed.TickAsync();
        await harness.Feed.TickAsync();
        await harness.Feed.CompleteAsync();

        var lines = harness.Current.Sent.OfType<LogMessage>().SelectMany(m => m.Entries).SelectMany(e => e.Lines);
        Check.Equal("one|two", string.Join("|", lines), "each line once, in order, and an idle tick sends nothing");
    }

    [Test("A test that logs too much is trimmed, not dropped from the dashboard")]
    public async Task RunawayLogsAreTrimmed()
    {
        var harness = new Harness();
        var context = Context("a");
        harness.Feed.AttemptStarted(context);
        await harness.ConnectAsync();

        var longLine = new string('x', 10_000);
        for (var i = 0; i < 3_000; i++)
        {
            context.Log(longLine);
        }

        await harness.Feed.TickAsync();
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed, [.. Enumerable.Repeat(longLine, 6_000)]), maxAttempts: 1);
        await harness.Feed.CompleteAsync();

        var batch = harness.Current.Sent.OfType<LogMessage>().First().Entries.Single();
        Check.True(batch.Lines.Count <= DashboardFeed.MaxLinesPerTick, $"one tick sends at most {DashboardFeed.MaxLinesPerTick} lines ({batch.Lines.Count})");
        Check.True(batch.Lines.All(l => l.Length <= DashboardFeed.MaxLineLength + 1), "each line is cut to the limit");

        var finished = harness.Current.Sent.OfType<TestFinishedMessage>().Single();
        Check.True(DashboardProtocol.Serialize(finished).Length < DashboardProtocol.MaxMessageBytes, "the verdict fits in one message");
        Check.True(finished.Messages[0].Contains("trimmed", StringComparison.Ordinal), "the page is told the log was cut");
    }

    [Test("Non-ASCII runaway logs from several attempts stay well under the dashboard's message limit")]
    public async Task LargeNonAsciiLogsStayUnderTheLimit()
    {
        var harness = new Harness();
        var a = Context("a");
        var b = Context("b");
        harness.Feed.AttemptStarted(a);
        harness.Feed.AttemptStarted(b);
        await harness.ConnectAsync();

        // Cyrillic and the characters the default encoder escapes as \uXXXX, long enough that a
        // handful of lines already approach MaxLineLength — the case the byte/char mismatch missed.
        var line = new string('Ы', 2_000) + "<script>&'+" + new string('я', 2_000);
        for (var i = 0; i < 3_000; i++)
        {
            a.Log(line);
            b.Log(line);
        }

        for (var i = 0; i < 20; i++)
        {
            await harness.Feed.TickAsync();
        }

        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed, [.. Enumerable.Repeat(line, 6_000)]), maxAttempts: 1);
        harness.Feed.TestFinished(Report("b", PreceptOutcome.Passed, [.. Enumerable.Repeat(line, 6_000)]), maxAttempts: 1);
        await harness.Feed.CompleteAsync();

        var limit = DashboardProtocol.MaxMessageBytes / 4;

        foreach (var message in harness.Current.Sent.OfType<LogMessage>())
        {
            var bytes = DashboardProtocol.Serialize(message).Length;
            Check.True(bytes < limit, $"a log batch serializes to {bytes} bytes, under a quarter of the limit");
        }

        foreach (var message in harness.Current.Sent.OfType<TestFinishedMessage>())
        {
            var bytes = DashboardProtocol.Serialize(message).Length;
            Check.True(bytes < limit, $"a verdict serializes to {bytes} bytes, under a quarter of the limit");
        }
    }

    [Test("A late join into a big run sends the snapshot as several chunks")]
    public async Task LargeSnapshotIsChunked()
    {
        var harness = new Harness();

        for (var i = 0; i < 2_500; i++)
        {
            var id = $"t{i}";
            harness.Feed.TestStarting(Starting(id), maxAttempts: 1);
            if (i < 2_499)
            {
                harness.Feed.TestFinished(Report(id, PreceptOutcome.Passed), maxAttempts: 1);
            }
        }

        var running = Context("t2499");
        harness.Feed.AttemptStarted(running);
        running.Log("in progress");

        await harness.ConnectAsync();
        await Eventually.Until(() => harness.Current.Sent.OfType<SnapshotMessage>().Count() >= 3, "the snapshot arrives in chunks");

        var chunks = harness.Current.Sent.OfType<SnapshotMessage>().ToList();
        Check.Equal(3, chunks.Count, "2500 rows split into chunks of at most 1000");
        Check.True(chunks.All(c => c.Tests.Count <= 1_000), "no chunk exceeds the row limit");
        Check.Equal(2_500, chunks.Sum(c => c.Tests.Count), "every row arrives, just spread across messages");
        Check.Equal("in progress", chunks[0].Logs.Single().Lines.Single(), "running logs go with the first chunk");
        Check.True(chunks.Skip(1).All(chunk => chunk.Logs.Count == 0), "later chunks do not repeat the log");
        await harness.Feed.CompleteAsync();
    }

    [Test("A new dashboard gets the running log again, then only new lines")]
    public void SnapshotRewindsLog()
    {
        var snapshot = new DashboardSnapshot();
        var context = Context("a");
        snapshot.StartAttempt(context);
        context.Log("before");
        Check.Equal("before", snapshot.TakeLogs().Single().Lines.Single(), "the first viewer has seen the line");
        var replay = snapshot.Build([]).Single();
        Check.Equal(0, replay.Tests.Count, "even an empty snapshot sends a message");
        Check.Equal("before", replay.Logs.Single().Lines.Single(), "the next viewer starts at the beginning");
        context.Log("after");
        Check.Equal("after", snapshot.TakeLogs().Single().Lines.Single(), "the cursor resumes after the snapshot");
    }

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

    [Test("A retry is announced as it starts")]
    public async Task RetriesAreAnnounced()
    {
        var harness = new Harness();
        await harness.ConnectAsync();

        harness.Feed.TestStarting(Starting("a"), maxAttempts: 2);
        harness.Feed.AttemptStarted(Context("a", attempt: 1));
        harness.Feed.AttemptEnded(Context("a", attempt: 1));
        harness.Feed.AttemptStarted(Context("a", attempt: 2));
        await harness.Feed.CompleteAsync();

        Check.True(harness.Current.Sent.OfType<AttemptStartingMessage>().Single() is { TestId: "a", Attempt: 2 }, "only the rerun is announced");
    }

    [Test("The run's end is sent with its counts, and the connection closed")]
    public async Task RunFinishedCarriesCounts()
    {
        var harness = new Harness();
        await harness.ConnectAsync();

        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), 1);
        harness.Feed.TestFinished(Report("b", PreceptOutcome.Failed), 1);
        harness.Feed.TestFinished(Report("c", PreceptOutcome.Skipped), 1);
        await harness.Feed.CompleteAsync();

        var finished = harness.Current.Sent.OfType<RunFinishedMessage>().Single();
        Check.Equal("1,1,1", $"{finished.Passed},{finished.Failed},{finished.Skipped}", "the counts add up");
        Check.True(harness.Current.Disposed, "the socket is closed");
    }

    [Test("A dashboard that stops reading holds the run's end for the grace period only")]
    public async Task StuckDashboardDoesNotHoldTheRun()
    {
        var harness = new Harness();
        await harness.ConnectAsync();
        harness.Current.Block();

        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), 1);
        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.CompleteAsync();

        // The grace period plus the one-second socket close is the real bound; the second second is slack.
        Check.True(stopwatch.Elapsed < DashboardFeed.ShutdownGrace + TimeSpan.FromSeconds(2), $"the run ended after {stopwatch.ElapsedMilliseconds} ms");
    }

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

    [Test("A test-thread failure breaks the feed, not the run, and is reported once")]
    public async Task ATestThreadFailureEndsTheConnection()
    {
        var harness = new Harness();
        await harness.ConnectAsync();

        // Path.GetFullPath("") throws ArgumentException — a broken artifact a module recorded, not
        // anything the feed itself does wrong. TestFinished must not let that reach the executor.
        var broken = Report("a", PreceptOutcome.Passed) with { Artifacts = [new PreceptArtifact("", "bad")] };

        harness.Feed.TestFinished(broken, maxAttempts: 1);
        await harness.Feed.TickAsync();

        Check.False(harness.Feed.IsConnected, "a broken feed stops streaming rather than keep failing");
        Check.Equal(1, harness.Lines.Count(l => l.Contains("Stopped streaming", StringComparison.Ordinal)), "the console is told once");

        // Further calls from test threads are no-ops now, not further throws.
        harness.Feed.TestFinished(Report("b", PreceptOutcome.Passed), maxAttempts: 1);
        await harness.Feed.CompleteAsync();
    }

    [Test("A feed broken after the loop's last tick ends the connection without a summary")]
    public async Task BrokenJustBeforeTheEnd()
    {
        var harness = new Harness();
        await harness.ConnectAsync();

        var broken = Report("a", PreceptOutcome.Passed) with { Artifacts = [new PreceptArtifact("", "bad")] };
        harness.Feed.TestFinished(broken, maxAttempts: 1);

        // No tick in between: the break is noticed by CompleteAsync or not at all.
        await harness.Feed.CompleteAsync();

        Check.False(harness.Current.Sent.OfType<RunFinishedMessage>().Any(), "a broken feed sends no run summary");
        Check.Equal(1, harness.Lines.Count(l => l.Contains("Stopped streaming", StringComparison.Ordinal)), "the console is told once");
        Check.True(harness.Current.Disposed, "the socket is closed");
    }

    [Test("A watch from the dashboard starts the source, and its frames go to the socket")]
    public async Task WatchStreamsFrames()
    {
        var registry = new LiveViewRegistry();
        var harness = new Harness(registry);
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        await harness.ConnectAsync();

        harness.Current.Reply(new WatchMessage { TestId = "a", Session = "", Mode = DashboardStreamMode.Full });
        await Eventually.Until(() => source.OnFrame is not null, "the source started");
        await source.OnFrame!(FakeFrameSource.Frame(7));

        await Eventually.Until(() => harness.Current.Frames.Count == 1, "the frame was sent");
        Check.Equal((byte)7, harness.Current.Frames[0][^1], "the image followed the header");
        Check.True(harness.Current.Sent.OfType<SnapshotMessage>().First().Sessions.Single() is { TestId: "a", Kind: "chromium" }, "the snapshot listed the session");
        await harness.Feed.CompleteAsync();
        await Eventually.Until(() => source.Stops == 1, "the run's end stops the source");
    }

    [Test("An attach racing the connect is never lost")]
    public async Task AttachRaceIsClosed()
    {
        for (var round = 0; round < 200; round++)
        {
            var registry = new LiveViewRegistry();
            var harness = new Harness(registry);
            harness.Offer();

            var attach = Task.Run(() => registry.Attach(Context("a"), "", "chromium", new FakeFrameSource()));
            await harness.Feed.TickAsync();
            await attach;

            await Eventually.Until(
                () => harness.Current.Sent.OfType<SnapshotMessage>().Any(s => s.Sessions.Any(x => x.TestId == "a"))
                    || harness.Current.Sent.OfType<LiveSessionAttachedMessage>().Any(m => m.TestId == "a"),
                $"round {round}: the session reached the dashboard one way or the other");
            await harness.Feed.CompleteAsync();
        }
    }

    [Test("An attempt that ends takes its live sessions with it")]
    public async Task AttemptEndedDetaches()
    {
        var registry = new LiveViewRegistry();
        var harness = new Harness(registry);
        var context = Context("a");
        registry.Attach(context, "", "chromium", new FakeFrameSource());

        harness.Feed.AttemptStarted(context);
        harness.Feed.AttemptEnded(context);

        Check.Equal(0, registry.Attached.Count, "nothing is left for a finished attempt");
    }

    [Test("A broken feed still detaches the attempt's live sessions")]
    public void AttemptEndedDetachesEvenWhenTheFeedIsBroken()
    {
        var registry = new LiveViewRegistry();
        var harness = new Harness(registry);
        var context = Context("a");
        registry.Attach(context, "", "chromium", new FakeFrameSource());

        // Path.GetFullPath("") throws — a broken artifact a module recorded, not the feed's own bug —
        // which breaks the feed the same way the other broken-feed tests do it.
        var broken = Report("a", PreceptOutcome.Passed) with { Artifacts = [new PreceptArtifact("", "bad")] };
        harness.Feed.TestFinished(broken, maxAttempts: 1);

        harness.Feed.AttemptStarted(context);
        harness.Feed.AttemptEnded(context);

        Check.Equal(0, registry.Attached.Count, "the registry is cleaned up whether or not the feed itself is healthy");
    }

    [Test("A message posted for a connection that is no longer current is dropped, not delivered wherever the run is now")]
    public async Task PostFromRegistryDropsAStaleConnection()
    {
        var harness = new Harness();
        await harness.ConnectAsync();
        var transportA = harness.Current;
        var connectionA = harness.Feed.Connection!;

        // A second, unrelated connection this feed never joined — standing in for the one a registry
        // call captured just before a real reconnect swapped it out from under the sink.
        var transportB = new FakeTransport();
        transportB.Reply(new WelcomeMessage { Protocol = DashboardProtocol.Version });
        var handshake = await DashboardConnection.OpenAsync(
            transportB,
            new HelloMessage { RunId = "other-run", Protocol = DashboardProtocol.Version },
            DashboardFeed.HandshakeTimeout,
            CancellationToken.None);
        var connectionB = handshake.Connection!;

        var stale = new StreamStartedMessage { StreamId = 1, TestId = "a", Session = "", Mode = "thumb" };
        harness.Feed.PostFromRegistry(connectionB, stale);
        await Task.Delay(20);

        Check.Equal(0, transportA.Sent.OfType<StreamStartedMessage>().Count(), "the message was not for the current connection, so it does not leak into it");
        Check.Equal(0, transportB.Sent.OfType<StreamStartedMessage>().Count(), "nor does it reach the connection it names, once that connection is not the current one");

        // Not simply "never posts": the same call, for the connection that IS current, delivers.
        var current = new StreamStartedMessage { StreamId = 2, TestId = "a", Session = "", Mode = "thumb" };
        harness.Feed.PostFromRegistry(connectionA, current);

        await Eventually.Until(() => transportA.Sent.OfType<StreamStartedMessage>().Any(), "a message for the current connection is delivered");

        await connectionB.DisposeAsync();
        await harness.Feed.CompleteAsync();
    }

    [Test("A command read from a connection that is no longer current is ignored")]
    public async Task CommandFromAStaleConnectionIsIgnored()
    {
        var registry = new LiveViewRegistry();
        var harness = new Harness(registry);
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        await harness.ConnectAsync();
        var transportA = harness.Current;
        var connectionA = harness.Feed.Connection!;

        // Stands in for a connection that was replaced while its reader still held a late command.
        var transportB = new FakeTransport();
        transportB.Reply(new WelcomeMessage { Protocol = DashboardProtocol.Version });
        var handshake = await DashboardConnection.OpenAsync(
            transportB,
            new HelloMessage { RunId = "other-run", Protocol = DashboardProtocol.Version },
            DashboardFeed.HandshakeTimeout,
            CancellationToken.None);
        var connectionB = handshake.Connection!;

        harness.Feed.HandleFromDashboard(connectionB, new WatchMessage { TestId = "a", Session = "", Mode = DashboardStreamMode.Full });
        harness.Feed.HandleFromDashboard(connectionA, new WatchMessage { TestId = "a", Session = "", Mode = DashboardStreamMode.Thumb });

        // Both calls announce synchronously into one FIFO queue, so a stale full stream, had it
        // started, would be in the log before the thumbnail one this waits for.
        await Eventually.Until(() => transportA.Sent.OfType<StreamStartedMessage>().Any(), "the current connection's watch started a stream");
        Check.Equal(
            DashboardStreamMode.Thumb,
            string.Join(",", transportA.Sent.OfType<StreamStartedMessage>().Select(m => m.Mode)),
            "only the current connection's watch was acted on");

        await connectionB.DisposeAsync();
        await harness.Feed.CompleteAsync();
    }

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

    [Test("A handshake in flight at the run's end is let finish, and the end is sent through it")]
    public async Task TheEndFinishesAHandshakeInFlight()
    {
        var slow = new FakeTransport();
        var harness = new Harness(slow);
        harness.Feed.Start();
        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), maxAttempts: 1);

        harness.Offer();
        await Eventually.Until(() => slow.Sent.OfType<HelloMessage>().Any(), "the tool holds this run's hello");
        var ending = harness.Feed.CompleteAsync();
        await Task.Delay(100);
        slow.Reply(new WelcomeMessage { Protocol = DashboardProtocol.Version });
        await ending;

        Check.True(slow.Sent.OfType<SnapshotMessage>().Any(), "the tool that was mid-hello got the run's rows");
        Check.True(slow.Sent.OfType<RunFinishedMessage>().Any(), "and its end, not a hello with no run behind it");
    }

    [Test("The run's end waits for a handshake nobody answers only as long as a handshake may take")]
    public async Task TheEndIsBoundedByAHandshake()
    {
        var silent = new FakeTransport();
        var harness = new Harness(silent);
        harness.Feed.Start();

        harness.Offer();
        await Eventually.Until(() => silent.Sent.OfType<HelloMessage>().Any(), "the handshake is in flight");
        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.CompleteAsync();

        Check.True(stopwatch.Elapsed < DashboardFeed.HandshakeTimeout + TimeSpan.FromSeconds(2), $"the end took {stopwatch.ElapsedMilliseconds} ms");
        Check.False(silent.Sent.OfType<RunFinishedMessage>().Any(), "nothing is sent to a tool that never answered");
    }
}
