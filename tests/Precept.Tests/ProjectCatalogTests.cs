using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Project catalog")]
[TestCategory("unit")]
public class ProjectCatalogTests
{
    private const string Precept = "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>";
    private const string Plain = "<Project><ItemGroup><PackageReference Include=\"xunit\" /></ItemGroup></Project>";

    private static DirectoryInfo Root() => Directory.CreateTempSubdirectory("precept-catalog");

    private static string Project(DirectoryInfo root, string relative, string text = Precept)
    {
        var path = Path.Combine(root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static Task<ProjectFacts> Facts(string path, CancellationToken _) =>
        Task.FromResult(new ProjectFacts(Path.GetFileNameWithoutExtension(path), "0.12.0", "local", "default", ["local", "staging"], "", ["net10.0"]));

    private static (ProjectCatalog Catalog, List<ProjectView> Changes) Catalog(DirectoryInfo home, ProjectInspect? inspect = null)
    {
        var changes = new List<ProjectView>();
        var catalog = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName),
            inspect ?? Facts,
            v => { lock (changes) { changes.Add(v); } },
            _ => { });
        return (catalog, changes);
    }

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
        await Eventually.Until(() => catalog.Projects.Any(p => p.State == "ready"), "inspected");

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

    [Test("A project that ran is learned, and a removed one stays removed")]
    public async Task LearnAndRemove()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Learned.Tests/Learned.Tests.csproj");
        var (catalog, _) = Catalog(home);
        await catalog.StartAsync(CancellationToken.None);

        catalog.Learn(project);
        await Eventually.Until(() => catalog.Projects.Any(p => p.Source == ProjectSource.Run && p.State == "ready"), "learned");

        catalog.RemoveProject(catalog.Projects.Single().Id);
        catalog.Learn(project);
        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

        Check.Equal(0, catalog.Projects.Count, "removed means removed, whoever finds it again");
    }

    [Test("A project that fails inspection shows why")]
    public async Task InspectionError()
    {
        var root = Root();
        Project(root, "Broken/Broken.csproj");
        var (catalog, _) = Catalog(Root(), (_, _) => Task.FromException<ProjectFacts>(new InvalidOperationException("MSBuild said no\nmore detail")));
        await catalog.StartAsync(CancellationToken.None);

        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.Any(p => p.State == "error"), "failed");

        Check.Equal("MSBuild said no", catalog.Projects.Single().Error!, "the first line");
    }

    [Test("The last run is remembered per project")]
    public async Task LastRunPersists()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var (catalog, _) = Catalog(home);
        await catalog.StartAsync(CancellationToken.None);
        catalog.Learn(project);

        catalog.RecordRun(project, new LastRun(3, 1, 0, DateTimeOffset.UnixEpoch));
        var (again, _) = Catalog(home);
        await again.StartAsync(CancellationToken.None);

        Check.Equal(new LastRun(3, 1, 0, DateTimeOffset.UnixEpoch), again.Projects.Single().LastRun!, "survives a restart");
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
}
