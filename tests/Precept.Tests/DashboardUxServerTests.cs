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
    private readonly List<DirectoryInfo> _dirs = [];

    private DirectoryInfo Root(string prefix) => Track(Directory.CreateTempSubdirectory(prefix));

    private DirectoryInfo Track(DirectoryInfo dir)
    {
        _dirs.Add(dir);
        return dir;
    }

    private string TempFile() =>
        Path.Combine(Root("precept-ux").FullName, "dashboard.json");

    [AfterTest]
    public void Cleanup()
    {
        FolderBrowser.TestFoundHook = null;
        foreach (var dir in _dirs)
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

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
        var root = Root("precept-ux-suggest");
        root.CreateSubdirectory("acme");
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var asker = await DashboardTestPage.OpenAsync(server);
        using var other = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(asker, m => Kind(m) == "replayed");
        await ReadUntil(other, m => Kind(m) == "replayed");

        await WebSocketText.SendAsync(asker, JsonSerializer.SerializeToUtf8Bytes(new { kind = "suggestFolders", path = Path.Combine(root.FullName, "ac") }), CancellationToken.None);
        var reply = (await ReadUntil(asker, m => Kind(m) == "folderSuggestions")).Last();

        Check.Equal("acme", reply.GetProperty("names")[0].GetString(), "the asker gets the names");
        var otherSaw = await ReadUntilQuiet(other, TimeSpan.FromMilliseconds(500));
        Check.False(otherSaw.Any(m => Kind(m) == "folderSuggestions"), "the other page gets nothing");
    }

    [Test("A newer preview cancels the older one, and each reply carries its previewId")]
    public async Task NewerPreviewWins()
    {
        var root = Root("precept-ux-preview");
        var dir = Path.Combine(root.FullName, "Acme.Tests");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Acme.Tests.csproj"), "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(page, m => Kind(m) == "replayed");

        // Preview "1" is held open on the real candidate it found, so it is still in flight when "2" is
        // sent. The hook only blocks the first candidate it sees, so "2" (the same folder) scans through
        // unheld once "1" is superseded. Catching the OperationCanceledException that release.Wait(ct)
        // throws once cancelled, and signalling oneCancelled from there, is what actually proves "1" was
        // cancelled: without it, "1" just stays blocked and sends nothing whether or not anything ever
        // cancelled it, and the test would pass just as well with that cancellation deleted.
        var reachedHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oneCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new SemaphoreSlim(0);
        var blocked = 0;
        FolderBrowser.TestFoundHook = (file, ct) =>
        {
            if (!file.StartsWith(root.FullName, StringComparison.Ordinal) || Interlocked.Exchange(ref blocked, 1) == 1)
            {
                return;
            }

            reachedHold.TrySetResult();
            try
            {
                release.Wait(ct);
            }
            catch (OperationCanceledException)
            {
                oneCancelled.TrySetResult();
                throw;
            }
        };

        try
        {
            await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "previewFolder", previewId = "1", path = root.FullName }), CancellationToken.None);
            await reachedHold.Task.WaitAsync(TimeSpan.FromSeconds(5));

            await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "previewFolder", previewId = "2", path = root.FullName }), CancellationToken.None);
            var seen = await ReadUntil(page, m => Kind(m) == "folderPreview" && m.GetProperty("done").GetBoolean() && m.GetProperty("previewId").GetString() == "2");
            var done = seen.Last();

            Check.Equal(1, done.GetProperty("count").GetInt32(), "preview 2 found the project");
            Check.False(seen.Any(m => Kind(m) == "folderPreview" && m.GetProperty("previewId").GetString() == "1"), "preview 1 sent nothing on the way to preview 2's done");

            var cancelled = await Task.WhenAny(oneCancelled.Task, Task.Delay(TimeSpan.FromSeconds(2)));
            Check.True(cancelled == oneCancelled.Task, "preview 1's scan observed its own cancellation within 2 seconds");

            var after = await ReadUntilQuiet(page, TimeSpan.FromMilliseconds(300));
            Check.False(after.Any(m => Kind(m) == "folderPreview" && m.GetProperty("previewId").GetString() == "1"), "preview 1 never sent anything once superseded, including a done");
        }
        finally
        {
            release.Release();
        }
    }

    [Test("Adding a folder reports its project count and that the search finished")]
    public async Task AddFolderReportsProgress()
    {
        var root = Root("precept-ux-folders");
        var dir = Path.Combine(root.FullName, "Acme.Tests");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Acme.Tests.csproj"), "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(page, m => Kind(m) == "replayed");

        // A null "searching" is left out of the JSON rather than written as null, so "done" means the
        // property is absent, not that it reads as JsonValueKind.Null. The scan merges what it found
        // before it marks itself finished, so the very first "folders" message with no "searching" for
        // this folder already carries the right count - no need to wait for a later, separate message.
        await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "addFolder", path = root.FullName }), CancellationToken.None);
        var seen = await ReadUntil(page, m => Kind(m) == "folders" &&
            m.GetProperty("folders").GetArrayLength() > 0 &&
            !m.GetProperty("folders")[0].TryGetProperty("searching", out _));
        var folder = seen.Last().GetProperty("folders")[0];

        Check.Equal(1, folder.GetProperty("projectCount").GetInt32(), "the one project found");
        Check.True(folder.TryGetProperty("searchedAt", out var searchedAt) && searchedAt.ValueKind != JsonValueKind.Null, "a search time was recorded");
        Check.False(folder.TryGetProperty("searching", out _), "the search is done");
    }

    [Test("The folders message names the home folder, so the page can show paths under it with a tilde")]
    public async Task FoldersCarryHome()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        var folders = (await ReadUntil(page, m => Kind(m) == "folders")).Last();

        Check.Equal(ProjectCatalog.ExpandHome("~"), folders.GetProperty("home").GetString(), "the folder ~ expands to");
    }

    [Test("A folder command that fails still answers with a note, so the page's busy button is released")]
    public async Task FailedFolderCommandAnswers()
    {
        var root = Root("precept-ux-failed");
        var catalog = new ProjectCatalog(Path.Combine(root.FullName, CatalogFile.FileName), (_, _) => throw new NotSupportedException(), _ => { }, _ => { });
        var runner = new NullRunner();
        var sent = new List<byte[]>();
        var hub = new ProjectsHub(catalog, b => { lock (sent) { sent.Add(b); } }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, "/home/me/.precept/dashboard.json", CancellationToken.None);

        // A NUL is legal to type and fully qualified, and Path.GetFullPath throws on it: a real failure
        // inside the catalog rather than a refusal it returns as a note.
        var broken = root.FullName + "/a\0b";
        await Check.ThrowsAsync<ArgumentException>(() => hub.HandleAsync(new UiCommand("addFolder", null, null, null, null, broken, null), CancellationToken.None), "the failure still reaches the caller's log");
        await Check.ThrowsAsync<ArgumentException>(() => hub.HandleAsync(new UiCommand("rescanFolder", null, null, null, null, broken, null), CancellationToken.None), "and for a rescan");

        List<string?> notes;
        lock (sent)
        {
            notes = [.. sent.Select(b => JsonDocument.Parse(b).RootElement).Where(m => Kind(m) == "folders").Select(m => m.TryGetProperty("note", out var n) ? n.GetString() : null)];
        }

        Check.True(notes.Any(n => n?.StartsWith("Could not add the folder: ", StringComparison.Ordinal) == true), "the add answered");
        Check.True(notes.Any(n => n?.StartsWith("Could not search the folder: ", StringComparison.Ordinal) == true), "the rescan answered");
    }

    [Test("Source for a project that is not in the list is refused, to the asker only")]
    public async Task TestSourceForUnknownProject()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var asker = await DashboardTestPage.OpenAsync(server);
        using var other = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(asker, m => Kind(m) == "replayed");
        await ReadUntil(other, m => Kind(m) == "replayed");

        await WebSocketText.SendAsync(asker, JsonSerializer.SerializeToUtf8Bytes(new { kind = "testSource", id = "nope", testId = "N.Tests.Adds", requestId = "r1" }), CancellationToken.None);
        var reply = (await ReadUntil(asker, m => Kind(m) == "testSourceResult")).Last();

        Check.Equal("r1", reply.GetProperty("requestId").GetString(), "correlated");
        Check.False(reply.GetProperty("ok").GetBoolean(), "not ok");
        Check.Equal("This project is not in the list.", reply.GetProperty("problem").GetString(), "problem");
        // DashboardProtocol.Json leaves nulls out, so "no source" is an absent property.
        Check.False(reply.TryGetProperty("source", out var source) && source.ValueKind != JsonValueKind.Null, "no source");
        var otherSaw = await ReadUntilQuiet(other, TimeSpan.FromMilliseconds(500));
        Check.False(otherSaw.Any(m => Kind(m) == "testSourceResult"), "the other page gets nothing");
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
        var root = Root("precept-ux-closed");
        var dir = Path.Combine(root.FullName, "Acme.Tests");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Acme.Tests.csproj"), "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");

        var catalog = new ProjectCatalog(
            Path.Combine(root.FullName, CatalogFile.FileName),
            (_, _) => throw new NotSupportedException("The folder preview must never inspect a project."),
            _ => { },
            _ => { });
        var runner = new NullRunner();
        var hub = new ProjectsHub(catalog, _ => { }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, "/home/me/.precept/dashboard.json", CancellationToken.None);

        var id = Guid.NewGuid();
        var sent = new List<byte[]>();
        var page = new UiPage(id, payload => { lock (sent) { sent.Add(payload); } });

        // Held open on the real candidate, so PageClosed races a scan that is genuinely still running:
        // without the fix this hangs past the 2 s limit instead of finishing early for the wrong reason.
        var reachedHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new SemaphoreSlim(0);
        FolderBrowser.TestFoundHook = (file, ct) =>
        {
            if (!file.StartsWith(root.FullName, StringComparison.Ordinal))
            {
                return;
            }

            reachedHold.TrySetResult();
            release.Wait(ct);
        };

        try
        {
            var task = hub.HandleAsync(new UiCommand("previewFolder", null, null, null, null, root.FullName, null) { PreviewId = "p" }, page, CancellationToken.None);
            await reachedHold.Task.WaitAsync(TimeSpan.FromSeconds(5));

            hub.PageClosed(id);

            var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(2)));
            Check.True(completed == task, "the preview task finished within 2 seconds of the page closing");
            await task;

            List<JsonElement> messages;
            lock (sent)
            {
                messages = [.. sent.Select(b => JsonDocument.Parse(b).RootElement)];
            }

            Check.False(messages.Any(m => Kind(m) == "folderPreview" && m.GetProperty("done").GetBoolean()), "the cancelled preview never finished");
        }
        finally
        {
            // A regression that stops PageClosed from cancelling "p" must fail the assertions above, not
            // leave a thread pool thread blocked on this semaphore for the rest of the run.
            release.Release();
        }
    }

    /// <summary>Never asked to start anything: the preview never touches the launcher or the lister.</summary>
    private sealed class NullRunner : IProcessRunner
    {
        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine) =>
            throw new NotSupportedException("The folder preview must never build or run a project.");
    }
}
