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
}
