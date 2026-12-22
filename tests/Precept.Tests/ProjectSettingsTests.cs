extern alias client;

using System.Text.Json;
using Precept.Dashboard;
using Precept.Dashboard.Projects;
using SettingsOverrides = client::Precept.Dashboard.Client.Catalog.SettingsOverrides;

namespace Precept.Tests;

[TestSuite("Dashboard project settings")]
[TestCategory("unit")]
public class ProjectSettingsTests
{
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

    private DirectoryInfo Folder()
    {
        var dir = Directory.CreateTempSubdirectory("precept-settings");
        _dirs.Add(dir);
        File.WriteAllText(Path.Combine(dir.FullName, "precept.json"), """
            {
              // comments and trailing commas, as the runner allows
              "$schema": "https://autom3tion.github.io/precept-docs/precept.schema.json",
              "Web": { "Headless": true, "BaseUrl": "https://shop.test", },
              "Api": { "DefaultHeaders": { "X-Tenant": "acme" } },
              "TestData": { "Files": [ "testdata.json", "vehicles.json" ] },
              "Reporting": { "Teams": { "WebhookUrl": "https://hook.test/abc" } },
              "Shop": { "Region": "eu" },
              "Filter": { "Exclude": null }
            }
            """);
        File.WriteAllText(Path.Combine(dir.FullName, "precept.staging.json"), """{ "Web": { "Headless": false } }""");
        return dir;
    }

    private static readonly Dictionary<string, string> NoVariables = [];

    private static SettingRow Row(SettingsView view, string key) => view.Rows.Single(r => r.Key == key);

    [Test("The schema names each setting's variable, keeping the spelling of a key a project chose")]
    public void VariableNames()
    {
        var schema = SettingsSchema.Default;
        Check.Equal("PRECEPT_WEB__HEADLESS", schema.VariableFor("Web:Headless"), "a setting");
        Check.Equal("PRECEPT_WEB__HEADLESS", schema.VariableFor("web:headless"), "in any case");
        Check.Equal("PRECEPT_API__DEFAULTHEADERS__X-Tenant", schema.VariableFor("Api:DefaultHeaders:X-Tenant"), "a dictionary key as written: the binder takes it from the variable");
        Check.Equal("PRECEPT_Shop__Region", schema.VariableFor("Shop:Region"), "a project's own section as written");
        Check.Equal("Web:Headless", SettingsSchema.KeyFor("PRECEPT_Web__Headless"), "and back");
        Check.True(SettingsSchema.KeyFor("PATH") is null, "another variable sets no setting");

        var headless = schema.Find("Web:Headless")!;
        Check.Equal(("boolean", "true"), (headless.Type, headless.Default), "type and default from the schema");
        Check.True(schema.Find("Web") is { IsSection: true }, "a section");
        Check.True(schema.Find("TestData:Files") is { IsCollection: true }, "a list");
        Check.False(schema.Settings().Any(s => s.Key == "$schema"), "the file's pointer at its schema is not a setting");
    }

    [Test("A value the binder would refuse is refused when it is saved, with the type it needs")]
    public void ValueProblems()
    {
        var schema = SettingsSchema.Default;
        Check.Contains("true or false", schema.ValueProblem("PRECEPT_WEB__HEADLESS", "1") ?? "", "a boolean written as 1");
        Check.True(schema.ValueProblem("precept_web__headless", "False") is null, "any casing of true and false");
        Check.Contains("whole number", schema.ValueProblem("PRECEPT_MAXPARALLELISM", "four") ?? "", "an integer");
        Check.True(schema.ValueProblem("PRECEPT_PARALLELSCOPE", "test") is null, "an enum name in any case");
        Check.Contains("one of Class, Test", schema.ValueProblem("PRECEPT_PARALLELSCOPE", "1") ?? "", "an enum by number");
        Check.True(schema.ValueProblem("PRECEPT_WEB__VIDEOFPS", "") is null, "an empty nullable number");
        Check.True(schema.ValueProblem("PRECEPT_SHOP__REGION", "anything") is null, "a key the schema does not know");
        Check.True(schema.ValueProblem("SOMETHING_ELSE", "x") is null, "a variable that is not a setting");

        var store = new VariableStore(null);
        Check.Contains("true or false", store.Save("/p/A.csproj", null, [new VariableEdit("PRECEPT_WEB__HEADLESS", "1", false)]) ?? "", "the store refuses it");
    }

    [Test("Each setting shows every layer, and a run's value comes from the last one that sets it")]
    public void Layers()
    {
        var folder = Folder();
        var inherited = new Dictionary<string, string> { ["PRECEPT_MAXPARALLELISM"] = "3", ["PRECEPT_DASHBOARD_FILE"] = "/x", ["PATH"] = "/bin", ["PRECEPT_WEB__BASEURL"] = "https://inherited.test" };
        (StoredVariable, bool)[] overrides =
        [
            (new StoredVariable("PRECEPT_WEB__BASEURL", "https://override.test", false), false),
            (new StoredVariable("PRECEPT_API__TIMEOUTMILLISECONDS", "9000", false), true),
            (new StoredVariable("UNRELATED", "x", false), false),
        ];

        var view = ProjectSettings.Build(folder.FullName, "staging", SettingsSchema.Default, inherited, overrides);

        var headless = Row(view, "Web:Headless");
        Check.Equal(("true", "true", "false"), (headless.Default, headless.Base, headless.Overlay), "default, base and overlay side by side");
        Check.Equal(("false", "overlay"), (headless.Effective, headless.Source), "the overlay wins over the base");
        Check.Equal("PRECEPT_WEB__HEADLESS", headless.Variable, "with its variable");

        var url = Row(view, "Web:BaseUrl");
        Check.Equal(("https://inherited.test", "https://override.test", "override"), (url.Inherited, url.Effective, url.Source), "a run variable wins over the dashboard's own");
        Check.False(url.OverrideForAll, "from this environment's set");

        var timeout = Row(view, "Api:TimeoutMilliseconds");
        Check.Equal(("9000", true), (timeout.Effective, timeout.OverrideForAll), "an override from the every-environment set says so");
        Check.Equal(("3", "inherited"), (Row(view, "MaxParallelism").Effective, Row(view, "MaxParallelism").Source), "the dashboard's environment reaches the run");
        Check.Equal(("30000", "default"), (Row(view, "Grpc:DeadlineMilliseconds").Effective, Row(view, "Grpc:DeadlineMilliseconds").Source), "an unset key reads as its default");
        Check.Equal("null", Row(view, "Filter:Exclude").Base, "a null in the file is shown as one");

        Check.False(view.Rows.Any(r => r.Key.Contains("DASHBOARD_FILE", StringComparison.OrdinalIgnoreCase)), "the dashboard's own file variable is not a setting");
        Check.False(view.Rows.Any(r => r.Key == "Web"), "a section is not a row");
        Check.Equal("vehicles.json", Row(view, "TestData:Files:1").Base, "a list entry is a row of its own");
        Check.Contains("one entry at a time", Row(view, "TestData:Files").CannotOverride ?? "", "a list is not overridden whole");
        Check.Contains("cannot be set here", Row(view, "Environment").CannotOverride ?? "", "the environment is the picker's");

        var own = Row(view, "Shop:Region");
        Check.Equal((false, "PRECEPT_Shop__Region", "eu"), (own.Known, own.Variable, own.Effective), "a project's own key is shown, as not Precept's");
        Check.Equal(0, view.Notes.Count, "nothing to warn about");
    }

    [Test("A secret's value is never in the view, from any layer")]
    public void Masks()
    {
        var folder = Folder();
        (StoredVariable, bool)[] overrides = [(new StoredVariable("PRECEPT_WEB__BASEURL", "https://secret.test", true), false)];
        var view = ProjectSettings.Build(folder.FullName, "local", SettingsSchema.Default, NoVariables, overrides);

        var hook = Row(view, "Reporting:Teams:WebhookUrl");
        Check.True(hook.Hidden, "a name that reads as a secret");
        Check.Equal((ProjectSettings.Mask, ProjectSettings.Mask), (hook.Base, hook.Effective), "masked even from a file");
        var url = Row(view, "Web:BaseUrl");
        Check.Equal((ProjectSettings.Mask, ProjectSettings.Mask, ProjectSettings.Mask), (url.Base, url.Override, url.Effective), "a secret override hides every layer of its key");

        var json = JsonSerializer.Serialize(view, DashboardProtocol.Json);
        Check.False(json.Contains("hook.test", StringComparison.Ordinal) || json.Contains("secret.test", StringComparison.Ordinal), "and neither value is anywhere in what the page is sent");
    }

    [Test("A missing overlay is noted, except for the environment that has none by design, and a broken file says so")]
    public void Notes()
    {
        var folder = Folder();
        Check.Contains("no precept.prod.json", string.Join(" ", ProjectSettings.Build(folder.FullName, "prod", SettingsSchema.Default, NoVariables, []).Notes), "a missing overlay");
        Check.Equal(0, ProjectSettings.Build(folder.FullName, "local", SettingsSchema.Default, NoVariables, []).Notes.Count, "local has no overlay by design");

        File.WriteAllText(Path.Combine(folder.FullName, "precept.staging.json"), "{ broken");
        Check.Contains("precept.staging.json could not be read", string.Join(" ", ProjectSettings.Build(folder.FullName, "staging", SettingsSchema.Default, NoVariables, []).Notes), "a file that will not parse");
    }

    [Test("The page asks for a project's settings and only it is answered; an environment the project lacks is refused")]
    public async Task Hub()
    {
        var home = Folder();
        var project = Path.Combine(home.FullName, "Acme.Tests.csproj");
        File.WriteAllText(project, "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
        var catalog = new ProjectCatalog(
            Path.Combine(Directory.CreateTempSubdirectory("precept-settings-home").FullName, CatalogFile.FileName),
            (_, _) => Task.FromResult(new ProjectFacts("Acme.Tests", "0.13.0", "local", "default", ["local", "staging"], "/out/a.dll", ["net10.0"])),
            _ => { },
            _ => { });
        await catalog.AddFolderAsync(home.FullName, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.SingleOrDefault()?.State == ProjectState.Ready, "the project is inspected");
        var id = catalog.Projects.Single().Id;

        var broadcast = new List<byte[]>();
        var toPage = new List<byte[]>();
        var runner = new NoRunner();
        var hub = new ProjectsHub(catalog, broadcast.Add, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None)
        {
            InheritedVariables = () => NoVariables,
        };
        var page = new UiPage(Guid.NewGuid(), toPage.Add);

        UiCommand Ask(string environment) => new UiCommand("projectSettings", null, null, null, null, null, id) with { Environment = environment, RequestId = "q1" };

        await hub.HandleAsync(Ask("staging"), page, CancellationToken.None);
        var answer = JsonSerializer.Deserialize<UiMessage>(toPage.Single(), DashboardProtocol.Json) as ProjectSettingsMessage;
        Check.Equal("q1", answer!.RequestId, "matched to the question");
        Check.Equal("false", answer.Settings!.Rows.Single(r => r.Key == "Web:Headless").Effective, "read from the project's folder");
        Check.Equal(0, broadcast.Count, "no other page is sent it");

        await hub.HandleAsync(Ask("../../etc"), page, CancellationToken.None);
        var refused = JsonSerializer.Deserialize<UiMessage>(toPage.Last(), DashboardProtocol.Json) as ProjectSettingsMessage;
        Check.Contains("no such environment", refused!.Problem ?? "", "only an environment the project has names a file to read");
    }

    [Test("An override replaces the environment's set with the variable added, sending back every secret without its value")]
    public void Overrides()
    {
        VariableView[] set = [new("PRECEPT_API__TOKEN", null, true), new("precept_web__headless", "true", false) { Origin = "ci.runsettings" }, new("OTHER", "1", false)];

        var with = SettingsOverrides.With(set, "PRECEPT_WEB__HEADLESS", "false", false);
        Check.Equal("PRECEPT_API__TOKEN,OTHER,PRECEPT_WEB__HEADLESS", string.Join(",", with.Select(e => e.Name)), "one entry per name, in any case");
        Check.True(with.Single(e => e.Name == "PRECEPT_API__TOKEN").Value is null, "the secret is kept, not sent");
        Check.Equal("false", with.Single(e => e.Name == "PRECEPT_WEB__HEADLESS").Value, "the override");

        Check.Equal("PRECEPT_API__TOKEN,OTHER", string.Join(",", SettingsOverrides.Without(set, "PRECEPT_WEB__HEADLESS").Select(e => e.Name)), "removing it");

        var unset = new SettingRow("Web:Headless", "PRECEPT_WEB__HEADLESS") { Type = "boolean", Default = "true", Effective = "true" };
        Check.False(SettingsOverrides.Shows(unset, "", everySetting: false), "a default nobody set is listed only when every setting is asked for");
        Check.True(SettingsOverrides.Shows(unset, "headless", everySetting: true), "by key");
        Check.True(SettingsOverrides.Shows(unset with { Base = "true" }, "PRECEPT_WEB", everySetting: false), "by variable");
        Check.False(SettingsOverrides.Shows(unset with { Key = "A", Variable = "PRECEPT_A", Base = "••", Hidden = true, Effective = "••" }, "••", everySetting: false), "a hidden value is not searched");
        Check.Equal("true,false", string.Join(",", SettingsOverrides.Choices(unset)!), "a boolean is picked, not typed");
    }

    private sealed class NoRunner : IProcessRunner
    {
        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine) => throw new InvalidOperationException("nothing runs here");
    }
}
