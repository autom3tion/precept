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
        {
            Path = System.IO.Path.Combine(Directory.CreateTempSubdirectory("precept-feed").FullName, "dashboard.json");
            Transports = new Queue<FakeTransport>(transports.Length == 0 ? [Welcoming()] : transports);

            Feed = new DashboardFeed(
                new HelloMessage { RunId = "run", Protocol = DashboardProtocol.Version },
                new DashboardLocator(Path),
                (_, _) =>
                {
                    Connects++;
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
                });
        }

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
            DashboardFeed.Create(settings, "Acme.Tests", 1, (_, _, _) => Task.CompletedTask, registry: null);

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

        Check.True(stopwatch.Elapsed < DashboardFeed.ShutdownGrace + TimeSpan.FromSeconds(1), $"the run ended after {stopwatch.ElapsedMilliseconds} ms");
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
}
