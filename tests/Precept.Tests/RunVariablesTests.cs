extern alias client;

using System.Text.Json;
using Precept.Dashboard;
using Precept.Dashboard.Projects;
using VariablesEditor = client::Precept.Dashboard.Client.Catalog.VariablesEditor;

namespace Precept.Tests;

[TestSuite("Dashboard run variables")]
[TestCategory("unit")]
public class RunVariablesTests
{
    private const string ProjectFile = "/src/Acme/Acme.Tests.csproj";

    private readonly List<DirectoryInfo> _dirs = [];

    [AfterTest]
    public void DeleteDirs()
    {
        foreach (var dir in _dirs)
        {
            try
            {
                dir.Delete(recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private DirectoryInfo TempDir()
    {
        var dir = Directory.CreateTempSubdirectory("precept-variables");
        _dirs.Add(dir);
        return dir;
    }

    private static VariableEdit Edit(string name, string? value, bool secret = false) => new(name, value, secret);

    [Test("A saved secret is set but never sent back; an edit with no value keeps it")]
    public void SecretsStay()
    {
        var store = new VariableStore(null);
        Check.True(store.Save(ProjectFile, "staging", [Edit("PRECEPT_API__TOKEN", "s3cret", secret: true), Edit("PRECEPT_WEB__HEADLESS", "false")]) is null, "saved");

        var set = store.View(ProjectFile).Single();
        Check.Equal("staging", set.Environment, "the set's environment");
        var token = set.Variables.Single(v => v.Name == "PRECEPT_API__TOKEN");
        Check.True(token.Secret && token.Value is null, "the secret's value is not in the view");
        Check.Equal("false", set.Variables.Single(v => v.Name == "PRECEPT_WEB__HEADLESS").Value, "a plain value is");

        Check.True(store.Save(ProjectFile, "staging", [Edit("PRECEPT_API__TOKEN", null, secret: true)]) is null, "saved without retyping it");
        Check.Equal("s3cret", store.Resolve(ProjectFile, "staging").Variables["PRECEPT_API__TOKEN"], "the stored value is kept");
        Check.False(store.Resolve(ProjectFile, "staging").Variables.ContainsKey("PRECEPT_WEB__HEADLESS"), "and a row left out is gone");
    }

    [Test("A secret cannot be unticked without its value, which would send it to the page")]
    public void UnsecretNeedsValue()
    {
        var store = new VariableStore(null);
        store.Save(ProjectFile, null, [Edit("API_KEY", "k", secret: true)]);

        Check.Contains("type its value again", store.Save(ProjectFile, null, [Edit("API_KEY", null, secret: false)]) ?? "", "refused");
        Check.True(store.View(ProjectFile).Single().Variables.Single().Value is null, "still secret");
        Check.True(store.Save(ProjectFile, null, [Edit("API_KEY", "k2", secret: false)]) is null, "a typed value may be plain");
        Check.Equal("k2", store.View(ProjectFile).Single().Variables.Single().Value, "and is then shown");
    }

    [Test("A set is refused whole for a bad name, a duplicate or a missing value")]
    public void Refusals()
    {
        var store = new VariableStore(null);
        string? Save(params VariableEdit[] edits) => store.Save(ProjectFile, null, edits);

        Check.Contains("cannot be set here", Save(Edit("PRECEPT_ENVIRONMENT", "prod")) ?? "", "the environment is the picker's");
        Check.Contains("cannot be set here", Save(Edit("dotnet_environment", "prod")) ?? "", "in any case");
        Check.Contains("cannot be set here", Save(Edit("PRECEPT_DASHBOARD", "Never")) ?? "", "a run the dashboard cannot follow");
        Check.Contains("steer the .NET runtime", Save(Edit("DOTNET_STARTUP_HOOKS", "/tmp/x.dll")) ?? "", "a startup hook");
        Check.Contains("steer the .NET runtime", Save(Edit("LD_PRELOAD", "/tmp/x.so")) ?? "", "a preloaded library");
        Check.Contains("not a variable name", Save(Edit("A=B", "x")) ?? "", "an '=' in a name");
        Check.Contains("not a variable name", Save(Edit("1ST", "x")) ?? "", "a leading digit");
        Check.Contains("twice", Save(Edit("FOO", "1"), Edit("foo", "2")) ?? "", "a name twice, in any case");
        Check.Contains("has no value", Save(Edit("FOO", null)) ?? "", "no value and none stored");
        Check.Contains("NUL", Save(Edit("FOO", "a\0b")) ?? "", "a NUL in a value");
        Check.True(Save(Edit("PRECEPT_API__DEFAULTHEADERS__X-TENANT", "acme")) is null, "a dictionary key with a dash is a real setting");
        Check.True(Save(Edit("EMPTY", "")) is null, "an empty value is a value");
    }

    [Test("A run gets every environment's set with its own environment's on top, names without case")]
    public void Merge()
    {
        var store = new VariableStore(null);
        store.Save(ProjectFile, null, [Edit("Precept_Web__Headless", "true"), Edit("SHARED", "all")]);
        store.Save(ProjectFile, "staging", [Edit("PRECEPT_WEB__HEADLESS", "false"), Edit("ONLY_STAGING", "s")]);

        var staging = store.Resolve(ProjectFile, "staging").Variables;
        Check.Equal("false", staging["PRECEPT_WEB__HEADLESS"], "the environment's value wins");
        Check.False(staging.ContainsKey("Precept_Web__Headless"), "under its own spelling, once");
        Check.Equal("all", staging["SHARED"], "the shared set is underneath");
        Check.Equal(3, staging.Count, "nothing else");

        var local = store.Resolve(ProjectFile, "local").Variables;
        Check.Equal("true", local["Precept_Web__Headless"], "another environment gets the shared set alone");
        Check.False(local.ContainsKey("ONLY_STAGING"), "and not staging's");
        Check.Equal(0, store.Resolve("/other/Other.csproj", "local").Variables.Count, "another project gets none");
    }

    [Test("A name the dashboard refuses, written into the file by hand, refuses the run")]
    public void HandEditedFile()
    {
        var file = Path.Combine(TempDir().FullName, VariableStore.FileName);
        File.WriteAllText(file, JsonSerializer.Serialize(new VariablesData(
            [new StoredProjectVariables(Path.GetFullPath(ProjectFile), [new StoredVariableSet(null, [new StoredVariable("DOTNET_STARTUP_HOOKS", "/tmp/x.dll", false)])])]),
            DashboardProtocol.Json));

        var resolved = new VariableStore(file).Resolve(ProjectFile, "local");
        Check.Contains("DOTNET_STARTUP_HOOKS cannot be set here", resolved.Problem ?? "", "the run is refused");
        Check.Equal(0, resolved.Variables.Count, "with nothing handed over");
    }

    [Test("The variables survive a restart, in a file only the user can read")]
    public void Persists()
    {
        var file = Path.Combine(TempDir().FullName, VariableStore.FileName);
        Check.True(new VariableStore(file).Save(ProjectFile, "staging", [Edit("TOKEN", "t", secret: true)]) is null, "saved");

        if (!OperatingSystem.IsWindows())
        {
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file), "owner-only");
        }

        var reopened = new VariableStore(file);
        Check.True(reopened.LoadProblem is null, "read cleanly");
        Check.Equal("t", reopened.Resolve(ProjectFile, "staging").Variables["TOKEN"], "the value came back");

        Check.True(reopened.Save(ProjectFile, "staging", []) is null, "emptied");
        Check.False(new VariableStore(file).Has(ProjectFile), "an empty set is not kept");
    }

    [Test("A file that will not parse is kept aside, and the dashboard starts with no variables")]
    public void BrokenFile()
    {
        var file = Path.Combine(TempDir().FullName, VariableStore.FileName);
        File.WriteAllText(file, "{ not json");

        var store = new VariableStore(file);
        Check.Contains(".bak", store.LoadProblem ?? "", "it says where the file went");
        Check.True(File.Exists(file + ".bak"), "the file is kept");
        Check.True(store.Save(ProjectFile, null, [Edit("A", "1")]) is null, "and saving works again");
    }

    [Test("Saving a set tells every page, without the secret; a refusal goes to the asking page only")]
    public async Task Hub()
    {
        var home = TempDir();
        var dir = Directory.CreateDirectory(Path.Combine(home.FullName, "Acme"));
        var project = Path.Combine(dir.FullName, "Acme.Tests.csproj");
        File.WriteAllText(project, "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
        var catalog = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName),
            (_, _) => Task.FromResult(new ProjectFacts("Acme.Tests", "0.13.0", "local", "default", ["local", "staging"], "/out/a.dll", ["net10.0"])),
            _ => { },
            _ => { });
        await catalog.AddFolderAsync(dir.FullName, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.SingleOrDefault()?.State == ProjectState.Ready, "the project is inspected");
        var id = catalog.Projects.Single().Id;

        var broadcast = new List<byte[]>();
        var toPage = new List<byte[]>();
        var gate = new Lock();
        var runner = new NoRunner();
        var hub = new ProjectsHub(catalog, b => broadcast.Add(b), new TestLister(runner, () => Path.GetTempFileName()), gate, runner, CancellationToken.None,
            new VariableStore(Path.Combine(home.FullName, VariableStore.FileName)));
        var page = new UiPage(Guid.NewGuid(), b => toPage.Add(b));

        UiCommand Set(string? environment, params VariableEdit[] edits) =>
            new UiCommand("setVariables", null, null, null, null, null, id) with { Environment = environment, Variables = edits };

        await hub.HandleAsync(Set("staging", Edit("TOKEN", "s3cret", secret: true)), page, CancellationToken.None);
        var sets = JsonDocument.Parse(broadcast.Single()).RootElement;
        Check.Equal("variables", sets.GetProperty("kind").GetString(), "every page is sent the sets");
        Check.False(broadcast.Single().AsSpan().IndexOf("s3cret"u8) >= 0, "without the secret's value");

        await hub.HandleAsync(Set("prod", Edit("A", "1")), page, CancellationToken.None);
        Check.Equal(1, broadcast.Count, "a refusal is not broadcast");
        var refused = JsonDocument.Parse(toPage.Single()).RootElement;
        Check.Equal("variablesRefused", refused.GetProperty("kind").GetString(), "the asking page is told");
        Check.Contains("no such environment", refused.GetProperty("reason").GetString()!, "why");

        List<byte[]> replay;
        lock (gate)
        {
            replay = [.. hub.Replay()];
        }

        Check.True(replay.Any(p => JsonDocument.Parse(p).RootElement.GetProperty("kind").GetString() == "variables"), "a page that opens later is replayed them");
    }

    [Test("The page sends an untouched secret with no value, a typed one with its value, and leaves blank rows out")]
    public void Editor()
    {
        var editor = new VariablesEditor();
        editor.Load([new VariableView("TOKEN", null, true), new VariableView("PLAIN", "1", false)]);
        Check.False(editor.IsDirty, "freshly loaded");

        editor.Add();
        Check.False(editor.IsDirty, "a row added and left is not a change");

        var edits = editor.Edits();
        Check.Equal(2, edits.Count, "the blank row is left out");
        Check.True(edits.Single(e => e.Name == "TOKEN").Value is null, "the stored secret is kept");
        Check.Equal("1", edits.Single(e => e.Name == "PLAIN").Value, "a plain value is sent");

        editor.Rows.Single(r => r.Name == "TOKEN").Value = "new";
        Check.True(editor.IsDirty, "typing a secret is a change");
        Check.Equal("new", editor.Edits().Single(e => e.Name == "TOKEN").Value, "and sends it");

        editor.Remove(editor.Rows.Single(r => r.Name == "PLAIN"));
        Check.False(editor.Edits().Any(e => e.Name == "PLAIN"), "a removed row is not sent");
    }

    private sealed class NoRunner : IProcessRunner
    {
        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine) => throw new InvalidOperationException("nothing runs here");
    }
}
