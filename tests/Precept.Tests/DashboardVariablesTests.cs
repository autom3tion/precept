extern alias client;

using System.Net;
using System.Text;
using System.Text.Json;
using Precept.Dashboard;
using Precept.Dashboard.Projects;
using RowChange = client::Precept.Dashboard.Client.Catalog.RowChange;
using VariablesEditor = client::Precept.Dashboard.Client.Catalog.VariablesEditor;

namespace Precept.Tests;

[TestSuite("Dashboard run variables")]
[TestCategory("unit")]
public class DashboardVariablesTests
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
        var file = Path.Combine(TempDir().FullName, DashboardVariables.FileName);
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
        var file = Path.Combine(TempDir().FullName, DashboardVariables.FileName);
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
        var file = Path.Combine(TempDir().FullName, DashboardVariables.FileName);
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
            new VariableStore(Path.Combine(home.FullName, DashboardVariables.FileName)));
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

    [Test("A project removed and added again arrives with its variables")]
    public async Task ReAdded()
    {
        var home = TempDir();
        var dir = Directory.CreateDirectory(Path.Combine(home.FullName, "Acme"));
        File.WriteAllText(Path.Combine(dir.FullName, "Acme.Tests.csproj"), "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");

        ProjectsHub? hub = null;
        var catalog = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName),
            (_, _) => Task.FromResult(new ProjectFacts("Acme.Tests", "0.13.0", "local", "default", ["local"], "/out/a.dll", ["net10.0"])),
            view => hub!.ProjectChanged(view),
            id => hub!.ProjectRemoved(id));
        var sent = new List<byte[]>();
        var runner = new NoRunner();
        hub = new ProjectsHub(catalog, b => { lock (sent) { sent.Add(b); } }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None,
            new VariableStore(Path.Combine(home.FullName, DashboardVariables.FileName)));
        var page = new UiPage(Guid.NewGuid(), _ => { });

        List<string> Kinds()
        {
            lock (sent)
            {
                return [.. sent.Select(p => JsonDocument.Parse(p).RootElement.GetProperty("kind").GetString()!)];
            }
        }

        await catalog.AddFolderAsync(dir.FullName, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.SingleOrDefault()?.State == ProjectState.Ready, "the project is inspected");
        Check.False(Kinds().Contains("variables"), "a project with none is sent none");

        var id = catalog.Projects.Single().Id;
        await hub.HandleAsync(new UiCommand("setVariables", null, null, null, null, null, id) { Variables = [Edit("A", "1")], RequestId = "r1" }, page, CancellationToken.None);
        lock (sent)
        {
            Check.Equal("r1", JsonDocument.Parse(sent[^1]).RootElement.GetProperty("requestId").GetString(), "the save it answers");
        }

        await hub.HandleAsync(new UiCommand("removeFolder", null, null, null, null, dir.FullName, null), page, CancellationToken.None);
        await Eventually.Until(() => Kinds().Contains("projectRemoved"), "it is gone");
        lock (sent)
        {
            sent.Clear();
        }

        await catalog.AddFolderAsync(dir.FullName, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.SingleOrDefault()?.State == ProjectState.Ready, "the project is back");
        await Eventually.Until(() => Kinds().Count(k => k == "project") >= 2, "and each step was sent");

        Check.Equal(1, Kinds().Count(k => k == "variables"), "a page that thinks it has none would replace them, and once is enough");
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

    private const string Settings = """
        <?xml version="1.0" encoding="utf-8"?>
        <RunSettings>
          <!-- a comment is fine -->
          <RunConfiguration>
            <ResultsDirectory>./TestResults</ResultsDirectory>
            <EnvironmentVariables>
              <PRECEPT_WEB__HEADLESS>false</PRECEPT_WEB__HEADLESS>
              <API_PASSWORD>hunter2</API_PASSWORD>
              <Shop.ApiKey>abc</Shop.ApiKey>
              <SPACED>  kept as written %HOME%  </SPACED>
              <precept_web__headless>true</precept_web__headless>
              <DOTNET_STARTUP_HOOKS>/tmp/x.dll</DOTNET_STARTUP_HOOKS>
              <NESTED><Inner>1</Inner></NESTED>
            </EnvironmentVariables>
          </RunConfiguration>
          <TestRunParameters>
            <Parameter name="BaseUrl" value="https://shop.test" />
          </TestRunParameters>
        </RunSettings>
        """;

    [Test("A .runsettings file gives its environment variables, and says why each other entry is not taken")]
    public void ReadsRunSettings()
    {
        var read = VariablesImportReader.Read(Settings);
        Check.True(read.Problem is null, "read cleanly");
        Check.Equal("PRECEPT_WEB__HEADLESS,API_PASSWORD,Shop.ApiKey,SPACED", string.Join(",", read.Variables.Select(v => v.Name)), "the variables, in file order");
        Check.Equal("false", read.Variables[0].Value, "a value");
        Check.Equal("  kept as written %HOME%  ", read.Variables.Single(v => v.Name == "SPACED").Value, "as written, nothing expanded or trimmed");
        Check.Equal("API_PASSWORD,Shop.ApiKey", string.Join(",", read.Variables.Where(v => v.Secret).Select(v => v.Name)), "secret-looking names start secret");
        Check.True(VariableNames.LooksSecret("PRECEPT_REPORTING__TEAMS__WEBHOOKURL"), "a webhook's address is its credential");
        Check.True(VariableNames.LooksSecret("Api:DefaultHeaders:Authorization"), "a header that holds a token");
        Check.True(VariableNames.LooksSecret("PRECEPT_API__DEFAULTHEADERS__COOKIE"), "and one that holds a session");
        Check.False(VariableNames.LooksSecret("PRECEPT_WEB__HEADLESS"), "a setting is not");

        string Why(string name) => read.Skipped.Single(s => s.Name == name).Reason;
        Check.Contains("more than once", Why("precept_web__headless"), "a name twice, in any case, keeps the first");
        Check.Contains("cannot be set here", Why("DOTNET_STARTUP_HOOKS"), "a refused name");
        Check.Contains("elements rather than a value", Why("NESTED"), "an element with elements in it");
        Check.Contains("test run parameter", Why("BaseUrl"), "a test run parameter");
        Check.False(read.Skipped.Any(s => s.Name == "ResultsDirectory"), "the rest of RunConfiguration is VSTest's, and not mentioned");
    }

    [Test("A file that is not a .runsettings, or would pull in another file, gives nothing")]
    public void RefusesOtherFiles()
    {
        var external = """
            <?xml version="1.0"?>
            <!DOCTYPE RunSettings [ <!ENTITY leak SYSTEM "file:///etc/passwd"> ]>
            <RunSettings><RunConfiguration><EnvironmentVariables><LEAK>&leak;</LEAK></EnvironmentVariables></RunConfiguration></RunSettings>
            """;
        var read = VariablesImportReader.Read(external);
        Check.Equal(0, read.Variables.Count, "an entity is never expanded");
        Check.Contains("not valid XML", read.Problem ?? "", "a DTD is refused outright");

        Check.Contains("root element is <Project>", VariablesImportReader.Read("<Project />").Problem ?? "", "another XML file");
        Check.Contains("KEY=VALUE", VariablesImportReader.Read("not xml").Problem ?? "", "neither format");
        Check.Contains("sets no environment variables", VariablesImportReader.Read("<RunSettings />").Problem ?? "", "a file with nothing to take");
    }

    [Test("A .env file is imported by the rules a run reads it with")]
    public void ReadsDotEnv()
    {
        var read = VariablesImportReader.Read("""
            # shop
            export API_PASSWORD='hunter2 # kept'
            PRECEPT_WEB__HEADLESS=false
            PRECEPT_ENVIRONMENT=stage
            """);

        Check.True(read.Problem is null, "read cleanly");
        Check.Equal("API_PASSWORD,PRECEPT_WEB__HEADLESS", string.Join(",", read.Variables.Select(v => v.Name)), "in file order");
        Check.Equal("hunter2 # kept", read.Variables[0].Value, "quotes are read, not kept");
        Check.True(read.Variables[0].Secret && !read.Variables[1].Secret, "a secret-looking name starts secret");
        Check.Contains("cannot be set here", read.Skipped.Single(s => s.Name == "PRECEPT_ENVIRONMENT").Reason, "the environment is the picker's");

        var broken = VariablesImportReader.Read("A=1\nB=\"hunter2");
        Check.Contains("line 2", broken.Problem ?? "", "where it is wrong");
        Check.False((broken.Problem ?? "").Contains("hunter2", StringComparison.Ordinal), "without the value");
        Check.Equal(0, broken.Variables.Count, "and half a file is not taken");
        Check.Contains("sets no environment variables", VariablesImportReader.Read("# nothing").Problem ?? "", "a file with nothing to take");
    }

    [Test("A value made only of spaces is imported as it is")]
    public void KeepsSpaces()
    {
        var read = VariablesImportReader.Read("<RunSettings><RunConfiguration><EnvironmentVariables><PAD>  </PAD></EnvironmentVariables></RunConfiguration></RunSettings>");
        Check.Equal("  ", read.Variables.Single().Value, "as a run given the file would have it");
    }

    [Test("The page reads a file through the dashboard behind the key, and a body past the limit is refused")]
    public async Task Endpoint()
    {
        var file = Path.Combine(TempDir().FullName, "dashboard.json");
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var url = $"http://127.0.0.1:{server.Address.Port}/api/variables-file";

        using (var stranger = new HttpClient())
        {
            using var refused = await stranger.PostAsync(url, new StringContent(Settings, Encoding.UTF8, "application/xml"));
            Check.Equal(HttpStatusCode.Unauthorized, refused.StatusCode, "no key, no answer");
        }

        using var http = DashboardTestPage.Http(server);
        using var answer = await http.PostAsync(url, new StringContent(Settings, Encoding.UTF8, "application/xml"));
        Check.Equal(HttpStatusCode.OK, answer.StatusCode, "read");
        var read = JsonSerializer.Deserialize<VariablesImport>(await answer.Content.ReadAsStringAsync(), DashboardProtocol.Json)!;
        Check.Equal(4, read.Variables.Count, "with its variables");
        Check.False(File.Exists(DashboardVariables.PathBeside(file)), "and nothing saved");

        using var big = await http.PostAsync(url, new ByteArrayContent(new byte[VariablesImportReader.MaxBytes + 1]));
        Check.Equal(HttpStatusCode.RequestEntityTooLarge, big.StatusCode, "too big");

        using var utf16 = await http.PostAsync(url, new ByteArrayContent([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("A=1")]));
        Check.Equal("1", JsonSerializer.Deserialize<VariablesImport>(await utf16.Content.ReadAsStringAsync(), DashboardProtocol.Json)!.Variables.SingleOrDefault()?.Value, "UTF-16 with a mark, as a run reads it");

        using var binary = await http.PostAsync(url, new ByteArrayContent([0xC3, 0x28]));
        Check.Contains("not UTF-8", JsonSerializer.Deserialize<VariablesImport>(await binary.Content.ReadAsStringAsync(), DashboardProtocol.Json)!.Problem ?? "", "not text");
    }

    [Test("Where a variable was imported from is kept with it, and only if it reads as a file name")]
    public void Origin()
    {
        var store = new VariableStore(null);
        store.Save(ProjectFile, null, [Edit("A", "1") with { Origin = "ci.runsettings" }, Edit("B", "2") with { Origin = "bad\nname" }, Edit("C", "3")]);
        var view = store.View(ProjectFile).Single().Variables;
        Check.Equal("ci.runsettings", view.Single(v => v.Name == "A").Origin, "kept");
        Check.True(view.Single(v => v.Name == "B").Origin is null, "a control character is not a file name");
        Check.True(view.Single(v => v.Name == "C").Origin is null, "typed in");
    }

    [Test("An import merges into the rows or replaces them, and marks what Save would change before anything is saved")]
    public void ImportPreview()
    {
        var editor = new VariablesEditor();
        editor.Load([new VariableView("KEEP", "1", false), new VariableView("TOKEN", null, true), new VariableView("HEADLESS", "true", false)]);
        ImportedVariable[] file = [new("headless", "false", false), new("NEW_ONE", "n", false), new("TOKEN", "t", false)];

        editor.Import(file, "ci.runsettings", replace: false);
        Check.True(editor.IsDirty, "an import is a change to save");
        Check.Equal(4, editor.Rows.Count, "merged by name, without case");
        var headless = editor.Rows.Single(r => r.Name == "HEADLESS");
        Check.Equal(("false", "ci.runsettings"), (headless.Value, headless.Origin), "a row of the same name takes the file's value");
        Check.Equal(RowChange.Changed, editor.ChangeOf(headless), "and is marked changed");
        Check.Equal(RowChange.Added, editor.ChangeOf(editor.Rows.Single(r => r.Name == "NEW_ONE")), "a new name is marked new");
        Check.Equal(RowChange.Unchanged, editor.ChangeOf(editor.Rows.Single(r => r.Name == "KEEP")), "an untouched row is not");
        Check.True(editor.Rows.Single(r => r.Name == "TOKEN").Secret, "a file cannot make a secret plain");
        Check.Equal(0, editor.Removed.Count, "merging removes nothing");

        editor.Load([new VariableView("KEEP", "1", false), new VariableView("TOKEN", null, true)]);
        editor.Import([new ImportedVariable("NEW_ONE", "n", false)], "ci.runsettings", replace: true);
        Check.Equal("KEEP,TOKEN", string.Join(",", editor.Removed), "replacing says what Save would remove");
        Check.Equal("ci.runsettings", editor.Edits().Single().Origin, "and the edit names the file");

        editor.Rows.Single().Value = "typed";
        Check.True(editor.Rows.Single().Origin is null, "a value typed over is the reader's own");
    }

    private sealed class NoRunner : IProcessRunner
    {
        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine) => throw new InvalidOperationException("nothing runs here");
    }
}
