extern alias client;

using ICommandChannel = client::Precept.Dashboard.Client.Connection.ICommandChannel;
using PageMessages = client::Precept.Dashboard.Client.Wire.PageMessages;
using ProjectRuns = client::Precept.Dashboard.Client.Catalog.ProjectRuns;
using RecentRuns = client::Precept.Dashboard.Client.Catalog.RecentRuns;
using ProjectsState = client::Precept.Dashboard.Client.State.ProjectsState;
using RunHistory = client::Precept.Dashboard.Client.State.RunHistory;
using RunsState = client::Precept.Dashboard.Client.State.RunsState;
using TestStatus = client::Precept.Dashboard.Client.Catalog.TestStatus;

namespace Precept.Tests;

[TestSuite("Dashboard page history")]
[TestCategory("unit")]
public class DashboardClientHistoryTests
{
    private static readonly DateTimeOffset Day = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);
    private const string Csproj = "/src/Acme.Tests/Acme.Tests.csproj";

    private sealed class Channel : ICommandChannel
    {
        public List<UiCommand> Sent { get; } = [];

        public bool IsOpen { get; set; } = true;

        public int Generation { get; set; } = 1;

        public bool Send(UiCommand command)
        {
            if (!IsOpen)
            {
                return false;
            }

            Sent.Add(command);
            return true;
        }

        public string Kinds => string.Join(",", Sent.Select(c => c.Kind));
    }

    private sealed class Page
    {
        public Channel Channel { get; } = new();

        public RunsState Runs { get; } = new();

        public ProjectsState Projects { get; } = new();

        public RunHistory History { get; }

        public ProjectRuns ProjectRuns { get; }

        public Page()
        {
            History = new RunHistory(Channel, Runs);
            ProjectRuns = new ProjectRuns(Projects, Runs, History);
        }

        /// <summary>As PageController does: every message to every part.</summary>
        public void Receive(params byte[][] messages)
        {
            foreach (var bytes in messages)
            {
                var message = PageMessages.Read(bytes) ?? throw new PreceptAssertionException("the page could not read a message the server wrote");
                Runs.Apply(message);
                Projects.Apply(message);
                History.Apply(message);
            }
        }
    }

    private static RunSummaryView Summary(string id, int minutes = 0, string? project = Csproj) => new(
        id, "Acme.Tests", "local", project, Day.AddMinutes(minutes), Day.AddMinutes(minutes + 1), Finished: true, Detail: null,
        TestCount: 2, Passed: 1, Failed: 1, Skipped: 0);

    private static SessionView Session(string id, int minutes = 0, SessionStatus status = SessionStatus.Finished) => new(
        id, "Acme.Tests", "local", "1.2.3", DashboardProtocol.Version, TestCount: 2, MaxParallelism: 4,
        Day.AddMinutes(minutes), status, Detail: null, Truncated: false, ProjectPath: Csproj);

    private static byte[] Finished(string run, string testId, PreceptOutcome outcome = PreceptOutcome.Passed) =>
        UiMessages.Message(run, DashboardProtocol.Serialize(new TestFinishedMessage
        {
            TestId = testId, DisplayName = $"Test {testId}", ClassName = "Acme.CheckoutTests", Outcome = outcome,
            EndTime = Day, Messages = [$"log of {testId}"],
        }));

    private static byte[] Project(string id = "p1") => UiMessages.Project(new ProjectView(
        id, Csproj, ProjectSource.Folder, ProjectState.Ready, null,
        new ProjectFacts("Acme.Tests", "1.2.3", "local", "default", ["local"], "/out/Acme.Tests.dll", ["net10.0"]), null, null));

    [Test("A run's environments are its project's, so its chip takes the project's colour")]
    public void EnvironmentsOfARunsProject()
    {
        var page = new Page();
        page.Receive(Project());

        Check.Equal(new[] { "local" }, page.Projects.EnvironmentsOf(Csproj)!.ToArray(), "the project with that file");
        Check.True(page.Projects.EnvironmentsOf("/elsewhere/Other.csproj") is null, "a run of a project not on the list has none");
        Check.True(page.Projects.EnvironmentsOf(null) is null, "and neither has a run that could not tell its project");
    }

    [Test("The list is asked for once when Runs is shown, and again only when it changes")]
    public void TheListIsAskedForOnce()
    {
        var page = new Page();

        page.History.Sync(showingRuns: false, null, null);
        Check.Equal("", page.Channel.Kinds, "nothing is asked for a view nobody is looking at");

        page.History.Sync(showingRuns: true, null, null);
        page.History.Sync(showingRuns: true, null, null);
        Check.Equal("history", page.Channel.Kinds, "one question, however often the page redraws");

        page.Receive(UiMessages.History(null, null, [Summary("r2", 10), Summary("r1")], more: false));
        Check.Equal("r2,r1", string.Join(",", page.History.Runs.Select(r => r.Id)), "the answer is the list");
        Check.True(page.History.Loaded, "and the page knows it has one");

        page.Receive(UiMessages.HistoryChanged());
        page.History.Sync(showingRuns: true, null, null);
        Check.Equal("history,history", page.Channel.Kinds, "a run was added, so the list is asked for again");
    }

    [Test("A filter asks again, and an answer to the old filter is ignored")]
    public void AFilterAsksAgain()
    {
        var page = new Page();
        page.History.Sync(showingRuns: true, null, null);

        page.History.FilterBy(Csproj);
        page.History.Sync(showingRuns: true, null, null);
        Check.Equal(Csproj, page.Channel.Sent[^1].Path!, "the project's file is the filter");

        page.Receive(UiMessages.History(null, null, [Summary("everyones")], more: false));
        Check.Equal(0, page.History.Runs.Count, "the late answer to the question before is not shown as this one's");

        page.Receive(UiMessages.History(Csproj, null, [Summary("mine")], more: false));
        Check.Equal("mine", page.History.Runs.Single().Id, "this one's is");
    }

    [Test("Older runs are added below the ones already shown")]
    public void OlderRunsAreAppended()
    {
        var page = new Page();
        page.History.Sync(showingRuns: true, null, null);
        page.Receive(UiMessages.History(null, null, [Summary("r3", 20), Summary("r2", 10)], more: true));

        page.History.LoadOlder();

        Check.Equal(Day.AddMinutes(10), page.Channel.Sent[^1].Before!.Value, "it asks for what came before the oldest shown");
        page.Receive(UiMessages.History(null, Day.AddMinutes(10), [Summary("r1")], more: false));
        Check.Equal("r3,r2,r1", string.Join(",", page.History.Runs.Select(r => r.Id)), "added, not replacing");
        Check.False(page.History.More, "and that was the last of them");
    }

    [Test("A past run the reader picks is asked for once, and again after a reconnect")]
    public void APickedPastRunIsAskedFor()
    {
        var page = new Page();

        page.History.Sync(showingRuns: true, selectedRun: "old", null);
        page.History.Sync(showingRuns: true, selectedRun: "old", null);
        Check.Equal(1, page.Channel.Sent.Count(c => c.Kind == "openRun" && c.Run == "old"), "asked for once");

        page.Receive(UiMessages.StoredSession(Session("old")), Finished("old", "a"));
        Check.True(page.Runs.Run("old") is { Stored: true } run && run.Test("a") is not null, "it joins the page's runs, marked as one from the store");

        // The connection drops: the page throws its runs away, and the reader's pick outlives it.
        page.Runs.Clear();
        page.History.Clear();
        page.Channel.Generation++;
        page.History.Sync(showingRuns: true, selectedRun: "old", null);
        Check.Equal(2, page.Channel.Sent.Count(c => c.Kind == "openRun"), "so it is asked for again");
    }

    [Test("A run opened by its address is asked for, though the list was never on screen")]
    public void ARunOpenedByItsAddressIsAskedFor()
    {
        var page = new Page();

        page.History.Sync(showingRuns: false, selectedRun: "cold", openProject: null);
        page.History.Sync(showingRuns: false, selectedRun: "cold", openProject: null);

        Check.Equal("openRun", page.Channel.Kinds, "the run alone, once, and no list");
        Check.Equal("cold", page.Channel.Sent.Single().Run, "by its id");
    }

    [Test("A run that is no longer kept is said to be gone, and not asked for again")]
    public void AGoneRunIsSaidToBeGone()
    {
        var page = new Page();
        page.History.Sync(showingRuns: true, selectedRun: "pruned", null);

        page.Receive(UiMessages.RunGone("pruned"));
        page.History.Sync(showingRuns: true, selectedRun: "pruned", null);

        Check.True(page.History.IsGone("pruned"), "the page can say so");
        Check.Equal(1, page.Channel.Sent.Count(c => c.Kind == "openRun"), "instead of asking for ever");
    }

    [Test("A run of this sitting is asked for by nobody")]
    public void ALiveRunIsNotAskedFor()
    {
        var page = new Page();
        page.Receive(UiMessages.Session(Session("live", status: SessionStatus.Running)));

        page.History.Sync(showingRuns: true, selectedRun: "live", null);

        Check.False(page.Channel.Sent.Any(c => c.Kind == "openRun"), "the page already holds it");
    }

    [Test("Only a few opened past runs are held, and never the selected one is dropped")]
    public void OnlyAFewPastRunsAreHeld()
    {
        var page = new Page();
        for (var i = 0; i <= RunHistory.MaxOpened; i++)
        {
            page.Receive(UiMessages.StoredSession(Session($"r{i}", minutes: i)));
        }

        page.History.Sync(showingRuns: true, selectedRun: "r0", null);

        Check.True(page.Runs.Run("r0") is not null, "the run on screen is kept, though it is the oldest opened");
        Check.True(page.Runs.Run("r1") is null, "the next oldest went instead");
        Check.Equal(RunHistory.MaxOpened, page.Runs.Runs.Count(), "and the page holds no more than it should");
    }

    [Test("Runs are listed by when they started, whatever order the page heard of them in")]
    public void RunsAreOrderedByStart()
    {
        var page = new Page();
        page.Receive(UiMessages.Session(Session("today", minutes: 100, status: SessionStatus.Running)));
        page.Receive(UiMessages.StoredSession(Session("last-week", minutes: 0)));

        Check.Equal("today,last-week", string.Join(",", page.Runs.Runs.Select(r => r.Id)), "a past run opened later is not the newest run");
    }

    [Test("A run is shown at the top while it is going, and in history once it is kept")]
    public void NowOrHistory()
    {
        var page = new Page();
        page.Receive(UiMessages.Settings(90, historyKept: true, null));
        page.Receive(UiMessages.Session(Session("going", status: SessionStatus.Running)));
        page.Receive(UiMessages.Session(Session("done")));
        page.Receive(UiMessages.Session(Session("refused", status: SessionStatus.Rejected)));
        page.Receive(UiMessages.StoredSession(Session("opened")));

        string Now() => string.Join(",", page.Runs.Runs.Where(page.History.IsNow).Select(r => r.Id).Order());
        Check.Equal("going,refused", Now(), "a finished run is history's, and so is one opened from it");

        page.History.Sync(showingRuns: true, null, null);
        page.Receive(UiMessages.History(null, null, [], more: false));
        Check.Equal("done,going,refused", Now(), "but a finished run the dashboard has not kept is not left on neither list");
        page.Receive(UiMessages.HistoryChanged("done"));
        Check.Equal("going,refused", Now(), "until the dashboard says it has kept it");

        page.Receive(UiMessages.Settings(90, historyKept: false, "The run history could not be opened."));
        Check.Equal("done,going,refused", Now(), "with no history kept, the top list is all there is");
    }

    private static RunSummaryView Past(string id, int passed, int failed, int skipped = 0, bool finished = true, int seconds = 30) =>
        new(id, "Shop.Tests", "local", "/shop/Shop.Tests.csproj", Day, Day.AddSeconds(seconds), finished, null, passed + failed + skipped, passed, failed, skipped);

    [Test("A project's recent runs are asked for once, and again when history changes")]
    public void RecentRunsAreAskedOnce()
    {
        var page = new Page();
        string[] paths = ["/shop/Shop.Tests.csproj"];

        page.History.WantRecent(paths);
        page.History.WantRecent(paths);
        Check.Equal(1, page.Channel.Sent.Count(c => c.Kind == "recentRuns" && c.Path == paths[0]), "asked once, however often the list is drawn");
        Check.Equal(0, page.History.Recent(paths[0]).Count, "nothing to show until the answer");

        page.Receive(UiMessages.RecentRuns(paths[0], [Past("r2", 3, 0), Past("r1", 2, 1)]));
        Check.Equal("r2,r1", string.Join(",", page.History.Recent(paths[0]).Select(r => r.Id)), "newest first, as sent");

        page.Receive(UiMessages.HistoryChanged("r3"));
        page.History.WantRecent(paths);
        Check.Equal(2, page.Channel.Sent.Count(c => c.Kind == "recentRuns"), "a run was kept since: asked again");
        Check.Equal(2, page.History.Recent(paths[0]).Count, "and what was shown stays until the new answer");
    }

    [Test("A past run's verdict is its worst outcome, and a run that never finished has none")]
    public void RecentRunVerdicts()
    {
        Check.Equal(TestStatus.Passed, RecentRuns.Verdict(Past("a", 5, 0)), "all passed");
        Check.Equal(TestStatus.Failed, RecentRuns.Verdict(Past("b", 5, 1)), "one failure fails the run");
        Check.Equal(TestStatus.Skipped, RecentRuns.Verdict(Past("c", 0, 0, skipped: 2)), "nothing but skips");
        Check.Equal(TestStatus.Passed, RecentRuns.Verdict(Past("d", 4, 0, skipped: 1)), "a skip beside passes is still a pass");
        Check.Equal(TestStatus.Stopped, RecentRuns.Verdict(Past("e", 5, 0, finished: false)), "a run that ended without finishing is not a pass, whatever it had counted");
        Check.Equal(TestStatus.Idle, RecentRuns.Verdict(Past("f", 0, 0)), "a run of no tests");
        Check.Equal(TestStatus.Failed, RecentRuns.Verdict(Past("g", 5, 0) with { Detail = "[AfterSuite] threw" }), "a finished run with something to say failed outside its tests");
    }

    [Test("The strip of recent runs says in words what its colours show")]
    public void RecentRunsInWords()
    {
        Check.Equal("Last 3 runs: 2 passed, 1 failed", RecentRuns.Describe([Past("a", 1, 0), Past("b", 1, 1), Past("c", 2, 0)]), "by verdict, the commonest wording first");
        Check.Equal("Last run: 1 stopped", RecentRuns.Describe([Past("a", 1, 0, finished: false)]), "one run is not 'runs'");
        Check.Equal("", RecentRuns.Describe([]), "nothing to say about none");
    }

    [Test("The average duration is of the runs that finished")]
    public void RecentRunAverage()
    {
        Check.Equal(TimeSpan.FromSeconds(20), RecentRuns.Average([Past("a", 1, 0, seconds: 10), Past("b", 1, 0, seconds: 30), Past("c", 1, 0, finished: false, seconds: 600)])!.Value, "a run cut short would skew it");
        Check.True(RecentRuns.Average([Past("c", 1, 0, finished: false)]) is null, "none finished: no average");
        Check.True(RecentRuns.Average([]) is null, "no runs: no average");
    }

    [Test("A test's status comes from the store when the page holds no run of it")]
    public void StatusFromTheStore()
    {
        var page = new Page();
        page.Receive(Project());

        page.History.Sync(showingRuns: false, null, openProject: "p1");
        Check.Equal("projectResults", page.Channel.Kinds, "the open project's latest results are asked for");

        page.Receive(UiMessages.ProjectResults("p1", [new LatestResultView("a", "old", Day, "Failed", Day.AddMinutes(1), 5, 1, 1)]));

        Check.Equal(TestStatus.Failed, page.ProjectRuns.StatusOf("p1", "a"), "the dot is the stored verdict");
        Check.Equal(TestStatus.Idle, page.ProjectRuns.StatusOf("p1", "never-run"), "and a test with none is idle");
        Check.Equal("old", page.ProjectRuns.Pending("p1", "a")!, "the Last run tab knows which run to ask for");
        Check.True(page.ProjectRuns.Latest("p1", "a") is null, "and has nothing to show until it arrives");

        page.Receive(UiMessages.StoredSession(Session("old")), Finished("old", "a", PreceptOutcome.Failed));

        Check.Equal("old", page.ProjectRuns.Latest("p1", "a")!.Run.Id, "then it shows that run's result, log and all");
        Check.True(page.ProjectRuns.Pending("p1", "a") is null, "and waits for nothing");
    }

    [Test("A run the page holds wins over an older stored result")]
    public void AHeldRunWinsOverAnOlderStoredOne()
    {
        var page = new Page();
        page.Receive(Project());
        page.Receive(UiMessages.ProjectResults("p1", [new LatestResultView("a", "old", Day, "Failed", Day.AddMinutes(1), 5, 1, 1)]));

        page.Receive(UiMessages.Session(Session("now", minutes: 60, status: SessionStatus.Running)), Finished("now", "a"));

        Check.Equal(TestStatus.Passed, page.ProjectRuns.StatusOf("p1", "a"), "a run of this sitting is not in the store until it ends, and is newer than anything there");
        Check.True(page.ProjectRuns.Pending("p1", "a") is null, "so nothing is fetched");
    }

    [Test("The settings are the dashboard's, and a choice is sent to it")]
    public void SettingsAreHeldAndSent()
    {
        var page = new Page();

        page.Receive(UiMessages.Settings(180, historyKept: true, null));
        Check.Equal(180, page.History.RetentionDays, "what the dashboard says");

        page.History.SetRetention(30);
        Check.Equal(30, page.Channel.Sent[^1].Days!.Value, "a choice goes to the dashboard");
        Check.Equal(180, page.History.RetentionDays, "and is shown once the dashboard says it took it");
    }

    [Test("A file the dashboard could not find is remembered as missing, whoever asked")]
    public void AMissingFileIsRemembered()
    {
        var missing = new client::Precept.Dashboard.Client.Attachments.MissingFiles();

        Check.False(missing.Contains("r1", "/out/a.png"), "nothing is missing until the dashboard says so");
        missing.Note("r1", "/out/a.png", status: 200);
        missing.Note("r1", "/out/b.png", status: 404);

        Check.False(missing.Contains("r1", "/out/a.png"), "a file that opened is not");
        Check.True(missing.Contains("r1", "/out/b.png"), "one the dashboard had no file for is");
        Check.False(missing.Contains("r2", "/out/b.png"), "for that run only");
    }

    [Test("A change keeps the older runs the reader had loaded")]
    public void AChangeKeepsOlderPages()
    {
        var page = new Page();
        page.History.Sync(showingRuns: true, null, null);
        page.Receive(UiMessages.History(null, null, [Summary("r3", 30), Summary("r2", 20)], more: true));
        page.History.LoadOlder();
        page.Receive(UiMessages.History(null, Day.AddMinutes(20), [Summary("r1", 10)], more: false));

        page.Receive(UiMessages.HistoryChanged("r4"));
        page.History.Sync(showingRuns: true, null, null);
        page.Receive(UiMessages.History(null, null, [Summary("r4", 40), Summary("r3", 30)], more: true));

        Check.Equal("r4,r3,r2,r1", string.Join(",", page.History.Runs.Select(r => r.Id)), "a new run goes on top; what was scrolled to stays");
        Check.False(page.History.More, "and the end of the list is still the end");
    }

    [Test("A run said to be gone is asked for again once history changes")]
    public void GoneIsNotForEver()
    {
        var page = new Page();
        page.History.Sync(showingRuns: true, selectedRun: "early", null);
        page.Receive(UiMessages.RunGone("early"));
        Check.True(page.History.IsGone("early"), "asked before the dashboard had imported it");

        page.Receive(UiMessages.HistoryChanged("early"));
        page.History.Sync(showingRuns: true, selectedRun: "early", null);

        Check.False(page.History.IsGone("early"), "history changed, so the answer may have");
        Check.Equal(2, page.Channel.Sent.Count(c => c.Kind == "openRun"), "and it is asked for again");
    }
}
