extern alias client;

using Precept.Dashboard;
using ClientFrameKey = client::Precept.Dashboard.Client.State.FrameKey;
using GridEmpty = client::Precept.Dashboard.Client.State.GridEmpty;
using GridWall = client::Precept.Dashboard.Client.State.GridWall;
using LiveSelection = client::Precept.Dashboard.Client.State.LiveSelection;
using RunText = client::Precept.Dashboard.Client.Runs.RunText;
using RunsState = client::Precept.Dashboard.Client.State.RunsState;
using TestStatus = client::Precept.Dashboard.Client.Catalog.TestStatus;
using WatchPlanner = client::Precept.Dashboard.Client.State.WatchPlanner;
using PageMessages = client::Precept.Dashboard.Client.Wire.PageMessages;

namespace Precept.Tests;

/// <summary>
/// The Blazor page's state, fed with the JSON the real server writes: the server's own
/// <see cref="UiMessages"/> produce every message here, so a field the two sides name differently
/// fails these tests rather than a browser.
/// </summary>
[TestSuite("Dashboard page state")]
[TestCategory("unit")]
public class DashboardClientStateTests
{
    private const string RunId = "run-1";

    private static readonly SessionView Session = new(
        RunId, "Shop.Tests", "local", "0.12.0", DashboardProtocol.Version, TestCount: 3, MaxParallelism: 1,
        DateTimeOffset.Now, SessionStatus.Running, Detail: null, Truncated: false, ProjectPath: null);

    [Test("A run is named after its project file, and after its assembly when it could not tell")]
    public void RunNames()
    {
        var withProject = Feed(UiMessages.Session(Session with { ProjectPath = @"C:\shop\Checkout.Tests.csproj" }));
        Check.Equal("Checkout.Tests", RunText.NameOf(withProject.Run(RunId)!), "the file name without its extension, whichever separator");

        var without = Feed(UiMessages.Session(Session));
        Check.Equal("Shop.Tests", RunText.NameOf(without.Run(RunId)!), "the assembly");
    }

    [Test("A test's status and a run's verdict come from one place")]
    public void RunVerdicts()
    {
        var runs = Feed(
            UiMessages.Session(Session),
            RunMessage(new TestStartingMessage { TestId = "a" }),
            RunMessage(new TestStartingMessage { TestId = "b" }));
        var run = runs.Run(RunId)!;
        Check.Equal(TestStatus.Running, RunText.StatusOf(run.Test("a")!), "a test without a verdict is running");
        Check.Equal(TestStatus.Running, RunText.Verdict(run), "and so is its run");

        Apply(runs, RunMessage(new TestFinishedMessage { TestId = "a", Outcome = PreceptOutcome.Failed }));
        Apply(runs, RunMessage(new TestFinishedMessage { TestId = "b", Outcome = PreceptOutcome.Inconclusive }));
        Check.Equal(TestStatus.Failed, RunText.StatusOf(run.Test("a")!), "failed");
        Check.Equal(TestStatus.Skipped, RunText.StatusOf(run.Test("b")!), "anything that neither passed nor failed is skipped");

        Apply(runs, UiMessages.Session(Session with { Status = SessionStatus.Finished }));
        Check.Equal(TestStatus.Failed, RunText.Verdict(run), "one failure fails the run");

        Apply(runs, UiMessages.Session(Session with { Status = SessionStatus.Disconnected }));
        Check.Equal(TestStatus.Stopped, RunText.Verdict(run), "a run that ended without finishing is stopped, whatever it had counted");

        Apply(runs, UiMessages.Session(Session with { Status = SessionStatus.Rejected }));
        Check.Equal(TestStatus.Failed, RunText.Verdict(run), "a run the dashboard refused is failed");
    }

    [Test("A run's progress is its finished tests out of the tests it said it has")]
    public void RunProgress()
    {
        var runs = Feed(
            UiMessages.Session(Session),
            RunMessage(new TestStartingMessage { TestId = "a" }),
            RunMessage(new TestFinishedMessage { TestId = "a", Outcome = PreceptOutcome.Passed }),
            RunMessage(new TestStartingMessage { TestId = "b" }));
        var run = runs.Run(RunId)!;

        Check.Equal(1.0 / 3, RunText.Fraction(run)!.Value, "one of three");
        Check.Equal("1 of 3 · 1 running", RunText.Progress(run), "in words, with what is running now");

        var unknown = Feed(UiMessages.Session(Session with { TestCount = 0 }), RunMessage(new TestStartingMessage { TestId = "a" }));
        Check.True(RunText.Fraction(unknown.Run(RunId)!) is null, "a run that did not say how many tests it has has no fraction");
        Check.Equal("0 done · 1 running", RunText.Progress(unknown.Run(RunId)!), "and says only what it has done");
    }

    [Test("A test is built up from the run's messages, and the verdict's log replaces the live one")]
    public void TestLifecycle()
    {
        var runs = Feed(
            UiMessages.Session(Session),
            RunMessage(new TestStartingMessage { TestId = "a", DisplayName = "Checkout", ClassName = "Shop", MaxAttempts = 1 }),
            RunMessage(new LogMessage { Entries = [new DashboardLogEntry { TestId = "a", Lines = ["one", "<b>two</b>"] }] }));

        var test = runs.Run(RunId)!.Test("a")!;
        Check.Equal("Checkout", test.Name, "the display name is the one the run sent");
        Check.True(test.IsRunning, "it is running until its verdict");
        Check.Equal(new[] { "one", "<b>two</b>" }, test.LogLines().ToArray(), "the live lines are kept as text");

        Apply(runs, RunMessage(new TestFinishedMessage
        {
            TestId = "a", DisplayName = "Checkout", ClassName = "Shop", Outcome = PreceptOutcome.Failed,
            Messages = ["the whole log"], Failure = new DashboardFailure { Type = "E", Message = "boom" },
        }));

        Check.False(test.IsRunning, "the verdict ends it");
        Check.Equal("failed", test.Status, "with the run's outcome");
        Check.Equal(new[] { "the whole log" }, test.LogLines().ToArray(), "and the verdict's log");
        Check.Equal(0, test.Live.Count, "the live copy is dropped");
    }

    [Test("A retried test's live log carries the same attempt headers its finished log will")]
    public void AttemptHeaders()
    {
        var runs = Feed(
            UiMessages.Session(Session),
            RunMessage(new TestStartingMessage { TestId = "a", MaxAttempts = 3 }),
            RunMessage(new LogMessage { Entries = [new DashboardLogEntry { TestId = "a", Attempt = 1, Lines = ["first"] }] }),
            RunMessage(new AttemptStartingMessage { TestId = "a", Attempt = 2 }),
            RunMessage(new LogMessage { Entries = [new DashboardLogEntry { TestId = "a", Attempt = 2, Lines = ["second"] }] }));

        Check.Equal(
            new[] { "[Attempt 1 of 3]", "first", "[Attempt 2 of 3]", "second" },
            runs.Run(RunId)!.Test("a")!.LogLines().ToArray(),
            "each attempt under its own header");
    }

    [Test("A kind the page does not show is ignored, and a known one after it still applies")]
    public void UnknownKindIgnored()
    {
        var project = Encoding("""{"kind":"project","project":{"id":"p"}}""");
        var runs = Feed(project, UiMessages.Session(Session), UiMessages.Replayed());

        Check.Equal(1, runs.Runs.Count(), "the run is there");
        Check.True(runs.Replayed, "and the end of the replay was seen");
    }

    [Test("A forgotten run is gone from the page")]
    public void RemovedRun()
    {
        var runs = Feed(UiMessages.Session(Session), UiMessages.Removed(RunId));

        Check.Equal(0, runs.Runs.Count(), "no run left");
    }

    [Test("The page watches running browsers, and unwatches before it watches")]
    public void WatchPlan()
    {
        var runs = Feed(
            UiMessages.Session(Session),
            RunMessage(new TestStartingMessage { TestId = "a" }),
            RunMessage(new TestStartingMessage { TestId = "b" }),
            RunMessage(new LiveSessionAttachedMessage { TestId = "a", Session = "", Kind = "chromium" }));
        var selection = new LiveSelection();
        selection.Offer(RunId, catchingUp: false);
        var planner = new WatchPlanner(runs, selection);

        var first = planner.Plan(planner.ListWatches());
        Check.Equal("watch|a|thumb", Describe(first.Single()), "a thumbnail for the one test with a browser");
        Check.Equal(0, planner.Plan(planner.ListWatches()).Count, "and nothing again while nothing changed");

        Apply(runs, RunMessage(new LiveSessionAttachedMessage { TestId = "b", Session = "", Kind = "chromium" }));
        selection.SelectTest("a");
        var second = planner.Plan(planner.ListWatches()).Select(Describe).ToArray();
        Check.Equal(new[] { "watch|a|full", "watch|b|thumb" }, second.Order().ToArray(), "the selected test in full, the other as a thumbnail");

        var hidden = planner.Plan(new Dictionary<ClientFrameKey, string>()).Select(Describe).ToArray();
        Check.Equal(new[] { "unwatch|a|", "unwatch|b|" }, hidden.Order().ToArray(), "a hidden page watches nothing");
        Check.False(planner.IsWatching(new ClientFrameKey(RunId, "a", "")), "and drops a frame still in flight");
    }

    [Test("A test that ends takes its watch with it at once")]
    public void EndedTestForgotten()
    {
        var runs = Feed(
            UiMessages.Session(Session),
            RunMessage(new TestStartingMessage { TestId = "a" }),
            RunMessage(new LiveSessionAttachedMessage { TestId = "a", Session = "", Kind = "chromium" }));
        var selection = new LiveSelection();
        selection.Offer(RunId, catchingUp: false);
        var planner = new WatchPlanner(runs, selection);
        planner.Plan(planner.ListWatches());

        var forgotten = planner.Forget(RunId, "a");

        Check.Equal("unwatch|a|", Describe(forgotten.Single()), "the run is told to stop");
        Check.False(planner.IsWatching(new ClientFrameKey(RunId, "a", "")), "and its frames are no longer wanted");
    }

    [Test("The Grid shows running browsers oldest first, then finished ones newest first")]
    public void GridOrder()
    {
        var runs = Feed(
            UiMessages.Session(Session),
            RunMessage(Started("late", Start.AddSeconds(5))),
            RunMessage(Started("early", Start)),
            RunMessage(Started("done", Start)),
            RunMessage(Browser("late")),
            RunMessage(Browser("early")),
            RunMessage(Browser("done")),
            RunMessage(Finished("done", Start.AddSeconds(8))));
        var grid = new GridWall(runs, new LiveSelection());

        var tiles = grid.Tiles(Start.AddSeconds(10));

        Check.Equal(new[] { "early", "late", "done" }, tiles.Select(t => t.Test.Id).ToArray(), "running by start, then finished");
        Check.False(tiles[2].Running, "the finished test keeps its tile for a while");
        Check.Equal(2, grid.LiveCount, "and only open browsers count as live");
    }

    [Test("A finished tile goes after ten seconds, unless kept while its run goes on")]
    public void GridLinger()
    {
        var runs = Feed(UiMessages.Session(Session), RunMessage(Started("a", Start)), RunMessage(Browser("a")), RunMessage(Finished("a", Start)));
        var grid = new GridWall(runs, new LiveSelection());

        Check.Equal(1, grid.Tiles(Start.AddSeconds(9)).Count, "still on the wall at nine seconds");
        Check.Equal(0, grid.Tiles(Start.AddSeconds(10)).Count, "gone at ten");
        Check.Equal(GridEmpty.Idle, grid.EmptyReason(Start.AddSeconds(10)), "and the wall says nothing is open");

        grid.KeepFinished = true;
        Check.Equal(1, grid.Tiles(Start.AddMinutes(5)).Count, "kept while the run goes on");

        Apply(runs, RunMessage(new RunFinishedMessage { EndTime = Start.AddMinutes(5) }));
        Check.Equal(0, grid.Tiles(Start.AddMinutes(5)).Count, "and let go when it ends");
    }

    [Test("The Grid streams tiles near the screen, up to its limit, and the focused one in full")]
    public void GridWatches()
    {
        var messages = new List<byte[]> { UiMessages.Session(Session) };
        for (var i = 0; i < GridWall.MaxThumbnails + 2; i++)
        {
            messages.Add(RunMessage(Started($"t{i}", Start.AddSeconds(i))));
            messages.Add(RunMessage(Browser($"t{i}")));
        }

        var runs = Feed([.. messages]);
        var grid = new GridWall(runs, new LiveSelection());
        var now = Start.AddMinutes(1);
        Check.Equal(0, grid.Watches(now).Count, "nothing is watched until the page says what is near the screen");

        grid.SetNear(grid.Tiles(now).Select(t => t.Key), []);
        var watches = grid.Watches(now);
        Check.Equal(GridWall.MaxThumbnails, watches.Count, "no more thumbnails than the limit");
        Check.Equal(2, grid.Capped.Count, "the rest say they are not streamed");

        var focused = grid.Tiles(now)[^1].Key;
        grid.Focus(focused);
        Check.Equal("full", grid.Watches(now)[focused], "the focused tile is streamed in full, over the limit");
    }

    [Test("The Grid's run filter and the list's search both narrow the wall")]
    public void GridFilters()
    {
        var runs = Feed(UiMessages.Session(Session), RunMessage(Started("checkout", Start)), RunMessage(Browser("checkout")));
        var selection = new LiveSelection();
        var grid = new GridWall(runs, selection);

        selection.SearchFor("payment");
        Check.Equal(GridEmpty.Filtered, grid.EmptyReason(Start), "a search that hides every tile says so");

        selection.SearchFor("");
        grid.RunFilter = "another-run";
        Check.Equal(0, grid.Tiles(Start).Count, "another run's filter shows none of this run's tiles");
        grid.ForgetRun("another-run");
        Check.Equal(1, grid.Tiles(Start).Count, "and a run that is gone takes its filter with it");
    }

    [Test("A page that opens on stored runs selects the newest, which the dashboard replays last")]
    public void NewestRunSelected()
    {
        var selection = new LiveSelection();

        // The dashboard replays its runs oldest first.
        selection.Offer("oldest", catchingUp: true);
        selection.Offer("middle", catchingUp: true);
        selection.Offer("newest", catchingUp: true);
        Check.Equal("newest", selection.RunId, "the run at the top of the list is the one shown");

        selection.Offer("started-later", catchingUp: false);
        Check.Equal("newest", selection.RunId, "a run that starts once the page is open does not take the view away");

        selection.SelectRun("oldest");
        selection.Offer("middle", catchingUp: true);
        selection.Offer("newest", catchingUp: true);
        Check.Equal("oldest", selection.RunId, "a run the reader picked survives the replay after a reconnect");
    }

    [Test("A page with nothing selected selects a run that starts later")]
    public void FirstLiveRunSelected()
    {
        var selection = new LiveSelection();

        selection.Offer("first", catchingUp: false);

        Check.Equal("first", selection.RunId, "a reader who opened an empty page sees the run as soon as it starts");
    }

    private static readonly DateTimeOffset Start = new(2026, 9, 24, 12, 0, 0, TimeSpan.Zero);

    private static TestStartingMessage Started(string id, DateTimeOffset at) => new() { TestId = id, DisplayName = id, StartTime = at };

    private static LiveSessionAttachedMessage Browser(string id) => new() { TestId = id, Session = "", Kind = "chromium" };

    private static TestFinishedMessage Finished(string id, DateTimeOffset at) =>
        new() { TestId = id, DisplayName = id, Outcome = PreceptOutcome.Passed, EndTime = at };

    private static RunsState Feed(params byte[][] messages)
    {
        var runs = new RunsState();
        foreach (var message in messages)
        {
            Apply(runs, message);
        }

        return runs;
    }

    private static void Apply(RunsState runs, byte[] json) =>
        runs.Apply(PageMessages.Read(json) ?? throw new InvalidOperationException("no message"));

    private static byte[] RunMessage(DashboardMessage message) =>
        UiMessages.Message(RunId, DashboardProtocol.Serialize(message));

    private static byte[] Encoding(string json) => System.Text.Encoding.UTF8.GetBytes(json);

    private static string Describe(UiCommand command) => $"{command.Kind}|{command.TestId}|{command.Mode}";
}
