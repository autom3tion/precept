using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Precept.Dashboard;
using Precept.Dashboard.History;

namespace Precept.Tests;

/// <summary>The real tool with a real store, and a page socket asking it about the past.</summary>
[TestSuite("Dashboard history")]
[TestCategory("unit")]
public class DashboardHistoryServerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-history").FullName, "dashboard.json");

    private static StoredRun Run(string id, int minutesAgo, string project = "/src/Acme.Tests/Acme.Tests.csproj", bool finished = true) => new(
        id, project, "Acme.Tests", "local", "1.2.3", TestCount: 2, MaxParallelism: 4,
        Now.AddMinutes(-minutesAgo), Now.AddMinutes(-minutesAgo).AddSeconds(30), finished, finished ? null : RunWatcher.EndedWithoutFinishing,
        Passed: 1, Failed: 1, Skipped: 0, Inconclusive: 0);

    private static StoredResult Result(string testId, PreceptOutcome outcome = PreceptOutcome.Passed, params string[] artifacts)
    {
        var message = new TestFinishedMessage
        {
            TestId = testId, DisplayName = $"Test {testId}", ClassName = "Acme.CheckoutTests", Outcome = outcome, EndTime = Now,
            Messages = [$"log of {testId}"], Artifacts = [.. artifacts.Select(path => new DashboardArtifact { Path = path, Description = "Screenshot" })],
        };
        return new StoredResult(testId, outcome.ToString(), Now, 5, 1, 1, DashboardProtocol.Serialize(message), artifacts);
    }

    private static Task SendAsync(ClientWebSocket page, object command) =>
        WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(command), CancellationToken.None);

    private static async Task<List<JsonElement>> ReadUntil(ClientWebSocket page, Func<JsonElement, bool> stop)
    {
        var seen = new List<JsonElement>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var bytes = await WebSocketText.ReceiveAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token)
                ?? throw new PreceptAssertionException("the page socket closed");
            var element = JsonDocument.Parse(bytes).RootElement.Clone();
            seen.Add(element);
            if (stop(element))
            {
                return seen;
            }
        }
    }

    private static string Kind(JsonElement message) => message.GetProperty("kind").GetString() ?? "";

    [Test("A page that opens is told the settings, and no past run is pushed at it")]
    public async Task ThePageIsToldTheSettings()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        server.History!.Save(Run("r1", 5), [Result("a")]);

        using var page = await DashboardTestPage.OpenAsync(server);
        var replay = await ReadUntil(page, m => Kind(m) == "replayed");

        var settings = replay.Single(m => Kind(m) == "settings");
        Check.Equal(RunStore.DefaultRetentionDays, settings.GetProperty("retentionDays").GetInt32(), "ninety days until someone says otherwise");
        Check.True(settings.GetProperty("historyKept").GetBoolean(), "and history is being kept");
        Check.False(replay.Any(m => Kind(m) is "session" or "storedSession" or "history"), "a page opens light: the past is sent when it is asked for");
    }

    [Test("History is listed newest first, a page at a time, and by project")]
    public async Task HistoryIsListedInPages()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        for (var i = 0; i < HistoryHub.PageSize + 5; i++)
        {
            server.History!.Save(Run($"r{i:000}", minutesAgo: i), []);
        }

        server.History!.Save(Run("other", 1000, "/src/Other/Other.csproj"), []);
        using var page = await DashboardTestPage.OpenAsync(server);

        await SendAsync(page, new { kind = "history" });
        var first = (await ReadUntil(page, m => Kind(m) == "history")).Last();
        var runs = first.GetProperty("runs").EnumerateArray().ToList();
        Check.Equal(HistoryHub.PageSize, runs.Count, "one page");
        Check.Equal("r000", runs[0].GetProperty("id").GetString()!, "newest first");
        Check.True(first.GetProperty("more").GetBoolean(), "and it says there is more");

        await SendAsync(page, new { kind = "history", before = runs[^1].GetProperty("startTime").GetString() });
        var second = (await ReadUntil(page, m => Kind(m) == "history")).Last();
        Check.Equal(6, second.GetProperty("runs").GetArrayLength(), "the rest: five more of the project and the other project's one");
        Check.False(second.GetProperty("more").GetBoolean(), "and that is all");

        await SendAsync(page, new { kind = "history", path = "/src/Other/Other.csproj" });
        var filtered = (await ReadUntil(page, m => Kind(m) == "history")).Last();
        Check.Equal("other", filtered.GetProperty("runs")[0].GetProperty("id").GetString()!, "one project's runs alone");
        Check.Equal("/src/Other/Other.csproj", filtered.GetProperty("projectPath").GetString()!, "and the answer says which question it answers");
    }

    [Test("A project's recent runs are its newest ten, and no other project's")]
    public async Task RecentRunsOfAProject()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        for (var i = 0; i < 14; i++)
        {
            server.History!.Save(Run($"r{i:00}", minutesAgo: i), []);
        }

        server.History!.Save(Run("other", 1, "/src/Other/Other.csproj"), []);
        using var page = await DashboardTestPage.OpenAsync(server);

        await SendAsync(page, new { kind = "recentRuns", path = "/src/Acme.Tests/Acme.Tests.csproj" });
        var answer = (await ReadUntil(page, m => Kind(m) == "recentRuns")).Last();
        var runs = answer.GetProperty("runs").EnumerateArray().ToList();
        Check.Equal(HistoryHub.RecentCount, runs.Count, "ten, not all fourteen");
        Check.Equal("r00", runs[0].GetProperty("id").GetString()!, "newest first");
        Check.False(runs.Any(r => r.GetProperty("id").GetString() == "other"), "another project's run is not among them");
        Check.Equal("/src/Acme.Tests/Acme.Tests.csproj", answer.GetProperty("projectPath").GetString()!, "and the answer says whose they are");

        await SendAsync(page, new { kind = "recentRuns", path = "/src/Never/Ran.csproj" });
        var none = (await ReadUntil(page, m => Kind(m) == "recentRuns")).Last();
        Check.Equal(0, none.GetProperty("runs").GetArrayLength(), "a project with no runs is answered with none, not left waiting");
    }

    [Test("A past run is sent to the page that asks, as the messages a live run sends")]
    public async Task APastRunIsReplayedToThePageThatAsks()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        server.History!.Save(Run("r1", 5), [Result("a"), Result("b", PreceptOutcome.Failed)]);
        using var page = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(page, m => Kind(m) == "replayed");

        await SendAsync(page, new { kind = "openRun", run = "r1" });
        var seen = await ReadUntil(page, m => Kind(m) == "message" && m.GetProperty("message").GetProperty("type").GetString() == "runFinished");

        Check.Equal("storedSession", Kind(seen[0]), "the run first, marked as one from the store");
        Check.Equal("finished", seen[0].GetProperty("session").GetProperty("status").GetString()!, "with how it ended");
        Check.Equal("testFinished,testFinished,runFinished", string.Join(",", seen.Skip(1).Select(m => m.GetProperty("message").GetProperty("type").GetString())), "then its results and its summary");
        Check.Contains("log of a", seen[1].GetRawText(), "logs included");
    }

    [Test("A run that ended without finishing is opened as one, with no summary")]
    public async Task ACrashedRunIsOpenedAsOne()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        server.History!.Save(Run("crashed", 5, finished: false), [Result("a")]);
        using var page = await DashboardTestPage.OpenAsync(server);

        await SendAsync(page, new { kind = "openRun", run = "crashed" });
        var session = (await ReadUntil(page, m => Kind(m) == "storedSession")).Last().GetProperty("session");

        Check.Equal("disconnected", session.GetProperty("status").GetString()!, "it is not shown as finished");
        Check.Equal(RunWatcher.EndedWithoutFinishing, session.GetProperty("detail").GetString()!, "and says what happened");
    }

    [Test("Asking for a run that is not kept is answered, not ignored")]
    public async Task APrunedRunIsAnswered()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        await SendAsync(page, new { kind = "openRun", run = "long-gone" });
        var gone = (await ReadUntil(page, m => Kind(m) == "runGone")).Last();

        Check.Equal("long-gone", gone.GetProperty("id").GetString()!, "the page can stop waiting and say so");
    }

    [Test("Setting the retention prunes at once and tells every page")]
    public async Task RetentionIsSetAndPrunes()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        server.History!.Save(Run("old", minutesAgo: 60 * 24 * 40), []);
        server.History!.Save(Run("new", 5), []);
        using var page = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(page, m => Kind(m) == "replayed");

        await SendAsync(page, new { kind = "setRetention", days = 7 });
        await SendAsync(page, new { kind = "setRetention", days = 30 });
        var seen = await ReadUntil(page, m => Kind(m) == "historyChanged");

        Check.Equal(30, seen.Single(m => Kind(m) == "settings").GetProperty("retentionDays").GetInt32(), "seven days is not offered, so only thirty was taken");
        Check.False(server.History!.Contains("old"), "a run forty days old went at once");
        Check.True(server.History!.Contains("new"), "a recent one stayed");
    }

    [Test("A stored run's artifact is served only while it exists, and only if that run reported it")]
    public async Task AStoredRunsArtifactIsServedOnlyWhileItExists()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        var folder = Directory.CreateTempSubdirectory("precept-history-artifacts");
        var file = Path.Combine(folder.FullName, "failure.png");
        var neighbour = Path.Combine(folder.FullName, "secret.txt");
        File.WriteAllBytes(file, [1, 2, 3]);
        File.WriteAllText(neighbour, "not reported");
        server.History!.Save(Run("r1", 5), [Result("a", PreceptOutcome.Failed, file)]);
        using var http = DashboardTestPage.Http(server);
        string Url(string run, string path) => $"{server.Address.PageUrl}api/artifact?run={Uri.EscapeDataString(run)}&path={Uri.EscapeDataString(path)}";

        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url("r1", file))).StatusCode, "a past run's file opens, long after the run");
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url("r1", neighbour))).StatusCode, "a file it did not report does not");
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url("r2", file))).StatusCode, "nor does its file under another run");

        File.Delete(file);
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url("r1", file))).StatusCode, "and a file that is gone is gone");
    }

    [Test("Without a store the dashboard still starts, and the page is told why there is no history")]
    public async Task WithoutAStoreThePageIsToldWhy()
    {
        var file = TempFile();

        // A folder where the store's file should be: nothing can open it as a database or replace it.
        Directory.CreateDirectory(Path.Combine(RunStore.PathBeside(file), "in-the-way"));
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        var settings = (await ReadUntil(page, m => Kind(m) == "settings")).Last();
        Check.False(settings.GetProperty("historyKept").GetBoolean(), "history is not being kept");
        Check.True(settings.GetProperty("problem").GetString() is { Length: > 0 }, "and the page can say why");

        await SendAsync(page, new { kind = "history" });
        var history = (await ReadUntil(page, m => Kind(m) == "history")).Last();
        Check.Equal(0, history.GetProperty("runs").GetArrayLength(), "a question about the past still gets an answer");

        var run = await TestRun.StartAsync(server);
        run.Feed.TestFinished(DashboardTestData.Report("a", PreceptOutcome.Passed), 1);
        await run.CompleteAsync();
        await ReadUntil(page, m => Kind(m) == "message" && m.GetProperty("message").GetProperty("type").GetString() == "runFinished");
    }

    [Test("A very large past run arrives whole")]
    public async Task ALargePastRunArrivesWhole()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        var count = UiHub.MaxBacklog + 2_000;

        // Each result as large as one with a real log, so the socket's own buffer cannot swallow the run.
        var json = System.Text.Encoding.UTF8.GetBytes($$"""{"type":"testFinished","testId":"t","messages":["{{new string('x', 2000)}}"]}""");
        server.History!.Save(Run("big", 5), [.. Enumerable.Range(0, count).Select(i => new StoredResult($"t{i}", "Passed", Now, 1, 1, 1, json, []))]);
        using var page = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(page, m => Kind(m) == "replayed");

        await SendAsync(page, new { kind = "openRun", run = "big" });

        // A page that is slow to read, as a browser drawing thousands of rows is: the whole run is
        // queued for it before it has taken any.
        await Task.Delay(1500);
        var seen = await ReadUntil(page, m => Kind(m) == "message" && m.GetProperty("message").GetProperty("type").GetString() == "runFinished");

        Check.Equal(count + 1, seen.Count(m => Kind(m) == "message"), "a page that asked for a run is not closed for being sent it");
    }
}
