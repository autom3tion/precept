extern alias client;

using System.Text.Json;
using Precept.Dashboard;
using ClientFrameKey = client::Precept.Dashboard.Client.State.FrameKey;
using LiveSelection = client::Precept.Dashboard.Client.State.LiveSelection;
using RunsState = client::Precept.Dashboard.Client.State.RunsState;
using WatchPlanner = client::Precept.Dashboard.Client.State.WatchPlanner;
using WireJson = client::Precept.Dashboard.Client.Wire.WireJson;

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
        selection.SelectRunIfNone(RunId);
        var planner = new WatchPlanner(runs, selection);

        var first = planner.Plan(visible: true);
        Check.Equal("watch|a|thumb", Describe(first.Single()), "a thumbnail for the one test with a browser");
        Check.Equal(0, planner.Plan(visible: true).Count, "and nothing again while nothing changed");

        Apply(runs, RunMessage(new LiveSessionAttachedMessage { TestId = "b", Session = "", Kind = "chromium" }));
        selection.SelectTest("a");
        var second = planner.Plan(visible: true).Select(Describe).ToArray();
        Check.Equal(new[] { "watch|a|full", "watch|b|thumb" }, second.Order().ToArray(), "the selected test in full, the other as a thumbnail");

        var hidden = planner.Plan(visible: false).Select(Describe).ToArray();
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
        selection.SelectRunIfNone(RunId);
        var planner = new WatchPlanner(runs, selection);
        planner.Plan(visible: true);

        var forgotten = planner.Forget(RunId, "a");

        Check.Equal("unwatch|a|", Describe(forgotten.Single()), "the run is told to stop");
        Check.False(planner.IsWatching(new ClientFrameKey(RunId, "a", "")), "and its frames are no longer wanted");
    }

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
        runs.Apply(JsonSerializer.Deserialize(json, WireJson.Default.UiMessage) ?? throw new InvalidOperationException("no message"));

    private static byte[] RunMessage(DashboardMessage message) =>
        UiMessages.Message(RunId, DashboardProtocol.Serialize(message));

    private static byte[] Encoding(string json) => System.Text.Encoding.UTF8.GetBytes(json);

    private static string Describe(UiCommand command) => $"{command.Kind}|{command.TestId}|{command.Mode}";
}
