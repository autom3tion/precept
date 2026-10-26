using System.Text.Json;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Run conversation over a pipe")]
[TestCategory("unit")]
public class RunConversationTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-conversation").FullName, "dashboard.json");

    private static HelloMessage Hello(string runId, int protocol = DashboardProtocol.Version) =>
        new() { RunId = runId, Assembly = "Acme.Tests", Protocol = protocol };

    /// <summary>The dashboard connects to the pipe and serves it; the run's end is returned to be driven by hand.</summary>
    private static async Task<(IDashboardTransport Run, Task Served)> MeetAsync(
        DashboardServer server, RunPipe pipe, Func<IReadOnlyList<TestFinishedMessage>>? catchUp = null)
    {
        var channel = await PipeRunChannel.ConnectAsync(pipe.Name, Soon, None)
            ?? throw new PreceptAssertionException("the dashboard could not connect to the run's pipe");
        var served = Task.Run(async () =>
        {
            await using (channel)
            {
                await RunConversation.ServeAsync(channel, server.Store, server.Hub, server.Projects, None, catchUp);
            }
        });

        await pipe.Waiting.WaitAsync(Soon);
        return (pipe.TryTake() ?? throw new PreceptAssertionException("the run was not handed the dashboard"), served);
    }

    private static string Kinds(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return string.Join(",", server.Store.Sessions.Single(s => s.Id == runId).Messages
                .Select(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("type").GetString()));
        }
    }

    private static SessionStatus Status(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return server.Store.Sessions.Single(s => s.Id == runId).Status;
        }
    }

    [Test("A run reached over its pipe is welcomed, and what it sends is stored in order")]
    public async Task ARunOverAPipeIsWelcomed()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        var (run, served) = await MeetAsync(server, pipe);

        var handshake = await DashboardConnection.OpenAsync(run, Hello("piped"), Soon, None);
        Check.True(handshake.Connection is not null, "a run that needs no token is welcomed");

        var connection = handshake.Connection!;
        connection.Post(new TestStartingMessage { TestId = "a", DisplayName = "A", ClassName = "C" });
        connection.Post(new TestFinishedMessage { TestId = "a", DisplayName = "A", ClassName = "C", Outcome = PreceptOutcome.Passed });
        connection.Post(new RunFinishedMessage { Passed = 1 });
        await connection.CompleteAsync(Soon);
        await served.WaitAsync(Soon);

        Check.Equal("testStarting,testFinished,runFinished", Kinds(server, "piped"), "every message arrived, in order");
        Check.Equal(SessionStatus.Finished, Status(server, "piped"), "and the run is shown as finished");
    }

    [Test("A run that goes away without finishing is shown as no longer streaming")]
    public async Task ARunThatVanishesIsDisconnected()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        var (run, served) = await MeetAsync(server, pipe);
        var handshake = await DashboardConnection.OpenAsync(run, Hello("gone"), Soon, None);

        await handshake.Connection!.DisposeAsync();
        await served.WaitAsync(Soon);

        Check.Equal(SessionStatus.Disconnected, Status(server, "gone"), "its end of the pipe closed with no summary");
    }

    [Test("A run speaking another protocol is refused over the pipe, and shown with the reason")]
    public async Task AnotherProtocolIsRefused()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        var (run, served) = await MeetAsync(server, pipe);

        var handshake = await DashboardConnection.OpenAsync(run, Hello("newer", DashboardProtocol.Version + 1), Soon, None);
        await served.WaitAsync(Soon);

        Check.True(handshake.Connection is null, "no stream");
        Check.Equal("protocol", handshake.Rejection?.Reason, "the run is told why");
        Check.Equal(SessionStatus.Rejected, Status(server, "newer"), "and the page shows a refused run");
    }

    [Test("Results the run finished before the dashboard connected are shown first")]
    public async Task EarlierResultsAreCaughtUp()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        TestFinishedMessage[] earlier =
        [
            new() { TestId = "early", DisplayName = "Early", ClassName = "C", Outcome = PreceptOutcome.Failed, Messages = ["its log"] },
        ];
        var (run, served) = await MeetAsync(server, pipe, () => earlier);

        var handshake = await DashboardConnection.OpenAsync(run, Hello("late"), Soon, None);
        handshake.Connection!.Post(new RunFinishedMessage { Failed = 1 });
        await handshake.Connection.CompleteAsync(Soon);
        await served.WaitAsync(Soon);

        Check.Equal("testFinished,runFinished", Kinds(server, "late"), "the earlier result is there, before anything live");
        lock (server.Store.Gate)
        {
            var first = server.Store.Sessions.Single().Messages[0].Json;
            Check.Contains("its log", System.Text.Encoding.UTF8.GetString(first), "with its log");
        }
    }

    [Test("A dashboard that rejoins a run is caught up on what finished in between, once")]
    public async Task ARejoinCatchesUpOnWhatItMissed()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        static TestFinishedMessage Done(string id) => new() { TestId = id, DisplayName = id, ClassName = "C", Outcome = PreceptOutcome.Passed };

        var (firstRun, firstServed) = await MeetAsync(server, pipe, () => [Done("a")]);
        var first = await DashboardConnection.OpenAsync(firstRun, Hello("rejoined"), Soon, None);
        await first.Connection!.DisposeAsync();
        await firstServed.WaitAsync(Soon);

        var (secondRun, secondServed) = await MeetAsync(server, pipe, () => [Done("a"), Done("b")]);
        var second = await DashboardConnection.OpenAsync(secondRun, Hello("rejoined"), Soon, None);
        second.Connection!.Post(new RunFinishedMessage { Passed = 2 });
        await second.Connection.CompleteAsync(Soon);
        await secondServed.WaitAsync(Soon);

        Check.Equal("testFinished,testFinished,runFinished", Kinds(server, "rejoined"), "the test that finished while nobody was connected is there, and the one already known is not repeated");
    }

    [Test("A record that cannot be read for catching up does not cost the live connection")]
    public async Task AFailedCatchUpIsNotTheEnd()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        var (run, served) = await MeetAsync(server, pipe, () => throw new IOException("the results file is being replaced"));

        var handshake = await DashboardConnection.OpenAsync(run, Hello("unreadable"), Soon, None);
        handshake.Connection!.Post(new RunFinishedMessage { Passed = 1 });
        await handshake.Connection.CompleteAsync(Soon);
        await served.WaitAsync(Soon);

        Check.Equal(SessionStatus.Finished, Status(server, "unreadable"), "the run is followed all the same");
    }

    [Test("A watch the pages already hold is sent to the run as soon as it is welcomed")]
    public async Task WatchesReachTheRun()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        using var page = await DashboardTestPage.OpenAsync(server);
        await WebSocketText.SendAsync(
            page,
            JsonSerializer.SerializeToUtf8Bytes(new { kind = "watch", run = "watched", testId = "a", name = "", mode = "full" }),
            None);
        await Task.Delay(200);

        var (run, served) = await MeetAsync(server, pipe);
        var handshake = await DashboardConnection.OpenAsync(run, Hello("watched"), Soon, None);
        var received = new TaskCompletionSource<DashboardMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        handshake.Connection!.StartReceiving(message => received.TrySetResult(message));

        Check.True(await received.Task.WaitAsync(Soon) is WatchMessage { TestId: "a", Mode: "full" }, "commands travel back down the same pipe");

        await handshake.Connection.CompleteAsync(Soon);
        await served.WaitAsync(Soon);
    }

    [Test("Connecting to a pipe nobody holds gives up within its timeout")]
    public async Task ConnectingToNothingGivesUp()
    {
        var started = DateTime.UtcNow;

        var channel = await PipeRunChannel.ConnectAsync("precept-0000000000000000", TimeSpan.FromMilliseconds(300), None);

        Check.True(channel is null, "there is no run there");
        Check.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3), "and finding that out is bounded");
    }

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
}
