using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

/// <summary>The real tool, a real feed with a fake frame source, and a page socket playing the browser.</summary>
[TestSuite("Dashboard live view")]
[TestCategory("unit")]
public class DashboardLiveViewServerTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-live").FullName, "dashboard.json");

    private static Task SendAsync(ClientWebSocket page, object command) =>
        WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(command), CancellationToken.None);

    /// <summary>Reads until a binary message arrives, skipping the text replay.</summary>
    private static async Task<byte[]> NextFrameAsync(ClientWebSocket page)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var payload = await WebSocketText.ReceiveAnyAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token)
                ?? throw new PreceptAssertionException("the page socket closed before a frame arrived");
            if (!payload.IsText)
            {
                return payload.Bytes;
            }
        }
    }

    [Test("A page's watch starts the run's source, and its frames reach the page")]
    public async Task WatchRoundTrip()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);
        var registry = new LiveViewRegistry();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        var run = await TestRun.StartAsync(server, runId: "run-1", registry: registry, connect: false);
        var feed = run.Feed;
        feed.Start();
        await Eventually.Until(() => feed.IsConnected, "the run connected");

        await SendAsync(page, new { kind = "watch", run = "run-1", testId = "a", name = "", mode = "full" });

        await Eventually.Until(() => source.OnFrame is not null, "the run was told to stream");
        Check.Equal(new PreceptFrameRequest(1280, 70, 15), source.Request!, "in full");
        await source.OnFrame!(FakeFrameSource.Frame(42));

        var message = await NextFrameAsync(page);
        var jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(message);
        using var meta = JsonDocument.Parse(message.AsMemory(4, jsonLength));
        Check.Equal("run-1", meta.RootElement.GetProperty("run").GetString()!, "the page knows whose frame it is");
        Check.Equal("a", meta.RootElement.GetProperty("testId").GetString()!, "which test");
        Check.True(DashboardFrameHeader.TryRead(message.AsSpan(4 + jsonLength), out var header), "the run's header follows");
        Check.Equal((byte)42, message[^1], "then the image, untouched");
        Check.True(header.Sequence == 1, "the first frame of the stream");

        await run.CompleteAsync();
    }

    [Test("Closing the page stops the run's source")]
    public async Task PageCloseStops()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var page = await DashboardTestPage.OpenAsync(server);
        var registry = new LiveViewRegistry();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        var run = await TestRun.StartAsync(server, runId: "run-1", registry: registry, connect: false);
        var feed = run.Feed;
        feed.Start();
        await Eventually.Until(() => feed.IsConnected, "the run connected");
        await SendAsync(page, new { kind = "watch", run = "run-1", testId = "a", name = "", mode = "thumb" });
        await Eventually.Until(() => source.Starts == 1, "started");

        await page.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        page.Dispose();

        await Eventually.Until(() => source.Stops == 1, "a page that went away is not watching any more");
        await run.CompleteAsync();
    }

    [Test("A run that is lost and reached again is sent what the pages are still watching")]
    public async Task ReconnectGetsWatches()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        var registry = new LiveViewRegistry();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        var run = await TestRun.StartAsync(server, runId: "run-1", registry: registry, connect: false);
        var feed = run.Feed;
        feed.Start();
        await Eventually.Until(() => feed.IsConnected, "connected");
        await SendAsync(page, new { kind = "watch", run = "run-1", testId = "a", name = "", mode = "thumb" });
        await Eventually.Until(() => source.Starts == 1, "started");

        // The connection goes, the run does not: its record still says running, so the dashboard's
        // next look reaches it again, and the page that was watching never asked to stop.
        await feed.Connection!.DisposeAsync();

        await Eventually.Until(
            () =>
            {
                server.Runs.Scan();
                return source.Starts == 2;
            },
            "the watch was replayed to the new connection");
        await run.CompleteAsync();
    }

    [Test("A page command that is too large closes only that page")]
    public async Task OversizeCommandClosesPage()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes(new string('x', UiHub.MaxCommandBytes + 1)), CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            while (await WebSocketText.ReceiveAnyAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token) is not null)
            {
            }
        }
        catch (WebSocketException)
        {
            // The dashboard may end the connection without a close frame; either shape means closed.
        }

        using var other = await DashboardTestPage.OpenAsync(server);
        Check.Equal(WebSocketState.Open, other.State, "the dashboard is fine");
    }

    [Test("Nonsense from a page is ignored")]
    public async Task NonsenseIgnored()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes("not json"), CancellationToken.None);
        await SendAsync(page, new { kind = "watch", run = "nope", testId = "a", name = "", mode = "full" });
        await SendAsync(page, new { kind = "dance" });

        var registry = new LiveViewRegistry();
        var run = await TestRun.StartAsync(server, runId: "run-1", registry: registry, connect: false);
        var feed = run.Feed;
        feed.Start();
        await Eventually.Until(() => feed.IsConnected, "a run still connects afterwards");
        Check.Equal(WebSocketState.Open, page.State, "and the page stayed open");
        await run.CompleteAsync();
    }
}
