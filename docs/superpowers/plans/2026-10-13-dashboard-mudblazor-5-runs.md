# Dashboard on MudBlazor, plan 5: Runs, history, the grid and artifacts

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The Runs tab becomes a summary (live runs as cards, history as a sortable table), a run opens on a page of its own with its own address, and the grid's controls and the artifact viewer are MudBlazor's.

**Architecture:** The address says which run is open (`#/live/run/{id}`), the way it already says which project is open; `LiveSelection` stops holding "the selected run" and keeps only what is picked inside one. The three-pane Runs view is replaced by two views in a new `Runs/` folder, `RunsView` (overview) and `RunPageView` (one run), which reuse the explorer's row, panel and header styles. What a view shows is worked out in state classes (`LiveSelection`, `RunText`) and tested there; the components only draw.

**Tech Stack:** .NET 10, Blazor WebAssembly, MudBlazor 9.11.0, Precept's own test framework (`[TestSuite]`/`[Test]`, the `Check` helper).

**Spec:** `docs/superpowers/specs/2026-10-13-dashboard-mudblazor-design.md`, sections 4.5, 5, 9 and 10. Task 9 adds amendment 14.2, which records the three places this plan departs from section 9.

## Global Constraints

- No `MarkupString`, no `innerHTML`: `DashboardClientSecurityTests` fails on them.
- No `style=` and no Mud `Style=` in our `.razor` files (`NoInlineStyleInComponents`). A width that depends on data is an SVG attribute (`OutcomeBar`, `Bar`) or a Mud parameter.
- The page's policy string is not touched. `DashboardPageKeyTests.PagePolicyIsExact` asserts it whole.
- A component draws and a state class decides. Filtering, grouping, counting and verdicts live in `State/` or in `Runs/RunText.cs`, with tests.
- Status goes through `StatusStyle.Of(TestStatus)`, never through a class-name string built from a status word.
- Test rows, log lines and live tiles stay plain markup. No Mud component per row except the `StatusIcon` the explorer's rows already use.
- A button that sends a command carries the class `needs-connection`. A link or a button that only navigates does not.
- Comments say why, never what.
- Numbers and dates formatted for the page use `CultureInfo.InvariantCulture` where a separator is involved.
- `.claude/launch.json` stays untracked.
- Never chain `git commit` after a build or test command. Build, read the output, then commit in a separate call.
- Commands:
  - Build: `dotnet build Precept.slnx` — expected `0 Warning(s)`, `0 Error(s)`.
  - One suite: `dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*DashboardClientState*"` (`--treenode-filter` is rejected by this app).
  - Whole suite: `dotnet run --project tests/Precept.Tests --no-build`. 1,125 tests pass before this plan. The output is partly Russian: "итог" is total, "успешно" passed, "сбой" failed.
- Looking at the page: start it with the Browser pane's `preview_start` name `dashboard` (it runs `dotnet run --project src/Precept.Dashboard --no-build -- --no-browser --port 5390`), take the key from `preview_logs`. The page is embedded at build time, so rebuild and restart after every change. The pane throttles CSS animations: take the screenshot again after two seconds before calling something broken.
- The old stylesheet rules for the views this plan deletes (`.live-view`, `.panes`, `.run-card`, `.lr-*`, `.seg`, `.history-*` of the old list) are left in `app.css`. Plan 6 deletes them.

## Review Focus

1. **A run's address opened cold.** `#/live/run/{id}` after a reload, for a run the page was never told about: the run is asked for and shown; one the store no longer has says so; neither leaves an empty page. Pinned in Task 3 (`ARunOpenedByItsAddressIsAskedFor`).
2. **A test picked in one run must not be selected, or streamed, in another.** Pinned in Task 3 (`ATestIsSelectedOnlyInItsOwnRun`, `OnlyTheOpenRunIsWatched`).
3. **A run id that needs escaping in the address** (a slash, a space, a percent sign) round-trips, and a broken escape lands on Runs rather than throwing. Pinned in Task 1.
4. **Esc with a dialog open over the side panel** closes the dialog only. `onEscape` in `page.js` knows our own dialogs and not MudBlazor's. Fixed in Task 4, checked by hand in Task 8.
5. **A history table sorted by something other than time, when a run finishes or older runs are loaded:** the new rows take their sorted place, none appears twice, and the reader is not thrown to the top. MudBlazor owns the sorting, so this is checked by hand in Task 6.

---

### Task 1: A run has an address

**Files:**
- Modify: `src/Precept.Dashboard.Client/Navigation/Route.cs`
- Modify: `src/Precept.Dashboard.Client/Shell/ViewMoves.cs`
- Test: `tests/Precept.Tests/DashboardClientPageTests.cs`

**Interfaces:**
- Produces: `Route.RunId` (`string?`), `Route.Run(string id)`, the fragment `#/live/run/{escaped id}`. `ViewMoves.Between` returns `In` when a run is opened and `Out` when it is left.

- [ ] **Step 1: Write the failing tests**

Add to `DashboardClientPageTests`, beside the existing route tests:

```csharp
[Test("A run has an address of its own, whatever its id holds")]
public void RunRoute()
{
    Check.Equal("#/live/run/abc", Route.Run("abc").ToFragment(), "a plain id");
    Check.Equal("abc", Route.Parse("#/live/run/abc").RunId, "read back");
    Check.Equal(PageTab.Live, Route.Parse("#/live/run/abc").Tab, "on the Runs tab");

    var odd = Route.Run("a/b c%d");
    Check.Equal("a/b c%d", Route.Parse(odd.ToFragment()).RunId, "an id that needs escaping survives the round trip");

    Check.Equal(Route.LiveList, Route.Parse("#/live/run/"), "no id is the list");
    Check.Equal(Route.LiveList, Route.Parse("#/live/run/%E0%A4%A"), "a broken escape is the list, not an exception");
    Check.True(Route.Parse("#/live/grid").RunId is null, "the grid is not a run");
}

[Test("Opening a run moves inward and leaving it moves outward")]
public void RunMoves()
{
    Check.Equal(ViewMove.In, ViewMoves.Between(Route.LiveList, Route.Run("a")), "list to run");
    Check.Equal(ViewMove.Out, ViewMoves.Between(Route.Run("a"), Route.LiveList), "run to list");
    Check.Equal(ViewMove.In, ViewMoves.Between(Route.Run("a"), Route.Run("b")), "one run to another");
    Check.Equal(ViewMove.None, ViewMoves.Between(Route.Run("a"), Route.Run("a")), "the same run");
    Check.Equal(ViewMove.Out, ViewMoves.Between(Route.Run("a"), Route.Parse("#/live/grid")), "a run to the grid leaves the run");
    Check.Equal(ViewMove.In, ViewMoves.Between(Route.Parse("#/live/grid"), Route.Run("a")), "and the grid's 'Open in results' arrives in one");
    Check.Equal(ViewMove.FromRight, ViewMoves.Between(Route.Run("a"), Route.Project("p")), "a change of tab still wins");
}
```

- [ ] **Step 2: Run them and see them fail**

Run: `dotnet build Precept.slnx`
Expected: FAIL to compile, `'Route' does not contain a definition for 'Run'`.

- [ ] **Step 3: Implement**

In `Route.cs`, the record gains a fourth member and the doc comment names the new form:

```csharp
/// so a saved link keeps working: <c>#/live</c>, <c>#/live/grid</c>, <c>#/live/run/{id}</c>, <c>#/projects</c> and <c>#/projects/{id}</c>.
/// </summary>
public sealed record Route(PageTab Tab, LiveLayout Layout = LiveLayout.List, string? ProjectId = null, string? RunId = null)
{
    public static Route LiveList { get; } = new(PageTab.Live);

    public static Route Projects { get; } = new(PageTab.Projects);

    public static Route Project(string id) => new(PageTab.Projects, ProjectId: id);

    /// <summary>One run, open on its own page.</summary>
    public static Route Run(string id) => new(PageTab.Live, RunId: id);
```

In `Parse`, after the `/projects/` block and before `return LiveList;`:

```csharp
        if (hash.StartsWith(RunPrefix, StringComparison.Ordinal))
        {
            try
            {
                var id = Uri.UnescapeDataString(hash[RunPrefix.Length..]);
                return id.Length > 0 ? Run(id) : LiveList;
            }
            catch (UriFormatException)
            {
                return LiveList;
            }
        }
```

Add `private const string RunPrefix = "/live/run/";` beside `LegacyGrid`, and in `ToFragment` put the run before the grid:

```csharp
        (PageTab.Live, _, _, { } run) => "#/live/run/" + Uri.EscapeDataString(run),
        (PageTab.Live, LiveLayout.Grid, _, _) => "#/live/grid",
```

(the switch tuple becomes `(Tab, Layout, ProjectId, RunId)`; give the two Projects arms a fourth `_`).

In `ViewMoves.Between`, replace everything after the tab comparison:

```csharp
        // What the page is inside of: a project or a run. The grid and the list are inside nothing.
        var (was, now) = (from.ProjectId ?? from.RunId, to.ProjectId ?? to.RunId);
        if (was == now)
        {
            return ViewMove.None;
        }

        return now is null ? ViewMove.Out : ViewMove.In;
```

and change the summary's "a project is inside the list" to "a project or a run is inside its list".

- [ ] **Step 4: Run the tests**

Run: `dotnet build Precept.slnx`, then `dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*DashboardClientPage*"`
Expected: all pass, the two new ones among them. The existing `Check.Equal(fragment, Route.Parse(fragment).ToFragment(), fragment)` loop still passes.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Dashboard.Client/Navigation/Route.cs src/Precept.Dashboard.Client/Shell/ViewMoves.cs tests/Precept.Tests/DashboardClientPageTests.cs
git commit -m "feat: a run has an address of its own"
```

---

### Task 2: What a run is called and how it stands

**Files:**
- Create: `src/Precept.Dashboard.Client/Runs/RunText.cs`
- Modify: `src/Precept.Dashboard.Client/_Imports.razor` (add `@using Precept.Dashboard.Client.Runs` after the `Navigation` line)
- Modify: `src/Precept.Dashboard.Client/State/ProjectsState.cs` (add `EnvironmentsOf`)
- Test: `tests/Precept.Tests/DashboardClientStateTests.cs`, `tests/Precept.Tests/DashboardClientHistoryTests.cs`

**Interfaces:**
- Produces, all `internal static` on `RunText` in namespace `Precept.Dashboard.Client.Runs`:
  - `string NameOf(RunView run)`, `string NameOf(RunSummaryView run)`
  - `TestStatus StatusOf(TestView test)`
  - `TestStatus Verdict(RunView run)`
  - `double? Fraction(RunView run)`
  - `string Progress(RunView run)`
  - `TimeSpan Duration(RunSummaryView run)`
- Produces: `IReadOnlyList<string>? ProjectsState.EnvironmentsOf(string? projectPath)`.

- [ ] **Step 1: Write the failing tests**

In `DashboardClientStateTests` (add `using RunText = client::Precept.Dashboard.Client.Runs.RunText;` and `using TestStatus = client::Precept.Dashboard.Client.Catalog.TestStatus;` beside the other aliases):

```csharp
[Test("A run is named after its project file, and after its assembly when it could not tell")]
public void RunNames()
{
    var withProject = Feed(UiMessages.Session(Session with { ProjectPath = @"C:\shop\Shop.Tests.csproj" }));
    Check.Equal("Shop.Tests", RunText.NameOf(withProject.Run(RunId)!), "the file name without its extension, whichever separator");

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
```

In `DashboardClientHistoryTests`:

```csharp
[Test("A run's environments are its project's, so its chip takes the project's colour")]
public void EnvironmentsOfARunsProject()
{
    var page = new Page();
    page.Receive(Project());

    Check.Equal(new[] { "local" }, page.Projects.EnvironmentsOf(Csproj)!.ToArray(), "the project with that file");
    Check.True(page.Projects.EnvironmentsOf("/elsewhere/Other.csproj") is null, "a run of a project not on the list has none");
    Check.True(page.Projects.EnvironmentsOf(null) is null, "and neither has a run that could not tell its project");
}
```

- [ ] **Step 2: Run them and see them fail**

Run: `dotnet build Precept.slnx`
Expected: FAIL to compile, `The type or namespace name 'Runs' does not exist`.

- [ ] **Step 3: Implement**

`src/Precept.Dashboard.Client/Runs/RunText.cs`:

```csharp
using Precept.Dashboard.Client.Catalog;
using Precept.Dashboard.Client.State;

namespace Precept.Dashboard.Client.Runs;

/// <summary>
/// What the Runs views say about a run: its name, how it stands, and how far it has got. One place,
/// so a run's card, its row in history and its own page cannot disagree.
/// </summary>
internal static class RunText
{
    public static string NameOf(RunView run) => NameOf(run.Session?.ProjectPath, run.Session?.Assembly ?? "Run");

    public static string NameOf(RunSummaryView run) => NameOf(run.ProjectPath, run.Assembly);

    public static TestStatus StatusOf(TestView test) => test.IsRunning ? TestStatus.Running : test.Outcome switch
    {
        PreceptOutcome.Passed => TestStatus.Passed,
        PreceptOutcome.Failed => TestStatus.Failed,
        _ => TestStatus.Skipped,
    };

    /// <summary>
    /// A run as one status, by the rule a project's card uses for a past run: one that ended without
    /// finishing is stopped whatever it had counted, because the tests it never reached might have failed.
    /// </summary>
    public static TestStatus Verdict(RunView run)
    {
        switch (run.Session?.Status)
        {
            case SessionStatus.Running:
                return TestStatus.Running;
            case SessionStatus.Rejected:
                return TestStatus.Failed;
            case SessionStatus.Disconnected:
                return TestStatus.Stopped;
        }

        var counts = run.Counts();
        return counts.Failed > 0 ? TestStatus.Failed
            : counts.Passed > 0 ? TestStatus.Passed
            : counts.Skipped > 0 ? TestStatus.Skipped
            : TestStatus.Idle;
    }

    /// <summary>From 0 to 1, or null for a run that did not say how many tests it has.</summary>
    public static double? Fraction(RunView run)
    {
        var total = run.Session?.TestCount ?? 0;
        return total <= 0 ? null : Math.Clamp((double)Done(run.Counts()) / total, 0, 1);
    }

    public static string Progress(RunView run)
    {
        var counts = run.Counts();
        var total = run.Session?.TestCount ?? 0;
        var done = total > 0 ? $"{Done(counts)} of {total}" : $"{Done(counts)} done";
        return counts.Running > 0 ? $"{done} · {counts.Running} running" : done;
    }

    public static TimeSpan Duration(RunSummaryView run) => run.EndTime - run.StartTime;

    private static int Done(RunCounts counts) => counts.Passed + counts.Failed + counts.Skipped;

    // The project's file name, as the Grid names a run; the assembly for a run that could not tell.
    private static string NameOf(string? projectPath, string assembly) => string.IsNullOrEmpty(projectPath)
        ? assembly
        : Path.GetFileNameWithoutExtension(projectPath.Replace('\\', '/').Split('/')[^1]);
}
```

In `ProjectsState.cs`, beside `OriginOf`:

```csharp
    /// <summary>The environments of the project with this file, so a run's chip takes the colour its project gives it.</summary>
    public IReadOnlyList<string>? EnvironmentsOf(string? projectPath) =>
        projectPath is null ? null : Projects.FirstOrDefault(project => project.Path == projectPath)?.Facts?.Environments;
```

Then make `RunView.Label` use the same name: replace its body's `name` computation with `var name = Runs.RunText.NameOf(this);` (the `Session is null` branch after it stays). If `State` referencing `Runs` reads as a cycle to you, it is the same direction `Theme/StatusStyle.cs` already takes to `Catalog`.

- [ ] **Step 4: Run the tests**

Run: `dotnet build Precept.slnx`, then the `*DashboardClientState*` and `*DashboardClientHistory*` suites.
Expected: all pass.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Dashboard.Client/Runs/RunText.cs src/Precept.Dashboard.Client/_Imports.razor src/Precept.Dashboard.Client/State/ProjectsState.cs src/Precept.Dashboard.Client/State/RunView.cs tests/Precept.Tests/DashboardClientStateTests.cs tests/Precept.Tests/DashboardClientHistoryTests.cs
git commit -m "feat: a run's name, verdict and progress are worked out in one place"
```

---

### Task 3: The address says which run is open

The old three-pane view keeps working after this task, with the open run taken from the address. Tasks 5 and 6 replace it.

**Files:**
- Modify: `src/Precept.Dashboard.Client/State/LiveSelection.cs`
- Modify: `src/Precept.Dashboard.Client/State/WatchPlanner.cs`
- Modify: `src/Precept.Dashboard.Client/State/GridWall.cs` (only if it names `StatusFilter`)
- Modify: `src/Precept.Dashboard.Client/PageController.cs`
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectPage.cs` (`OpenLiveRun`, `OpenLog`)
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectTestRow.razor` (the `Log →` link)
- Modify: `src/Precept.Dashboard.Client/Grid/GridFocus.razor` (`OpenInResults`)
- Modify: `src/Precept.Dashboard.Client/Shared/TestFilterChips.razor` (`Offered`)
- Modify: `src/Precept.Dashboard.Client/Components/LiveRuns.razor`, `RunCard.razor`, `HistoryRow.razor`, `TestList.razor`, `TestRow.razor`
- Delete: `src/Precept.Dashboard.Client/Components/StatusFilterBar.razor`
- Test: `tests/Precept.Tests/DashboardClientStateTests.cs`, `tests/Precept.Tests/DashboardClientHistoryTests.cs`, and whichever catalog test names `OpenLog` or `StatusFilter`

**Interfaces:**
- Consumes: `Route.Run`, `Route.RunId` (Task 1).
- Produces on `LiveSelection`:
  - `string? TestIn(string? runId)` — the selected test, if it is in that run
  - `void SelectTest(string runId, string testId)`
  - `void Show(string runId, string testId, string browser)`
  - `void CloseTest()`
  - `void Forget(string runId)`
  - `TestFilter Status`, `void Filter(TestFilter status)`
  - `static IReadOnlyList<TestFilter> RunFilters` — All, Failed, Passed, Skipped
  - `IReadOnlyDictionary<TestFilter, int> Counts(RunView? run)`
  - `RunTestsView View(RunView run)`, with `record RunTestsView(IReadOnlyList<TestView> Running, IReadOnlyList<RunTestGroup> Finished)` (`bool IsEmpty`) and `record RunTestGroup(string ClassName, IReadOnlyList<TestView> Tests)`
  - unchanged: `Browser`, `Search`, `FilterActive`, `SelectBrowser`, `SearchFor`, `ClearFilter`, `BrowserOf`, `MatchesSearch`, `Matches`, `Changed`
  - removed: `RunId`, `TestId` as public members, `SelectRun`, `Offer`, the `StatusFilter` enum
- Produces: `WatchPlanner.ListWatches(string? runId)`.
- Produces: `TestFilterChips` parameter `IReadOnlyList<TestFilter>? Offered` (null offers all five).

- [ ] **Step 1: Write the failing tests**

In `DashboardClientStateTests`, delete `NewestRunSelected` and `FirstLiveRunSelected` (the page no longer picks a run for the reader: the address does) and add (alias `TestFilter = client::Precept.Dashboard.Client.Catalog.TestFilter` if it is not there):

```csharp
[Test("A test is selected only in its own run")]
public void ATestIsSelectedOnlyInItsOwnRun()
{
    var selection = new LiveSelection();

    selection.SelectTest("run-1", "a");
    Check.Equal("a", selection.TestIn("run-1"), "selected in the run it was picked in");
    Check.True(selection.TestIn("run-2") is null, "and in no other: two runs of one project have the same test ids");
    Check.True(selection.TestIn(null) is null, "nor when no run is open");

    selection.Show("run-2", "b", "admin");
    Check.Equal("b", selection.TestIn("run-2"), "the Grid's 'Open in results' picks a test and its browser");
    Check.Equal("admin", selection.Browser, "the browser it was showing");
    Check.True(selection.TestIn("run-1") is null, "and the other run's test is no longer picked");

    selection.Forget("run-1");
    Check.Equal("b", selection.TestIn("run-2"), "forgetting another run changes nothing");
    selection.Forget("run-2");
    Check.True(selection.TestIn("run-2") is null, "a forgotten run takes its selection with it");

    selection.SelectTest("run-1", "a");
    selection.CloseTest();
    Check.True(selection.TestIn("run-1") is null, "closing the panel unselects");
}

[Test("An open run's tests are counted and grouped under the search and the status filter")]
public void RunTestsUnderFilters()
{
    var runs = Feed(
        UiMessages.Session(Session),
        RunMessage(new TestStartingMessage { TestId = "a", DisplayName = "Pay by card", ClassName = "Checkout" }),
        RunMessage(new TestFinishedMessage { TestId = "a", DisplayName = "Pay by card", ClassName = "Checkout", Outcome = PreceptOutcome.Failed }),
        RunMessage(new TestStartingMessage { TestId = "b", DisplayName = "Pay by invoice", ClassName = "Checkout" }),
        RunMessage(new TestFinishedMessage { TestId = "b", DisplayName = "Pay by invoice", ClassName = "Checkout", Outcome = PreceptOutcome.Passed }),
        RunMessage(new TestStartingMessage { TestId = "c", DisplayName = "Sign in", ClassName = "Account" }));
    var run = runs.Run(RunId)!;
    var selection = new LiveSelection();

    var counts = selection.Counts(run);
    Check.Equal(3, counts[TestFilter.All], "all of them");
    Check.Equal(1, counts[TestFilter.Failed], "one failed");
    Check.Equal(1, counts[TestFilter.Passed], "one passed");
    Check.Equal(0, counts[TestFilter.Skipped], "none skipped");
    Check.False(counts.ContainsKey(TestFilter.NotRun), "a run has no tests it has not run: only the four are offered");

    var all = selection.View(run);
    Check.Equal(new[] { "c" }, all.Running.Select(t => t.Id).ToArray(), "running tests first");
    Check.Equal(new[] { "Checkout" }, all.Finished.Select(g => g.ClassName).ToArray(), "finished ones by class");

    selection.Filter(TestFilter.Failed);
    var failed = selection.View(run);
    Check.Equal(new[] { "a" }, failed.Finished.Single().Tests.Select(t => t.Id).ToArray(), "only the failed one");
    Check.Equal(1, failed.Running.Count, "a running test stays whatever the status: a run under way must not look empty");

    selection.SearchFor("invoice");
    Check.True(selection.View(run).IsEmpty, "search and status together match nothing");
    Check.Equal(1, selection.Counts(run)[TestFilter.Passed], "the counts are of what the search leaves");

    Check.Equal(0, selection.Counts(null)[TestFilter.All], "no run, no tests");
}

[Test("Only the open run is watched")]
public void OnlyTheOpenRunIsWatched()
{
    var runs = Feed(
        UiMessages.Session(Session),
        RunMessage(new TestStartingMessage { TestId = "a" }),
        RunMessage(new LiveSessionAttachedMessage { TestId = "a", Session = "", Kind = "chromium" }));
    var selection = new LiveSelection();
    var planner = new WatchPlanner(runs, selection);

    Check.Equal(0, planner.ListWatches(null).Count, "no run open, nothing watched");
    Check.Equal(0, planner.ListWatches("another-run").Count, "nor for a run the page does not hold");

    selection.SelectTest("another-run", "a");
    var watches = planner.ListWatches(RunId);
    Check.Equal(DashboardStreamMode.Thumb, watches.Single().Value, "a test of the same id picked in another run is not shown in full here");

    selection.SelectTest(RunId, "a");
    Check.Equal(DashboardStreamMode.Full, planner.ListWatches(RunId).Single().Value, "picked in this run, it is");
}
```

In the two existing watch tests (`WatchPlan`, `EndedTestForgotten`): delete the `selection.Offer(RunId, catchingUp: false);` lines, change every `planner.ListWatches()` to `planner.ListWatches(RunId)`, and `selection.SelectTest("a")` to `selection.SelectTest(RunId, "a")`.

In `DashboardClientHistoryTests`:

```csharp
[Test("A run opened by its address is asked for, though the list was never on screen")]
public void ARunOpenedByItsAddressIsAskedFor()
{
    var page = new Page();

    page.History.Sync(showingRuns: false, selectedRun: "cold", openProject: null);
    page.History.Sync(showingRuns: false, selectedRun: "cold", openProject: null);

    Check.Equal("openRun", page.Channel.Kinds, "the run alone, once, and no list");
    Check.Equal("cold", page.Channel.Sent.Single().Run, "by its id");
}
```

- [ ] **Step 2: Run them and see them fail**

Run: `dotnet build Precept.slnx`
Expected: FAIL to compile on `TestIn`, `Counts`, `View`, `ListWatches(string)`.

- [ ] **Step 3: Rewrite `LiveSelection`**

Replace the file's class and delete the `StatusFilter` enum at its end:

```csharp
using Precept.Dashboard.Client.Catalog;

namespace Precept.Dashboard.Client.State;

/// <summary>An open run's tests as its page lists them: the running ones, then the finished ones by class.</summary>
internal sealed record RunTestsView(IReadOnlyList<TestView> Running, IReadOnlyList<RunTestGroup> Finished)
{
    public bool IsEmpty => Running.Count == 0 && Finished.Count == 0;
}

internal sealed record RunTestGroup(string ClassName, IReadOnlyList<TestView> Tests);

/// <summary>
/// What the reader picked inside a run: a test, one of its browsers, and a filter. Which run is open
/// is not here: the address says that, so a reload and a shared link open the same run.
/// </summary>
internal sealed class LiveSelection
{
    /// <summary>The statuses a run's tests can be filtered by. A run has no test it has not run.</summary>
    public static readonly IReadOnlyList<TestFilter> RunFilters = [TestFilter.All, TestFilter.Failed, TestFilter.Passed, TestFilter.Skipped];

    // The run the selected test is in. Two runs of one project have the same test ids, so a test
    // picked in one must not be selected in the other.
    private string? _runId;
    private string? _testId;

    public event Action? Changed;

    /// <summary>The browser session the detail panel shows, or null for the test's default one.</summary>
    public string? Browser { get; private set; }

    public TestFilter Status { get; private set; } = TestFilter.All;

    public string Search { get; private set; } = "";

    public bool FilterActive => Status != TestFilter.All || !string.IsNullOrWhiteSpace(Search);

    /// <summary>The selected test, if it is in this run.</summary>
    public string? TestIn(string? runId) => runId is not null && runId == _runId ? _testId : null;

    public void SelectTest(string runId, string testId)
    {
        _runId = runId;
        _testId = testId;
        Browser = null;
        Changed?.Invoke();
    }

    /// <summary>One browser of one test, as the Grid's "Open in results" asks for.</summary>
    public void Show(string runId, string testId, string browser)
    {
        _runId = runId;
        _testId = testId;
        Browser = browser;
        Changed?.Invoke();
    }

    public void CloseTest()
    {
        _runId = null;
        _testId = null;
        Browser = null;
        Changed?.Invoke();
    }

    public void SelectBrowser(string session)
    {
        Browser = session;
        Changed?.Invoke();
    }

    public void Filter(TestFilter status)
    {
        Status = status;
        Changed?.Invoke();
    }

    public void SearchFor(string text)
    {
        Search = text;
        Changed?.Invoke();
    }

    public void ClearFilter()
    {
        Status = TestFilter.All;
        Search = "";
        Changed?.Invoke();
    }

    /// <summary>A forgotten run takes its selection with it.</summary>
    public void Forget(string runId)
    {
        if (_runId == runId)
        {
            _runId = null;
            _testId = null;
            Browser = null;
        }
    }

    /// <summary>The browser the detail panel shows: the one picked, if the test still has it, else its default.</summary>
    public string? BrowserOf(TestView test) =>
        Browser is not null && test.Browsers.ContainsKey(Browser) ? Browser : test.ThumbSession;

    public bool MatchesSearch(TestView test)
    {
        var q = Search.Trim();
        return q.Length == 0 ||
            test.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            test.ClassName.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A running test passes any status: a run under way would otherwise look empty until its first verdict.</summary>
    public bool Matches(TestView test) =>
        MatchesSearch(test) && (test.IsRunning || Status == TestFilter.All || Status == BucketOf(test));

    /// <summary>How many tests each filter would show, of what the search leaves.</summary>
    public IReadOnlyDictionary<TestFilter, int> Counts(RunView? run)
    {
        var tests = run?.Tests.Where(MatchesSearch).ToList() ?? [];
        return RunFilters.ToDictionary(
            filter => filter,
            filter => filter == TestFilter.All ? tests.Count : tests.Count(test => !test.IsRunning && BucketOf(test) == filter));
    }

    public RunTestsView View(RunView run)
    {
        var shown = run.Tests.Where(Matches).ToList();
        return new RunTestsView(
            [.. shown.Where(test => test.IsRunning)],
            [.. shown.Where(test => !test.IsRunning).GroupBy(test => test.ClassName).Select(group => new RunTestGroup(group.Key, [.. group]))]);
    }

    /// <summary>The same three buckets as <see cref="RunView.Counts"/>.</summary>
    public static TestFilter BucketOf(TestView test) => test.Outcome switch
    {
        PreceptOutcome.Passed => TestFilter.Passed,
        PreceptOutcome.Failed => TestFilter.Failed,
        _ => TestFilter.Skipped,
    };
}
```

- [ ] **Step 4: Follow the change through**

`WatchPlanner.ListWatches` takes the run:

```csharp
    /// <summary>
    /// What an open run's page watches: a thumbnail for every running test with a browser that the
    /// filter shows, and the full view for the selected test's selected browser.
    /// </summary>
    public Dictionary<FrameKey, string> ListWatches(string? runId)
    {
        var want = new Dictionary<FrameKey, string>();
        var run = runs.Run(runId);
        if (run is null)
        {
            return want;
        }

        foreach (var test in run.Tests)
        {
            if (test.IsRunning && test.ThumbSession is { } thumb && selection.Matches(test))
            {
                want[new FrameKey(run.Id, test.Id, thumb)] = DashboardStreamMode.Thumb;
            }
        }

        if (run.Test(selection.TestIn(run.Id)) is { IsRunning: true } selected && selection.BrowserOf(selected) is { } shown)
        {
            want[new FrameKey(run.Id, selected.Id, shown)] = DashboardStreamMode.Full;
        }

        return want;
    }
```

and its class summary says "`ListWatches` for an open run" instead of "for Runs' list".

`PageController`:
- delete the `case SessionMessage m:` arm with `selection.Offer`;
- in `SyncWatches`, replace the `onRuns` lines and the watch choice:

```csharp
        // What the page shows of the past is asked for, never pushed: the list while the overview is
        // on screen, the run whose page is open, and the open project's latest results.
        var onRuns = router.Current is { Tab: PageTab.Live, Layout: LiveLayout.List };
        var openRun = onRuns ? router.Current.RunId : null;
        history.Sync(onRuns && openRun is null, openRun, router.Current is { Tab: PageTab.Projects } ? router.Current.ProjectId : null);
```

```csharp
        var want = !browser.IsVisible ? []
            : router.Current is { Tab: PageTab.Live, Layout: LiveLayout.Grid } ? grid.Watches(DateTimeOffset.UtcNow)
            : openRun is not null ? watches.ListWatches(openRun)
            : [];
```

`ProjectPage`:

```csharp
    /// <summary>Opens a run on its own page, with nothing in it selected yet.</summary>
    public void OpenLiveRun(string runId) => _router.Go(Route.Run(runId));

    /// <summary>Opens a test's latest run, with the test selected.</summary>
    public void OpenLog(string runId, string testId)
    {
        _live.SelectTest(runId, testId);
        _router.Go(Route.Run(runId));
    }
```

`ProjectTestRow.razor`: the link's `href="#/live"` becomes `href="@Route.Run(latest.Run.Id).ToFragment()"`.

`GridFocus.razor`: `OpenInResults` ends with `Router.Go(Route.Run(run.Id));`.

`TestFilterChips.razor`: add

```razor
    /// <summary>The filters to offer; all five when null. A run offers four: it has no test it has not run.</summary>
    [Parameter]
    public IReadOnlyList<TestFilter>? Offered { get; set; }
```

and loop over `Filters.Where(f => Offered is null || Offered.Contains(f.Filter))`.

The old view, with the smallest edits that keep it working until Tasks 5 and 6:
- `LiveRuns.razor`: `var run = Runs.Run(Router.Current.RunId);`; every other `Selection.RunId` becomes `Router.Current.RunId`; `<StatusFilterBar Run="run" />` becomes `<TestFilterChips Value="Selection.Status" ValueChanged="Selection.Filter" Counts="Selection.Counts(run)" Offered="LiveSelection.RunFilters" />`; `Test="run?.Test(Selection.TestId)"` becomes `Test="run?.Test(Selection.TestIn(run?.Id))"`.
- `RunCard.razor` and `HistoryRow.razor`: `@inject HashRouter Router`, and the click becomes `() => Router.Go(Route.Run(Run.Id))`.
- `TestList.razor`: `Selected="test.Id == Selection.TestIn(Run.Id)"` in both loops.
- `TestRow.razor`: `() => Selection.SelectTest(RunId, Test.Id)`.
- Delete `Components/StatusFilterBar.razor`.

Fix whatever else the compiler names (`StatusFilter.All` in `GridWall` or a test becomes `TestFilter.All`; a catalog test that expected `OpenLog` to land on `Route.LiveList` now expects `Route.Run(runId)`). Each such test change goes in the commit message body with its reason.

- [ ] **Step 5: Run the tests**

Run: `dotnet build Precept.slnx`, then the whole suite.
Expected: 0 warnings; every test passes; the count is 1,125 plus the tests added so far, minus the two deleted.

- [ ] **Step 6: Look at it**

Start the dashboard. On Runs, click a past run: the address becomes `#/live/run/…` and its tests appear. Reload: the same run is still open. Click `Log →` on a project's test row: the run opens with the test selected.

- [ ] **Step 7: Commit**

```bash
git add -A src/Precept.Dashboard.Client tests/Precept.Tests
git commit -m "refactor: the address says which run is open, and the selection is only what is picked inside it"
```

---

### Task 4: Shared pieces the run page needs

**Files:**
- Move: `Components/LogView.razor` → `Shared/LogView.razor`; `Components/Bar.razor` → `Shared/Bar.razor`; `Components/LiveComponent.cs` → `Shared/LiveComponent.cs` (namespace `Precept.Dashboard.Client.Shared`)
- Create: `src/Precept.Dashboard.Client/Shared/SidePanel.razor`
- Modify: `src/Precept.Dashboard.Client/Catalog/DetailPanel.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/js/page.js` (`onEscape`)

**Interfaces:**
- Produces: `SidePanel` with parameters `bool Open`, `string Label`, `EventCallback OnClose`, `RenderFragment ChildContent`. It owns the wrapper, the backdrop, the resize handle, the remembered width (`Preferences.DetailWidth`) and Esc.

No new test: nothing here decides anything. The explorer's panel behaving as before is the check.

- [ ] **Step 1: Move the three files**

`git mv` each. `LiveComponent.cs` gets `namespace Precept.Dashboard.Client.Shared;`. Every `.razor` already imports both namespaces through `_Imports.razor`; a `.cs` file that names `Components.LiveComponent` is fixed by the compiler's say-so.

- [ ] **Step 2: Extract `SidePanel`**

`src/Precept.Dashboard.Client/Shared/SidePanel.razor`:

```razor
@implements IDisposable
@inject Preferences Preferences
@inject BrowserPage Browser

@*
    A panel at the page's right edge: beside the list on a wide screen, over it on a narrow one. It is
    hidden rather than removed while closed, so its resize handle is wired once and the width the
    reader dragged it to is there when it opens again.
*@
<div class="dp-wrap" hidden="@(!Open)">
    <div class="dp-backdrop" @onclick="OnClose"></div>
    <aside class="detail-panel" role="complementary" aria-label="@Label">
        <div @ref="_handle" class="dp-handle" role="separator" aria-orientation="vertical" aria-label="Resize the panel" tabindex="0"></div>
        @ChildContent
    </aside>
</div>

@code {
    private ElementReference _handle;
    private DotNetObjectReference<SidePanel>? _self;
    private ScriptHandle? _escape;

    [Parameter]
    public bool Open { get; set; }

    [Parameter, EditorRequired]
    public string Label { get; set; } = "";

    [Parameter]
    public EventCallback OnClose { get; set; }

    [Parameter]
    public RenderFragment? ChildContent { get; set; }

    [JSInvokable]
    public void Resized(int width) => Preferences.DetailWidth = width;

    /// <summary>Esc closes the panel; a dialog or a field on the page takes it first.</summary>
    [JSInvokable]
    public void Escaped()
    {
        if (Open)
        {
            _ = OnClose.InvokeAsync();
        }
    }

    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
        {
            _self = DotNetObjectReference.Create(this);
            Browser.ResizePanel(_handle, Preferences.DetailWidth ?? 480, _self);
            _escape = Browser.OnEscape(_self);
        }
    }

    public void Dispose()
    {
        _escape?.Dispose();
        _self?.Dispose();
    }
}
```

In `DetailPanel.razor`: the outer `<div class="dp-wrap" …>`, the backdrop, the `<aside>` and the handle are replaced by

```razor
<SidePanel Open="@(Detail.SelectedFor(Project.Id) is not null)" Label="Test detail" OnClose="Detail.Close">
    @if (Detail.SelectedFor(Project.Id) is { } testId)
    {
        …everything that was inside the aside after the handle, unchanged…
    }
</SidePanel>
```

and from its `@code` go `_handle`, `_self`, `_escape`, `Resized`, `Escaped`, `OnAfterRender`, `Dispose`, `@implements IDisposable`, and the `Preferences`/`BrowserPage` injections if nothing else in the file uses them (`CopyAsync` uses `Browser`, the editor link uses `Preferences`: keep those).

- [ ] **Step 3: Esc and MudBlazor's dialogs**

In `page.js`, `onEscape` knows only the page's own dialogs. A MudBlazor dialog is open over the panel in Task 8, and one press of Esc must close the dialog and leave the panel. Change the first line of the listener:

```js
    // Our own dialogs, and MudBlazor's: one press of Esc closes the dialog on top and nothing under it.
    if (e.key !== "Escape" || e.defaultPrevented || dialogs.length > 0 || document.querySelector(".mud-dialog")) return;
```

- [ ] **Step 4: Build, run the suite, look**

Run: `dotnet build Precept.slnx`, then the whole suite. Expected: 0 warnings, all pass.

In the browser, open a project, click a test: the panel opens, its handle resizes it and the width is kept after a reload, Esc closes it, and below 1280 px it is a drawer whose backdrop closes it. Open **Remove this project?** on a card from the Projects list, press Esc: only the dialog closes.

- [ ] **Step 5: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "refactor: the side panel is a piece of its own, and the pieces two views share live in Shared"
```

---

### Task 5: A run's own page

**Files:**
- Create: `src/Precept.Dashboard.Client/Runs/RunPageView.razor`, `Runs/RunTests.razor`, `Runs/RunTestRow.razor`, `Runs/RunTestPanel.razor`
- Modify: `src/Precept.Dashboard.Client/App.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Delete: `Components/TestList.razor`, `Components/TestRow.razor`, `Components/TestDetail.razor`
- Modify: `Components/LiveRuns.razor` (drop the Tests and detail panes it can no longer draw)

**Interfaces:**
- Consumes: `LiveSelection.View/Counts/TestIn/SelectTest/CloseTest/RunFilters` (Task 3), `RunText` and `ProjectsState.EnvironmentsOf` (Task 2), `SidePanel`, `LogView` (Task 4), `Route.Run` (Task 1), `Browser.TestRows(ElementReference, DotNetObjectReference<T>)` which calls `RowOpened(string)` and `RowMoved(string)` on its owner, `Browser.SetSearch(ElementReference)`.
- Produces: `<RunPageView RunId="…" />`.

- [ ] **Step 1: The row**

`Runs/RunTestRow.razor`:

```razor
@inject LiveSelection Selection

@* aria-current, not aria-selected: a plain list item has no selection state to report. *@
<li class="@(Selected ? "pv-row rv-row selected" : "pv-row rv-row")" tabindex="0" data-row="@Test.Id" aria-current="@(Selected ? "true" : null)"
    @onclick="() => Selection.SelectTest(RunId, Test.Id)">
    <StatusIcon Status="RunText.StatusOf(Test)" />
    <span class="pv-main">
        <span class="pv-name">@Test.Name</span>
        @if (Test.MaxAttempts > 1)
        {
            <span class="tag">attempt @Test.Attempt of @Test.MaxAttempts</span>
        }
        @if (ShowLive && Test.Live.Count > 0)
        {
            <span class="rv-last">@Test.Live[^1].Text</span>
        }
    </span>
    @if (ShowLive && Test.ThumbSession is { } thumb)
    {
        <img class="rv-thumb" alt="" data-frame="@(new FrameKey(RunId, Test.Id, thumb).Id)">
    }
    <span class="pv-ran faint">@(Test.IsRunning ? "" : CatalogText.Duration(TimeSpan.FromMilliseconds(Test.DurationMs)))</span>
</li>

@code {
    private long _drawnVersion = -1;
    private bool _drawnSelected;
    private bool _drawnShowLive;

    [Parameter, EditorRequired]
    public string RunId { get; set; } = "";

    [Parameter, EditorRequired]
    public TestView Test { get; set; } = null!;

    [Parameter]
    public bool Selected { get; set; }

    [Parameter]
    public bool ShowLive { get; set; }

    // A run of two thousand tests redraws its list on every tick; a row whose test has not changed
    // since it was last drawn is skipped, so a log line costs one row, not the list.
    protected override bool ShouldRender() =>
        Test.Version != _drawnVersion || Selected != _drawnSelected || ShowLive != _drawnShowLive;

    protected override void OnAfterRender(bool firstRender)
    {
        _drawnVersion = Test.Version;
        _drawnSelected = Selected;
        _drawnShowLive = ShowLive;
    }
}
```

- [ ] **Step 2: The list**

`Runs/RunTests.razor`:

```razor
@implements IDisposable
@inject LiveSelection Selection
@inject BrowserPage Browser

@{
    var view = Selection.View(Run);
    var selected = Selection.TestIn(Run.Id);
}

<section @ref="_pane" class="pv-tests rv-tests" aria-label="Tests">
    @if (view.IsEmpty && Run.Tests.Any() && Selection.FilterActive)
    {
        <EmptyState Icon="@Icons.Material.Outlined.FilterAltOff" Text="No test matches the filters.">
            <MudButton Variant="Variant.Text" OnClick="Selection.ClearFilter">Clear the filters</MudButton>
        </EmptyState>
    }
    else if (view.IsEmpty)
    {
        <EmptyState Icon="@Icons.Material.Outlined.Checklist" Text="@(Run.IsActive ? "No test has started yet." : "This run has no results.")" />
    }
    else
    {
        @if (view.Running.Count > 0)
        {
            <div class="pv-suite-head"><h3>Running</h3><span class="faint">@view.Running.Count</span></div>
            <ol class="list">
                @foreach (var test in view.Running)
                {
                    <RunTestRow @key="test.Id" RunId="@Run.Id" Test="test" Selected="test.Id == selected" ShowLive="true" />
                }
            </ol>
        }
        @foreach (var group in view.Finished)
        {
            <div class="pv-suite-head" @key="group.ClassName"><h3>@group.ClassName</h3><span class="faint">@group.Tests.Count</span></div>
            <ol class="list">
                @foreach (var test in group.Tests)
                {
                    <RunTestRow @key="test.Id" RunId="@Run.Id" Test="test" Selected="test.Id == selected" ShowLive="false" />
                }
            </ol>
        }
    }
</section>

@code {
    private ElementReference _pane;
    private DotNetObjectReference<RunTests>? _self;

    [Parameter, EditorRequired]
    public RunView Run { get; set; } = null!;

    /// <summary>Enter on a focused row opens it in the panel.</summary>
    [JSInvokable]
    public void RowOpened(string testId) => Selection.SelectTest(Run.Id, testId);

    /// <summary>↑ or ↓ moved to another row: the panel follows the keyboard once it is open, and not before.</summary>
    [JSInvokable]
    public void RowMoved(string testId)
    {
        if (Selection.TestIn(Run.Id) is not null)
        {
            Selection.SelectTest(Run.Id, testId);
        }
    }

    protected override void OnAfterRender(bool firstRender)
    {
        if (firstRender)
        {
            _self = DotNetObjectReference.Create(this);
            Browser.TestRows(_pane, _self);
        }
    }

    public void Dispose() => _self?.Dispose();
}
```

- [ ] **Step 3: The panel**

`Runs/RunTestPanel.razor` draws what `Components/TestDetail.razor` drew, in the explorer panel's shape:

```razor
@inject LiveSelection Selection
@inject FrameDisplay Frames

@if (Test is not null)
{
    var final = Test.Final;
    var status = RunText.StatusOf(Test);
    var look = StatusStyle.Of(status);
    <div class="dp-head">
        <div class="dp-title-row">
            <h3 class="dp-title">@Test.Name</h3>
            <MudIconButton Icon="@Icons.Material.Filled.Close" Size="Size.Small" aria-label="Close the detail panel" OnClick="Selection.CloseTest" />
        </div>
        <div class="dp-meta">
            <span class="dp-status @look.Tone"><StatusIcon Status="status" Decorative="true" />@look.Label</span>
            @if (Test.ClassName.Length > 0)
            {
                <span class="dp-class">@Test.ClassName</span>
            }
            @if (!Test.IsRunning)
            {
                <span class="faint">@CatalogText.Duration(TimeSpan.FromMilliseconds(Test.DurationMs))</span>
            }
            @if (Test.MaxAttempts > 1)
            {
                <span class="tag">attempt @Test.Attempt of @Test.MaxAttempts</span>
            }
        </div>
    </div>
    <div class="dp-body rv-detail">
        @if (Test.IsRunning && Selection.BrowserOf(Test) is { } shown)
        {
            <h4>Browser</h4>
            @if (Test.Browsers.Count > 1)
            {
                var names = Test.Browsers.Keys.ToList();
                <MudTabs ActivePanelIndex="@names.IndexOf(shown)" ActivePanelIndexChanged="@(i => Selection.SelectBrowser(names[i]))" Elevation="0" MinimumTabWidth="72px" aria-label="Browser sessions">
                    @foreach (var name in names)
                    {
                        <MudTabPanel @key="name" Text="@(name.Length == 0 ? "default" : name)" />
                    }
                </MudTabs>
            }
            <div class="rv-screen">
                <img class="rv-frame" alt="" data-frame="@(new FrameKey(Run.Id, Test.Id, shown).Id)">
                <p class="faint small">Live. Shows whatever the application shows, test credentials included.</p>
            </div>
        }
        else if (Test.IsRunning && Frames.HasFramesFor(Run.Id, Test.Id))
        {
            <h4>Browser</h4>
            <p class="faint">The browser session ended.</p>
        }

        @if (final?.Failure is { } failure)
        {
            <h4>Failure</h4>
            <pre class="log bad">@FailureText(failure)</pre>
        }
        else if (final?.SkipReason is { } skipReason)
        {
            <MudAlert Severity="Severity.Warning" Dense="true">@skipReason</MudAlert>
        }

        <h4>@(Test.IsRunning ? "Log (live)" : "Log")</h4>
        @if (!Test.IsRunning && final is null)
        {
            <p class="faint">This test finished before the dashboard connected. Its log is in the run's TRX report.</p>
        }
        else
        {
            <LogView @key="(Run.Id, Test.Id)" Class="log dp-log" Lines="Test.LogLines()" Version="Test.Version" />
        }

        @if (final is { Artifacts.Count: > 0 })
        {
            <h4>Artifacts · @final.Artifacts.Count</h4>
            <ArtifactList RunId="@Run.Id" Artifacts="final.Artifacts.Select(ArtifactInfo.From).ToList()" />
        }
    </div>
}

@code {
    [Parameter, EditorRequired]
    public RunView Run { get; set; } = null!;

    /// <summary>Null when the selected test is not in the run any more: the panel is then closed by its owner.</summary>
    [Parameter]
    public TestView? Test { get; set; }

    private static string FailureText(DashboardFailure failure) =>
        failure.StackTrace is null
            ? $"{failure.Type}: {failure.Message}"
            : $"{failure.Type}: {failure.Message}\n\n{failure.StackTrace}";
}
```

- [ ] **Step 4: The page**

`Runs/RunPageView.razor`:

```razor
@inherits LiveComponent
@inject RunsState Runs
@inject RunHistory History
@inject ProjectsState Projects
@inject LiveSelection Selection
@inject GridWall Grid
@inject BrowserPage Browser

@{
    var run = Runs.Run(RunId);
}

@if (run?.Session is not { } session)
{
    @* A past run is sent only when its page is opened, so there is a moment with nothing to draw. *@
    <div class="run-view">
        <MudButton Href="@Route.LiveList.ToFragment()" StartIcon="@Icons.Material.Filled.ArrowBack" Variant="Variant.Text">Runs</MudButton>
        <p class="faint">@(History.IsGone(RunId) ? "This run is no longer kept." : "Loading the run…")</p>
    </div>
}
else
{
    var counts = run.Counts();
    var verdict = RunText.Verdict(run);
    var look = StatusStyle.Of(verdict);
    var origin = Projects.OriginOf(run.Id);
    var test = run.Test(Selection.TestIn(run.Id));
    var liveBrowsers = Grid.LiveCount;

    <div class="run-view">
        <header class="pv-head">
            <MudIconButton Href="@Route.LiveList.ToFragment()" Icon="@Icons.Material.Filled.ArrowBack" Size="Size.Small" aria-label="Back to Runs" />
            <span class="pv-title">
                <h2 class="project-title" title="@session.ProjectPath">@RunText.NameOf(run)</h2>
                <EnvironmentChip Name="@session.Environment" Among="Projects.EnvironmentsOf(session.ProjectPath)" />
                <span class="dp-status @look.Tone"><StatusIcon Status="verdict" Decorative="true" />@look.Label</span>
                <span class="faint rv-when">started @session.StartTime.ToLocalTime().ToString("MMM d, HH:mm:ss")</span>
            </span>
            <div class="pv-actions">
                @if (origin is not null)
                {
                    <MudButton Href="@Route.Project(origin.ProjectId).ToFragment()" Variant="Variant.Text" Size="Size.Small" title="@Projects.Project(origin.ProjectId)?.Path">from Projects · @origin.Scope</MudButton>
                }
                @if (liveBrowsers > 0)
                {
                    <MudButton Href="@(new Route(PageTab.Live, LiveLayout.Grid).ToFragment())" Variant="Variant.Outlined" Size="Size.Small" StartIcon="@Icons.Material.Outlined.GridView">Watch browsers · @liveBrowsers</MudButton>
                }
            </div>
        </header>

        <div class="rv-summary">
            @if (verdict == TestStatus.Running)
            {
                <MudProgressLinear Color="Color.Primary" Indeterminate="@(RunText.Fraction(run) is null)" Value="@((RunText.Fraction(run) ?? 0) * 100)" aria-label="@RunText.Progress(run)" />
                <span class="rv-progress">@RunText.Progress(run)</span>
            }
            <OutcomeBar Passed="counts.Passed" Failed="counts.Failed" Skipped="counts.Skipped" NotRun="counts.Pending + counts.Running" />
        </div>

        <div class="pv-status">
            @if (session.Status is SessionStatus.Rejected or SessionStatus.Disconnected)
            {
                <MudAlert Severity="Severity.Error" Dense="true">@session.Detail</MudAlert>
            }
            @if (session.Truncated)
            {
                <MudAlert Severity="Severity.Info" Dense="true">This run was long, so earlier live log lines were trimmed. Finished tests still show their whole log.</MudAlert>
            }
            @if (run.Dropped > 0)
            {
                <MudAlert Severity="Severity.Warning" Dense="true">@run.Dropped events were missed because the dashboard fell behind.</MudAlert>
            }
        </div>

        <div class="pv-tools">
            <input @ref="_search" type="search" class="pv-filter" placeholder="Search tests  ( / )" aria-label="Search tests" autocomplete="off"
                   value="@Selection.Search" @oninput="e => Selection.SearchFor(e.Value as string ?? string.Empty)">
            <TestFilterChips Value="Selection.Status" ValueChanged="Selection.Filter" Counts="Selection.Counts(run)" Offered="LiveSelection.RunFilters" />
        </div>

        <div class="@(test is null ? "rv-body" : "rv-body has-panel")">
            <RunTests Run="run" />
            <SidePanel Open="@(test is not null)" Label="Test detail" OnClose="Selection.CloseTest">
                <RunTestPanel Run="run" Test="test" />
            </SidePanel>
        </div>
    </div>
}

@code {
    private ElementReference _search;
    private bool _wired;

    [Parameter, EditorRequired]
    public string RunId { get; set; } = "";

    protected override void OnAfterRender(bool firstRender)
    {
        // The search exists only once the run has arrived, which for a past run is after the first draw.
        if (!_wired && Runs.Run(RunId)?.Session is not null)
        {
            _wired = true;

            // "/" moves the cursor to the search while this page is on screen.
            Browser.SetSearch(_search);
        }
    }
}
```

`OutcomeBar`'s `NotRun` counts the tests the run has not reached yet, so the bar fills as the run goes.

- [ ] **Step 5: Route it**

In `App.razor`, the switch gains an arm before the default, keyed so one run's page is not reused for another (its `_wired` and its panel's scroll belong to one run):

```razor
                    case { Tab: PageTab.Live, Layout: LiveLayout.List, RunId: { } runId }:
                        <RunPageView @key="runId" RunId="@runId" />
                        break;
```

In `Components/LiveRuns.razor`, delete the two `<section class="pane" …>` blocks for Tests and Test detail (the run opens on its own page now) and whatever locals only they used. Delete `Components/TestList.razor`, `TestRow.razor` and `TestDetail.razor`.

- [ ] **Step 6: Styles**

Add to `app.css`, after the explorer's `.pv-*` rules and before the first `@media` that follows them:

```css
/* A run's own page. It wears the explorer's header, tools, rows and panel; only its body differs:
   one list and a panel, with no suites beside them. */
.run-view { flex: 1; display: flex; flex-direction: column; min-height: 0; padding: 12px 16px 0; }
.rv-when { font-size: 12px; }
.rv-summary { display: flex; flex-direction: column; gap: 6px; padding: 10px 0; border-bottom: 1px solid var(--line); }
.rv-progress { font-size: 12px; color: var(--muted); font-variant-numeric: tabular-nums; }
.rv-body { flex: 1; min-height: 0; display: grid; grid-template-columns: minmax(0, 1fr); }
.rv-body.has-panel { grid-template-columns: minmax(0, 1fr) var(--panel-w, 480px); }
.rv-tests { padding-left: 0; }
.rv-row { grid-template-columns: auto minmax(0, 1fr) auto auto; }
.rv-last { display: block; font-family: var(--mono); font-size: 11px; color: var(--muted); white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.rv-thumb { width: 96px; aspect-ratio: 16 / 10; object-fit: cover; border-radius: 4px; border: 1px solid var(--line); background: var(--bg-2); }
.rv-thumb:not([src]) { visibility: hidden; }
.rv-detail { padding: 0 16px 16px; overflow: auto; }
.rv-detail h4 { margin: 14px 0 6px; font-size: 12px; font-weight: 600; color: var(--muted); text-transform: uppercase; letter-spacing: .04em; }
.rv-screen { border: 1px solid var(--line); border-radius: var(--r-control); padding: 8px; background: var(--bg-2); }
.rv-frame { display: block; width: 100%; border-radius: 4px; }
```

In the `@media (max-width: 1280px)` block that turns the explorer's panel into a drawer, add `.rv-body.has-panel { grid-template-columns: minmax(0, 1fr); }`. In the narrow-screen block that sets `.pv-body { flex: 1 0 auto; … }`, add `.rv-body { flex: 1 0 auto; } .run-view { padding: 8px 8px 0; } .rv-thumb { display: none; }`.

- [ ] **Step 7: Build, run the suite, look**

Run: `dotnet build Precept.slnx`, then the whole suite. Expected: 0 warnings, all pass (`NoInlineStyleInComponents` among them).

In the browser, with `samples/Precept.Sample.Tests` on the list: start a run from its project page, follow "Open the run" from the run bar. Check, in dark and light, at 1280, 768 and 375 px:
- the header names the project, shows the environment chip in the project's colour, the status and the start time;
- while it runs, the progress bar and "n of m · k running" move, running tests are listed first with their last log line and a thumbnail for a Chromium test;
- the chips count and filter, the search narrows, "/" focuses the search, "Clear the filters" resets both;
- clicking a row opens the panel with the log (live while running), a failure, artifacts; ↑/↓ move between rows and the panel follows; Esc closes it;
- below 1280 px the panel is a drawer;
- Back returns to Runs, and the browser's Back does the same;
- a past run opened from Runs shows "Loading the run…" for a moment, then the same page;
- `#/live/run/does-not-exist` typed into the address says "This run is no longer kept."

- [ ] **Step 8: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "feat: a run opens on a page of its own"
```

---

### Task 6: The Runs overview

**Files:**
- Create: `src/Precept.Dashboard.Client/Runs/RunsView.razor`, `Runs/RunCard.razor`, `Runs/HistoryTable.razor`
- Modify: `src/Precept.Dashboard.Client/App.razor`
- Modify: `src/Precept.Dashboard.Client/Shell/SettingsMenu.razor` (the retention moves to the table)
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Delete: `Components/LiveRuns.razor`, `Components/RunCard.razor`, `Components/HistoryRow.razor`

**Interfaces:**
- Consumes: `RunText`, `ProjectsState.EnvironmentsOf` (Task 2), `Route.Run` (Task 1), `RecentRuns.Verdict(RunSummaryView)`, `CatalogText.Duration(TimeSpan)`, `CatalogText.Ago(DateTimeOffset, DateTimeOffset)`, `CatalogText.Clock(TimeSpan)`, `RunHistory.Runs/More/Loaded/ProjectFilter/RetentionDays/Kept/Problem/IsNow/FilterBy/LoadOlder/SetRetention/RetentionChoices`.
- Produces: `<RunsView />`.

- [ ] **Step 1: A live run's card**

`Runs/RunCard.razor` wears the project card's shell, so the two tabs look like one page:

```razor
@inject ProjectsState Projects

@{
    var session = Run.Session!;
    var counts = Run.Counts();
    var verdict = RunText.Verdict(Run);
    var look = StatusStyle.Of(verdict);
    var running = verdict == TestStatus.Running;
    var origin = Projects.OriginOf(Run.Id);
}

<div class="project-card run-card">
    <div class="project-card-edge">
        @if (running)
        {
            <MudProgressLinear Color="Color.Primary" Indeterminate="@(RunText.Fraction(Run) is null)" Value="@((RunText.Fraction(Run) ?? 0) * 100)" aria-label="@RunText.Progress(Run)" />
        }
    </div>
    <div class="card-head">
        @* The name is the card's link, stretched over the whole card by the stylesheet. *@
        <a class="project-card-name" href="@Route.Run(Run.Id).ToFragment()" title="@session.ProjectPath">@RunText.NameOf(Run)</a>
        <span class="card-path">started @session.StartTime.ToLocalTime().ToString("HH:mm:ss")@(running ? $" · {CatalogText.Clock(Now - session.StartTime)}" : "")</span>
    </div>
    <div class="run-card-state">
        <EnvironmentChip Name="@session.Environment" Among="Projects.EnvironmentsOf(session.ProjectPath)" />
        <span class="dp-status @look.Tone"><StatusIcon Status="verdict" Decorative="true" />@look.Label</span>
        <span class="run-card-progress">@(running ? RunText.Progress(Run) : session.Detail)</span>
    </div>
    @if (counts == default)
    {
        <span class="faint small">No results yet</span>
    }
    else
    {
        <OutcomeBar Passed="counts.Passed" Failed="counts.Failed" Skipped="counts.Skipped" NotRun="counts.Pending + counts.Running" />
    }
    @* A link of its own, lifted above the card's: it goes to the project, not into the run. *@
    @if (origin is not null)
    {
        <a class="run-card-from" href="@Route.Project(origin.ProjectId).ToFragment()" title="@Projects.Project(origin.ProjectId)?.Path">from Projects · @origin.Scope</a>
    }
</div>

@code {
    [Parameter, EditorRequired]
    public RunView Run { get; set; } = null!;

    [Parameter]
    public DateTimeOffset Now { get; set; }
}
```

- [ ] **Step 2: The history table**

`Runs/HistoryTable.razor`:

```razor
@inject RunHistory History
@inject ProjectsState Projects
@inject HashRouter Router

@*
    The runs the dashboard keeps. MudBlazor sorts the rows it was given, which are the ones loaded so
    far: "Show older runs" adds to them, and the new rows take their sorted place.
*@
<MudTable T="RunSummaryView" Items="History.Runs" Dense="true" Hover="true" Elevation="0" Breakpoint="Breakpoint.Sm"
          Loading="@(!History.Loaded)" RowClass="history-row" Class="history-table"
          OnRowClick="@(row => Open(row.Item))">
    <ToolBarContent>
        <h2 class="history-title">History</h2>
        <MudSpacer />
        <MudSelect T="string" Value="@(History.ProjectFilter ?? "")" ValueChanged="History.FilterBy" Label="Project"
                   Variant="Variant.Outlined" Margin="Margin.Dense" Dense="true" Class="history-select" RelativeWidth="DropdownWidth.Adaptive">
            <MudSelectItem Value="@("")">All projects</MudSelectItem>
            @foreach (var project in Projects.Projects.OrderBy(p => CatalogText.NameOf(p), StringComparer.OrdinalIgnoreCase))
            {
                <MudSelectItem @key="project.Path" Value="@project.Path">@CatalogText.NameOf(project)</MudSelectItem>
            }
        </MudSelect>
        @* The dashboard's, not this browser's: one store, however many pages are open on it. *@
        <MudSelect T="int" Value="History.RetentionDays" ValueChanged="History.SetRetention" Label="Keep runs for"
                   Variant="Variant.Outlined" Margin="Margin.Dense" Dense="true" Class="history-select needs-connection">
            @foreach (var days in RunHistory.RetentionChoices)
            {
                <MudSelectItem @key="days" Value="days">@Days(days)</MudSelectItem>
            }
        </MudSelect>
    </ToolBarContent>
    <HeaderContent>
        <MudTh><MudTableSortLabel SortBy="@ByVerdict">Status</MudTableSortLabel></MudTh>
        <MudTh><MudTableSortLabel SortBy="@ByName">Project</MudTableSortLabel></MudTh>
        <MudTh><MudTableSortLabel SortBy="@ByEnvironment">Environment</MudTableSortLabel></MudTh>
        <MudTh>Results</MudTh>
        <MudTh><MudTableSortLabel SortBy="@ByDuration">Duration</MudTableSortLabel></MudTh>
        <MudTh><MudTableSortLabel SortBy="@ByStart" InitialDirection="SortDirection.Descending">When</MudTableSortLabel></MudTh>
    </HeaderContent>
    <RowTemplate>
        @{
            var verdict = RecentRuns.Verdict(context);
            var look = StatusStyle.Of(verdict);
        }
        <MudTd DataLabel="Status"><span class="dp-status @look.Tone"><StatusIcon Status="verdict" Decorative="true" />@look.Label</span></MudTd>
        @* A link, so the row has an address and the keyboard can reach it; the click on the row is for the pointer. *@
        <MudTd DataLabel="Project"><a class="history-link" href="@Route.Run(context.Id).ToFragment()" title="@context.ProjectPath">@RunText.NameOf(context)</a></MudTd>
        <MudTd DataLabel="Environment"><EnvironmentChip Name="@context.Environment" Among="Projects.EnvironmentsOf(context.ProjectPath)" /></MudTd>
        <MudTd DataLabel="Results" Class="history-results">
            @if (context.Passed + context.Failed + context.Skipped > 0)
            {
                <OutcomeBar Passed="context.Passed" Failed="context.Failed" Skipped="context.Skipped" />
            }
            @if (!context.Finished)
            {
                <span class="faint small">@(context.Detail ?? "Did not finish")</span>
            }
        </MudTd>
        <MudTd DataLabel="Duration" Class="history-number">@CatalogText.Duration(RunText.Duration(context))</MudTd>
        <MudTd DataLabel="When" Class="history-number"><span title="@context.StartTime.ToLocalTime().ToString("f")">@CatalogText.Ago(context.StartTime, Now)</span></MudTd>
    </RowTemplate>
    <NoRecordsContent>
        <span class="faint">@(History.ProjectFilter is null ? "No past runs are kept yet." : "No past runs of this project are kept.")</span>
    </NoRecordsContent>
</MudTable>
@if (History.More)
{
    <MudButton Variant="Variant.Text" Class="history-more needs-connection" OnClick="History.LoadOlder">Show older runs</MudButton>
}

@code {
    private static readonly Func<RunSummaryView, object> ByVerdict = run => (int)RecentRuns.Verdict(run);
    private static readonly Func<RunSummaryView, object> ByName = run => RunText.NameOf(run);
    private static readonly Func<RunSummaryView, object> ByEnvironment = run => run.Environment;
    private static readonly Func<RunSummaryView, object> ByDuration = run => RunText.Duration(run);
    private static readonly Func<RunSummaryView, object> ByStart = run => run.StartTime;

    [Parameter]
    public DateTimeOffset Now { get; set; }

    private void Open(RunSummaryView? run)
    {
        if (run is not null)
        {
            Router.Go(Route.Run(run.Id));
        }
    }

    private static string Days(int days) => days == 365 ? "1 year" : $"{days} days";
}
```

If `MudTable` does not re-sort when `History.Runs` (one list, changed in place) gains a row, pass `Items="@History.Runs.ToList()"`: at most a few hundred summaries, copied once per redraw.

- [ ] **Step 3: The view**

`Runs/RunsView.razor`:

```razor
@inherits LiveComponent
@inject RunsState Runs
@inject RunHistory History
@inject GridWall Grid

@{
    // Above: what is going on now. Below: what the dashboard keeps. A finished run of this sitting
    // is in the store within moments, and is history's from then on.
    var now = DateTimeOffset.UtcNow;
    var live = Runs.Runs.Where(History.IsNow).ToList();
    var nothing = live.Count == 0 && History.Loaded && History.Runs.Count == 0 && History.ProjectFilter is null;
    var browsers = Grid.LiveCount;
}

<section class="runs-view" aria-label="Runs">
    <div class="projects-bar">
        <h1 class="page-title">Runs</h1>
        @if (browsers > 0)
        {
            <MudButton Href="@(new Route(PageTab.Live, LiveLayout.Grid).ToFragment())" Variant="Variant.Outlined" Size="Size.Small" StartIcon="@Icons.Material.Outlined.GridView">Watch browsers · @browsers</MudButton>
        }
    </div>
    @if (History.Problem is { } problem)
    {
        <MudAlert Severity="Severity.Warning" Dense="true" Class="mb-3">@problem</MudAlert>
    }
    @if (nothing)
    {
        <EmptyState Icon="@Icons.Material.Outlined.PlayCircle" Text="No runs yet. Start one from Projects, or run your tests as usual. Runs of the projects on your list appear here by themselves.">
            <MudButton Href="@Route.Projects.ToFragment()" Variant="Variant.Outlined">Open Projects</MudButton>
        </EmptyState>
    }
    else
    {
        @if (live.Count > 0)
        {
            <div class="group">Now · @live.Count</div>
            <div class="cards">
                @foreach (var run in live)
                {
                    <RunCard @key="run.Id" Run="run" Now="now" />
                }
            </div>
        }
        @if (History.Kept)
        {
            <HistoryTable Now="now" />
        }
    }
</section>
```

- [ ] **Step 4: Route it, and move the retention**

In `App.razor`, the default arm becomes two:

```razor
                    case { Tab: PageTab.Live, Layout: LiveLayout.Grid }:
                        <GridView />
                        break;
                    default:
                        <RunsView />
                        break;
```

(`GridView` has no toolbar of its own until Task 7; between this task and that one the grid has its tiles and no controls.)

In `SettingsMenu.razor`, delete the **Keep runs for** submenu, the `Days` helper and the `RunHistory` injection: the setting is in the table's toolbar, beside the runs it deletes.

Delete `Components/LiveRuns.razor`, `Components/RunCard.razor`, `Components/HistoryRow.razor`.

- [ ] **Step 5: Styles**

Add to `app.css` beside the project card's rules:

```css
/* The Runs overview: live runs as cards in the projects' grid, then the kept runs as a table. */
.runs-view { padding: 12px 16px 24px; overflow: auto; }
.run-card-state { display: flex; flex-wrap: wrap; align-items: center; gap: 6px 10px; }
.run-card-progress { font-size: 12px; color: var(--muted); font-variant-numeric: tabular-nums; }
.run-card-from { position: relative; z-index: 1; align-self: flex-start; font-size: 12px; color: var(--muted); }
.run-card-from:hover { color: var(--accent); }
.history-table { margin-top: 20px; background: transparent; }
.history-title { margin: 0; font-size: 14px; font-weight: 600; }
.history-select { flex: 0 1 200px; margin-left: 8px; }
.history-row { cursor: pointer; }
.history-link { color: inherit; font-weight: 600; text-decoration: none; }
.history-link:hover, .history-link:focus-visible { color: var(--accent); text-decoration: underline; }
.history-results { min-width: 180px; }
.history-number { white-space: nowrap; font-variant-numeric: tabular-nums; }
.history-more { margin-top: 8px; }
```

If the project card's own rules lay its children out in a way a run's card does not fit (a fixed grid of rows, say), give `.run-card` what it needs under them; do not change `.project-card`.

- [ ] **Step 6: Build, run the suite, look**

Run: `dotnet build Precept.slnx`, then the whole suite. Expected: 0 warnings, all pass.

In the browser, dark and light, at 1280, 768 and 375 px:
- with a run going: its card is under **Now** with the environment chip, the progress and the counts moving, a clock ticking; clicking anywhere on it opens the run; "from Projects · …" opens the project instead;
- the table lists past runs newest first, the **When** header shows the sort arrow; clicking **Duration**, **Project**, **Status**, **Environment** sorts, clicking again reverses;
- sorted by **Duration**: start a short run and let it finish. Its row appears in its sorted place, once, and the page does not jump. Click **Show older runs** if offered: the older rows are sorted in too (Review Focus 5);
- the **Project** select narrows the table; "All projects" restores it; an empty result says so;
- **Keep runs for** shows the current value and changes it; ⚙ no longer has it;
- Tab reaches each row's project link and Enter opens the run;
- at 375 px each row is a stacked card with its labels;
- with the connection down (stop the dashboard): the selects that send a command and **Show older runs** are disabled;
- with no run at all (a fresh `~/.precept` is not required: filter by a project with no runs to see the table's empty line; the page's empty state is checked by reading the code path if no clean store is at hand, and said so in the report).

- [ ] **Step 7: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "feat: Runs is a summary, with live runs as cards and the kept runs as a sortable table"
```

---

### Task 7: The grid's own toolbar, and its controls

**Files:**
- Modify: `src/Precept.Dashboard.Client/Grid/GridView.razor`, `Grid/GridControls.razor`, `Grid/GridFocus.razor`
- Create: `src/Precept.Dashboard.Client/Grid/GridFocusBody.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`

**Interfaces:**
- Consumes: `GridWall`, `LiveSelection.Search/SearchFor/ClearFilter/Show`, `Preferences.GridSize`, `Route.Run`.
- Produces: nothing new for later tasks.

The tiles (`GridTileView`) are not touched: frames are painted into them many times a second.

- [ ] **Step 1: The toolbar**

At the top of `GridView.razor`'s markup, inside `<div @ref="_root" class="grid-view" …>` and before `<div id="grid" …>`:

```razor
    <div class="projects-bar grid-bar">
        <MudIconButton Href="@Route.LiveList.ToFragment()" Icon="@Icons.Material.Filled.ArrowBack" Size="Size.Small" aria-label="Back to Runs" />
        <h1 class="page-title">Browsers</h1>
        <input @ref="_search" type="search" class="pv-filter" placeholder="Search tests  ( / )" aria-label="Search tests" autocomplete="off"
               value="@Selection.Search" @oninput="e => Selection.SearchFor(e.Value as string ?? string.Empty)">
        <GridControls />
    </div>
```

Add `private ElementReference _search;` and, in `OnAfterRender`'s `firstRender` block, `Browser.SetSearch(_search);`. The two empty states become:

```razor
            <EmptyState Icon="@Icons.Material.Outlined.FilterAltOff" Text="No test matches this search.">
                <MudButton Variant="Variant.Text" OnClick="Selection.ClearFilter">Clear the search</MudButton>
            </EmptyState>
```

```razor
            <EmptyState Icon="@Icons.Material.Outlined.GridView" Text="No browsers open. Tiles appear here while tests have a browser open.">
                <MudButton Href="@Route.LiveList.ToFragment()" Variant="Variant.Outlined">Back to Runs</MudButton>
            </EmptyState>
```

and the `HashRouter` injection goes if nothing else uses it.

- [ ] **Step 2: The controls**

`GridControls.razor`'s markup becomes:

```razor
<div class="grid-controls">
    <MudSelect T="string" Value="@(Grid.RunFilter ?? "")" ValueChanged="PickRun" Label="Run" Variant="Variant.Outlined" Margin="Margin.Dense" Dense="true"
               Class="grid-run" RelativeWidth="DropdownWidth.Adaptive">
        <MudSelectItem Value="@("")">All runs</MudSelectItem>
        @foreach (var run in Runs.Runs)
        {
            <MudSelectItem @key="run.Id" Value="@run.Id">@run.Label</MudSelectItem>
        }
    </MudSelect>
    <MudToggleGroup T="TileSize" Value="Preferences.GridSize" ValueChanged="PickSize" SelectionMode="SelectionMode.SingleSelection" Size="Size.Small" Outlined="true" Class="grid-size" aria-label="Tile size">
        @foreach (var size in Enum.GetValues<TileSize>())
        {
            <MudToggleItem @key="size" Value="size" aria-label="@($"Tile size {size}")">@size</MudToggleItem>
        }
    </MudToggleGroup>
    <MudSwitch T="bool" Value="Grid.KeepFinished" ValueChanged="KeepFinished" Color="Color.Primary" Size="Size.Small" Label="Keep finished" />
    <span class="grid-live muted" role="status">@LiveText</span>
</div>
```

and the handlers take values, not events:

```csharp
    private void PickRun(string id)
    {
        Grid.RunFilter = id.Length > 0 ? id : null;
        Schedule.Request();
    }

    private void PickSize(TileSize size)
    {
        Preferences.GridSize = size;
        Schedule.Request();
    }

    private void KeepFinished(bool keep)
    {
        Grid.KeepFinished = keep;
        Schedule.Request();
    }
```

If `MudToggleGroup` in 9.11.0 names a parameter differently, use the name it has; the three choices, one always on, is the requirement.

- [ ] **Step 3: The focused tile as a dialog**

The focused tile used the page's own dialog shell and its focus trap, which plan 6 deletes. It becomes an inline `MudDialog`: `GridWall.Focused` still decides whether it is on the page.

`Grid/GridFocusBody.razor` holds what moves, and redraws on the page's tick because a dialog's content is drawn by MudBlazor's provider, not by the view that declared it:

```razor
@inherits LiveComponent
@inject RunsState Runs

@if (Runs.Run(Key.Run) is { } run && run.Test(Key.TestId) is { } test)
{
    var live = test.IsRunning && test.Browsers.ContainsKey(Key.Name);
    var status = RunText.StatusOf(test);
    var look = StatusStyle.Of(status);
    <div class="gf-meta">
        <span class="dp-status @look.Tone"><StatusIcon Status="status" Decorative="true" />@look.Label</span>
        <span class="gf-where muted">@(test.MaxAttempts > 1 ? $"{run.Label} · attempt {test.Attempt} of {test.MaxAttempts}" : run.Label)</span>
    </div>
    <div class="gf-body">
        <div class="gf-frame">
            @if (live)
            {
                <span class="tile-wait">Waiting for a frame…</span>
                <img class="gf-img" data-frame="@Key.Id" alt="">
                <p class="gf-note faint small">Live. Shows whatever the application shows, test credentials included.</p>
            }
            else
            {
                <p class="gf-gone muted">@(test.IsRunning ? "The browser session ended." : "The test finished. Its browser is closed.")</p>
            }
        </div>
        <div class="gf-side">
            <h4>Log</h4>
            @if (test.Final?.Failure is { } failure)
            {
                <MudAlert Severity="Severity.Error" Dense="true">@failure.Type: @failure.Message</MudAlert>
            }
            @if (!test.IsRunning && test.Final is null)
            {
                <pre class="log gf-log">This test finished before the dashboard connected. Its log is in the run's TRX report.</pre>
            }
            else
            {
                <LogView Class="log gf-log" Lines="test.LogLines()" Version="test.Version" />
            }
        </div>
    </div>
}

@code {
    [Parameter, EditorRequired]
    public FrameKey Key { get; set; }
}
```

`Grid/GridFocus.razor` becomes:

```razor
@inject GridWall Grid
@inject RunsState Runs
@inject LiveSelection Selection
@inject HashRouter Router

@* One tile large, streamed in full, with its log beside it. MudBlazor keeps Tab inside it and closes it on Esc. *@
<MudDialog Visible="true" VisibleChanged="@(shown => { if (!shown) { _ = OnClose.InvokeAsync(); } })" Options="Options" ContentClass="gf-content">
    <TitleContent>
        <span class="gf-title">@Title</span>
    </TitleContent>
    <DialogContent>
        <GridFocusBody Key="Key" />
    </DialogContent>
    <DialogActions>
        <MudButton Variant="Variant.Text" EndIcon="@Icons.Material.Filled.ArrowForward" OnClick="OpenInResults">Open in results</MudButton>
        <MudButton Variant="Variant.Filled" Color="Color.Primary" DropShadow="false" OnClick="@(() => OnClose.InvokeAsync())">Close</MudButton>
    </DialogActions>
</MudDialog>

@code {
    private static readonly DialogOptions Options = new() { FullWidth = true, MaxWidth = MaxWidth.ExtraLarge, CloseButton = true, CloseOnEscapeKey = true };

    [Parameter, EditorRequired]
    public FrameKey Key { get; set; }

    [Parameter]
    public EventCallback OnClose { get; set; }

    private string Title =>
        Runs.Run(Key.Run)?.Test(Key.TestId) is { } test ? (Key.Name.Length == 0 ? test.Name : $"{test.Name} · {Key.Name}") : "Focused browser";

    private void OpenInResults()
    {
        Selection.Show(Key.Run, Key.TestId, Key.Name);
        Grid.Unfocus();
        Router.Go(Route.Run(Key.Run));
    }
}
```

`GridView` already renders `<GridFocus @key="key" Key="key" OnClose="CloseFocus" />` while a tile is focused; that stays.

If the inline form in 9.11.0 will not open from `Visible="true"` on its first render, keep a `bool _shown` set in `OnAfterRender(firstRender)` followed by `StateHasChanged()`, and bind `Visible="_shown"`. Record which form was needed as a ruling.

- [ ] **Step 4: Styles**

```css
/* The grid's toolbar and its focused tile, now that both are MudBlazor's. */
.grid-bar { flex-wrap: wrap; gap: 8px 12px; }
.grid-controls { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; margin-left: auto; }
.grid-run { flex: 0 1 220px; min-width: 160px; }
.gf-content { display: flex; flex-direction: column; gap: 8px; min-height: 60vh; }
.gf-title { font-weight: 600; overflow-wrap: anywhere; }
```

The old `.gf-backdrop`, `.gf-panel` and `.gf-head` rules are dead after this task; leave them for plan 6. If an old `.grid-controls` rule fights the new one, change the old rule in place rather than adding a second.

- [ ] **Step 5: Build, run the suite, look**

Run: `dotnet build Precept.slnx`, then the whole suite. Expected: 0 warnings, all pass.

In the browser: run the sample project's web scenarios (they need a Playwright browser, which the first launch installs). While a Chromium test is open, **Watch browsers · n** appears on Runs and on the run's page; the grid shows its toolbar; S/M/L resize the tiles and the choice survives a reload; **Keep finished** holds a finished tile; the run select narrows; the search narrows and "/" focuses it. Click a tile: the dialog opens with the picture moving and the log growing; Tab stays inside; Esc closes it and focus is back on the tile (if it is not, focus the tile's button from `CloseFocus` and say so in a ruling); **Open in results** lands on the run's page with the test selected and its panel open. If the machine has no Playwright browser and cannot install one, say so in the report and check the toolbar, the controls and the empty state only.

- [ ] **Step 6: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "feat: the grid has a toolbar of its own, and its controls and focused tile are MudBlazor's"
```

---

### Task 8: Artifacts

**Files:**
- Create: `src/Precept.Dashboard.Client/Attachments/ArtifactIcons.cs`
- Modify: `Attachments/ArtifactList.razor`, `Attachments/ArtifactTile.razor`, `Attachments/ArtifactViewer.razor`, `Attachments/CopyPathButton.razor`
- Delete: `Components/Icon.razor`, `Components/Progress.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Test: `tests/Precept.Tests/DashboardClientPageTests.cs`

**Interfaces:**
- Produces: `internal static string ArtifactIcons.Of(string name)` — a MudBlazor icon for one of `ArtifactInfo.Icon`'s names, and for `"file"`, `"copy"`, `"check"`, `"external"`.

`ArtifactInfo.Icon` keeps returning its names (`"trace"`, `"video"`, `"image"`, `"network"`, `"text"`): an existing test asserts them.

- [ ] **Step 1: Write the failing test**

In `DashboardClientPageTests` (alias `ArtifactIcons = client::Precept.Dashboard.Client.Attachments.ArtifactIcons`):

```csharp
[Test("Every picture an artifact asks for exists, and each kind has its own")]
public void ArtifactIconsExist()
{
    var names = new[] { "trace", "video", "image", "network", "text", "file", "copy", "check", "external" };
    var icons = names.Select(ArtifactIcons.Of).ToList();

    Check.True(icons.All(icon => icon.Length > 0), "none is blank");
    Check.Equal(names.Length, icons.Distinct().Count(), "no two share a picture");
    Check.Equal(ArtifactIcons.Of("file"), ArtifactIcons.Of("something-new"), "a name the page does not know is drawn as a plain file, not as nothing");
}
```

- [ ] **Step 2: Run it and see it fail**

Run: `dotnet build Precept.slnx`
Expected: FAIL to compile, `ArtifactIcons` does not exist.

- [ ] **Step 3: Implement**

`Attachments/ArtifactIcons.cs`:

```csharp
using MudBlazor;

namespace Precept.Dashboard.Client.Attachments;

/// <summary>The pictures the artifact views use, by the names <see cref="ArtifactInfo.Icon"/> gives.</summary>
internal static class ArtifactIcons
{
    public static string Of(string name) => name switch
    {
        "trace" => Icons.Material.Outlined.Timeline,
        "video" => Icons.Material.Outlined.Movie,
        "image" => Icons.Material.Outlined.Image,
        "network" => Icons.Material.Outlined.Language,
        "text" => Icons.Material.Outlined.Description,
        "copy" => Icons.Material.Outlined.ContentCopy,
        "check" => Icons.Material.Filled.Check,
        "external" => Icons.Material.Outlined.OpenInNew,
        _ => Icons.Material.Outlined.InsertDriveFile,
    };
}
```

In the three components every `<Icon Name="x" … />` becomes a `MudIcon`:
- `ArtifactList.razor`: `<MudIcon Icon="@ArtifactIcons.Of("file")" Size="Size.Small" aria-hidden="true" />`
- `ArtifactTile.razor`: `<MudIcon Icon="@ArtifactIcons.Of(Artifact.Icon)" Size="Size.Large" Class="at-icon" aria-hidden="true" />` in the thumbnail, `<MudIcon Icon="@ArtifactIcons.Of("external")" Class="at-icon-tiny" aria-hidden="true" />` after a trace's facts, and the busy mark `<span class="spinner" …>` becomes `<MudProgressCircular Size="Size.Small" Indeterminate="true" Class="at-busy" aria-hidden="true" />`
- `CopyPathButton.razor`: `<MudIcon Icon="@ArtifactIcons.Of(_copied ? "check" : "copy")" Size="Size.Small" aria-hidden="true" />`

`ArtifactViewer.razor` becomes an inline `MudDialog`; whether it is on the page is still its tile's decision:

```razor
@* An image, a video or a text file, opened in a dialog. Everything is shown from a blob: or as text. *@
<MudDialog Visible="true" VisibleChanged="@(shown => { if (!shown) { _ = OnClose.InvokeAsync(); } })" Options="Options" ContentClass="av-content">
    <TitleContent>
        <span class="av-title">@Artifact.Name</span>
        <span class="av-subtitle muted">@Subtitle</span>
    </TitleContent>
    <DialogContent>
        @switch (Artifact.Kind)
        {
            case ArtifactKind.Image:
                <div class="av-frame">
                    @* A click shows the image at its own size, and another fits it again. *@
                    <img src="@Content.Url" alt="@Artifact.Name" class="@(_actualSize ? "av-image actual" : "av-image")" @onclick="() => _actualSize = !_actualSize">
                </div>
                break;
            case ArtifactKind.Video:
                <div class="av-frame"><video src="@Content.Url" controls class="av-video"></video></div>
                break;
            default:
                @if (Content.Text is { } text)
                {
                    @if (text.Size > ArtifactFiles.TextLimit)
                    {
                        <p class="faint small">Showing the first 1 MB of @Megabytes(text.Size). The whole file is at its path.</p>
                    }
                    <pre class="av-text">@text.Text</pre>
                }
                break;
        }
    </DialogContent>
    <DialogActions>
        <CopyPathButton Path="@Artifact.Path" Name="@Artifact.Name" WithLabel="true" />
        <MudButton Variant="Variant.Filled" Color="Color.Primary" DropShadow="false" OnClick="@(() => OnClose.InvokeAsync())">Close</MudButton>
    </DialogActions>
</MudDialog>
```

with `private static readonly DialogOptions Options = new() { FullWidth = true, MaxWidth = MaxWidth.Large, CloseButton = true, CloseOnEscapeKey = true };` and the rest of its `@code` unchanged. Use whichever `Visible` form Task 7 found to work.

In `ArtifactTile.razor`, `CloseViewer` is also the dialog's close: after it, focus goes back to the tile. Make the callback given to the viewer

```csharp
    private async Task ClosedAsync()
    {
        CloseViewer();
        StateHasChanged();

        // MudBlazor hands focus back to the page, not to what opened the dialog.
        await _open.FocusAsync();
    }
```

and pass `OnClose="ClosedAsync"`. If MudBlazor already returns focus to the tile, the extra call is harmless.

Delete `Components/Icon.razor` and `Components/Progress.razor` (nothing draws either after this task; the build says so if something does).

- [ ] **Step 4: Styles**

`.at-grid` is already `repeat(auto-fill, minmax(150px, 1fr))`. Add:

```css
/* The artifact viewer inside MudBlazor's dialog. */
.av-content { display: flex; flex-direction: column; min-height: 40vh; }
.av-title { font-weight: 600; overflow-wrap: anywhere; }
.av-subtitle { display: block; font-size: 12px; }
.at-busy { position: absolute; top: 6px; right: 6px; }
.at-icon-tiny { font-size: 14px; vertical-align: text-bottom; }
```

In the narrow-screen block (`max-width: 600px`, or the nearest the file has) add `.at-grid { grid-template-columns: repeat(2, minmax(0, 1fr)); }` so a phone shows two tiles a row instead of one wide one.

- [ ] **Step 5: Build, run the suite, look**

Run: `dotnet build Precept.slnx`, then the whole suite. Expected: 0 warnings, all pass.

In the browser, on a past run of the sample project with a failed web scenario (it has a screenshot, a trace and a text artifact): the tiles lay out in a grid in the panel at 1280, 768 and 375 px; an image tile shows its thumbnail and opens in the dialog, a click toggles its real size; a text file opens as text; a trace opens in a new tab; **Copy path** says "Copied" on the button; one press of Esc closes the dialog and leaves the panel open (Review Focus 4), and focus is back on the tile; a second Esc closes the panel; a file deleted from disk says "No longer on disk" and still offers its path. Then open the same test from the project page's **Last run** tab: the same tiles and dialog.

- [ ] **Step 6: Commit**

```bash
git add -A src/Precept.Dashboard.Client tests/Precept.Tests
git commit -m "feat: artifacts use MudBlazor's icons, and the viewer is its dialog"
```

---

### Task 9: Documentation and the spec's amendment

**Files:**
- Modify: `docs/site/dashboard.md` (sections **Runs**, **History**, **Filtering tests**, **Grid**)
- Modify: `docs/superpowers/specs/2026-10-13-dashboard-mudblazor-design.md` (append 14.2)

- [ ] **Step 1: The dashboard page**

Read the four sections first; keep their plain style (short sentences, no semicolons, written for someone who uses the package). Replace **Runs** up to its `### History` heading with:

```markdown
## Runs

The **Runs** tab shows every run of the projects on your list, whether you started it from a
terminal, an IDE or the Projects tab.

- **Now.** The runs that are going, one card each. A card shows the project, the environment, when
  the run started and how long it has been going, how many tests are done, and the counts so far.
- **History.** Every run the dashboard keeps, in a table. See [History](#history).

A run you started from the **Projects** tab says so on its card, for example "from Projects ·
Checkout". Click that line to go to the project. Runs started from a terminal or an IDE have no
such line.

Before the first run the tab says "No runs yet". Start one from **Projects**, or run your tests as
usual.

If you ran tests and nothing appeared, the project is not on the list yet. See
[When a run does not appear](#when-a-run-does-not-appear).

### Opening a run

Click a card, or a row of the table, to open the run. A past run opens the same way as one that is
running. Each run has its own address, so you can reload the page, use the browser's Back button, or
send the link to yourself.

- **Header.** The project, the environment, how the run stands, and when it started. While the run
  is going, a bar shows how far it has got.
- **Tests.** Running tests at the top, with their latest log line. Finished tests grouped by class,
  each with its status and duration. A retried test shows which attempt it is on.
- **Detail.** Click a test to open its panel: the log, live while the test runs, its failure and
  stack trace, and its artifacts, which open from the page. See [Artifacts](#artifacts). `↑` and `↓`
  move between tests, and `Esc` closes the panel.
- **Browsers.** A running test that drives Chromium shows a small live picture of its page. Open the
  test to watch it at full size. A test with several browser sessions gets a tab for each. Firefox
  and WebKit are not shown yet.
```

In **History**, replace the three bullets and the sentence about ⚙ with:

```markdown
- Click a column's heading to sort by it, and again to reverse the order. The table sorts the runs
  it has loaded. **Show older runs** loads more.
- **Project** shows one project's runs, or every project's.
- A run that stopped before it finished says "The run ended without finishing", and shows the tests
  it got to.

Runs are kept in `~/.precept/dashboard.db`, which only you can read, for 90 days. **Keep runs for**,
above the table, changes that to 30, 90 or 180 days, or a year. This is the dashboard's setting, not
the browser's: every page open on the dashboard shares it. Choosing a shorter time deletes the older
runs at once, and they cannot be brought back from the page.
```

In **Filtering tests**, the first sentence becomes "The toolbar of an open run narrows the tests you see.", "**Clear filter**" becomes "**Clear the filters**", and the last sentence stays.

In **Grid**: "**Runs** shows a **Watch browsers** button" becomes "**Runs** and an open run show a **Watch browsers** button"; both "**← Results**" become "the back arrow"; "**Open in results →** takes you to the test in **Runs**. Press `Esc` or ✕ to close it." becomes "**Open in results** takes you to the test in its run. Press `Esc` or **Close** to close it."; in the controls table "**S**, **M**, **L**" keeps its row and "**Keep finished**" is described as a switch if the text calls it a checkbox.

- [ ] **Step 2: Build the docs**

Run: `dotnet run --project eng/DocsBuilder`
Expected: it finishes without naming a broken link. `#opening-a-run` is new; nothing links to a heading that was removed (search `docs/` for `#filtering-tests`, `#history`, `#grid` to be sure they still resolve).

- [ ] **Step 3: The amendment**

Append to the spec:

```markdown
### 14.2 A run has its own page, and three things section 9 says differently (2026-10-13)

Decided while planning step 5.

- **A run opens on its own page, at `#/live/run/{id}`.** Section 9 lists "an open run" without
  saying where; section 4.5 already has "opening a project or a run" move inward. The Runs tab is
  the overview (live cards and the history table) and nothing is selected on it. The page no longer
  opens the newest run by itself: a run going now is a card at the top, one click away.
- **The retention setting is in the history table's toolbar and nowhere else.** It left the ⚙ menu,
  so the setting sits beside the runs it deletes.
- **The history table sorts the runs it has loaded.** The dashboard hands history out fifty runs at
  a time, newest first. Sorting on the server is not added.
- **An open run's test rows are not virtualised in this step.** A row is skipped when its test has
  not changed, as before. Virtualising rows is one piece of work for the explorer and for a run, and
  has its own plan (3b).
- **The grid's focused tile and the artifact viewer are inline `MudDialog`s**, shown while the state
  that owns them says so.
```

- [ ] **Step 4: The whole suite, once more, and the version checks**

Run: `dotnet build Precept.slnx`, the whole suite, then `eng/set-version.sh --check`.
Expected: 0 warnings; all pass; the version check passes (the docs page carries install snippets it stamps).

- [ ] **Step 5: Commit**

```bash
git add docs/site/dashboard.md docs/superpowers/specs/2026-10-13-dashboard-mudblazor-design.md
git commit -m "docs: Runs as a summary, a run's own page, and the history table"
```

---

## What this plan leaves

- `Components/` holds only `ActionButton.razor`, and `Feedback/` is as it was: the Add folder and Manage folders dialogs still use both. Plan 6 moves them and deletes the folders, the focus trap in `page.js`, and the old stylesheet rules this plan orphaned.
- Virtualised rows and redraw gating for large lists: plan 3b, for the explorer and for a run together.
- `eng/dashboard-benchmark.sh` and the download size are measured once, at the end of plan 6.
