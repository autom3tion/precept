using System.Text;
using Precept.Dashboard;
using Precept.Dashboard.Projects;

namespace Precept.Tests;

/// <summary>
/// The exact JSON the dashboard sends its page, one sample per kind, which the page reads through the
/// records in Precept.Dashboard.Shared. A change here is a change to the page protocol, and has to be
/// made on purpose.
/// </summary>
[TestSuite("Dashboard page messages")]
[TestCategory("unit")]
public class DashboardUiMessagesTests
{
    private static readonly DateTimeOffset At = new(2026, 9, 24, 10, 30, 0, TimeSpan.Zero);

    internal static IEnumerable<(string Name, byte[] Json)> Samples()
    {
        var session = new SessionView("r1", "Shop.Tests", "local", "0.12.0", 1, 3, 2, At, SessionStatus.Running, null, false, "C:/shop/Shop.Tests.csproj");
        var facts = new ProjectFacts("Shop.Tests", "0.12.0", "local", "default", ["local", "ci"], "C:/shop/bin/Shop.Tests.dll", ["net10.0"]);
        var project = new ProjectView("p1", "C:/shop/Shop.Tests.csproj", ProjectSource.Folder, ProjectState.Ready, null, facts, new LastRun(3, 1, 0, At, "local", At), 4);
        var listing = new TestListing(
            [new ListedTestView("t1", "Checkout", "Cart", "Shop.Cart", ["smoke"], "Cart.feature", 12, 1)],
            "0.12.0", NamesOnly: false, FromLastGoodBuild: false, Note: null, ListedAt: At);
        var source = new TestSource("gherkin", "Cart.feature", "C:/shop/Cart.feature", 12, new SourceBlock(10, ["Scenario: Checkout"], 12), null, null, null, false);

        yield return ("session", UiMessages.Session(session));
        yield return ("removed", UiMessages.Removed("r1"));
        yield return ("project", UiMessages.Project(project));
        yield return ("project, nothing known yet", UiMessages.Project(new ProjectView("p2", "C:/x.csproj", ProjectSource.Run, ProjectState.Inspecting, null, null, null, null)));
        yield return ("projectRemoved", UiMessages.ProjectRemoved("p1"));
        yield return ("folderSuggestions", UiMessages.FolderSuggestions("C:/wo", new FolderSuggestions(["work", "world"], null)));
        yield return ("folderSuggestions, refused", UiMessages.FolderSuggestions("C:/nope", new FolderSuggestions([], "No such folder.")));
        yield return ("folderPreview, found", UiMessages.FolderPreviewFound("v1", [new PreviewedProject("Shop.Tests", "shop")]));
        yield return ("folderPreview, done", UiMessages.FolderPreviewDone("v1", new FolderPreview(1, false, null, "C:/work")));
        yield return ("folderPreview, done with a problem", UiMessages.FolderPreviewDone("v1", new FolderPreview(0, true, "Too many folders.")));
        yield return ("testSourceResult", UiMessages.TestSourceResult("q1", new SourceResult(source, null)));
        yield return ("testSourceResult, refused", UiMessages.TestSourceResult("q2", new SourceResult(null, "The file is gone.")));
        yield return ("folders", UiMessages.Folders([new FolderView("C:/work", 2, At, null), new FolderView("C:/new", 0, null, new FolderSearch(10, 1))], "Two folders."));
        yield return ("catalogProblem", UiMessages.CatalogProblem("The catalog could not be read."));
        yield return ("tests", UiMessages.Tests("p1", listing, busy: false));
        yield return ("tests, busy", UiMessages.Tests("p1", listing, busy: true));
        yield return ("output", UiMessages.Output("p1", ["Build succeeded."], reset: true));
        yield return ("launch", UiMessages.Launch("p1", new LaunchView("l1", "p1", LaunchState.Running, "r1", null, null, At, "All tests")));
        yield return ("launch, with variables", UiMessages.Launch("p1", new LaunchView("l1", "p1", LaunchState.Running, "r1", null, null, At, "All tests") { Variables = ["PRECEPT_API__TOKEN"] }));
        yield return ("launchRefused", UiMessages.LaunchRefused("p1", "A run is already going."));
        yield return ("variables", UiMessages.Variables("p1", [new VariableSetView(null, [new VariableView("SHARED", "1", false)]), new VariableSetView("ci", [new VariableView("PRECEPT_API__TOKEN", null, true)])]));
        yield return ("variablesRefused", UiMessages.VariablesRefused("p1", "ci", "FOO is in the list twice."));
        yield return ("replayed", UiMessages.Replayed());
        yield return ("message", UiMessages.Message("r1", Encoding.UTF8.GetBytes("""{"type":"dropped","count":2}""")));
    }

    // The folder "~" stands for is this machine's; the sample says where it goes, not what it is.
    private static string Text(byte[] json) =>
        Encoding.UTF8.GetString(json).Replace(
            "\"home\":" + System.Text.Json.JsonSerializer.Serialize(ProjectCatalog.ExpandHome("~"), DashboardProtocol.Json),
            "\"home\":\"~\"",
            StringComparison.Ordinal);

    private static readonly Dictionary<string, string> Expected = new()
    {
        ["session"] = """{"kind":"session","session":{"id":"r1","assembly":"Shop.Tests","environment":"local","preceptVersion":"0.12.0","protocol":1,"testCount":3,"maxParallelism":2,"startTime":"2026-09-24T10:30:00+00:00","status":"running","truncated":false,"projectPath":"C:/shop/Shop.Tests.csproj"}}""",
        ["removed"] = """{"kind":"removed","id":"r1"}""",
        ["project"] = """{"kind":"project","project":{"id":"p1","path":"C:/shop/Shop.Tests.csproj","source":"folder","state":"ready","facts":{"name":"Shop.Tests","preceptVersion":"0.12.0","defaultEnvironment":"local","defaultEnvironmentOrigin":"default","environments":["local","ci"],"targetPath":"C:/shop/bin/Shop.Tests.dll","targetFrameworks":["net10.0"]},"lastRun":{"passed":3,"failed":1,"skipped":0,"at":"2026-09-24T10:30:00+00:00","environment":"local","startedAt":"2026-09-24T10:30:00+00:00"},"testCount":4}}""",
        ["project, nothing known yet"] = """{"kind":"project","project":{"id":"p2","path":"C:/x.csproj","source":"run","state":"inspecting"}}""",
        ["projectRemoved"] = """{"kind":"projectRemoved","id":"p1"}""",
        ["folderSuggestions"] = """{"kind":"folderSuggestions","path":"C:/wo","names":["work","world"]}""",
        ["folderSuggestions, refused"] = """{"kind":"folderSuggestions","path":"C:/nope","names":[],"problem":"No such folder."}""",
        ["folderPreview, found"] = """{"kind":"folderPreview","previewId":"v1","found":[{"name":"Shop.Tests","folder":"shop"}],"done":false}""",
        ["folderPreview, done"] = """{"kind":"folderPreview","previewId":"v1","found":[],"done":true,"count":1,"truncated":false,"folder":"C:/work"}""",
        ["folderPreview, done with a problem"] = """{"kind":"folderPreview","previewId":"v1","found":[],"done":true,"count":0,"truncated":true,"problem":"Too many folders."}""",
        ["testSourceResult"] = """{"kind":"testSourceResult","requestId":"q1","ok":true,"source":{"language":"gherkin","file":"Cart.feature","absolutePath":"C:/shop/Cart.feature","line":12,"block":{"startLine":10,"lines":["Scenario: Checkout"],"markLine":12},"approximate":false}}""",
        ["testSourceResult, refused"] = """{"kind":"testSourceResult","requestId":"q2","ok":false,"problem":"The file is gone."}""",
        ["folders"] = """{"kind":"folders","folders":[{"path":"C:/work","projectCount":2,"searchedAt":"2026-09-24T10:30:00+00:00"},{"path":"C:/new","projectCount":0,"searching":{"looked":10,"found":1}}],"note":"Two folders.","home":"~"}""",
        ["catalogProblem"] = """{"kind":"catalogProblem","message":"The catalog could not be read."}""",
        ["tests"] = """{"kind":"tests","id":"p1","listing":{"tests":[{"id":"t1","name":"Checkout","suite":"Cart","className":"Shop.Cart","tags":["smoke"],"file":"Cart.feature","line":12,"maxAttempts":1}],"preceptVersion":"0.12.0","namesOnly":false,"fromLastGoodBuild":false,"listedAt":"2026-09-24T10:30:00+00:00"},"busy":false}""",
        ["tests, busy"] = """{"kind":"tests","id":"p1","busy":true}""",
        ["output"] = """{"kind":"output","id":"p1","lines":["Build succeeded."],"reset":true}""",
        ["launch"] = """{"kind":"launch","id":"p1","launch":{"id":"l1","projectId":"p1","state":"running","runId":"r1","startedAt":"2026-09-24T10:30:00+00:00","scope":"All tests"}}""",
        ["launch, with variables"] = """{"kind":"launch","id":"p1","launch":{"id":"l1","projectId":"p1","state":"running","runId":"r1","startedAt":"2026-09-24T10:30:00+00:00","scope":"All tests","variables":["PRECEPT_API__TOKEN"]}}""",
        ["launchRefused"] = """{"kind":"launchRefused","id":"p1","reason":"A run is already going."}""",
        ["variables"] = """{"kind":"variables","id":"p1","sets":[{"variables":[{"name":"SHARED","value":"1","secret":false}]},{"environment":"ci","variables":[{"name":"PRECEPT_API__TOKEN","secret":true}]}]}""",
        ["variablesRefused"] = """{"kind":"variablesRefused","id":"p1","environment":"ci","reason":"FOO is in the list twice."}""",
        ["replayed"] = """{"kind":"replayed"}""",
        ["message"] = """{"kind":"message","session":"r1","message":{"type":"dropped","count":2}}""",
    };

    [Test("Every kind of page message keeps its exact JSON")]
    public void ExactJson()
    {
        var samples = Samples().ToList();
        Check.Equal(Expected.Count, samples.Count, "one expectation per sample");
        foreach (var (name, json) in samples)
        {
            Check.Equal(Expected[name], Text(json), name);
        }
    }

    [Test("A frame for the page names its stream in the JSON in front of the run's frame")]
    public void FrameMeta()
    {
        var frame = UiMessages.Frame("r1", "t1", "", [1, 2, 3]);
        var length = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(frame);

        Check.Equal("""{"run":"r1","testId":"t1","name":""}""", Encoding.UTF8.GetString(frame, 4, length), "the stream's names");
        Check.Equal(new byte[] { 1, 2, 3 }, frame[(4 + length)..], "then the run's frame, untouched");
    }
}
