extern alias client;

using AddFolderModel = client::Precept.Dashboard.Client.Catalog.AddFolderModel;
using BrowserPage = client::Precept.Dashboard.Client.Browser.BrowserPage;
using CatalogText = client::Precept.Dashboard.Client.Catalog.CatalogText;
using DetailTab = client::Precept.Dashboard.Client.Catalog.DetailTab;
using EditorLinks = client::Precept.Dashboard.Client.Catalog.EditorLinks;
using ExplorerView = client::Precept.Dashboard.Client.Catalog.ExplorerView;
using FolderBrowserModel = client::Precept.Dashboard.Client.Catalog.FolderBrowserModel;
using FolderCatalog = client::Precept.Dashboard.Client.Catalog.FolderCatalog;
using GroupBy = client::Precept.Dashboard.Client.Catalog.GroupBy;
using HashRouter = client::Precept.Dashboard.Client.Navigation.HashRouter;
using ICommandChannel = client::Precept.Dashboard.Client.Connection.ICommandChannel;
using LiveSelection = client::Precept.Dashboard.Client.State.LiveSelection;
using PageMessages = client::Precept.Dashboard.Client.Wire.PageMessages;
using ProjectPage = client::Precept.Dashboard.Client.Catalog.ProjectPage;
using ProjectRuns = client::Precept.Dashboard.Client.Catalog.ProjectRuns;
using ProjectsState = client::Precept.Dashboard.Client.State.ProjectsState;
using RenderSchedule = client::Precept.Dashboard.Client.State.RenderSchedule;
using RunHistory = client::Precept.Dashboard.Client.State.RunHistory;
using RunsState = client::Precept.Dashboard.Client.State.RunsState;
using SourceHighlighter = client::Precept.Dashboard.Client.Catalog.SourceHighlighter;
using TestDetail = client::Precept.Dashboard.Client.Catalog.TestDetail;
using TestFilter = client::Precept.Dashboard.Client.Catalog.TestFilter;
using TestGroups = client::Precept.Dashboard.Client.Catalog.TestGroups;
using TestStatus = client::Precept.Dashboard.Client.Catalog.TestStatus;
using Toasts = client::Precept.Dashboard.Client.Feedback.Toasts;
using VariableSave = client::Precept.Dashboard.Client.Catalog.VariableSave;

namespace Precept.Tests;

/// <summary>The Blazor page's Projects view, without a browser: its rules are plain classes.</summary>
[TestSuite("Dashboard page projects")]
[TestCategory("unit")]
public class DashboardClientCatalogTests
{
    private const string ProjectId = "p1";
    private const string ProjectPath = "C:/shop/Shop.Tests.csproj";

    private static readonly ProjectFacts Facts = new("Shop.Tests", "0.12.0", "local", "default", ["local", "ci"], "C:/shop/bin/Shop.Tests.dll", ["net10.0"]);
    // Not "Listed": that name is the file's helper for a listed test, and three strings would fit both.
    private static FolderListing Shown(string folder, params string[] children) => new(
        folder,
        "/up",
        [new FolderEntry("/", "/"), new FolderEntry("here", folder)],
        [.. children.Select(name => new FolderEntry(name, folder + "/" + name))],
        false,
        [new FolderEntry("Home", "/home/me")],
        null);

    private static (FolderBrowserModel Browser, AddFolderModel Add, RecordingChannel Channel) Browser()
    {
        var channel = new RecordingChannel();
        var add = new AddFolderModel(Folders(channel), new Toasts(), () => { });
        return (new FolderBrowserModel(Folders(channel), add, () => { }), add, channel);
    }

    [Test("The folder browser opens at home and shows what the dashboard lists there")]
    public void BrowserOpensAtHome()
    {
        var (browser, add, channel) = Browser();

        browser.Open();
        Check.Equal("", channel.Sent.Single(c => c.Kind == "browseFolder").Path!, "no path asks for home");
        Check.True(browser.Loading && browser.Listing is null, "waiting, with nothing to show yet");

        browser.OnListing(new FolderListingMessage("", Shown("/home/me", "work")));
        Check.Equal("/home/me", browser.Listing!.Folder!, "the listing");
        Check.True(!browser.Loading, "no longer waiting");
        Check.Equal("/home/me", add.Text, "and the folder is handed to the add dialog");
        Check.Equal(0, channel.Sent.Count(c => c.Kind == "suggestFolders"), "without offering completions for a path nobody is typing");
    }

    // The dialog opens at home, and home is every checkout the reader has: searched on arrival it was
    // walked eight folders deep on every open, and one Enter added all of it.
    [Test("Home and a root are shown but not searched until the reader asks")]
    public void BrowserDoesNotSearchHomeOrARoot()
    {
        var (browser, add, channel) = Browser();
        browser.Open();
        browser.OnListing(new FolderListingMessage("", Shown("/home/me", "work")));

        Check.Equal(0, channel.Sent.Count(c => c.Kind == "previewFolder"), "home is not searched on arrival");
        Check.True(add.Held && !add.CanAdd, "it is held: in the field, and not something to add yet");

        browser.Go("/");
        browser.OnListing(new FolderListingMessage("/", Shown("/", "home") with { Parent = null }));
        Check.Equal(0, channel.Sent.Count(c => c.Kind == "previewFolder"), "nor is a root, which is the whole disk");

        browser.SearchHere();
        Check.Equal("/", channel.Sent.Single(c => c.Kind == "previewFolder").Path!, "until the reader asks for it");
        Check.True(!add.Held, "and then it is being searched like any other");

        browser.Go("/home/me/work");
        browser.OnListing(new FolderListingMessage("/home/me/work", Shown("/home/me/work")));
        Check.Equal("/home/me/work", channel.Sent.Last(c => c.Kind == "previewFolder").Path!, "a folder inside is searched at once");
    }

    [Test("Enter adds a path the reader typed, not a folder they only browsed to")]
    public void EnterDoesNotAddABrowsedFolder()
    {
        var (_, add, channel) = Browser();

        add.Show("/home/me/work");
        add.OnPreview(new FolderPreviewMessage(add.Preview!.Id, [], Done: true, 2, false, null, "/home/me/work"));
        Check.True(add.CanAdd, "the button would add it");

        add.Enter();
        Check.Equal(0, channel.Sent.Count(c => c.Kind == "addFolder"), "but Enter in the field does not: nobody typed that path");

        add.Add(() => { });
        Check.Equal("/home/me/work", channel.Sent.Single(c => c.Kind == "addFolder").Path!, "the button does");
    }

    [Test("The Add button names the folder it will add")]
    public void AddLabelNamesTheFolder()
    {
        var (_, add, _) = Browser();

        add.Show("/home/me/work");
        Check.Equal("Add folder", add.AddLabel, "nothing to name until the search has answered");

        add.OnPreview(new FolderPreviewMessage(add.Preview!.Id, [], Done: true, 2, false, null, "/home/me/work"));
        Check.Equal("Add \"work\" · 2 projects", add.AddLabel, "the folder, and what it holds");
    }

    [Test("A listing that arrives while the reader is typing does not replace what they typed")]
    public void ListingDoesNotOverwriteTyping()
    {
        var (browser, add, _) = Browser();
        browser.Open();
        browser.OnListing(new FolderListingMessage("", Shown("/home/me", "docs")));

        browser.Go("/home/me/docs");
        add.Changed("~/dev/sam");
        browser.OnListing(new FolderListingMessage("/home/me/docs", Shown("/home/me/docs")));

        Check.Equal("~/dev/sam", add.Text, "the field keeps what was typed after the click");
        Check.Equal("/home/me/docs", browser.Listing!.Folder!, "and the list still shows the folder that was clicked");
    }

    [Test("A listing lost with the connection is asked for again")]
    public void BrowserAsksAgainAfterAReconnect()
    {
        var (browser, _, channel) = Browser();
        browser.Open();

        browser.OnReconnect();
        browser.OnOpen();

        Check.Equal(2, channel.Sent.Count(c => c.Kind == "browseFolder"), "the answer died with the old connection, so the question is put again");
    }

    [Test("An answer for a folder the reader has left is not shown")]
    public void BrowserIgnoresALateListing()
    {
        var (browser, add, _) = Browser();
        browser.Open();
        browser.OnListing(new FolderListingMessage("", Shown("/home/me", "work", "play")));

        browser.Go("/home/me/work");
        browser.Go("/home/me/play");
        browser.OnListing(new FolderListingMessage("/home/me/work", Shown("/home/me/work")));

        Check.Equal("/home/me", browser.Listing!.Folder!, "the answer for the folder passed through is dropped");
        Check.Equal("/home/me", add.Text, "and the add dialog is not given it either");

        browser.OnListing(new FolderListingMessage("/home/me/play", Shown("/home/me/play")));
        Check.Equal("/home/me/play", browser.Listing!.Folder!, "the one waited for is shown");
        Check.Equal("/home/me/play", add.Text, "and handed on");
    }

    [Test("A folder that cannot be listed shows why and keeps the places")]
    public void BrowserShowsAProblem()
    {
        var (browser, add, channel) = Browser();
        browser.Open();
        browser.OnListing(new FolderListingMessage("", Shown("/home/me")));
        var previews = channel.Sent.Count(c => c.Kind == "previewFolder");

        browser.Go("/secret");
        browser.OnListing(new FolderListingMessage("/secret", new FolderListing(null, null, [], [], false, [new FolderEntry("Home", "/home/me")], "Can't read this folder.")));

        Check.Equal("Can't read this folder.", browser.Listing!.Problem!, "the reason");
        Check.Equal("Home", browser.Listing.Places[0].Name, "and the way out");
        Check.Equal("here", browser.Crumbs[^1].Name, "and the crumbs of the last folder that could be listed, so the way back up stays");
        Check.Equal(previews, channel.Sent.Count(c => c.Kind == "previewFolder"), "nothing is searched: there is no folder to search");
        Check.Equal("/home/me", add.Text, "and the add dialog still holds the last folder that was");
    }

    [Test("A path pasted into the field takes the browser there, once")]
    public void BrowserFollowsAPastedPath()
    {
        var (browser, add, channel) = Browser();
        browser.Open();
        browser.OnListing(new FolderListingMessage("", Shown("/home/me")));

        add.Show("/srv/tests");
        add.OnPreview(new FolderPreviewMessage(add.Preview!.Id, [], Done: true, 2, false, null, "/srv/tests"));

        Check.Equal("/srv/tests", channel.Sent.Last(c => c.Kind == "browseFolder").Path!, "the folder the preview resolved is browsed to");
        var before = channel.Sent.Count;
        browser.OnListing(new FolderListingMessage("/srv/tests", Shown("/srv/tests")));
        Check.Equal(before, channel.Sent.Count, "and arriving there does not search it a second time, or ask again");
        Check.Equal("/srv/tests", browser.Listing!.Folder!, "the browser is there");
    }

    private static readonly ProjectView Project = new(ProjectId, ProjectPath, ProjectSource.Folder, ProjectState.Ready, null, Facts, null, 3);

    [Test("Suites keep the source's order, and A to Z sorts numbers as numbers")]
    public void SuiteOrder()
    {
        var tests = new[] { Listed("t1", "Test 10", "Cart"), Listed("t2", "Test 2", "Cart"), Listed("t3", "Login", "Auth") };

        Check.Equal(new[] { "Cart", "Auth" }, TestGroups.Of(tests, GroupBy.Suite, alphabetically: false).Select(g => g.Name).ToArray(), "as discovered");
        var sorted = TestGroups.Of(tests, GroupBy.Suite, alphabetically: true);
        Check.Equal(new[] { "Auth", "Cart" }, sorted.Select(g => g.Name).ToArray(), "by name");
        Check.Equal(new[] { "Test 2", "Test 10" }, sorted[1].Tests.Select(t => t.Name).ToArray(), "2 before 10");
    }

    [Test("Tags are listed by name with the untagged last, and a test with two tags is in both")]
    public void TagGroups()
    {
        var tests = new[] { Listed("t1", "A", "Cart", "smoke", "api"), Listed("t2", "B", "Cart"), Listed("t3", "C", "Cart", "api") };
        var groups = TestGroups.Of(tests, GroupBy.Tag, alphabetically: false);

        Check.Equal(new[] { "@api", "@smoke", "No tag" }, groups.Select(g => g.Name).ToArray(), "names, then no tag");
        Check.Equal(2, groups[0].Tests.Count, "both api tests");
        Check.Equal(2, TestGroups.DistinctTests(groups.Take(2)), "a test in two picked tags counts once");
        Check.Equal("@api, @smoke", TestGroups.Label(GroupBy.Tag, [.. groups.Take(2)]), "a few tags are named");
    }

    [Test("Source is coloured as text only, whatever it holds")]
    public void Highlighting()
    {
        var gherkin = SourceHighlighter.Gherkin(["  Given the user \"<b>bob</b>\" has <count> items", "  | a | b |"]);
        Check.Equal("tok-kw", gherkin[0][1].Class, "the step keyword");
        Check.True(gherkin[0].Any(t => t.Class == "tok-str" && t.Text == "\"<b>bob</b>\""), "markup in a string is text in a token");
        Check.True(gherkin[0].Any(t => t.Class == "tok-num" && t.Text == "<count>"), "an outline's placeholder");
        Check.Equal("tok-table", gherkin[1].Single().Class, "a table row");

        var csharp = SourceHighlighter.CSharp(["[Test(\"x\")] public void A() /* one", "two */ var s = @\"q\";"]);
        Check.True(csharp[0].Any(t => t.Class == "tok-attr"), "an attribute");
        Check.True(csharp[0].Any(t => t.Class == "tok-kw" && t.Text == "public"), "a keyword");
        Check.Equal("tok-cm", csharp[1][0].Class, "a block comment carries over to the next line");
        Check.True(csharp[1].Any(t => t.Class == "tok-str" && t.Text == "@\"q\""), "a verbatim string");
        Check.Equal("[Test(\"x\")] public void A() /* one", string.Concat(csharp[0].Select(t => t.Text)), "no character lost or added");
    }

    [Test("An editor link encodes the path the way each editor reads it")]
    public void EditorLink()
    {
        Check.Equal("vscode://file/C:/my%20dir/Cart.cs:12", EditorLinks.For("vscode", @"C:\my dir\Cart.cs", 12), "a Windows path for VS Code");
        Check.Equal("cursor://file/home/me/%23shop/Cart.cs:3", EditorLinks.For("cursor", "/home/me/#shop/Cart.cs", 3), "a # cannot end the path early");
        Check.Equal("jetbrains://rider/navigate/reference?path=%2Fsrc%2FCart.cs&line=7", EditorLinks.For("rider", "/src/Cart.cs", 7), "Rider takes the path as a parameter");
        Check.True(EditorLinks.For("none", "/src/Cart.cs", 7) is null, "none means no link");
    }

    [Test("A share never reads 0% or 100% when it is neither, and clocks tick in whole seconds")]
    public void Wording()
    {
        Check.Equal(1, CatalogText.Percent(1, 1000), "a little is not nothing");
        Check.Equal(99, CatalogText.Percent(999, 1000), "almost is not everything");
        Check.Equal(100, CatalogText.Percent(5, 5), "everything is");
        Check.Equal("1:05", CatalogText.Clock(TimeSpan.FromSeconds(65.9)), "a running clock");
        Check.Equal("2 min 05 s", CatalogText.Duration(TimeSpan.FromSeconds(125)), "a duration that is over");
        Check.Equal("…/work/shop", CatalogText.ShortPath("C:/work/shop/Shop.Tests.csproj"), "the folder and its parent");
        Check.Equal("Shop.Tests", CatalogText.NameOf(Project with { Facts = null }), "a project not yet inspected is named after its file");
    }

    [Test("A long build's output is trimmed to its limit, and drawn again whole when it is")]
    public void OutputTrim()
    {
        var projects = new ProjectsState();
        projects.Apply(new OutputMessage(ProjectId, ["first"], Reset: true));
        var generation = projects.OutputGeneration(ProjectId);

        projects.Apply(new OutputMessage(ProjectId, [.. Enumerable.Range(0, ProjectsState.MaxOutputLines + 600).Select(i => $"line {i}")], Reset: false));

        Check.Equal(ProjectsState.MaxOutputLines, projects.Output(ProjectId).Count, "the newest lines are kept");
        Check.True(projects.OutputGeneration(ProjectId) > generation, "and the page redraws the whole output");
    }

    [Test("A test's status is its latest run's, and stopped once the process that ran it is gone")]
    public void Statuses()
    {
        var (projects, runs, projectRuns) = World();
        Feed(runs, UiMessages.Session(Session("r1", SessionStatus.Running)), Run("r1", new TestStartingMessage { TestId = "a" }));

        Check.Equal(TestStatus.Running, projectRuns.StatusOf(ProjectId, "a"), "a run from the same project file counts");
        Check.Equal(TestStatus.Idle, projectRuns.StatusOf(ProjectId, "b"), "a test no run holds");

        Feed(runs, UiMessages.Session(Session("r1", SessionStatus.Disconnected)));
        Check.Equal(TestStatus.Stopped, projectRuns.StatusOf(ProjectId, "a"), "its run's connection closed with the test running");
        Check.Equal(TestStatus.Failed, ProjectRuns.Worst([TestStatus.Passed, TestStatus.Failed, TestStatus.Running]), "one failure makes the group fail");
    }

    [Test("Run all sends the run, waits for its launch, then announces it on the run bar and in a toast")]
    public void RunAll()
    {
        var (projects, runs, projectRuns) = World();
        var channel = new RecordingChannel();
        var toasts = new Toasts(_ => new TaskCompletionSource().Task);
        var page = Page(projects, projectRuns, channel, toasts);

        page.RunAll(Project);
        var sent = channel.Sent.Single();
        Check.Equal("run", sent.Kind, "a run command");
        Check.Equal("all", sent.Scope, "for every test");
        Check.True(sent.Environment is null, "the default environment is left to the run to resolve");
        Check.True(page.IsPending(ProjectId, "run-all"), "the button shows busy");
        Check.False(page.CanRun(Project), "and no second run starts meanwhile");

        var launch = new LaunchView("l1", ProjectId, LaunchState.Building, null, null, null, DateTimeOffset.Now, "All tests");
        projects.Apply(new LaunchMessage(ProjectId, launch));

        Check.False(page.IsPending(ProjectId, "run-all"), "the launch answers the click");
        Check.Equal(3, page.RunBar(ProjectId, launch)?.Total, "the run bar knows how many tests were asked for");
        Check.Equal("▶ All tests launched · 3 tests", toasts.Items.Single().Text, "and the page that clicked says so");
    }

    [Test("A refused run says why, once, on the page that asked")]
    public void RefusedRun()
    {
        var (projects, runs, projectRuns) = World();
        var toasts = new Toasts(_ => new TaskCompletionSource().Task);
        var page = Page(projects, projectRuns, new RecordingChannel(), toasts);

        projects.Apply(new LaunchRefusedMessage(ProjectId, "Another page asked."));
        Check.Equal(0, toasts.Items.Count, "a refusal of another page's run is not this page's news");

        page.ChooseEnvironment(ProjectId, "ci");
        page.RunAll(Project);
        projects.Apply(new LaunchRefusedMessage(ProjectId, "A run is already going."));

        Check.Equal("The run was not started. A run is already going.", toasts.Items.Single().Text, "the reason, in an error");
        Check.True(page.CanRun(Project), "and the page can ask again");
    }

    [Test("The detail panel opens a failed test on its last run, and ignores an answer for a test it left")]
    public void DetailPanel()
    {
        var (projects, runs, projectRuns) = World();
        Feed(
            runs,
            UiMessages.Session(Session("r1", SessionStatus.Finished)),
            Run("r1", new TestFinishedMessage { TestId = "bad", Outcome = PreceptOutcome.Failed }));
        var channel = new RecordingChannel();
        var detail = new TestDetail(channel, projectRuns, new RenderSchedule());

        detail.Open(ProjectId, "bad");
        Check.Equal(DetailTab.Run, detail.Tab, "a failure opens on why it failed");
        var first = channel.Sent.Single().RequestId;

        detail.Open(ProjectId, "good");
        detail.OnSourceResult(new TestSourceResultMessage(first!, true, null, Source()));
        Check.True(detail.Loading, "the old test's source is not shown for the new one");
    }

    [Test("The folder field narrows its suggestions as the reader types, and a pick completes the path")]
    public void FolderSuggestions()
    {
        var model = new AddFolderModel(Folders(new RecordingChannel()), new Toasts(), () => { });

        model.Changed("C:/wo");
        model.OnSuggestions(new FolderSuggestionsMessage("C:/wo", ["work", "world", "Other"], null));
        Check.Equal(new[] { "work", "world" }, model.Matches.ToArray(), "names starting with what is typed");

        model.Changed("C:/work");
        Check.Equal(new[] { "work" }, model.Matches.ToArray(), "narrowed on the page before the next answer");

        model.TakeSuggestion();
        Check.Equal("C:/work/", model.Text, "Tab completes the folder and adds a separator, to keep going down");
        Check.Equal(0, model.Matches.Count, "and a new folder has no suggestions until it is asked about");
    }

    // The list covered the projects the preview had just found in the folder picked.
    [Test("Picking a suggestion closes the list on the folder, and the next keystroke opens it again")]
    public void FolderPick()
    {
        var model = new AddFolderModel(Folders(new RecordingChannel()), new Toasts(), () => { });
        model.Changed("C:/wo");
        model.OnSuggestions(new FolderSuggestionsMessage("C:/wo", ["work", "world"], null));

        model.Accept("work");
        Check.Equal("C:/work", model.Text, "a pick completes the folder, with no separator after it");
        Check.Equal(0, model.Shown.Count, "and closes the list, so the folder's projects show");

        model.Changed("C:/work/");
        model.OnSuggestions(new FolderSuggestionsMessage("C:/work/", ["acme"], null));
        Check.Equal(new[] { "acme" }, model.Shown.ToArray(), "typing / opens it on the folder's subfolders");

        model.Arrow(down: true);
        model.Enter();
        Check.Equal("C:/work/acme", model.Text, "Enter on a highlighted name picks it the same way");
        Check.Equal(0, model.Shown.Count, "and closes the list too");
    }

    // Explorer's "Copy as path" wraps the path in quotes, and a path in quotes is not fully qualified:
    // pasted as it came, it got no suggestions and "No folder here."
    [Test("A pasted path loses the quotes and leading spaces a file manager copies with it")]
    public void PastedFolderPath()
    {
        var channel = new RecordingChannel();
        var model = new AddFolderModel(Folders(channel), new Toasts(), () => { });

        model.Changed("\"C:\\work\\acme tests\"");
        Check.Equal("C:\\work\\acme tests", model.Text, "Explorer's quotes are dropped, and the field shows the path used");

        model.Changed("  '/Users/ada/work'");
        Check.Equal("/Users/ada/work", model.Text, "single quotes and leading spaces too");

        model.Changed("/Users/ada/My Tests ");
        Check.Equal("/Users/ada/My Tests ", model.Text, "a trailing space is left alone: it is where a folder name with a space is being typed");

        model.Changed("\"C:\\work");
        Check.Equal("\"C:\\work", model.Text, "an unmatched quote is the reader's, and stays");
    }

    [Test("A run button's label names the environment the run will use")]
    public void RunLabelNamesTheEnvironment()
    {
        var (projects, _, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());

        Check.Equal("Run all 3 on local", page.RunLabel(Project, "Run all 3"), "the default, before any pick");

        page.ChooseEnvironment(ProjectId, "ci");
        Check.Equal("Run all 3 on ci", page.RunLabel(Project, "Run all 3"), "the reader's pick");

        var narrowed = Project with { Facts = Facts with { Environments = ["local"] } };
        Check.Equal("Run all 3 on local", page.RunLabel(narrowed, "Run all 3"), "a pick the project no longer offers falls back to its default, as the command does");
    }

    [Test("A project with no environments is not said to run on one")]
    public void RunLabelWithoutEnvironments()
    {
        var (projects, _, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());

        var none = Project with { Facts = Facts with { Environments = [], DefaultEnvironment = "" } };
        Check.Equal("Run all 3", page.RunLabel(none, "Run all 3"), "nothing to name");
        Check.Equal("Run all 3", page.RunLabel(Project with { Facts = null }, "Run all 3"), "nor for a project not inspected yet");
    }

    [Test("The default environment says where it comes from, unless that is only the built-in default")]
    public void DefaultNote()
    {
        Check.Equal("default", CatalogText.DefaultNote("default"), "the built-in default has no origin worth naming");
        Check.Equal("default", CatalogText.DefaultNote(""), "nor does an unknown one");
        Check.Equal("default, from PRECEPT_ENVIRONMENT", CatalogText.DefaultNote("PRECEPT_ENVIRONMENT"), "a variable is named");
    }

    [Test("A project is found by its name or by any part of its path, whatever the case")]
    public void ProjectSearch()
    {
        Check.True(ProjectPage.Matches(Project, "shop"), "by name");
        Check.True(ProjectPage.Matches(Project, "SHOP.TESTS"), "whatever the case");
        Check.True(ProjectPage.Matches(Project, "C:/shop"), "by its folder");
        Check.True(ProjectPage.Matches(Project, ""), "an empty search hides nothing");
        Check.True(!ProjectPage.Matches(Project, "billing"), "and not by what it does not say");
    }

    [Test("The Projects page says in one line how its projects stand")]
    public void ProjectsOverview()
    {
        var at = new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);
        ProjectView With(string id, int? tests, LastRun? last) => Project with { Id = id, TestCount = tests, LastRun = last };

        var line = CatalogText.Overview([
            With("a", 1000, new LastRun(990, 0, 10, at)),
            With("b", 38, new LastRun(30, 2, 6, at)),
            With("c", 8, null),
            With("d", null, null),
        ]);
        Check.Equal("4 projects · 1,046 tests · 1 passing · 1 failing · 2 not run yet", line, "counted from each project's latest run");
        Check.Equal("1 project · 8 tests · 1 not run yet", CatalogText.Overview([With("c", 8, null)]), "only what there is, and one project is not 'projects'");
        Check.Equal(
            "1 project · 8 tests · 1 failing",
            CatalogText.Overview([With("e", 8, new LastRun(8, 0, 0, at, FailedOutsideTests: true))]),
            "a run that failed outside its tests is failing, although they all passed");
        Check.Equal("", CatalogText.Overview([]), "nothing to say about none");
    }

    [Test("A card says when its latest run was, how long it took and how much of the project it ran")]
    public void LatestFacts()
    {
        var now = new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.Zero);
        var run = new LastRun(Passed: 2, Failed: 1, Skipped: 0, At: now.AddHours(-2), Environment: "ci", StartedAt: now.AddHours(-2).AddSeconds(-90));

        var all = CatalogText.LatestFacts(run, testCount: 3, now);
        Check.Contains(CatalogText.Ago(run.At, now), all, "when");
        Check.Contains(CatalogText.Duration(TimeSpan.FromSeconds(90)), all, "how long");
        Check.True(!all.Contains(" of ", StringComparison.Ordinal), "a run of every test does not say '3 of 3'");
        Check.True(!all.Contains("ci", StringComparison.Ordinal), "the environment is the chip's to say, not this line's");

        Check.Contains("3 of 10 run", CatalogText.LatestFacts(run, testCount: 10, now), "a partial run says how much");

        var old = run with { StartedAt = null };
        Check.Equal(CatalogText.Ago(old.At, now), CatalogText.LatestFacts(old, 3, now), "a run saved before its start was recorded says only when");
    }

    private static TestListing Listing(params ListedTestView[] tests) => new(tests, "0.12.0", false, false, null, DateTimeOffset.Now);

    [Test("A status is in one filter's bucket, and a running test in none")]
    public void StatusBuckets()
    {
        Check.Equal(TestFilter.Passed, ProjectPage.BucketOf(TestStatus.Passed)!.Value, "passed");
        Check.Equal(TestFilter.Failed, ProjectPage.BucketOf(TestStatus.Failed)!.Value, "failed");
        Check.Equal(TestFilter.Skipped, ProjectPage.BucketOf(TestStatus.Skipped)!.Value, "skipped");
        Check.Equal(TestFilter.NotRun, ProjectPage.BucketOf(TestStatus.Idle)!.Value, "never run");
        Check.Equal(TestFilter.NotRun, ProjectPage.BucketOf(TestStatus.Stopped)!.Value, "a test whose process went away has no verdict either");
        Check.True(ProjectPage.BucketOf(TestStatus.Running) is null, "a running test has no verdict yet");

        Check.True(ProjectPage.Shows(TestFilter.Failed, TestStatus.Running), "and is shown under every filter: the test running now is never what a filter hides");
        Check.True(ProjectPage.Shows(TestFilter.All, TestStatus.Passed), "All shows everything");
        Check.True(!ProjectPage.Shows(TestFilter.Failed, TestStatus.Passed), "a filter hides the other verdicts");
    }

    [Test("The explorer narrows by name and by status together, and counts what the name leaves")]
    public void ExplorerFilters()
    {
        var (projects, runs, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());
        var listing = Listing(Listed("a", "Pay by card", "Checkout"), Listed("b", "Pay by invoice", "Checkout"), Listed("c", "Sign in", "Login"));
        Feed(runs, UiMessages.Session(Session("r1", SessionStatus.Running)), Run("r1", new TestStartingMessage { TestId = "a" }));

        ExplorerView all = page.Explorer(ProjectId, listing, alphabetically: false);
        Check.Equal("Checkout,Login", string.Join(",", all.Groups.Select(g => g.Name)), "no filter: every group");
        Check.True(!all.Filtered, "and it says nothing is filtered");
        Check.Equal(3, all.Counts[TestFilter.All], "three tests in all");
        Check.Equal(2, all.Counts[TestFilter.NotRun], "two never run");
        Check.Equal(0, all.Counts[TestFilter.Failed], "none failed");

        page.Filter = "pay";
        var named = page.Explorer(ProjectId, listing, false);
        Check.Equal("Checkout", string.Join(",", named.Groups.Select(g => g.Name)), "by name: only the group that has a match");
        Check.Equal(2, named.Counts[TestFilter.All], "the counts are of what the name leaves");
        Check.True(named.Filtered, "and it says so");

        page.SetStatusFilter(ProjectId, TestFilter.NotRun);
        var both = page.Explorer(ProjectId, listing, false);
        Check.Equal("a,b", string.Join(",", both.Groups.Single().Tests.Select(t => t.Id)), "the running test stays beside the one never run");
        Check.Equal(2, both.Complete["Checkout"].Tests.Count, "the whole group is still on hand, for a run of the suite");

        page.Filter = "";
        page.SetStatusFilter(ProjectId, TestFilter.Failed);
        var failed = page.Explorer(ProjectId, listing, false);
        Check.Equal("a", string.Join(",", failed.Groups.SelectMany(g => g.Tests).Select(t => t.Id)), "nothing failed: only the running test is left");
        Check.Equal("Checkout", failed.Selected.Single().Name, "and the selection is the first group that is left");
    }

    [Test("The status filter is each project's own, and clearing takes both filters off")]
    public void StatusFilterPerProject()
    {
        var (projects, _, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());

        page.SetStatusFilter(ProjectId, TestFilter.Failed);
        Check.Equal(TestFilter.Failed, page.StatusFilterOf(ProjectId), "kept for the project");
        Check.Equal(TestFilter.All, page.StatusFilterOf("other"), "and not for another");

        page.Filter = "pay";
        page.ClearFilters(ProjectId);
        Check.Equal(TestFilter.All, page.StatusFilterOf(ProjectId), "cleared");
        Check.Equal("", page.Filter, "with the name filter");
    }

    [Test("The explorer's summary counts every test of the project, whatever the filters")]
    public void ExplorerSummary()
    {
        var (projects, runs, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());
        var listing = Listing(Listed("a", "Pay by card", "Checkout"), Listed("b", "Sign in", "Login"));
        Feed(runs, UiMessages.Session(Session("r1", SessionStatus.Running)), Run("r1", new TestStartingMessage { TestId = "a" }));

        page.Filter = "sign";
        var view = page.Explorer(ProjectId, listing, false);

        Check.Equal(2, view.Summary.NotRun, "a running test and one never run: neither has a verdict, and the name filter hides neither from the summary");
        Check.Equal(0, view.Summary.Passed + view.Summary.Failed + view.Summary.Skipped, "nothing else");
        Check.Equal(0, page.Explorer(ProjectId, null, false).Groups.Count, "and a project not listed yet has no groups, not a crash");
    }

    // Toggle used to rebuild the selection from what the filter left on screen: sixty-five suites
    // picked, a filter typed, one box unticked, and sixty-three picks were gone when it was cleared.
    [Test("A filter does not cost the reader the suites they picked")]
    public void FilterKeepsTheSelection()
    {
        var (projects, _, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());
        var listing = Listing(Listed("a", "Pay by card", "Checkout"), Listed("b", "Sign in", "Login"), Listed("c", "Find a shop", "Search"));

        var open = page.Explorer(ProjectId, listing, false);
        page.Toggle(ProjectId, open.Selected, "Login");
        page.Toggle(ProjectId, page.Explorer(ProjectId, listing, false).Selected, "Search");
        Check.Equal("Checkout,Login,Search", string.Join(",", page.Explorer(ProjectId, listing, false).Selected.Select(g => g.Name)), "three picked");

        page.Filter = "sign";
        var narrowed = page.Explorer(ProjectId, listing, false);
        Check.Equal("Login", string.Join(",", narrowed.Selected.Select(g => g.Name)), "the filter shows one of them");
        page.Toggle(ProjectId, narrowed.Selected, "Login");

        page.Filter = "";
        Check.Equal("Checkout,Search", string.Join(",", page.Explorer(ProjectId, listing, false).Selected.Select(g => g.Name)), "unticking it took that one out and left the two the filter was hiding");
    }

    [Test("The explorer hands each test's status to the panes, so they do not look it up again")]
    public void ExplorerCarriesStatuses()
    {
        var (projects, runs, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());
        var listing = Listing(Listed("a", "Pay by card", "Checkout"), Listed("b", "Pay by invoice", "Checkout"), Listed("c", "Sign in", "Login"));
        Feed(runs, UiMessages.Session(Session("r1", SessionStatus.Running)), Run("r1", new TestStartingMessage { TestId = "a" }));

        page.Filter = "invoice";
        var view = page.Explorer(ProjectId, listing, false);

        Check.Equal(TestStatus.Running, view.Statuses["a"], "a test the filter hides still has its status");
        Check.Equal(TestStatus.Idle, view.Statuses["c"], "and one never run");
        Check.Equal(TestStatus.Running, view.StatusOf(view.Complete["Checkout"]), "a group's status is the worst of its whole group");
        Check.Equal(TestStatus.Idle, view.StatusOf(view.Complete["Login"]), "and idle when none of it ran");
    }

    [Test("A launch's verdict is what its bar is coloured by")]
    public void LaunchVerdict()
    {
        var (projects, _, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());
        LaunchView Launch(LaunchState state, int? exit = null) => new("l1", ProjectId, state, null, exit, null, DateTimeOffset.Now, "All tests");

        Check.Equal(TestStatus.Running, page.Verdict(Launch(LaunchState.Building)), "building is under way");
        Check.Equal(TestStatus.Running, page.Verdict(Launch(LaunchState.Running)), "so is running");
        Check.Equal(TestStatus.Failed, page.Verdict(Launch(LaunchState.Failed)), "a launch that could not start failed");
        Check.Equal(TestStatus.Stopped, page.Verdict(Launch(LaunchState.Stopped)), "a stopped one was stopped");
        Check.Equal(TestStatus.Failed, page.Verdict(Launch(LaunchState.Finished, exit: 1)), "finished with a bad exit and no run to explain it");
        Check.Equal(TestStatus.Idle, page.Verdict(Launch(LaunchState.Finished, exit: 0)), "finished cleanly with no run linked: nothing to colour it by");
    }

    [Test("The run bar names the environment the click named, until the run says its own")]
    public void LaunchEnvironmentComesFromTheRun()
    {
        var (projects, runs, projectRuns) = World();
        var page = Page(projects, projectRuns, new RecordingChannel(), new Toasts());
        page.ChooseEnvironment(ProjectId, "ci");
        page.RunAll(Project);
        var launch = new LaunchView("l1", ProjectId, LaunchState.Running, null, null, null, DateTimeOffset.Now, "All tests");
        projects.Apply(new LaunchMessage(ProjectId, launch));

        Check.Equal("ci", page.LaunchEnvironment(ProjectId, launch), "what the button said when it was clicked");

        var linked = launch with { RunId = "r1" };
        projects.Apply(new LaunchMessage(ProjectId, linked));
        Feed(runs, UiMessages.Session(Session("r1", SessionStatus.Running)));
        Check.Equal("local", page.LaunchEnvironment(ProjectId, linked), "the run's own word wins once it is heard, even when it differs");
    }

    private static (ProjectsState Projects, RunsState Runs, ProjectRuns ProjectRuns) World()
    {
        var projects = new ProjectsState();
        projects.Apply(new ProjectMessage(Project));
        var runs = new RunsState();
        return (projects, runs, new ProjectRuns(projects, runs, new RunHistory(new RecordingChannel(), runs)));
    }

    [Test("Only the answer to this page's own save ends it")]
    public void SaveIsAnsweredByItsOwn()
    {
        var channel = new RecordingChannel();
        var (projects, _, runs) = World();
        var save = new VariableSave(Page(projects, runs, channel, new Toasts()));
        List<bool> answered = [];
        projects.VariablesSaved += (_, request) => answered.Add(save.Answered(request));
        var dropped = false;
        projects.Dropped += () => dropped = save.End();

        Check.True(save.Start(ProjectId, "ci", [new VariableEdit("A", "1", false)]) is null, "sent");
        var asked = channel.Sent.Single(c => c.Kind == "setVariables").RequestId;

        projects.Apply(PageMessages.Read(UiMessages.Variables(ProjectId, []))!);
        projects.Apply(PageMessages.Read(UiMessages.Variables(ProjectId, [], "another page's"))!);
        Check.True(save.Pending, "a replay, or another page's save, says nothing about this one");

        projects.Apply(PageMessages.Read(UiMessages.Variables(ProjectId, [], asked))!);
        Check.Equal("False,False,True", string.Join(",", answered), "its own does");
        Check.False(save.Pending, "and ends it");

        save.Start(ProjectId, "ci", [new VariableEdit("A", "2", false)]);
        projects.Clear();
        Check.True(dropped && !save.Pending, "a dropped connection ends it unanswered");
    }

    [Test("A set too large for one command is not sent, and the reader is told")]
    public void SaveTooLarge()
    {
        var channel = new RecordingChannel();
        var (projects, _, runs) = World();
        var save = new VariableSave(Page(projects, runs, channel, new Toasts()));

        var problem = save.Start(ProjectId, null, [new VariableEdit("CERTIFICATE", new string('x', UiCommand.MaxBytes), true)]);

        Check.Contains("64 KB", problem ?? "", "the limit");
        Check.False(save.Pending, "nothing to wait for");
        Check.Equal(0, channel.Sent.Count, "the dashboard would close the connection on it");
        Check.True(save.Start(ProjectId, null, [new VariableEdit("CERTIFICATE", new string('x', UiCommand.MaxBytes - 1024), true)]) is null, "one that fits is sent");
    }

    private static ProjectPage Page(ProjectsState projects, ProjectRuns projectRuns, RecordingChannel channel, Toasts toasts) =>
        new(projects, projectRuns, channel, toasts, Router(), new LiveSelection(), new RenderSchedule(), _ => new TaskCompletionSource().Task);

    private static FolderCatalog Folders(RecordingChannel channel) => new(new ProjectsState(), channel, new Toasts(), new RenderSchedule());

    // The router is only read here; nothing in these tests navigates.
    private static HashRouter Router() => new(new TestNavigation(), new BrowserPage(new NoScript()));

    private static void Feed(RunsState runs, params byte[][] messages)
    {
        foreach (var json in messages)
        {
            runs.Apply(PageMessages.Read(json)!);
        }
    }

    private static byte[] Run(string runId, DashboardMessage message) => UiMessages.Message(runId, DashboardProtocol.Serialize(message));

    private static SessionView Session(string id, SessionStatus status) =>
        new(id, "Shop.Tests", "local", "0.12.0", 1, 3, 1, DateTimeOffset.Now, status, null, false, ProjectPath);

    private static ListedTestView Listed(string id, string name, string suite, params string[] tags) =>
        new(id, name, suite, "Shop." + suite, tags, null, null, 1);

    private static TestSource Source() =>
        new("csharp", "Cart.cs", "C:/shop/Cart.cs", 1, new SourceBlock(1, ["class Cart {}"], 1), null, null, null, false);

    private sealed class RecordingChannel : ICommandChannel
    {
        public List<UiCommand> Sent { get; } = [];

        public bool IsOpen => true;

        public int Generation => 1;

        public bool Send(UiCommand command)
        {
            Sent.Add(command);
            return true;
        }
    }

    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("http://127.0.0.1/", "http://127.0.0.1/");

        protected override void NavigateToCore(string uri, NavigationOptions options) => Uri = ToAbsoluteUri(uri).ToString();
    }

    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
