namespace Precept.Tests;

[TestSuite("Project catalog")]
[TestCategory("unit")]
public class ProjectCatalogTests
{
    private const string Precept = "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>";
    private const string Plain = "<Project><ItemGroup><PackageReference Include=\"xunit\" /></ItemGroup></Project>";

    private readonly List<DirectoryInfo> _roots = [];

    private DirectoryInfo Root()
    {
        var root = Directory.CreateTempSubdirectory("precept-catalog");
        _roots.Add(root);
        return root;
    }

    [AfterTest]
    public void DeleteRoots()
    {
        foreach (var root in _roots)
        {
            try
            {
                root.Delete(recursive: true);
            }
            catch (IOException)
            {
                // An inspection still in flight may be holding a file; the temp folder is cleaned eventually.
            }
        }
    }

    private static string Project(DirectoryInfo root, string relative, string text = Precept)
    {
        var path = Path.Combine(root.FullName, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static Task<ProjectFacts> Facts(string path, CancellationToken _) =>
        Task.FromResult(new ProjectFacts(Path.GetFileNameWithoutExtension(path), "0.12.0", "local", "default", ["local", "staging"], "", ["net10.0"]));

    private static (ProjectCatalog Catalog, List<ProjectView> Changes) Catalog(
        DirectoryInfo home, ProjectInspect? inspect = null, List<string>? removed = null, Action? foldersChanged = null)
    {
        var changes = new List<ProjectView>();
        var catalog = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName),
            inspect ?? Facts,
            v => { lock (changes) { changes.Add(v); } },
            id => { if (removed is not null) { lock (removed) { removed.Add(id); } } },
            foldersChanged);
        return (catalog, changes);
    }

    private static ProjectInspect Counting(Func<int, Task<ProjectFacts>> answer, StrongBox<int> calls) =>
        (path, ct) => answer(Interlocked.Increment(ref calls.Value));

    private static async Task Settled(ProjectCatalog catalog, string because) =>
        await Eventually.Until(() => catalog.Projects.Count > 0 && catalog.Projects.All(p => p.State != ProjectState.Inspecting), because);

    [Test("A folder scan finds Precept projects and nothing else")]
    public void ScanFindsCandidates()
    {
        var root = Root();
        var a = Project(root, "Acme/Acme.Tests/Acme.Tests.csproj");
        Project(root, "Acme/Acme.Web/Acme.Web.csproj", Plain);
        Project(root, "Acme/Acme.Tests/bin/Debug/Copy.csproj");
        Project(root, "Acme/.hidden/Hidden.csproj");
        Project(root, "node_modules/x/X.csproj");

        var result = ProjectScanner.Scan(root.FullName, CancellationToken.None);

        Check.Equal(a, result.Projects.Single(), "only the real test project");
        Check.True(result.Note is null, "no limit was hit");
    }

    [Test("A scan stops at the depth and count limits with a note")]
    public void ScanLimits()
    {
        var root = Root();
        var deep = string.Join('/', Enumerable.Range(0, ProjectScanner.MaxDepth + 2).Select(i => $"d{i}"));
        Project(root, $"{deep}/Deep.csproj");
        for (var i = 0; i <= ProjectScanner.MaxCandidates; i++)
        {
            Project(root, $"many/p{i}/P{i}.csproj");
        }

        var result = ProjectScanner.Scan(root.FullName, CancellationToken.None);

        Check.Equal(ProjectScanner.MaxCandidates, result.Projects.Count, "stopped at the cap");
        Check.Contains("500", result.Note ?? "", "and said so");
        Check.False(result.Projects.Any(p => p.EndsWith("Deep.csproj", StringComparison.Ordinal)), "too deep is not searched");
    }

    [Test("Adding a folder lists its projects and remembers the folder across restarts")]
    public async Task FolderPersists()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var (catalog, _) = Catalog(home);
        await catalog.StartAsync(CancellationToken.None);

        Check.True(await catalog.AddFolderAsync(root.FullName, CancellationToken.None) is null, "accepted");
        await Eventually.Until(() => catalog.Projects.Any(p => p.State == ProjectState.Ready), "inspected");

        var (again, _) = Catalog(home);
        await again.StartAsync(CancellationToken.None);
        Check.Equal(root.FullName, again.Folders.Single(), "the folder is remembered");
        Check.Equal(project, again.Projects.Single().Path, "and its project found again");
    }

    [Test("A relative or missing folder is refused with a reason")]
    public async Task BadFolderRefused()
    {
        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);

        Check.True(await catalog.AddFolderAsync("relative/path", CancellationToken.None) is { } a && a.Length > 0, "relative");
        Check.True(await catalog.AddFolderAsync("/definitely/not/here", CancellationToken.None) is { } b && b.Length > 0, "missing");
        Check.Equal(0, catalog.Folders.Count, "nothing stored");
    }

    [Test("A removed project stays removed on refresh and comes back when its folder is added again")]
    public async Task AddingTheFolderRestores()
    {
        var root = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var calls = new StrongBox<int>();
        var (catalog, changes) = Catalog(Root(), Counting(_ => Facts(project, CancellationToken.None), calls));
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Settled(catalog, "inspected");

        catalog.RemoveProject(catalog.Projects.Single().Id);
        await catalog.RefreshAsync(CancellationToken.None);
        Check.Equal(0, catalog.Projects.Count, "a scan does not undo the removal");

        lock (changes)
        {
            changes.Clear();
        }

        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Settled(catalog, "back and inspected again");

        Check.Equal(project, catalog.Projects.Single().Path, "adding the folder asks for its projects");
        Check.Equal(2, calls.Value, "and the restored project was inspected again");
        lock (changes)
        {
            Check.True(changes.Any(v => v.Path == project), "the page is told it is back");
        }
    }

    [Test("A folder written with ~ is read from the home folder")]
    public async Task TildeIsHome()
    {
        var home = Path.Combine(Path.GetTempPath(), "someone");
        Check.Equal(home, ProjectCatalog.ExpandHome("~", home), "~ alone");
        Check.Equal(Path.Combine(home, "dev", "tests"), ProjectCatalog.ExpandHome("~/dev/tests", home), "a leading ~/");
        Check.Equal("~other/dev", ProjectCatalog.ExpandHome("~other/dev", home), "another user's ~ is not guessed at");
        Check.Equal("/srv/a~/b", ProjectCatalog.ExpandHome("/srv/a~/b", home), "a ~ further in is a name");

        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);
        var missing = $"precept-missing-{Guid.NewGuid():N}";
        var note = await catalog.AddFolderAsync("~/" + missing, CancellationToken.None);
        var expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), missing);
        Check.Contains(expected, note ?? "", "expanded before it was checked, so it is refused as missing, not as relative");
    }

    [Test("A scan searches eight folders deep and no further")]
    public void ScanDepth()
    {
        var root = Root();
        var eight = Project(root, string.Join('/', Enumerable.Range(0, 8).Select(i => $"d{i}")) + "/Eight.csproj");
        Project(root, string.Join('/', Enumerable.Range(0, 9).Select(i => $"e{i}")) + "/Nine.csproj");

        var result = ProjectScanner.Scan(root.FullName, CancellationToken.None);

        Check.Equal(eight, result.Projects.Single(), "depth 8 is found, depth 9 is not");
    }

    [Test("Removing a folder drops only the projects nothing else lists")]
    public async Task RemoveFolderDropsItsProjects()
    {
        var root = Root();
        var removed = new List<string>();
        var own = Project(root, "Own.Tests/Own.Tests.csproj");
        var covered = Project(root, "sub/Covered.Tests/Covered.Tests.csproj");
        var learned = Project(root, "Learned.Tests/Learned.Tests.csproj");

        // Nothing learns a project from a run any more, but a list saved by a dashboard that did
        // still holds such entries, and they are kept as they were.
        var home = Root();
        CatalogFile.Write(Path.Combine(home.FullName, CatalogFile.FileName), new CatalogData([], [new CatalogEntry(learned, ProjectSource.Run, false, null)]));
        var (catalog, _) = Catalog(home, removed: removed);
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await catalog.AddFolderAsync(Path.Combine(root.FullName, "sub"), CancellationToken.None);
        await Settled(catalog, "inspected");

        catalog.RemoveFolder(root.FullName);

        Check.Equal(string.Join(",", new[] { learned, covered }.Order(StringComparer.Ordinal)),
            string.Join(",", catalog.Projects.Select(p => p.Path)), "a project an earlier dashboard learned from a run stays, and so does the one another folder covers");
        Check.Equal(ProjectInspector.IdFor(own), removed.Single(), "the folder's own project is gone, and the page is told");
    }

    [Test("A project whose file was deleted is dropped on refresh")]
    public async Task DeletedProjectDropped()
    {
        var root = Root();
        var removed = new List<string>();
        var project = Project(root, "Gone.Tests/Gone.Tests.csproj");
        var (catalog, _) = Catalog(Root(), removed: removed);
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Settled(catalog, "inspected");

        File.Delete(project);
        await catalog.RefreshAsync(CancellationToken.None);

        Check.Equal(0, catalog.Projects.Count, "no longer listed");
        Check.Equal(ProjectInspector.IdFor(project), removed.Single(), "and the page is told");
    }

    [Test("A refresh inspects again only what changed, including shared props")]
    public async Task RefreshUsesTheCache()
    {
        var root = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var props = Path.Combine(root.FullName, "Directory.Packages.props");
        File.WriteAllText(props, "<Project />");
        var calls = new StrongBox<int>();
        var (catalog, _) = Catalog(Root(), Counting(_ => Facts(project, CancellationToken.None), calls));
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Settled(catalog, "inspected");

        await catalog.RefreshAsync(CancellationToken.None);
        await Settled(catalog, "refreshed");
        Check.Equal(1, calls.Value, "nothing changed, so nothing was inspected again");

        File.SetLastWriteTimeUtc(props, DateTime.UtcNow.AddMinutes(1));
        await catalog.RefreshAsync(CancellationToken.None);
        await Settled(catalog, "refreshed after the props changed");
        Check.Equal(2, calls.Value, "a newer Directory.Packages.props is a reason to look again");
    }

    [Test("Overlapping folders retry a failed inspection only once per refresh")]
    public async Task RefreshChecksEachProjectOnce()
    {
        var root = Root();
        var child = root.CreateSubdirectory("child");
        var calls = new StrongBox<int>();
        using var failed = new ManualResetEventSlim();
        var catalog = new ProjectCatalog(
            Path.Combine(Root().FullName, CatalogFile.FileName),
            Counting(_ => Task.FromException<ProjectFacts>(new InvalidOperationException("not restored")), calls),
            view =>
            {
                if (view.State == ProjectState.Error)
                {
                    failed.Set();
                }
            },
            _ => { });
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await catalog.AddFolderAsync(child.FullName, CancellationToken.None);
        Project(child, "A.csproj");

        // A busy inspection would mask a duplicate request. Let it fail before the second scan.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        catalog.SearchStartedHook = (path, ct) =>
        {
            if (path == child.FullName)
            {
                failed.Wait(ct);
            }
        };

        await catalog.RefreshAsync(timeout.Token);
        await Settled(catalog, "the failed inspection completed");
        Check.Equal(1, calls.Value, "the child scan and the final pass both skip the project already checked");
    }

    [Test("A failed inspection is tried again on the next refresh")]
    public async Task ErrorIsNotCached()
    {
        var root = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var calls = new StrongBox<int>();
        var (catalog, _) = Catalog(Root(), Counting(
            call => call == 1 ? Task.FromException<ProjectFacts>(new InvalidOperationException("not restored")) : Facts(project, CancellationToken.None),
            calls));
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.Any(p => p.State == ProjectState.Error), "failed first");

        await catalog.RefreshAsync(CancellationToken.None);

        await Eventually.Until(() => catalog.Projects.Any(p => p.State == ProjectState.Ready), "inspected again, and ready");
        Check.Equal(2, calls.Value, "the error was not kept as the answer");
    }

    [Test("A catalog that cannot be saved still learns the project and says why")]
    public async Task SaveFailureIsReported()
    {
        var root = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var blocker = Path.Combine(Root().FullName, "not-a-folder");
        File.WriteAllText(blocker, "");
        var catalog = new ProjectCatalog(Path.Combine(blocker, CatalogFile.FileName), Facts, _ => { }, _ => { });
        await catalog.StartAsync(CancellationToken.None);

        await catalog.AddFolderAsync(Path.GetDirectoryName(project)!, CancellationToken.None);

        await Eventually.Until(() => catalog.Projects.Any(p => p.State == ProjectState.Ready), "inspected all the same");
        Check.True(catalog.SaveProblem is { Length: > 0 }, "the failed save is reported");
    }

    [Test("A catalog file that cannot be read is never overwritten")]
    public async Task UnreadableFileIsNotOverwritten()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var root = Root();
        Project(root, "Acme.Tests/Acme.Tests.csproj");
        var home = Root();
        var file = Path.Combine(home.FullName, CatalogFile.FileName);
        File.WriteAllText(file, "{\"folders\":[\"/somewhere/kept\"],\"projects\":[]}");
        var original = File.ReadAllBytes(file);
        File.SetUnixFileMode(file, UnixFileMode.None);
        var (catalog, _) = Catalog(home);

        try
        {
            await catalog.StartAsync(CancellationToken.None);
            await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
            await Settled(catalog, "the list still works in memory");
        }
        finally
        {
            File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        Check.True(catalog.LoadProblem is { Length: > 0 }, "the read failure is reported");
        Check.Contains("restarts", catalog.SaveProblem ?? "", "and so is the hold on saving");
        Check.True(original.AsSpan().SequenceEqual(File.ReadAllBytes(file)), "the file is exactly as it was");
        Check.False(File.Exists(file + ".bak"), "and was not moved aside");
    }

    [Test("A project that fails inspection shows why")]
    public async Task InspectionError()
    {
        var root = Root();
        Project(root, "Broken/Broken.csproj");
        var (catalog, _) = Catalog(Root(), (_, _) => Task.FromException<ProjectFacts>(new InvalidOperationException("MSBuild said no\nmore detail")));
        await catalog.StartAsync(CancellationToken.None);

        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.Any(p => p.State == ProjectState.Error), "failed");

        Check.Equal("MSBuild said no\nmore detail", catalog.Projects.Single().Error!, "the whole message; the page shows the first line");
    }

    [Test("The last run is remembered per project")]
    public async Task LastRunPersists()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var (catalog, _) = Catalog(home);
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(Path.GetDirectoryName(project)!, CancellationToken.None);

        var run = new LastRun(3, 1, 0, DateTimeOffset.UnixEpoch.AddMinutes(2), "dev", DateTimeOffset.UnixEpoch);
        catalog.RecordRun(project, run);
        var (again, _) = Catalog(home);
        await again.StartAsync(CancellationToken.None);

        Check.Equal(run, again.Projects.Single().LastRun!, "survives a restart, with its environment and start");
    }

    [Test("A project's test count is remembered once its tests have been listed")]
    public async Task TestCountPersists()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var (catalog, _) = Catalog(home);
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(Path.GetDirectoryName(project)!, CancellationToken.None);
        await Settled(catalog, "inspected");

        catalog.SetTestCount(catalog.Projects.Single().Id, 142);
        var (again, _) = Catalog(home);
        await again.StartAsync(CancellationToken.None);

        Check.Equal(142, again.Projects.Single().TestCount!.Value, "survives a restart");
    }

    [Test("A catalog saved before runs had an environment and a count still loads")]
    public async Task OlderCatalogLoads()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        File.WriteAllText(Path.Combine(home.FullName, CatalogFile.FileName), $$"""
            { "folders": [], "projects": [ { "path": {{System.Text.Json.JsonSerializer.Serialize(project)}}, "source": "run", "removed": false,
              "lastRun": { "passed": 3, "failed": 1, "skipped": 0, "at": "1970-01-01T00:00:00+00:00" } } ] }
            """);
        var (catalog, _) = Catalog(home);

        await catalog.StartAsync(CancellationToken.None);

        Check.True(catalog.LoadProblem is null, "no problem reported");
        var view = catalog.Projects.Single();
        Check.Equal(new LastRun(3, 1, 0, DateTimeOffset.UnixEpoch), view.LastRun!, "the run, with no environment or start");
        Check.True(view.TestCount is null, "no count yet");
    }

    [Test("An unreadable catalog file is kept aside and the dashboard starts empty")]
    public async Task UnreadableFile()
    {
        var home = Root();
        File.WriteAllText(Path.Combine(home.FullName, CatalogFile.FileName), "{ not json");
        var (catalog, _) = Catalog(home);

        await catalog.StartAsync(CancellationToken.None);

        Check.True(catalog.LoadProblem is { Length: > 0 }, "the problem is reported");
        Check.True(File.Exists(Path.Combine(home.FullName, CatalogFile.FileName + ".bak")), "the old file is kept");
    }

    [Test("Environments come from the settings files, the default first")]
    public async Task InspectorReadsEnvironments()
    {
        var root = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        File.WriteAllText(Path.Combine(root.FullName, "Acme.Tests", "precept.json"), "{ \"Environment\": \"local\" }");
        File.WriteAllText(Path.Combine(root.FullName, "Acme.Tests", "precept.staging.json"), "{}");
        File.WriteAllText(Path.Combine(root.FullName, "Acme.Tests", "precept.prod.json"), "{}");

        var facts = await ProjectInspector.InspectAsync(project, CancellationToken.None, evaluate: (_, _) =>
            Task.FromResult(new Precept.Tooling.Projects.ProjectEvaluation(true,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["AssemblyName"] = "Acme.Tests", ["TargetFramework"] = "net10.0" },
                ["Precept.TestPlatform"])));

        Check.Equal("local", facts.DefaultEnvironment, "from precept.json");
        Check.Equal("local,prod,staging", string.Join(",", facts.Environments), "default first, then the overlays");
        Check.Equal("Acme.Tests", facts.Name, "the assembly name");
    }

    [Test("A folder drops a project that is not a test project, quietly, and does not inspect it again")]
    public async Task NonTestProjectIsDropped()
    {
        var root = Root();
        var tests = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var library = Project(root, "Acme.Steps/Acme.Steps.csproj");
        var calls = new StrongBox<int>();
        var removed = new List<string>();
        var (catalog, changes) = Catalog(Root(), (path, ct) =>
        {
            Interlocked.Increment(ref calls.Value);
            return path == library
                ? Task.FromResult(ProjectFacts.NotATestProject("Acme.Steps"))
                : Facts(path, ct);
        }, removed);
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Eventually.Until(() => calls.Value == 2 && catalog.Projects.All(p => p.State == ProjectState.Ready), "both inspected");

        // The catalog saves the list before it tells the page, so the verdict is visible in its state
        // a file write earlier than the removal is.
        await Eventually.Until(() => { lock (removed) { return removed.Count > 0; } }, "the page was told");

        Check.Equal(tests, catalog.Projects.Single().Path, "only the test project is listed");
        Check.False(catalog.Projects.Any(p => p.State == ProjectState.Error), "and the other is no error card");
        Check.Equal(ProjectInspector.IdFor(library), removed.Single(), "its inspecting card was taken off the page");
        Check.True(catalog.Find(ProjectInspector.IdFor(library)) is null, "and it cannot be run");

        int LibraryCards()
        {
            lock (changes)
            {
                return changes.Count(v => v.Path == library);
            }
        }

        var cards = LibraryCards();
        await catalog.RefreshAsync(CancellationToken.None);
        await Task.Delay(100);
        Check.Equal(2, calls.Value, "the verdict is kept until its files change");
        Check.Equal(cards, LibraryCards(), "and a refresh shows no card for it");
    }

    [Test("A folder reports its project count and when it was searched")]
    public async Task FolderViewAfterAdd()
    {
        var root = Root();
        Project(root, "A/A.csproj");
        Project(root, "B/B.csproj");
        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);

        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

        var view = catalog.FolderViews.Single();
        Check.Equal(2, view.ProjectCount, "two projects");
        Check.True(view.SearchedAt is not null, "searched");
        Check.True(view.Searching is null, "not searching any more");
    }

    [Test("A folder search reports progress while it runs")]
    public async Task FolderProgress()
    {
        var root = Root();
        for (var i = 0; i < 20; i++)
        {
            Project(root, $"P{i}/P{i}.csproj");
        }

        var snapshots = new List<FolderView>();
        ProjectCatalog? catalog = null;
        (catalog, _) = Catalog(Root(), foldersChanged: () => { lock (snapshots) { snapshots.AddRange(catalog!.FolderViews); } });
        await catalog.StartAsync(CancellationToken.None);

        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

        Check.True(snapshots.Any(v => v.Searching is { Looked: > 0 }), "progress was reported");
        Check.True(snapshots.Last().Searching is null, "the last report is the finished one");
    }

    [Test("The final folder snapshot after adding a folder already shows its project count")]
    public async Task FolderProgressEndsWithTheCount()
    {
        var root = Root();
        Project(root, "A/A.csproj");
        var snapshots = new List<FolderView>();
        ProjectCatalog? catalog = null;
        (catalog, _) = Catalog(Root(), foldersChanged: () => { lock (snapshots) { snapshots.Add(catalog!.FolderViews.Single()); } });
        await catalog.StartAsync(CancellationToken.None);

        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

        FolderView last;
        lock (snapshots)
        {
            last = snapshots.Last();
        }

        Check.True(last.Searching is null, "the last snapshot is the finished one");
        Check.Equal(1, last.ProjectCount, "and it already shows the project the search found, not the count from before the merge");
    }

    [Test("Simultaneous rescans admit one search and a refresh or repeated add cannot replace it")]
    public async Task RescanWhileSearchingRefused()
    {
        var root = Root();
        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var release = new ManualResetEventSlim();
        var started = 0;
        catalog.SearchStartedHook = (_, ct) =>
        {
            Interlocked.Increment(ref started);
            release.Wait(ct);
        };

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<string?> Rescan()
        {
            await start.Task;
            return await catalog.RescanFolderAsync(root.FullName, timeout.Token);
        }

        var first = Rescan();
        var second = Rescan();
        start.SetResult();
        try
        {
            var refused = await Task.WhenAny(first, second).WaitAsync(timeout.Token);
            Check.Equal("Already searching this folder.", await refused ?? "", "one request is refused before the scan finishes");
            var add = await catalog.AddFolderAsync(root.FullName, timeout.Token);
            Check.Equal("Already searching this folder.", add ?? "", "adding the same folder also checks the reservation");
            await catalog.RefreshAsync(timeout.Token);
            Check.True(catalog.FolderViews.Single().Searching is not null, "refresh preserves the active search");
        }
        finally
        {
            release.Set();
            await Task.WhenAll(first, second);
        }

        Check.Equal(1, started, "only one request reached the scanner");
        Check.True(catalog.FolderViews.Single().Searching is null, "the owner released the folder");
    }

    [Test("A cancelled scan releases its folder for the next search")]
    public async Task CancelledSearchReleasesFolder()
    {
        var root = Root();
        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

        await Check.ThrowsAsync<OperationCanceledException>(
            () => catalog.RescanFolderAsync(root.FullName, new CancellationToken(canceled: true)),
            "cancellation before the worker starts still reaches the caller");

        Check.True(catalog.FolderViews.Single().Searching is null, "the page can search again");
        Check.True(await catalog.RescanFolderAsync(root.FullName, CancellationToken.None) is null, "the next search runs");
    }

    [Test("An old scan cannot finish the search of a removed and re-added folder")]
    public async Task ReaddedFolderOwnsItsSearch()
    {
        var root = Root();
        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var oldSearch = new ManualResetEventSlim();
        using var newSearch = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        catalog.SearchStartedHook = (_, ct) =>
        {
            entered.SetResult();
            oldSearch.Wait(ct);
        };

        var first = catalog.AddFolderAsync(root.FullName, timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        catalog.RemoveFolder(root.FullName);
        catalog.SearchStartedHook = (_, ct) => newSearch.Wait(ct);
        var second = catalog.AddFolderAsync(root.FullName, timeout.Token);
        try
        {
            oldSearch.Set();
            await first;
            Check.True(catalog.FolderViews.Single().Searching is { Looked: 0 }, "the replacement still owns its progress");
        }
        finally
        {
            newSearch.Set();
            await second;
        }
    }

    [Test("Adding a folder again while it is being searched still restores its removed projects")]
    public async Task AddingWhileSearchingRestores()
    {
        var root = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var home = Root();
        var calls = new StrongBox<int>();
        var (catalog, _) = Catalog(home, Counting(_ => Facts(project, CancellationToken.None), calls));
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Settled(catalog, "inspected");
        catalog.RemoveProject(catalog.Projects.Single().Id);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var release = new ManualResetEventSlim();
        catalog.SearchStartedHook = (_, ct) => release.Wait(ct);
        var search = catalog.RescanFolderAsync(root.FullName, timeout.Token);
        try
        {
            var note = await catalog.AddFolderAsync(root.FullName, timeout.Token);

            Check.Equal("Already searching this folder.", note ?? "", "a second search is still refused");
            Check.Equal(1, catalog.Projects.Count, "the project is back before the search ends");
            await Settled(catalog, "inspected without waiting for the search");
            Check.Equal(2, calls.Value, "the restored project was inspected again");
            Check.True(!CatalogFile.Read(Path.Combine(home.FullName, CatalogFile.FileName), out _).Projects.Single().Removed,
                "and the restoration is saved");
        }
        finally
        {
            release.Set();
            await search;
        }
    }

    [Test("Searching one folder again finds a project added since")]
    public async Task RescanFindsNew()
    {
        var root = Root();
        Project(root, "A/A.csproj");
        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        Project(root, "B/B.csproj");

        await catalog.RescanFolderAsync(root.FullName, CancellationToken.None);

        Check.Equal(2, catalog.FolderViews.Single().ProjectCount, "B was found");
    }

    [Test("Searching an unlisted folder is refused")]
    public async Task RescanUnlistedFolderRefused()
    {
        var root = Root();
        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);

        var note = await catalog.RescanFolderAsync(root.FullName, CancellationToken.None);

        Check.Equal("This folder is not on the list.", note ?? "", "the page is told why");
    }

    [Test("Removing a folder drops its search state")]
    public async Task RemoveFolderDropsState()
    {
        var root = Root();
        Project(root, "A/A.csproj");
        var (catalog, _) = Catalog(Root());
        await catalog.StartAsync(CancellationToken.None);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

        catalog.RemoveFolder(root.FullName);

        Check.Equal(0, catalog.FolderViews.Count, "the folder and its state are gone");
    }

    [Test("A library, and an executable that is not a test app, are not test projects; a test app is")]
    public async Task InspectorTellsTestProjects()
    {
        var root = Root();

        async Task<ProjectFacts> Inspect(string name, bool restored, params (string Name, string Value)[] properties)
        {
            var project = Project(root, $"{name}/{name}.csproj");
            if (restored)
            {
                Directory.CreateDirectory(Path.Combine(root.FullName, name, "obj"));
                File.WriteAllText(Path.Combine(root.FullName, name, "obj", "project.assets.json"), "{}");
            }

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["AssemblyName"] = name, ["TargetFramework"] = "net10.0" };
            foreach (var (key, value) in properties)
            {
                values[key] = value;
            }

            return await ProjectInspector.InspectAsync(project, CancellationToken.None, evaluate: (_, _) =>
                Task.FromResult(new Precept.Tooling.Projects.ProjectEvaluation(true, values, ["Precept.TestPlatform"])));
        }

        var library = await Inspect("Acme.Steps", restored: true, ("OutputType", "Library"));
        var tool = await Inspect("Acme.Mcp", restored: true, ("OutputType", "Exe"), ("IsTestingPlatformApplication", "false"));
        var app = await Inspect("Acme.Tests", restored: true, ("OutputType", "Exe"), ("IsTestingPlatformApplication", "true"));
        var unrestored = await Inspect("Acme.Fresh", restored: false, ("OutputType", "Library"));

        Check.False(library.IsTestProject, "a library has no tests to run");
        Check.False(tool.IsTestProject, "nor has an exe that says it is no test app");
        Check.True(app.IsTestProject, "a test exe does");
        Check.True(unrestored.IsTestProject, "an unrestored project is kept: it reads as a library until its packages are restored");
    }

    [Test("Reading history leaves the catalog available and a removed folder cannot contribute a late result")]
    public async Task HistoryReadOutsideGate()
    {
        var root = Root();
        Project(root, "A/A.csproj");
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var catalog = new ProjectCatalog(
            Path.Combine(Root().FullName, CatalogFile.FileName), Facts, _ => { }, _ => { },
            latestRun: _ =>
            {
                reading.SetResult();
                release.Wait(timeout.Token);
                return null;
            });
        await catalog.StartAsync(CancellationToken.None);

        var scan = Task.Run(() => catalog.AddFolderAsync(root.FullName, timeout.Token));
        try
        {
            await reading.Task.WaitAsync(timeout.Token);
            await Task.Run(() => catalog.RemoveFolder(root.FullName)).WaitAsync(timeout.Token);
            Check.Equal(0, catalog.Folders.Count, "removal completed while history was blocked");
        }
        finally
        {
            release.Set();
            await scan;
        }

        Check.Equal(0, catalog.Projects.Count, "the delayed result no longer has a folder");
    }

    [Test("With a store a card's last run comes from it, and the project list no longer carries one")]
    public async Task LastRunComesFromTheStore()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var stored = new LastRun(7, 1, 0, DateTimeOffset.UnixEpoch.AddMinutes(9), "dev", DateTimeOffset.UnixEpoch);
        var catalog = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName), Facts, _ => { }, _ => { },
            latestRun: path => path == project ? stored : null);
        await catalog.StartAsync(CancellationToken.None);

        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Settled(catalog, "inspected");
        catalog.RecordRun(project, new LastRun(1, 0, 0, DateTimeOffset.UnixEpoch.AddMinutes(20)));

        var saved = CatalogFile.Read(Path.Combine(home.FullName, CatalogFile.FileName), out _);
        Check.True(saved.Projects.Single().LastRun is null, "the store is where a run is remembered; the list keeps none");

        var again = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName), Facts, _ => { }, _ => { },
            latestRun: path => path == project ? stored : null);
        await again.StartAsync(CancellationToken.None);
        Check.Equal(stored, again.Projects.Single().LastRun!, "and a restart reads it back from the store");
    }
}
