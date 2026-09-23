using System.Text;
using System.Text.Json;
using Precept.Dashboard;
using Precept.Dashboard.Projects;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard folder browser, over the wire")]
[TestCategory("unit")]
public class DashboardUxServerTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-ux").FullName, "dashboard.json");

    private static string? Kind(JsonElement m) => m.GetProperty("kind").GetString();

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

    /// <summary>Reads until nothing arrives for <paramref name="window"/>, and returns what it saw.</summary>
    private static async Task<List<JsonElement>> ReadUntilQuiet(System.Net.WebSockets.ClientWebSocket page, TimeSpan window)
    {
        var seen = new List<JsonElement>();
        try
        {
            while (true)
            {
                using var timeout = new CancellationTokenSource(window);
                var bytes = await WebSocketText.ReceiveAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token);
                if (bytes is null)
                {
                    return seen;
                }

                seen.Add(JsonDocument.Parse(bytes).RootElement.Clone());
            }
        }
        catch (OperationCanceledException)
        {
            return seen;
        }
    }

    [Test("Suggestions go only to the page that asked")]
    public async Task SuggestionsAreOnlyForTheAsker()
    {
        var root = Directory.CreateTempSubdirectory("precept-ux-suggest");
        root.CreateSubdirectory("acme");
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var asker = await DashboardTestPage.OpenAsync(server);
        using var other = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(asker, m => Kind(m) == "replayed");
        await ReadUntil(other, m => Kind(m) == "replayed");

        await WebSocketText.SendAsync(asker, JsonSerializer.SerializeToUtf8Bytes(new { kind = "suggestFolders", path = Path.Combine(root.FullName, "ac") }), CancellationToken.None);
        var reply = (await ReadUntil(asker, m => Kind(m) == "folderSuggestions")).Last();

        Check.Equal("acme", reply.GetProperty("names")[0].GetString(), "the asker gets the names");
        await WebSocketText.SendAsync(other, JsonSerializer.SerializeToUtf8Bytes(new { kind = "refresh" }), CancellationToken.None);
        var otherSaw = await ReadUntilQuiet(other, TimeSpan.FromMilliseconds(500));
        Check.False(otherSaw.Any(m => Kind(m) == "folderSuggestions"), "the other page gets nothing");
    }

    [Test("A newer preview cancels the older one, and each reply carries its previewId")]
    public async Task NewerPreviewWins()
    {
        var root = Directory.CreateTempSubdirectory("precept-ux-preview");
        var dir = Path.Combine(root.FullName, "Acme.Tests");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Acme.Tests.csproj"), "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(page, m => Kind(m) == "replayed");

        await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "previewFolder", previewId = "1", path = "/definitely/not/here" }), CancellationToken.None);
        await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "previewFolder", previewId = "2", path = root.FullName }), CancellationToken.None);
        var done = (await ReadUntil(page, m => Kind(m) == "folderPreview" && m.GetProperty("done").GetBoolean() && m.GetProperty("previewId").GetString() == "2")).Last();

        Check.Equal(1, done.GetProperty("count").GetInt32(), "preview 2 found the project");
    }

    [Test("A malformed folder command is ignored and the page stays connected")]
    public async Task MalformedIgnored()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(page, m => Kind(m) == "replayed");

        await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes("""{"kind":"previewFolder","previewId":7}"""), CancellationToken.None);
        await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes("""{"kind":"suggestFolders"}"""), CancellationToken.None);
        await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "suggestFolders", path = "/" }), CancellationToken.None);

        await ReadUntil(page, m => Kind(m) == "folderSuggestions");
    }

    [Test("A page that closes mid-preview leaves no search running")]
    public async Task PageClosedStopsPreview()
    {
        var root = Directory.CreateTempSubdirectory("precept-ux-closed");
        for (var i = 0; i < 300; i++)
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, $"d{i}"));
        }

        var catalog = new ProjectCatalog(
            Path.Combine(root.FullName, CatalogFile.FileName),
            (_, _) => throw new NotSupportedException("The folder preview must never inspect a project."),
            _ => { },
            _ => { });
        var runner = new NullRunner();
        var hub = new ProjectsHub(catalog, _ => { }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, "/home/me/.precept/dashboard.json");

        var id = Guid.NewGuid();
        var page = new UiPage(id, _ => { });
        var task = hub.HandleAsync(new UiCommand("previewFolder", null, null, null, null, root.FullName, null) { PreviewId = "p" }, page, CancellationToken.None);
        hub.PageClosed(id);

        var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(2)));
        Check.True(completed == task, "the preview task finished within 2 seconds of the page closing");
    }

    /// <summary>Never asked to start anything: the preview never touches the launcher or the lister.</summary>
    private sealed class NullRunner : IProcessRunner
    {
        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine) =>
            throw new NotSupportedException("The folder preview must never build or run a project.");
    }
}
