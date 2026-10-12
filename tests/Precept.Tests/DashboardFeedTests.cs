using System.Diagnostics;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using Precept.TestPlatform.Reporting;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

[TestSuite("Dashboard feed")]
[TestCategory("unit")]
public class DashboardFeedTests
{
    private sealed class Harness
    {
        public Harness(params FakeTransport[] transports)
            : this((LiveViewRegistry?)null, transports.AsEnumerable())
        {
        }

        public Harness(LiveViewRegistry registry, params FakeTransport[] transports)
            : this(registry, transports.AsEnumerable())
        {
        }

        private Harness(LiveViewRegistry? registry, IEnumerable<FakeTransport> transports, string launchId = "", DashboardConnector? connect = null)
        {
            var list = transports.ToArray();
            Path = System.IO.Path.Combine(Directory.CreateTempSubdirectory("precept-feed").FullName, "dashboard.json");
            Transports = new Queue<FakeTransport>(list.Length == 0 ? [Welcoming()] : list);

            Feed = new DashboardFeed(
                new HelloMessage { RunId = "run", Protocol = DashboardProtocol.Version, LaunchId = launchId },
                new DashboardLocator(Path),
                (address, cancellationToken) =>
                {
                    Connects++;
                    if (connect is not null)
                    {
                        return connect(address, cancellationToken);
                    }

                    Current = Transports.Dequeue();
                    return Task.FromResult<IDashboardTransport>(Current);
                },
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

        /// <summary>A feed for a run the dashboard started, as <c>PRECEPT_DASHBOARD_LAUNCH</c> marks one.</summary>
        public static Harness Launched(string launchId, DashboardConnector? connect = null) =>
            new(null, [Welcoming()], launchId, connect);

        public string Path { get; }

        public Queue<FakeTransport> Transports { get; }

        public FakeTransport Current { get; private set; } = null!;

        public DashboardFeed Feed { get; }

        public int Connects { get; private set; }

        public List<string> Lines { get; } = [];

        public void Announce(string token = "secret") =>
            DashboardAddressFile.Write(Path, new DashboardAddress(1234, token, DashboardProtocol.Version, System.Environment.ProcessId, "test"));

        public async Task ConnectAsync()
        {
            Announce();
            await Feed.TickAsync();
            Check.True(Feed.IsConnected, "the feed joined the announced dashboard");
        }

        public static FakeTransport Welcoming()
        {
            var transport = new FakeTransport();
            transport.Reply(new WelcomeMessage { Protocol = DashboardProtocol.Version });
            return transport;
        }
    }

    [Test("A run on CI, or with the dashboard switched off, never looks for one")]
    public void GatedOnSettings()
    {
        static DashboardFeed? Create(PreceptSettings settings) =>
            DashboardFeed.Create(settings, "run-abc", "Acme.Tests", 1, (_, _, _) => Task.CompletedTask, registry: null);

        Check.True(Create(new PreceptSettings { IsContinuousIntegration = true }) is null, "CI never looks");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = false, Dashboard = { Enabled = false } }) is null, "switched off never looks");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = false }) is not null, "a local run looks");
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

    [Test("A dashboard that appears is joined with its token, and the run says where")]
    public async Task JoinsWithTheToken()
    {
        var harness = new Harness();

        await harness.ConnectAsync();

        Check.True(harness.Current.Sent[0] is HelloMessage { Token: "secret", RunId: "run" }, "the token from the file is presented");
        Check.True(harness.Lines.Any(l => l.Contains("http://127.0.0.1:1234/", StringComparison.Ordinal)), "the console says where to look");
        await harness.Feed.CompleteAsync();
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
            harness.Feed.TestFinished(Report(id, PreceptOutcome.Passed), maxAttempts: 1);
        }

        await harness.ConnectAsync();
        await Eventually.Until(() => harness.Current.Sent.OfType<SnapshotMessage>().Count() >= 3, "the snapshot arrives in chunks");

        var chunks = harness.Current.Sent.OfType<SnapshotMessage>().ToList();
        Check.Equal(3, chunks.Count, "2500 rows split into chunks of at most 1000");
        Check.True(chunks.All(c => c.Tests.Count <= 1_000), "no chunk exceeds the row limit");
        Check.Equal(2_500, chunks.Sum(c => c.Tests.Count), "every row arrives, just spread across messages");
        await harness.Feed.CompleteAsync();
    }

    [Test("A refused run says why once and stops looking")]
    public async Task RefusalIsFinal()
    {
        var refusing = new FakeTransport();
        refusing.Reply(new RejectedMessage { Reason = "protocol", Protocol = 7 });
        var harness = new Harness(refusing);

        harness.Announce();
        await harness.Feed.TickAsync();
        File.SetLastWriteTimeUtc(harness.Path, DateTime.UtcNow.AddMinutes(1));
        await harness.Feed.TickAsync();

        Check.False(harness.Feed.IsConnected, "a refused run streams nothing");
        Check.Equal(1, harness.Connects, "and does not ask again");
        Check.Equal(1, harness.Lines.Count(l => l.Contains("protocol 7", StringComparison.Ordinal)), "the console says which versions disagree, once");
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

    [Test("A dashboard that closed the handshake is tried again on a later poll")]
    public async Task FailedHandshakeIsRetried()
    {
        var closing = new FakeTransport();
        closing.Reply(null);
        var harness = new Harness(closing, Harness.Welcoming());

        harness.Announce();
        await harness.Feed.TickAsync();
        Check.False(harness.Feed.IsConnected, "the first handshake got no answer");

        await harness.Feed.TickAsync();
        Check.Equal(2, harness.Connects, "the unchanged file was tried again");
        Check.True(harness.Feed.IsConnected, "and the second handshake was welcomed");
        await harness.Feed.CompleteAsync();
    }

    [Test("A dashboard that never answers is tried three times, then left alone until its file changes")]
    public async Task FailedHandshakesStopAfterThree()
    {
        static FakeTransport Closing()
        {
            var transport = new FakeTransport();
            transport.Reply(null);
            return transport;
        }

        var harness = new Harness(Closing(), Closing(), Closing(), Closing());

        harness.Announce();
        for (var i = 0; i < 6; i++)
        {
            await harness.Feed.TickAsync();
        }

        Check.Equal(DashboardFeed.MaxFailedConnects, harness.Connects, "no fourth try while the file is unchanged");
        Check.Equal(0, harness.Lines.Count, "failed tries print nothing");

        File.SetLastWriteTimeUtc(harness.Path, DateTime.UtcNow.AddMinutes(1));
        await harness.Feed.TickAsync();
        Check.Equal(DashboardFeed.MaxFailedConnects + 1, harness.Connects, "a changed file is tried again");
        await harness.Feed.CompleteAsync();
    }

    [Test("A lost dashboard is looked for again")]
    public async Task ReconnectsAfterALoss()
    {
        var harness = new Harness(Harness.Welcoming(), Harness.Welcoming());
        var context = Context("a");
        harness.Feed.AttemptStarted(context);
        await harness.ConnectAsync();

        harness.Current.FailSends = true;
        context.Log("into the void");

        // The first tick sends the line and the send fails. A later tick notices the closed
        // connection and, in the same pass, reads the unchanged file again and reconnects.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (harness.Connects < 2 && DateTime.UtcNow < deadline)
        {
            await harness.Feed.TickAsync();
            await Task.Delay(10);
        }

        Check.Equal(2, harness.Connects, "the same dashboard file is tried again after a loss");
        Check.True(harness.Feed.IsConnected, "and the run is streaming again");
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
            harness.Announce();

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

    [Test("A launched run that ends before it connects still reaches the dashboard with every row and its summary")]
    public async Task LaunchedRunReachesTheDashboardAtItsEnd()
    {
        var harness = Harness.Launched("launch-1");
        harness.Announce();

        // No tick: the run's tests all finished before the first poll's connect could complete.
        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), maxAttempts: 1);
        harness.Feed.TestStarting(Starting("b"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("b", PreceptOutcome.Failed), maxAttempts: 1);
        await harness.Feed.CompleteAsync();

        Check.Equal(1, harness.Connects, "one connection, made at the end");
        var sent = harness.Current.Sent;
        Check.True(sent[0] is HelloMessage { LaunchId: "launch-1", Token: "secret" }, "the hello names the launch");
        var rows = sent.OfType<SnapshotMessage>().SelectMany(m => m.Tests).ToList();
        Check.Equal("a:Passed,b:Failed", string.Join(",", rows.OrderBy(r => r.TestId).Select(r => $"{r.TestId}:{r.Outcome}")), "every test arrives with its verdict");
        Check.True(sent[^1] is RunFinishedMessage { Passed: 1, Failed: 1 }, "the summary comes last, with the counts");
        Check.True(harness.Current.Disposed, "the socket is closed");
    }

    [Test("A run nobody launched that ends before it connects sends nothing and does not wait")]
    public async Task UnlaunchedRunEndsWithoutConnecting()
    {
        var harness = new Harness();
        harness.Announce();

        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), maxAttempts: 1);
        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.CompleteAsync();

        Check.Equal(0, harness.Connects, "no connection is attempted at the end");
        Check.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"the run ended after {stopwatch.ElapsedMilliseconds} ms");
    }

    [Test("A launched run whose connect is in flight at its end waits for it rather than connecting twice")]
    public async Task LaunchedRunAwaitsTheConnectInFlight()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = Harness.Welcoming();
        var harness = Harness.Launched("launch-1", async (_, cancellationToken) =>
        {
            await release.Task.WaitAsync(cancellationToken);
            return transport;
        });
        harness.Announce();

        harness.Feed.Start();
        await Eventually.Until(() => harness.Connects == 1, "the loop's first poll started connecting");
        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), maxAttempts: 1);

        var completing = harness.Feed.CompleteAsync();
        await Task.Delay(50);
        release.SetResult();
        await completing;

        Check.Equal(1, harness.Connects, "the connect in flight was the one used");
        Check.True(transport.Sent.OfType<SnapshotMessage>().Single().Tests.Single() is { TestId: "a", Outcome: PreceptOutcome.Passed }, "the row arrived");
        Check.Equal(1, transport.Sent.OfType<RunFinishedMessage>().Count(), "and the summary");
    }

    [Test("A launched run's end waits for a dashboard that does not answer only as long as its limit")]
    public async Task LaunchedRunEndIsBounded()
    {
        var harness = Harness.Launched("launch-1", async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        });
        harness.Announce();

        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.CompleteAsync();

        Check.Equal(1, harness.Connects, "the end tried once");
        Check.True(stopwatch.Elapsed >= DashboardFeed.LaunchedConnectTimeout - TimeSpan.FromMilliseconds(100), $"it waited out its limit ({stopwatch.ElapsedMilliseconds} ms)");
        Check.True(stopwatch.Elapsed < DashboardFeed.LaunchedConnectTimeout + TimeSpan.FromSeconds(1), $"and no longer ({stopwatch.ElapsedMilliseconds} ms)");
        Check.False(harness.Feed.IsConnected, "nothing is connected");
    }

    [Test("A launched run connects before its first test, so a failure's message streams in full")]
    public async Task LaunchedRunConnectsBeforeItsFirstTest()
    {
        var harness = Harness.Launched("launch-1");
        harness.Announce();

        await harness.Feed.StartAsync();
        Check.True(harness.Feed.IsConnected, "connected before any test started");

        var context = Context("a");
        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.AttemptStarted(context);
        context.Log("step one");
        harness.Feed.AttemptEnded(context);
        harness.Feed.TestFinished(
            Report("a", PreceptOutcome.Failed, ["step one"]) with { Failure = new InvalidOperationException("the basket was empty") },
            maxAttempts: 1);
        await harness.Feed.CompleteAsync();

        var sent = harness.Current.Sent;
        Check.Equal(1, harness.Connects, "one connection, made at the start");
        Check.True(sent[0] is HelloMessage { LaunchId: "launch-1" }, "the hello names the launch");
        Check.True(sent.OfType<TestStartingMessage>().Any(m => m.TestId == "a"), "the start went out live");
        var finished = sent.OfType<TestFinishedMessage>().Single();
        Check.Equal("the basket was empty", finished.Failure?.Message, "the failure's message reached the dashboard");
        Check.Equal("step one", string.Join("|", finished.Messages), "and the test's log");
        Check.True(sent[^1] is RunFinishedMessage { Failed: 1 }, "the summary comes last");
    }

    [Test("A run nobody launched starts without waiting and without looking for a dashboard that is not announced")]
    public async Task UnlaunchedStartDoesNotWait()
    {
        var harness = new Harness();

        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.StartAsync();
        stopwatch.Stop();
        await harness.Feed.CompleteAsync();

        Check.Equal(0, harness.Connects, "the connector was never called");
        Check.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"the start returned after {stopwatch.ElapsedMilliseconds} ms");
    }

    [Test("A launched run's start waits for a dashboard that does not answer only as long as its limit")]
    public async Task LaunchedStartIsBounded()
    {
        // Hangs on the first connect only, so the run's end connects at once and the test pays for
        // one limit rather than two.
        var calls = 0;
        var transport = Harness.Welcoming();
        var harness = Harness.Launched("launch-1", async (_, cancellationToken) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return transport;
        });
        harness.Announce();

        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.StartAsync();
        stopwatch.Stop();

        Check.False(harness.Feed.IsConnected, "nothing is connected");
        Check.True(stopwatch.Elapsed >= DashboardFeed.LaunchedConnectTimeout - TimeSpan.FromMilliseconds(100), $"it waited out its limit ({stopwatch.ElapsedMilliseconds} ms)");
        Check.True(stopwatch.Elapsed < DashboardFeed.LaunchedConnectTimeout + TimeSpan.FromSeconds(1), $"and no longer ({stopwatch.ElapsedMilliseconds} ms)");
        await harness.Feed.CompleteAsync();
    }

    [Test("A launched run whose connect fails at the start still reaches the dashboard at its end")]
    public async Task LaunchedRunConnectsAtItsEndAfterAFailedStart()
    {
        var calls = 0;
        var transport = Harness.Welcoming();
        var harness = Harness.Launched("launch-1", (_, _) =>
            Interlocked.Increment(ref calls) == 1
                ? Task.FromException<IDashboardTransport>(new IOException("the dashboard is still starting"))
                : Task.FromResult<IDashboardTransport>(transport));
        harness.Announce();

        await harness.Feed.StartAsync();
        Check.False(harness.Feed.IsConnected, "the start could not connect");
        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Failed), maxAttempts: 1);
        await harness.Feed.CompleteAsync();

        Check.Equal(2, harness.Connects, "the end tried again");
        Check.True(transport.Sent.OfType<SnapshotMessage>().SelectMany(m => m.Tests).Single() is { TestId: "a", Outcome: PreceptOutcome.Failed }, "the row arrived");
        Check.True(transport.Sent[^1] is RunFinishedMessage { Failed: 1 }, "and the summary last");
    }

    [Test("A launched run with no dashboard announced starts at once")]
    public async Task LaunchedStartWithoutDashboardDoesNotWait()
    {
        var harness = Harness.Launched("launch-1");

        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.StartAsync();
        stopwatch.Stop();
        await harness.Feed.CompleteAsync();

        Check.Equal(0, harness.Connects, "nothing to connect to");
        Check.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"the start returned after {stopwatch.ElapsedMilliseconds} ms");
    }

    [Test("A launched run stopped while its start waits for the dashboard stops waiting at once")]
    public async Task LaunchedStartFollowsTheRunToken()
    {
        var harness = Harness.Launched("launch-1", async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        });
        harness.Announce();
        using var run = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.StartAsync(run.Token);
        stopwatch.Stop();

        Check.True(stopwatch.Elapsed < DashboardFeed.LaunchedConnectTimeout - TimeSpan.FromSeconds(1), $"Ctrl+C was not held for the connect's limit ({stopwatch.ElapsedMilliseconds} ms)");
        Check.False(harness.Feed.IsConnected, "nothing is connected");
    }

    [Test("A run nobody launched lets a connect in flight at its end finish, and sends its end through it")]
    public async Task UnlaunchedRunFinishesTheConnectInFlight()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = Harness.Welcoming();
        var harness = new HarnessWithConnector(async (_, cancellationToken) =>
        {
            await release.Task.WaitAsync(cancellationToken);
            return transport;
        });
        harness.Announce();

        harness.Feed.Start();
        await Eventually.Until(() => harness.Connects == 1, "the loop's first poll started connecting");
        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), maxAttempts: 1);

        var completing = harness.Feed.CompleteAsync();
        await Task.Delay(50);
        release.SetResult();
        await completing;

        Check.Equal(1, harness.Connects, "the connect in flight was the one used");
        Check.True(transport.Sent.OfType<SnapshotMessage>().Single().Tests.Single() is { TestId: "a", Outcome: PreceptOutcome.Passed }, "the row arrived");
        Check.True(transport.Sent[^1] is RunFinishedMessage { Passed: 1 }, "and the summary, so the dashboard records the run as finished");
    }

    [Test("A run nobody launched waits for a connect in flight only as long as a handshake may take")]
    public async Task UnlaunchedRunEndIsBounded()
    {
        var harness = new HarnessWithConnector(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new UnreachableException();
        });
        harness.Announce();

        harness.Feed.Start();
        await Eventually.Until(() => harness.Connects == 1, "the loop's first poll started connecting");
        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.CompleteAsync();

        Check.True(stopwatch.Elapsed < DashboardFeed.HandshakeTimeout + TimeSpan.FromSeconds(1), $"the end waited {stopwatch.ElapsedMilliseconds} ms");
        Check.False(harness.Feed.IsConnected, "nothing is connected");
    }

    [Test("A run nobody launched, with a dashboard that is not running, ends without waiting")]
    public async Task UnlaunchedRunWithoutDashboardDoesNotWait()
    {
        var harness = new Harness();

        harness.Feed.Start();
        await Task.Delay(50);
        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.CompleteAsync();

        Check.Equal(0, harness.Connects, "nothing was announced");
        Check.True(stopwatch.Elapsed < TimeSpan.FromMilliseconds(500), $"the end took {stopwatch.ElapsedMilliseconds} ms");
    }

    /// <summary>A run nobody launched, with a connector the test controls.</summary>
    private sealed class HarnessWithConnector
    {
        private readonly string _path = Path.Combine(Directory.CreateTempSubdirectory("precept-feed").FullName, "dashboard.json");
        private int _connects;

        public HarnessWithConnector(DashboardConnector connect)
        {
            Feed = new DashboardFeed(
                new HelloMessage { RunId = "run", Protocol = DashboardProtocol.Version },
                new DashboardLocator(_path),
                (address, cancellationToken) =>
                {
                    Interlocked.Increment(ref _connects);
                    return connect(address, cancellationToken);
                },
                (_, _, _) => Task.CompletedTask);
        }

        public DashboardFeed Feed { get; }

        public int Connects => Volatile.Read(ref _connects);

        public void Announce() =>
            DashboardAddressFile.Write(_path, new DashboardAddress(1234, "secret", DashboardProtocol.Version, System.Environment.ProcessId, "test"));
    }
}
