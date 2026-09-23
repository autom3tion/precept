using System.Collections.Concurrent;
using System.Diagnostics;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard connection")]
[TestCategory("unit")]
public class DashboardConnectionTests
{
    private static readonly HelloMessage Hello = new() { Token = "t", Protocol = DashboardProtocol.Version, RunId = "run" };
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private static async Task<(DashboardConnection Connection, FakeTransport Transport)> WelcomedAsync()
    {
        var transport = new FakeTransport();
        transport.Reply(new WelcomeMessage { Protocol = DashboardProtocol.Version });

        var handshake = await DashboardConnection.OpenAsync(transport, Hello, Timeout, CancellationToken.None);
        return (handshake.Connection!, transport);
    }

    [Test("A welcomed run gets a connection, and introduced itself first")]
    public async Task Welcome()
    {
        var (connection, transport) = await WelcomedAsync();

        Check.True(transport.Sent[0] is HelloMessage { Token: "t" }, "the hello, with the token, goes before anything else");
        await connection.DisposeAsync();
    }

    [Test("An unknown message before welcome does not abandon the handshake")]
    public async Task UnknownMessageBeforeWelcomeIsIgnored()
    {
        var transport = new FakeTransport();
        transport.Reply(new DashboardMessage());
        transport.Reply(new WelcomeMessage { Protocol = DashboardProtocol.Version });

        var handshake = await DashboardConnection.OpenAsync(transport, Hello, Timeout, CancellationToken.None);

        Check.True(handshake.Connection is not null, "welcome still arrives, just after the unknown message");
        await handshake.Connection!.DisposeAsync();
    }

    [Test("A rejected run is told why and holds no connection")]
    public async Task Rejected()
    {
        var transport = new FakeTransport();
        transport.Reply(new RejectedMessage { Reason = "protocol", Protocol = 2 });

        var handshake = await DashboardConnection.OpenAsync(transport, Hello, Timeout, CancellationToken.None);

        Check.True(handshake.Connection is null, "a refused run streams nothing");
        Check.Equal("protocol", handshake.Rejection?.Reason, "the reason reaches the run");
        Check.True(transport.Disposed, "the socket is closed");
    }

    [Test("A dashboard that never answers costs the handshake timeout and no more")]
    public async Task NoAnswer()
    {
        var transport = new FakeTransport();
        var stopwatch = Stopwatch.StartNew();

        var handshake = await DashboardConnection.OpenAsync(transport, Hello, TimeSpan.FromMilliseconds(200), CancellationToken.None);

        Check.True(handshake.Connection is null && handshake.Rejection is null, "no connection and no reason");
        Check.True(stopwatch.ElapsedMilliseconds < 2_000, $"gave up after {stopwatch.ElapsedMilliseconds} ms");
    }

    [Test("Posting never waits for a dashboard that has stopped reading")]
    public async Task PostingNeverBlocks()
    {
        var (connection, transport) = await WelcomedAsync();
        transport.Block();

        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 5_000; i++)
        {
            connection.Post(new AttemptStartingMessage { TestId = $"t{i}", Attempt = 2 });
        }

        stopwatch.Stop();

        Check.True(stopwatch.ElapsedMilliseconds < 1_000, $"5000 posts took {stopwatch.ElapsedMilliseconds} ms against a stuck dashboard");
        Check.True(connection.Dropped >= 5_000 - DashboardConnection.QueueCapacity - 1, $"overflow is counted ({connection.Dropped})");

        transport.Release();
        await connection.CompleteAsync(Timeout);
    }

    [Test("Dropped messages are reported to the dashboard")]
    public async Task DropsAreReported()
    {
        var (connection, transport) = await WelcomedAsync();
        transport.Block();

        for (var i = 0; i < DashboardConnection.QueueCapacity + 10; i++)
        {
            connection.Post(new AttemptStartingMessage { TestId = $"t{i}", Attempt = 2 });
        }

        transport.Release();
        await connection.CompleteAsync(Timeout);

        Check.True(connection.Dropped > 0, "the queue overflowed");
        Check.Equal(connection.Dropped, transport.Sent.OfType<DroppedMessage>().Sum(d => d.Count), "every dropped message is accounted for");
    }

    [Test("A dashboard that goes away closes the connection")]
    public async Task TransportFailureCloses()
    {
        var (connection, transport) = await WelcomedAsync();
        transport.FailSends = true;

        connection.Post(new DroppedMessage { Count = 1 });

        await connection.Closed.WaitAsync(Timeout);
        Check.True(connection.Closed.IsCompleted, "the feed can see the connection is gone");
        await connection.DisposeAsync();
    }

    [Test("A stream keeps only its newest unsent frame")]
    public async Task FrameSlotKeepsLatest()
    {
        var (connection, transport) = await WelcomedAsync();
        transport.BlockFrames();

        var first = connection.OfferFrame(1, [1]);           // taken by the pump, stuck in the send
        await Eventually.Until(() => !first.IsCompleted, "the pump is sending the first frame");
        var second = connection.OfferFrame(1, [2]);
        var third = connection.OfferFrame(1, [3]);

        await second.WaitAsync(TimeSpan.FromSeconds(5));
        Check.True(second.IsCompletedSuccessfully, "a replaced frame is let go, not faulted");

        transport.Release();
        await third.WaitAsync(TimeSpan.FromSeconds(5));
        Check.Equal("1,3", string.Join(",", transport.Frames.Select(f => f[0])), "the replaced frame was never sent");
        await connection.DisposeAsync();
    }

    [Test("Events waiting go out before a frame")]
    public async Task EventsBeforeFrames()
    {
        var (connection, transport) = await WelcomedAsync();
        transport.Block();
        transport.BlockFrames();

        connection.Post(new DroppedMessage { Count = 1 });  // the pump takes this and waits
        await Task.Delay(50);
        var frame = connection.OfferFrame(1, [9]);
        connection.Post(new DroppedMessage { Count = 2 });
        transport.Release();

        await frame.WaitAsync(TimeSpan.FromSeconds(5));
        await Eventually.Until(() => transport.Sent.Count >= 2, "both events went out");
        Check.Equal(2, transport.Sent.OfType<DroppedMessage>().Count(), "the queued event was not held behind the frame");
        await connection.DisposeAsync();
    }

    [Test("Dropping a stream's frames lets its waiting source go")]
    public async Task DropFramesReleasesWaiter()
    {
        var (connection, transport) = await WelcomedAsync();
        transport.BlockFrames();

        _ = connection.OfferFrame(1, [1]);
        await Task.Delay(50);
        var waiting = connection.OfferFrame(1, [2]);
        connection.DropFrames(1);

        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Check.True(waiting.IsCompletedSuccessfully, "the source is never left waiting on a stream nobody watches");
        transport.Release();
        await connection.DisposeAsync();
    }

    [Test("Commands from the dashboard reach the run once it starts listening")]
    public async Task CommandsAreDelivered()
    {
        var (connection, transport) = await WelcomedAsync();
        var received = new ConcurrentQueue<DashboardMessage>();

        transport.Reply(new WatchMessage { TestId = "a", Mode = DashboardStreamMode.Thumb });
        connection.StartReceiving(received.Enqueue);

        await Eventually.Until(() => received.Count == 1, "the watch arrived");
        Check.True(received.Single() is WatchMessage { TestId: "a" }, "as the message it was");
        await connection.DisposeAsync();
    }

    [Test("A dashboard that closes its side ends the connection")]
    public async Task DashboardCloseEndsConnection()
    {
        var (connection, transport) = await WelcomedAsync();
        connection.StartReceiving(_ => { });

        transport.Reply(null);

        await connection.Closed.WaitAsync(TimeSpan.FromSeconds(5));
        Check.True(connection.Closed.IsCompleted, "noticed without waiting for the next send");
    }

    [Test("Completing sends what is queued, then closes, then disposes")]
    public async Task CompleteClosesInOrder()
    {
        var (connection, transport) = await WelcomedAsync();
        connection.StartReceiving(_ => { });

        connection.Post(new RunFinishedMessage());
        await connection.CompleteAsync(TimeSpan.FromSeconds(2));

        Check.True(transport.Sent.Any(m => m is RunFinishedMessage), "the last message went out");
        Check.True(transport.Closed, "a close frame was sent");
        Check.True(transport.Disposed, "and the socket disposed");
    }

    [Test("Completing without ever receiving disposes without a close handshake")]
    public async Task CompleteWithoutReceivingSkipsClose()
    {
        var (connection, transport) = await WelcomedAsync();

        connection.Post(new RunFinishedMessage());
        await connection.CompleteAsync(TimeSpan.FromSeconds(2));

        Check.False(transport.Closed, "nobody would have read the close reply");
        Check.True(transport.Disposed, "the transport's own close-and-drain path still runs");
    }

    [Test("A frame offered to a closed connection is let go at once")]
    public async Task FrameAfterCloseCompletes()
    {
        var (connection, _) = await WelcomedAsync();
        await connection.DisposeAsync();

        var frame = connection.OfferFrame(1, [1]);

        Check.True(frame.IsCompletedSuccessfully, "a source must never wait on a connection that is gone");
    }
}
