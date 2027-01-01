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

    [Test("A folder's listing goes only to the page that asked, and says which question it answers")]
    public async Task ListingIsOnlyForTheAsker()
    {
        var root = Root("precept-ux-browse");
        root.CreateSubdirectory("acme");
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var asker = await DashboardTestPage.OpenAsync(server);
        using var other = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(asker, m => Kind(m) == "replayed");
        await ReadUntil(other, m => Kind(m) == "replayed");

        await WebSocketText.SendAsync(asker, JsonSerializer.SerializeToUtf8Bytes(new { kind = "browseFolder", path = root.FullName }), CancellationToken.None);
        var reply = (await ReadUntil(asker, m => Kind(m) == "folderListing")).Last();

        Check.Equal(root.FullName, reply.GetProperty("path").GetString(), "the path as it was asked, so a late answer can be told from the one waited for");
        Check.Equal("acme", reply.GetProperty("listing").GetProperty("folders")[0].GetProperty("name").GetString(), "with the folder's folders");
        var otherSaw = await ReadUntilQuiet(other, TimeSpan.FromMilliseconds(500));
        Check.False(otherSaw.Any(m => Kind(m) == "folderListing"), "the other page gets nothing");

        await WebSocketText.SendAsync(asker, JsonSerializer.SerializeToUtf8Bytes(new { kind = "browseFolder", path = "" }), CancellationToken.None);
        var home = (await ReadUntil(asker, m => Kind(m) == "folderListing")).Last();
        Check.True(home.GetProperty("listing").GetProperty("folder").GetString() is { Length: > 0 }, "an empty path is answered with the home folder, not ignored");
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
        var hub = new ProjectsHub(catalog, b => { lock (sent) { sent.Add(b); } }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);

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
        await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes("""{"kind":"testSource"}"""), CancellationToken.None);
        await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes("""{"kind":"testSource","id":"p","requestId":"r"}"""), CancellationToken.None);
        await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes("""{"kind":"testSource","id":5,"testId":["t"],"requestId":true}"""), CancellationToken.None);
        await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "suggestFolders", path = "/" }), CancellationToken.None);

        var seen = await ReadUntil(page, m => Kind(m) == "folderSuggestions");
        Check.False(seen.Any(m => Kind(m) == "testSourceResult"), "a testSource without its ids is not answered");
    }

    [Test("A refused rescan's note reaches the open pages, and a page that connects later is not replayed it")]
    public async Task RefusedNoteIsNotReplayed()
    {
        var root = Root("precept-ux-note");
        var runner = new NullRunner();
        var sent = new List<byte[]>();
        var gate = new Lock();
        var catalog = new ProjectCatalog(Path.Combine(root.FullName, CatalogFile.FileName), (_, _) => throw new NotSupportedException(), _ => { }, _ => { });
        var hub = new ProjectsHub(catalog, b => { lock (sent) { sent.Add(b); } }, new TestLister(runner, () => Path.GetTempFileName()), gate, runner, CancellationToken.None);

        await hub.HandleAsync(new UiCommand("rescanFolder", null, null, null, null, root.FullName, null), CancellationToken.None);

        JsonElement answered;
        lock (sent)
        {
            answered = JsonDocument.Parse(sent.Last()).RootElement;
        }

        Check.Equal("This folder is not on the list.", answered.GetProperty("note").GetString(), "the open pages hear the refusal");

        List<byte[]> replay;
        lock (gate)
        {
            replay = [.. hub.Replay()];
        }

        var folders = replay.Select(b => JsonDocument.Parse(b).RootElement).Single(m => Kind(m) == "folders");
        Check.False(folders.TryGetProperty("note", out var note) && note.ValueKind != JsonValueKind.Null, "the replay carries no note");
    }

    [Test("A search's progress reaches the pages at most once every 200 ms, and its end at once and last")]
    public async Task FolderProgressIsThrottled()
    {
        var root = Root("precept-ux-throttle");
        var sent = new List<(long At, JsonElement Message)>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        ProjectsHub? hub = null;
        var catalog = new ProjectCatalog(Path.Combine(root.FullName, CatalogFile.FileName), (_, _) => throw new NotSupportedException(), _ => { }, _ => { }, () => hub?.FoldersChanged());
        var runner = new NullRunner();
        hub = new ProjectsHub(catalog, b =>
        {
            lock (sent)
            {
                sent.Add((clock.ElapsedMilliseconds, JsonDocument.Parse(b).RootElement.Clone()));
            }
        }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);

        var searching = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new SemaphoreSlim(0);
        catalog.SearchStartedHook = (_, ct) =>
        {
            searching.TrySetResult();
            release.Wait(ct);
        };

        var add = catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        long releasedAt;
        try
        {
            await searching.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // What a big tree's scan does: a progress report every few milliseconds, for over a second.
            for (var i = 0; i < 120; i++)
            {
                hub.FoldersChanged();
                await Task.Delay(10);
            }

            // Let go just after a progress message went out, so the throttle window is freshly open
            // when the search finishes.
            int before;
            lock (sent)
            {
                before = sent.Count;
            }

            for (var i = 0; i < 100 && before == CountOf(sent); i++)
            {
                hub.FoldersChanged();
                await Task.Delay(2);
            }
        }
        finally
        {
            releasedAt = clock.ElapsedMilliseconds;
            release.Release();
        }

        await add;
        await Task.Delay(400);

        List<(long At, JsonElement Message)> folders;
        lock (sent)
        {
            folders = [.. sent.Where(s => Kind(s.Message) == "folders")];
        }

        static bool IsSearching(JsonElement m) => m.GetProperty("folders").EnumerateArray().Any(f => f.TryGetProperty("searching", out var s) && s.ValueKind != JsonValueKind.Null);

        var progress = folders.Where(f => IsSearching(f.Message)).ToList();
        Check.True(progress.Count >= 3, $"progress kept arriving during the burst ({progress.Count} messages)");

        // TickCount64, which the throttle reads, and the Stopwatch can disagree by a tick either way.
        var gaps = progress.Zip(progress.Skip(1), (a, b) => b.At - a.At).ToList();
        Check.True(gaps.All(g => g >= 180), $"no two progress messages closer than 200 ms (gaps: {string.Join(", ", gaps)})");

        var last = folders.Last();
        Check.False(IsSearching(last.Message), "the finished state is the last message");
        // Generous, for a thread-pool-starved agent: what it rules out is a finish held back by the
        // throttle indefinitely, or sent only by a later progress report that never comes.
        var sinceRelease = last.At - releasedAt;
        Check.True(sinceRelease < 1000, $"and it was sent at once ({sinceRelease} ms after the search was let go)");
    }

    private static int CountOf<T>(List<T> list)
    {
        lock (list)
        {
            return list.Count;
        }
    }

    [Test("Source asked for before the project is listed says the listing is still coming")]
    public async Task SourceBeforeListing()
    {
        var (catalog, id) = await KnownProject();
        var runner = new NullRunner();
        var hub = new ProjectsHub(catalog, _ => { }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);

        var reply = await AskSource(hub, id, "t1");

        Check.False(reply.GetProperty("ok").GetBoolean(), "not ok");
        Check.Equal("The tests are still being listed.", reply.GetProperty("problem").GetString(), "problem");
    }

    [Test("Source that throws while it is read is still answered")]
    public async Task SourceThatThrowsIsAnswered()
    {
        var (catalog, id) = await KnownProject();
        var runner = new ListingRunner(@"Bad\u0000.cs");
        var hub = new ProjectsHub(catalog, _ => { }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);
        await hub.HandleAsync(new UiCommand("refreshProject", null, null, null, null, null, id), CancellationToken.None);

        var reply = await AskSource(hub, id, "t1");

        Check.False(reply.GetProperty("ok").GetBoolean(), "not ok");
        Check.Equal("The source could not be read.", reply.GetProperty("problem").GetString(), "problem");
    }

    private static async Task<JsonElement> AskSource(ProjectsHub hub, string id, string testId)
    {
        var sent = new List<byte[]>();
        var page = new UiPage(Guid.NewGuid(), b => { lock (sent) { sent.Add(b); } });
        await hub.HandleAsync(new UiCommand("testSource", null, testId, null, null, null, id) { RequestId = "r1" }, page, CancellationToken.None);
        lock (sent)
        {
            return JsonDocument.Parse(sent.Single()).RootElement.Clone();
        }
    }

    private async Task<(ProjectCatalog Catalog, string Id)> KnownProject()
    {
        var dir = Root("precept-ux-source");
        var project = Path.Combine(dir.FullName, "Acme.Tests.csproj");
        File.WriteAllText(project, "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
        var catalog = new ProjectCatalog(
            Path.Combine(Root("precept-ux-source-home").FullName, CatalogFile.FileName),
            (_, _) => Task.FromResult(new ProjectFacts("Acme.Tests", "0.13.0", "local", "default", ["local"], "/out/a.dll", ["net10.0"])),
            _ => { },
            _ => { });
        await catalog.AddFolderAsync(Path.GetDirectoryName(project)!, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.SingleOrDefault()?.State == ProjectState.Ready, "the project is inspected");
        return (catalog, catalog.Projects.Single().Id);
    }

    /// <summary>Builds nothing, and answers the listing request with one test whose file is <c>file</c>, written into the JSON as it is.</summary>
    private sealed class ListingRunner(string file) : IProcessRunner
    {
        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine)
        {
            var at = spec.Arguments.ToList().IndexOf("--precept-list-tests-json");
            if (at >= 0)
            {
                File.WriteAllText(spec.Arguments[at + 1], $$"""
                    { "preceptVersion": "0.13.0", "tests": [ { "id": "t1", "name": "Pays", "suite": "Checkout", "className": "Acme.Checkout", "tags": [], "file": "{{file}}", "line": 1, "maxAttempts": 1 } ] }
                    """);
            }

            return new Done();
        }

        private sealed class Done : IRunningProcess
        {
            public int Id => 0;

            public Task<int> Exited { get; } = Task.FromResult(0);

            public void Kill()
            {
            }
        }
    }

    [Test("A preview asked for by a page that has already closed searches nothing")]
    public async Task ClosedPageStartsNoPreview()
    {
        var root = Root("precept-ux-closed");
        var dir = Path.Combine(root.FullName, "Acme.Tests");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Acme.Tests.csproj"), "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
        var runner = new NullRunner();
        var catalog = new ProjectCatalog(Path.Combine(root.FullName, CatalogFile.FileName), (_, _) => throw new NotSupportedException(), _ => { }, _ => { });
        var hub = new ProjectsHub(catalog, _ => { }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);
        var sent = new List<string?>();
        var command = new UiCommand("previewFolder", null, null, null, null, root.FullName, null) { PreviewId = "1" };
        UiPage Page(Guid id) => new(id, bytes => { lock (sent) { sent.Add(Kind(JsonDocument.Parse(bytes).RootElement)); } });

        // The page's socket can close between its command being read and being run.
        var closed = Guid.NewGuid();
        hub.PageClosed(closed);
        await hub.HandleAsync(command, Page(closed), CancellationToken.None);
        Check.Equal(0, sent.Count, "nobody is left to read the answer, so the disk is not searched");

        await hub.HandleAsync(command, Page(Guid.NewGuid()), CancellationToken.None);
        Check.True(sent.Count > 0, "a page that is open is answered");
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
        var hub = new ProjectsHub(catalog, _ => { }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);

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
