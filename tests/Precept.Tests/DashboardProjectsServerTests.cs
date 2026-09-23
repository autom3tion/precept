using System.Text;
using System.Text.Json;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard projects")]
[TestCategory("unit")]
public class DashboardProjectsServerTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-projects").FullName, "dashboard.json");

    private static async Task<List<JsonElement>> ReadUntil(System.Net.WebSockets.ClientWebSocket page, Func<JsonElement, bool> stop)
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

    [Test("Adding a folder from the page lists its project on every open page")]
    public async Task AddFolderFromPage()
    {
        var root = Directory.CreateTempSubdirectory("precept-projects-root");
        Directory.CreateDirectory(Path.Combine(root.FullName, "Acme.Tests"));
        File.WriteAllText(Path.Combine(root.FullName, "Acme.Tests", "Acme.Tests.csproj"),
            "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");

        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "addFolder", path = root.FullName }), CancellationToken.None);

        var seen = await ReadUntil(page, m => m.GetProperty("kind").GetString() == "project");
        var project = seen.Last().GetProperty("project");
        Check.True(project.GetProperty("path").GetString()!.EndsWith("Acme.Tests.csproj", StringComparison.Ordinal), "the project is listed");
    }

    [Test("A page's replay ends with replayed, after the catalog and the runs")]
    public async Task ReplayEndsWithReplayed()
    {
        var dir = Directory.CreateTempSubdirectory("precept-projects-replay");
        var csproj = Path.Combine(dir.FullName, "Run.Tests.csproj");
        File.WriteAllText(csproj, "<Project />");
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);

        var feed = new DashboardFeed(
            new HelloMessage { RunId = "r", Protocol = DashboardProtocol.Version, ProjectPath = csproj },
            new DashboardLocator(file), WebSocketTransport.ConnectAsync, (_, _, _) => Task.CompletedTask);
        await feed.TickAsync();
        await Eventually.Until(
            () => { lock (server.Store.Gate) { return server.Store.Sessions.Any(); } },
            "the run is known before the page opens");

        using var page = await DashboardTestPage.OpenAsync(server);
        var seen = await ReadUntil(page, m => m.GetProperty("kind").GetString() == "replayed");
        var kinds = seen.Select(m => m.GetProperty("kind").GetString()).ToList();

        Check.Equal("folders", kinds[0], "the catalog comes first");
        Check.True(kinds.Contains("session"), "the run was replayed");
        Check.True(kinds.IndexOf("session") < kinds.IndexOf("replayed"), "and replayed comes after it");
        Check.Equal(1, kinds.Count(k => k == "replayed"), "once");
        await feed.CompleteAsync();
    }

    [Test("A run that connects is learned as a project")]
    public async Task RunIsLearned()
    {
        var dir = Directory.CreateTempSubdirectory("precept-projects-run");
        var csproj = Path.Combine(dir.FullName, "Run.Tests.csproj");
        File.WriteAllText(csproj, "<Project />");
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        var feed = new DashboardFeed(
            new HelloMessage { RunId = "r", Protocol = DashboardProtocol.Version, ProjectPath = csproj },
            new DashboardLocator(file), WebSocketTransport.ConnectAsync, (_, _, _) => Task.CompletedTask);
        await feed.TickAsync();

        var seen = await ReadUntil(page, m => m.GetProperty("kind").GetString() == "project");
        Check.Equal("run", seen.Last().GetProperty("project").GetProperty("source").GetString()!, "learned from the run");
        await feed.CompleteAsync();
    }
}
