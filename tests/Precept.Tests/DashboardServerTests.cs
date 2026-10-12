using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

/// <summary>The real tool, in process on a free port, with a real feed streaming to it.</summary>
[TestSuite("Dashboard server")]
[TestCategory("unit")]
public class DashboardServerTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-server").FullName, "dashboard.json");

    private static SessionView[] Views(DashboardServer server)
    {
        lock (server.Store.Gate)
        {
            return [.. server.Store.Sessions.Select(s => s.View())];
        }
    }

    [Test("The dashboard announces itself, and withdraws when it stops")]
    public async Task AnnouncesItself()
    {
        var file = TempFile();
        var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);

        Check.Equal(server.Address, DashboardAddressFile.TryRead(file), "the file names this dashboard");
        Check.True(server.Address.Port > 0, "a real port was bound");

        await server.DisposeAsync();
        Check.False(File.Exists(file), "a stopped dashboard leaves no file");
    }

    [Test("A run streams its tests to the dashboard")]
    public async Task RunStreams()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var run = await TestRun.StartAsync(server);
        var feed = run.Feed;

        feed.TestStarting(Starting("a"), 1);
        feed.TestFinished(Report("a", PreceptOutcome.Failed), 1);
        await run.CompleteAsync();

        await Eventually.Until(() => Views(server).Any(v => v.Status == SessionStatus.Finished), "the run is shown as finished");

        lock (server.Store.Gate)
        {
            var kinds = server.Store.Sessions.Single().Messages
                .Select(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("type").GetString());
            Check.Equal("snapshot,testStarting,testFinished,runFinished", string.Join(",", kinds), "every message arrived, in order");
        }
    }

    [Test("A run speaking a newer protocol is refused, and the page says which side to update")]
    public async Task NewerProtocolIsShown()
    {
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
    }

    [Test("Another site in the same browser cannot open the page socket")]
    public async Task ForeignOriginIsRefused()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "http://evil.example");

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(DashboardTestPage.UiUri(server), CancellationToken.None),
            "the stream shows whatever the application under test shows");
    }

    [Test("A browser page cannot pretend to be a run")]
    public async Task BrowserCannotBeARun()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Address.Port}");

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(server.Address.RunsUri, CancellationToken.None),
            "runs never carry an Origin, browsers always do");
    }

    [Test("A page that opens late is replayed what it missed")]
    public async Task LatePageIsReplayed()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var run = await TestRun.StartAsync(server);
        var feed = run.Feed;
        feed.TestFinished(Report("a", PreceptOutcome.Passed), 1);
        await run.CompleteAsync();
        await Eventually.Until(() => Views(server).Any(v => v.Status == SessionStatus.Finished), "the run finished");

        using var page = await DashboardTestPage.OpenAsync(server);

        var seen = new StringBuilder();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!seen.ToString().Contains("\"testFinished\"", StringComparison.Ordinal))
        {
            var message = await WebSocketText.ReceiveAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token);
            seen.Append(Encoding.UTF8.GetString(message!)).Append('\n');
        }

        Check.Contains("\"kind\":\"session\"", seen.ToString(), "the page learns about the run first");
        Check.Contains("\"kind\":\"message\"", seen.ToString(), "then gets its messages");
    }

    [Test("A run streams while a page is open, through the feed's own loop")]
    public async Task RunStreamsToAnOpenPage()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);

        // The page first: every earlier test opened it after the run, so no broadcast ever reached a
        // page and a broadcast that threw went unnoticed.
        using var page = await DashboardTestPage.OpenAsync(server);

        var lines = new List<string>();
        var run = await TestRun.StartAsync(server, lines: lines, connect: false);
        var feed = run.Feed;
        feed.Start();
        await Eventually.Until(() => feed.IsConnected, "the loop serves the dashboard that found it");

        feed.TestStarting(Starting("a"), 1);
        feed.TestFinished(Report("a", PreceptOutcome.Passed), 1);
        await run.CompleteAsync();

        await Eventually.Until(() => Views(server).Any(v => v.Status == SessionStatus.Finished), "the run is shown as finished");

        lock (server.Store.Gate)
        {
            var kinds = server.Store.Sessions.Single().Messages
                .Select(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("type").GetString());
            Check.Equal("snapshot,testStarting,testFinished,runFinished", string.Join(",", kinds), "every message was stored");
        }

        lock (lines)
        {
            Check.Equal(0, lines.Count, "a run that is followed says nothing about it");
        }

        var seen = new StringBuilder();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!seen.ToString().Contains("\"runFinished\"", StringComparison.Ordinal))
        {
            var message = await WebSocketText.ReceiveAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token);
            seen.Append(Encoding.UTF8.GetString(message!)).Append('\n');
        }

        Check.Contains("\"testFinished\"", seen.ToString(), "the open page was sent the run live");
    }

    [Test("A run's last messages are not lost when it disposes its socket right away")]
    public async Task LastMessagesSurviveAnImmediateDispose()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var run = await TestRun.StartAsync(server);
        var feed = run.Feed;

        feed.TestStarting(Starting("a"), 1);
        feed.TestFinished(Report("a", PreceptOutcome.Passed), 1);

        // No delay: CompleteAsync posts runFinished and disposes the transport back to back, the way
        // a real run's process exit does. The dashboard must still have read everything by the time
        // the run's own await returns.
        await run.CompleteAsync();

        await Eventually.Until(() => Views(server).Any(v => v.Status == SessionStatus.Finished), "the run is shown as finished");

        lock (server.Store.Gate)
        {
            var kinds = server.Store.Sessions.Single().Messages
                .Select(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("type").GetString());
            Check.Equal("snapshot,testStarting,testFinished,runFinished", string.Join(",", kinds), "nothing sent before disposal was lost");
        }
    }

    [Test("A finished run keeps its verdicts and drops the live log batches they repeat")]
    public async Task FinishedRunDropsLiveLogs()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var run = await TestRun.StartAsync(server);
        var feed = run.Feed;

        var context = Context("a");
        feed.TestStarting(Starting("a"), 1);
        feed.AttemptStarted(context);
        context.Log("one");
        await feed.TickAsync();
        await Eventually.Until(() => Kinds(server).Contains("log"), "the live log reached the dashboard");

        feed.TestFinished(Report("a", PreceptOutcome.Passed, ["one"]), 1);
        feed.TestStarting(Starting("b"), 1);
        feed.TestFinished(Report("b", PreceptOutcome.Failed), 1);
        await run.CompleteAsync();
        await Eventually.Until(() => Views(server).Any(v => v.Status == SessionStatus.Finished), "the run finished");

        Check.Equal(
            "snapshot,testStarting,testFinished,testStarting,testFinished,runFinished",
            string.Join(",", Kinds(server)),
            "no live log is kept, every verdict is, and the order holds");
    }

    [Test("A run that reconnects under the same run id stays running while the new connection is open")]
    public async Task ReconnectKeepsTheSessionRunning()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        var hello = new HelloMessage { RunId = "same", Assembly = "Acme.Tests", Protocol = DashboardProtocol.Version, Token = server.Address.Token };

        using var first = await JoinAsync(server, hello);
        using var second = await JoinAsync(server, hello);

        // A clean close: the dashboard answers it, and its handler for the first socket then ends.
        await first.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await Task.Delay(300);

        Check.Equal(SessionStatus.Running, Views(server).Single().Status, "the old connection's end does not hide the new one");

        await second.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await Eventually.Until(() => Views(server).Single().Status == SessionStatus.Disconnected, "the current connection's end still counts");
    }

    private static async Task<ClientWebSocket> JoinAsync(DashboardServer server, HelloMessage hello)
    {
        var socket = new ClientWebSocket();
        await socket.ConnectAsync(server.Address.RunsUri, CancellationToken.None);
        await WebSocketText.SendAsync(socket, DashboardProtocol.Serialize(hello), CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var reply = await WebSocketText.ReceiveAsync(socket, DashboardProtocol.MaxMessageBytes, timeout.Token);
        Check.True(reply is not null && DashboardProtocol.Deserialize(reply) is WelcomeMessage, "the dashboard welcomed the run");
        return socket;
    }

    private static string[] Kinds(DashboardServer server)
    {
        lock (server.Store.Gate)
        {
            return [.. server.Store.Sessions.Single().Messages
                .Select(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("type").GetString() ?? "")];
        }
    }

    [Test("The sessions endpoint lists the runs")]
    public async Task SessionsEndpoint()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = DashboardTestPage.Http(server);

        var body = await http.GetStringAsync($"http://127.0.0.1:{server.Address.Port}/api/sessions");

        Check.Equal("[]", body, "no runs yet");
    }

    [Test("A request rebound to another host is refused before any endpoint runs")]
    public async Task RehoundRequestIsRefused()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{server.Address.Port}/api/sessions");
        request.Headers.Host = $"evil.example:{server.Address.Port}";

        var response = await http.SendAsync(request);

        Check.Equal(HttpStatusCode.BadRequest, response.StatusCode, "a rebound Host is refused, whatever endpoint it names");
    }
}
