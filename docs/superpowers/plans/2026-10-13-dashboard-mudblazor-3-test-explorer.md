# Dashboard on MudBlazor, plan 3: the test explorer — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Move a project's page onto the shared pieces: every run button names its environment, the run bar says which environment a run is on, tests can be filtered by their latest status, and the detail panel folds into a drawer and then a full screen as the window narrows.

**Architecture:** The page keeps its structure — a grid of groups, tests and detail, the two resize handles, the keyboard rows, the output drawer — and its script. What changes is who decides and who draws: `ProjectPage` gains one `Explorer(...)` call that returns everything the two panes show (groups after both filters, the selection, counts per status, the project's summary), computed once per redraw, and the components stop filtering for themselves. The run bar's verdict and its environment move into `ProjectPage` too. Controls become MudBlazor's or the shared pieces from plan 2.

**Tech Stack:** .NET 10, Blazor WebAssembly, MudBlazor 9.11.0, Precept's own test framework (`[TestSuite]`/`[Test]`, the `Check` helper).

**Spec:** `docs/superpowers/specs/2026-10-13-dashboard-mudblazor-design.md` (sections 6.1–6.7 and step 3 of section 13).

## Where this plan sits

Plans 1 (shell) and 2 (shared pieces, Projects list) have landed. This is plan 3 of 6. Plan 4 is the folder browser.

Two places where this plan departs from the spec, each on purpose:

- **Rows are not virtualised here.** The spec asks for Blazor's `Virtualize`. It needs rows of one fixed height, and today a row grows with a long name or many tags; it also cannot hold the in-flow tag sections that "show this suite" scrolls to. That is a redesign of the row and of section scrolling, and deserves a review of its own. It becomes plan 3b, written after this one, with a measurement first. This plan makes the row lean instead: the row's run button is plain markup.
- **The filter field stays a plain `<input>`.** The `/` shortcut focuses it by element reference, which the page's script holds. It is styled by the page's own input rule.

Carried over from plan 2's review and fixed here, because this plan is their first user: `RunButton`'s compact form (it announced the environment twice, showed two tooltips and had no busy state), and `StatusStyle`'s tone names (they did not match the stylesheet's classes).

## Global Constraints

- No `MarkupString`, `innerHTML` or the like. No inline `style=` and no Mud `Style=` in our own `.razor` files. `DashboardClientSecurityTests` must pass.
- The state classes keep their APIs; this plan only adds members. `ProjectPage.Selected`, `Pick`, `Toggle`, `Filter`, `RunAll`, `RunGroups`, `RunTagInSuite`, `RunTest` behave as before, and their existing tests pass unchanged.
- What a run command carries does not change.
- Every control that starts a run is a `RunButton`. No component builds a run label or names an environment itself.
- Every Mud button that sends a command carries `needs-connection`.
- Status is drawn through `StatusStyle` / `StatusIcon`. `StatusLook.Tone` is one of `passed`, `failed`, `skipped`, `running`, `stopped`, `idle`: the words the stylesheet already uses.
- A running test is shown under every status filter: hiding the test that is running now is never what a filter is for.
- Breakpoints: the detail is a third column from 1281px up, a drawer over the right edge from 901px to 1280px, and a full-screen sheet at 900px and below, where the groups also become a picker.
- `page.js` is not changed by this plan.
- Tests use the `Check` helper. Run a subset with `dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*Name*"`.
- Comments explain why, not what.
- MudBlazor names are written for 9.11.0. Where one differs, use the name the compiler or the package's XML documentation gives and change nothing else.

## Review Focus

1. **A filter that hides what the reader is acting on.** With a status filter on, "Run suite" and the multi-select "Run n suites" must still run the whole suite, not the filtered remainder; and the selected test's detail must stay open when the test no longer matches. Pinned by Task 1's tests on `Complete` and by Task 5's by-hand table.
2. **A run bar that names the wrong environment.** Before the run links, the bar shows what the click named; once it links, it shows what the run itself reports, even when the two differ. Pinned by Task 1's tests.
3. **Thousands of tests.** Selecting every suite of a large project must stay usable: the page computes each test's status once per redraw, not once per pane. Pinned by Task 1 (one `Explorer` call) and Task 5's by-hand check against `tests/Precept.Tests` (about 1,090 tests).
4. **The three widths.** At 1280px the detail must not squeeze the tests to nothing; at 900px the groups picker, the tests and the detail sheet must all be reachable; the output drawer must stay in reach at every width. Pinned by Task 6's by-hand table.
5. **Keyboard through the explorer.** `/` focuses the filter; ↑ ↓ move between test rows and Enter opens one; Escape closes the detail; a row's run button is reachable and does not open the detail. Pinned by Task 5's and Task 6's by-hand tables.

---

### Task 1: What the explorer shows, decided in one place

**Files:**
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectPage.cs`
- Test: `tests/Precept.Tests/DashboardClientCatalogTests.cs`

**Interfaces:**
- Consumes: existing `TestGroups.Of`, `ProjectRuns.StatusOf(projectId, testId)`, `ProjectRuns.LinkedRun(launch)`, `RunView.Counts()`, `ProjectPage.Selected`, `GroupByOf`, `Filter`, `RunBar`, `EnvironmentOf`.
- Produces (all in namespace `Precept.Dashboard.Client.Catalog`):
  - `public enum TestFilter { All, Failed, Passed, Skipped, NotRun }`
  - `public sealed record OutcomeCounts(int Passed, int Failed, int Skipped, int NotRun)`
  - `public sealed record ExplorerView(GroupBy By, IReadOnlyList<TestGroup> Groups, IReadOnlyList<TestGroup> Selected, IReadOnlyDictionary<string, TestGroup> Complete, IReadOnlyDictionary<TestFilter, int> Counts, OutcomeCounts Summary, bool Filtered)`
  - `public ExplorerView ProjectPage.Explorer(string projectId, TestListing? listing, bool alphabetically)`
  - `public TestFilter ProjectPage.StatusFilterOf(string projectId)`, `public void SetStatusFilter(string projectId, TestFilter filter)`, `public void ClearFilters(string projectId)`
  - `public static TestFilter? ProjectPage.BucketOf(TestStatus status)` (null for `Running`), `public static bool ProjectPage.Shows(TestFilter filter, TestStatus status)`
  - `public TestStatus ProjectPage.Verdict(LaunchView launch)`
  - `public string? ProjectPage.LaunchEnvironment(string projectId, LaunchView launch)`
  - `public TimeSpan? ProjectPage.RunTime(string projectId, LaunchView launch)`
  - `RunBarState` and `PendingRun` each gain a last optional member `string? Environment = null`.

- [ ] **Step 1: Write the failing tests**

In `tests/Precept.Tests/DashboardClientCatalogTests.cs`, add these aliases with the others:

```csharp
using ExplorerView = client::Precept.Dashboard.Client.Catalog.ExplorerView;
using TestFilter = client::Precept.Dashboard.Client.Catalog.TestFilter;
```

and these tests, above `World()`. They use the file's `World()`, `Page(…)`, `Feed`, `Run`, `Session`, `Listed`, `RecordingChannel`, `Project`, `ProjectId`:

```csharp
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

        var all = page.Explorer(ProjectId, listing, alphabetically: false);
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
```

`LaunchMessage(string Id, LaunchView Launch)` is the record the dashboard sends for a launch; `Session("r1", …)` in this file builds a session whose environment is `local` and whose project path is this project's, which is what links the run.

- [ ] **Step 2: Run to see it fail**

```bash
dotnet build tests/Precept.Tests/Precept.Tests.csproj -v q -nologo
```

Expected: FAIL to compile. `ExplorerView` and `TestFilter` do not exist, and `ProjectPage` has no `Explorer`, `BucketOf`, `Shows`, `SetStatusFilter`, `StatusFilterOf`, `ClearFilters`, `Verdict` or `LaunchEnvironment`.

- [ ] **Step 3: Add the types**

In `src/Precept.Dashboard.Client/Catalog/ProjectPage.cs`, change the two records at the top:

```csharp
public sealed record RunBarState(string LaunchId, string? Scope, int? Total, bool Dismissed, DateTimeOffset? EndedAt, string? Environment = null);

/// <summary>A run this page asked for and has not heard back about: what it asked to run, which button asked, and the environment that button named.</summary>
public sealed record PendingRun(string Scope, int? Total, string Key, string? Environment = null);
```

and add after them:

```csharp
/// <summary>The project page's filter by a test's latest status.</summary>
public enum TestFilter
{
    All,
    Failed,
    Passed,
    Skipped,
    NotRun,
}

/// <summary>How a project's tests stand by their latest run.</summary>
public sealed record OutcomeCounts(int Passed, int Failed, int Skipped, int NotRun);

/// <summary>
/// Everything the project page's two panes show, worked out once per redraw. <see cref="Groups"/>
/// are narrowed by both filters; <see cref="Complete"/> holds each whole group by key, because a
/// row's status and a run of it are the whole group's, whatever the filters hide.
/// <see cref="Counts"/> are of what the name filter leaves, so each status chip says how many
/// tests it would show. <see cref="Summary"/> is of the whole project.
/// </summary>
public sealed record ExplorerView(
    GroupBy By,
    IReadOnlyList<TestGroup> Groups,
    IReadOnlyList<TestGroup> Selected,
    IReadOnlyDictionary<string, TestGroup> Complete,
    IReadOnlyDictionary<TestFilter, int> Counts,
    OutcomeCounts Summary,
    bool Filtered);
```

- [ ] **Step 4: Add the explorer's members**

In the class, add a field beside `_environment`:

```csharp
    private readonly Dictionary<string, TestFilter> _statusFilter = [];
```

and, after the `Filter` property:

```csharp
    public TestFilter StatusFilterOf(string projectId) => _statusFilter.GetValueOrDefault(projectId);

    public void SetStatusFilter(string projectId, TestFilter filter)
    {
        _statusFilter[projectId] = filter;
        _schedule.Request();
    }

    /// <summary>Takes both filters off: the way out of "no test matches".</summary>
    public void ClearFilters(string projectId)
    {
        Filter = "";
        _statusFilter.Remove(projectId);
        _schedule.Request();
    }

    /// <summary>The filter a status is counted under. A running test has no verdict yet, so none.</summary>
    public static TestFilter? BucketOf(TestStatus status) => status switch
    {
        TestStatus.Passed => TestFilter.Passed,
        TestStatus.Failed => TestFilter.Failed,
        TestStatus.Skipped => TestFilter.Skipped,
        TestStatus.Running => null,
        _ => TestFilter.NotRun,
    };

    /// <summary>Whether a filter shows a test. A running test is shown under every one: the test running now is never what a filter is for hiding.</summary>
    public static bool Shows(TestFilter filter, TestStatus status) =>
        filter == TestFilter.All || status == TestStatus.Running || BucketOf(status) == filter;

    /// <summary>
    /// What the project page shows. Each test's status is looked up once here and used for the
    /// filter, the counts and the summary, rather than once in each pane: a status is a search of
    /// the project's runs and of the store, and a large project has thousands of tests.
    /// </summary>
    public ExplorerView Explorer(string projectId, TestListing? listing, bool alphabetically)
    {
        var tests = listing?.Tests ?? [];
        var by = GroupByOf(projectId);
        var all = TestGroups.Of(tests, by, alphabetically);
        var name = Filter.Trim();
        var filter = StatusFilterOf(projectId);
        var statuses = tests.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => _runs.StatusOf(projectId, g.Key));

        bool Named(ListedTestView test) => name.Length == 0 || test.Name.Contains(name, StringComparison.OrdinalIgnoreCase);
        var filtered = name.Length > 0 || filter != TestFilter.All;
        IReadOnlyList<TestGroup> groups = !filtered ? all
            : [.. all.Select(g => g.WithTests([.. g.Tests.Where(t => Named(t) && Shows(filter, statuses[t.Id]))])).Where(g => g.Tests.Count > 0)];

        var named = tests.Where(Named).ToList();
        var counts = Enum.GetValues<TestFilter>().ToDictionary(
            f => f,
            f => f == TestFilter.All ? named.Count : named.Count(t => BucketOf(statuses[t.Id]) == f));

        int Of(TestFilter bucket) => statuses.Values.Count(s => BucketOf(s) == bucket);
        var summary = new OutcomeCounts(
            Of(TestFilter.Passed),
            Of(TestFilter.Failed),
            Of(TestFilter.Skipped),
            statuses.Count - Of(TestFilter.Passed) - Of(TestFilter.Failed) - Of(TestFilter.Skipped));

        return new ExplorerView(by, groups, Selected(projectId, groups), all.ToDictionary(g => g.Key), counts, summary, filtered);
    }
```

- [ ] **Step 5: Add the run bar's decisions**

After `ScopeOf`:

```csharp
    /// <summary>
    /// What a launch came to, for its bar's colour and icon: under way, failed, stopped, or the
    /// worst of what its run's tests did. A run that left a test running is stopped, not passed:
    /// the process that ran it is gone.
    /// </summary>
    public TestStatus Verdict(LaunchView launch)
    {
        switch (launch.State)
        {
            case LaunchState.Building or LaunchState.Running:
                return TestStatus.Running;
            case LaunchState.Failed:
                return TestStatus.Failed;
            case LaunchState.Stopped:
                return TestStatus.Stopped;
        }

        var run = _runs.LinkedRun(launch);
        var counts = run?.Counts();
        return counts?.Failed > 0 || (run is null && launch.ExitCode is not null and not 0) ? TestStatus.Failed
            : counts?.Running > 0 ? TestStatus.Stopped
            : counts?.Skipped > 0 ? TestStatus.Skipped
            : counts?.Passed > 0 ? TestStatus.Passed
            : TestStatus.Idle;
    }

    /// <summary>
    /// The environment a launch runs on: the run's own word once it has connected, and until then
    /// what the button named when it was clicked. The two can differ — a default edited on disk
    /// since the dashboard last read it — and the run is the one that knows.
    /// </summary>
    public string? LaunchEnvironment(string projectId, LaunchView launch) =>
        _runs.LinkedRun(launch)?.Session?.Environment is { Length: > 0 } said ? said : RunBar(projectId, launch)?.Environment;

    /// <summary>
    /// How long a launch took: the run's own time when it said it finished; else from the launch to
    /// when this page saw it end, which a launch replayed after a reconnect does not have.
    /// </summary>
    public TimeSpan? RunTime(string projectId, LaunchView launch)
    {
        var run = _runs.LinkedRun(launch);
        return run?.Summary?.EndTime is { } end && run.Session is { } session ? end - session.StartTime
            : RunBar(projectId, launch)?.EndedAt is { } ended ? ended - launch.StartedAt
            : null;
    }
```

In the private `Run(ProjectView project, UiCommand command, PendingRun asked)`, replace `_pending[project.Id] = asked;` with:

```csharp
        // What the button named, kept for the run bar until the run says its own.
        _pending[project.Id] = asked with { Environment = EnvironmentOf(project) is { Length: > 0 } named ? named : null };
```

In `OnLaunch`, replace the line that creates the bar's state with:

```csharp
                _runBar[projectId] = new RunBarState(launch.Id, asked?.Scope, asked?.Total, Dismissed: false, EndedAt: null, asked?.Environment);
```

- [ ] **Step 6: Run the tests to see them pass**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes, the six new ones among them and every existing `DashboardClientCatalogTests` test unchanged.

- [ ] **Step 7: Commit**

```bash
git add src/Precept.Dashboard.Client/Catalog/ProjectPage.cs tests/Precept.Tests/DashboardClientCatalogTests.cs
git commit -m "feat: the project page decides what its panes show in one place, with a filter by status"
```

---

### Task 2: The shared pieces this page needs

**Files:**
- Modify: `src/Precept.Dashboard.Client/Theme/StatusStyle.cs`
- Modify: `src/Precept.Dashboard.Client/Shared/RunButton.razor`
- Create: `src/Precept.Dashboard.Client/Shared/StatusFilter.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Test: `tests/Precept.Tests/DashboardClientThemeTests.cs`

**Interfaces:**
- Consumes: `TestFilter`, `ExplorerView.Counts` (Task 1); `EnvironmentColor.CssClass(name, among)` (plan 2).
- Produces:
  - `StatusLook.Tone` values `passed`, `failed`, `skipped`, `running`, `stopped`, `idle`.
  - `RunButton` with `Compact="true"` is one plain `<button class="run-compact needs-connection">` that stops its click from reaching what it sits in.
  - `<StatusFilter Value="…" ValueChanged="…" Counts="…" />` with `Value` a `TestFilter` and `Counts` an `IReadOnlyDictionary<TestFilter, int>`.

- [ ] **Step 1: Write the failing test**

In `tests/Precept.Tests/DashboardClientThemeTests.cs`, add:

```csharp
    // The stylesheet's status classes are these words (.dot.passed, .pv-runbar.failed): a tone that
    // spelled one differently would colour nothing, and nothing would say so.
    [Test("A status's tone is the word the stylesheet uses for it")]
    public void TonesAreTheStylesheetsWords()
    {
        Check.Equal("passed", StatusStyle.Of(TestStatus.Passed).Tone, "passed");
        Check.Equal("failed", StatusStyle.Of(TestStatus.Failed).Tone, "failed");
        Check.Equal("skipped", StatusStyle.Of(TestStatus.Skipped).Tone, "skipped");
        Check.Equal("running", StatusStyle.Of(TestStatus.Running).Tone, "running");
        Check.Equal("stopped", StatusStyle.Of(TestStatus.Stopped).Tone, "stopped");
        Check.Equal("idle", StatusStyle.Of(TestStatus.Idle).Tone, "idle");
    }
```

- [ ] **Step 2: Run to see it fail**

```bash
dotnet build Precept.slnx && dotnet run --project tests/Precept.Tests --no-build -- --precept-filter "class:*DashboardClientThemeTests*"
```

Expected: `TonesAreTheStylesheetsWords` FAILS: expected "passed" but got "pass".

- [ ] **Step 3: Rename the tones**

In `src/Precept.Dashboard.Client/Theme/StatusStyle.cs`, change the last argument of five of the six looks: `"pass"` → `"passed"`, `"fail"` → `"failed"`, `"skip"` → `"skipped"`, `"run"` → `"running"`, `"stop"` → `"stopped"`. `"idle"` stays.

Run the same command. Expected: PASS, every theme test.

- [ ] **Step 4: Make the compact run button one plain button**

In `src/Precept.Dashboard.Client/Shared/RunButton.razor`, replace the `@if (Compact) { … }` block with:

```razor
@if (Compact)
{
    @* Plain markup: a project lists thousands of tests and each row has one of these. The click stops
       here, because the row or card it sits in opens something when clicked. The name is said once,
       by the label; the dot is for the eye. *@
    <button type="button" class="run-compact needs-connection" disabled="@off" aria-busy="@Busy(busy)" aria-label="@says" title="@says"
            @onclick="OnRun" @onclick:stopPropagation="true">
        @if (busy)
        {
            <span class="spinner" aria-hidden="true"></span>
        }
        else
        {
            <svg class="run-glyph" viewBox="0 0 20 20" aria-hidden="true"><path d="M6 4l10 6-10 6z" /></svg>
        }
        @if (environment.Length > 0)
        {
            <span class="env-dot @EnvironmentColor.CssClass(environment, environments)" aria-hidden="true"></span>
        }
    </button>
}
```

- [ ] **Step 5: Write the status filter**

Create `src/Precept.Dashboard.Client/Shared/StatusFilter.razor`:

```razor
@*
    The filter by a test's latest status, as chips that say how many tests each would show. Plain
    buttons with aria-pressed: one of them is always on, which is what a toggle group is.
*@
<div class="status-filter" role="group" aria-label="Show tests">
    @foreach (var (filter, label, tone) in Filters)
    {
        <button type="button" class="status-chip @tone" aria-pressed="@(Value == filter ? "true" : "false")" @onclick="() => ValueChanged.InvokeAsync(filter)">
            @label<span class="status-chip-count">@Counts.GetValueOrDefault(filter)</span>
        </button>
    }
</div>

@code {
    // Failed first after All: it is the one a reader comes for.
    private static readonly (TestFilter Filter, string Label, string Tone)[] Filters =
    [
        (TestFilter.All, "All", "idle"),
        (TestFilter.Failed, "Failed", "failed"),
        (TestFilter.Passed, "Passed", "passed"),
        (TestFilter.Skipped, "Skipped", "skipped"),
        (TestFilter.NotRun, "Not run", "idle"),
    ];

    [Parameter, EditorRequired]
    public TestFilter Value { get; set; }

    [Parameter]
    public EventCallback<TestFilter> ValueChanged { get; set; }

    [Parameter, EditorRequired]
    public IReadOnlyDictionary<TestFilter, int> Counts { get; set; } = new Dictionary<TestFilter, int>();
}
```

The chips do not carry `needs-connection`: filtering sends nothing.

- [ ] **Step 6: Add their rules**

In `app.css`, replace the two compact-run lines plan 2 added (`.run-compact { display: inline-flex; align-items: center; gap: 2px; }`) with:

```css
.run-compact { flex: none; display: inline-flex; align-items: center; justify-content: center; gap: 3px; height: 26px; min-width: 26px; padding: 0 5px; border-radius: var(--r-control); color: var(--accent); transition: background var(--fast); }
.run-compact:not(:disabled):hover { background: var(--accent-soft); }
.run-compact:disabled { opacity: .5; }
.run-glyph { width: 14px; height: 14px; fill: currentColor; }
.run-compact .env-dot { width: 6px; height: 6px; }
/* StatusFilter */
.status-filter { display: flex; flex-wrap: wrap; gap: 6px; }
.status-chip { display: inline-flex; align-items: center; gap: 6px; height: 26px; padding: 0 10px; font-size: 12px; font-weight: 500; border-radius: 999px; color: var(--muted); border: 1px solid var(--line-2); transition: background var(--fast), color var(--fast), border-color var(--fast); }
.status-chip:hover { color: var(--text); }
.status-chip[aria-pressed=true] { color: var(--text); background: var(--bg-2); border-color: var(--tone, var(--accent)); box-shadow: inset 0 0 0 1px var(--tone, var(--accent)); }
.status-chip.failed { --tone: var(--fail); } .status-chip.passed { --tone: var(--pass); } .status-chip.skipped { --tone: var(--skip); }
.status-chip-count { font-variant-numeric: tabular-nums; color: var(--muted); }
.status-chip.failed .status-chip-count:not(:empty) { color: var(--fail); }
```

The `.env-dot` in a compact button needs its `--env` colour: `EnvironmentColor.CssClass` puts the `env-N` class on the dot itself, and the `.env-N { --env: … }` rules from plan 2 apply to whatever carries the class.

- [ ] **Step 7: Build, run the suite, commit**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
git add -A src/Precept.Dashboard.Client tests/Precept.Tests/DashboardClientThemeTests.cs
git commit -m "feat: a lean run button for rows, and a filter by status that counts what it would show"
```

Expected: no warnings; every test passes.

---

### Task 3: The page's frame — header, run bar, notices

**Files:**
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectPageView.razor`
- Modify: `src/Precept.Dashboard.Client/Catalog/RunBar.razor`
- Delete: `src/Precept.Dashboard.Client/Catalog/CloseBar.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`

**Interfaces:**
- Consumes: `ProjectPage.Explorer`, `Verdict`, `LaunchEnvironment`, `RunTime`, `StatusFilterOf`, `SetStatusFilter` (Task 1); `StatusFilter`, `RunButton` (Task 2); `StatusIcon`, `EnvironmentChip` (plan 2). Existing: `Projects.Listing`, `Launch`, `Output`, `IsListing`, `ListingSince`, `RefusedReason`, `OutputGeneration`; `Page.IsRefreshing`, `Refresh`, `AwaitingFirstListing`, `IsUnlinked`, `TakeOpenOutput`, `BarDismissed`, `ScopeOf`, `Progress`, `IsStopping`, `Stop`, `OpenLiveRun`, `DismissBar`, `RunAll`; `Browser.SetSearch`, `OpenAtEnd`, `OpenDetails`.
- Produces: `ProjectPageView` computes one `ExplorerView` per render and passes it as `View` to `SuiteList` and `TestsPane` (Tasks 4 and 5 add that parameter; until then the two components ignore it — see Step 1).

- [ ] **Step 1: Give the two panes the parameter they will read**

So that this task builds on its own, add to the `@code` of both `Catalog/SuiteList.razor` and `Catalog/TestsPane.razor`:

```csharp
    /// <summary>What the page shows, worked out once by the page.</summary>
    [Parameter, EditorRequired]
    public ExplorerView View { get; set; } = null!;
```

They do not use it yet.

- [ ] **Step 2: Rebuild the page's frame**

In `Catalog/ProjectPageView.razor`, replace everything from the first `@if (Projects.Project(ProjectId) is not { } project)` to the closing `}` before `@code` with:

```razor
@if (Projects.Project(ProjectId) is not { } project)
{
    <div id="projects">
        <MudButton Href="@Route.Projects.ToFragment()" StartIcon="@Icons.Material.Filled.ArrowBack" Variant="Variant.Text">Projects</MudButton>
        <p class="faint">@(Projects.Replayed ? "This project is not in the list." : "Loading…")</p>
    </div>
}
else
{
    var listing = Projects.Listing(ProjectId);
    var launch = Projects.Launch(ProjectId);
    var active = ProjectsState.IsActive(launch);
    var count = listing?.Tests.Count ?? project.TestCount;
    var output = Projects.Output(ProjectId);
    var first = listing is null && (Projects.IsListing(ProjectId) || Page.AwaitingFirstListing(ProjectId));
    var view = Page.Explorer(ProjectId, listing, Preferences.SortAlphabetically);

    <div id="projects">
        <div class="project-view">
            <header class="pv-head">
                <MudIconButton Href="@Route.Projects.ToFragment()" Icon="@Icons.Material.Filled.ArrowBack" Size="Size.Small" aria-label="Back to Projects" />
                <span class="pv-title">
                    <h2 class="project-title" title="@project.Path">@CatalogText.NameOf(project)</h2>
                    <span class="chip">Precept @(project.Facts?.PreceptVersion ?? listing?.PreceptVersion ?? "?")</span>
                </span>
                <div class="pv-actions">
                    @* The dashboard skips a listing while the project's tests run, and cannot build a project it could not inspect. *@
                    <MudButton Variant="Variant.Outlined" Size="Size.Small" Class="needs-connection" StartIcon="@Icons.Material.Filled.Refresh"
                               Disabled="@(project.Facts is null || active || Page.IsRefreshing(ProjectId))" aria-busy="@(Page.IsRefreshing(ProjectId) ? "true" : "false")"
                               OnClick="@(() => Page.Refresh(ProjectId))">@(Page.IsRefreshing(ProjectId) ? "Refreshing…" : "Refresh")</MudButton>
                    @* Stop lives in the run bar while a launch is active, so this button only ever starts one. *@
                    <RunButton Project="project" Label="@(count is { } n ? $"Run all {n}" : "Run all")" Key="run-all" OnRun="@(() => Page.RunAll(project))" />
                </div>
            </header>

            @if (launch is not null)
            {
                <RunBar Project="project" Launch="launch" OnShowOutput="ShowOutput" />
            }

            <div class="pv-status">
                @if (project.State == ProjectState.Error)
                {
                    <MudAlert Severity="Severity.Error" Dense="true" title="@project.Error">Error: @CatalogText.FirstLine(project.Error)</MudAlert>
                }
                else if (project.State == ProjectState.Inspecting)
                {
                    <MudAlert Severity="Severity.Info" Dense="true" NoIcon="true">Inspecting the project…<MudProgressLinear Indeterminate="true" Class="mt-1" aria-label="Inspecting the project" /></MudAlert>
                }
                @* The first listing has the first-open screen to itself; a later one runs over the list it replaces. *@
                @if (Projects.IsListing(ProjectId) && listing is not null)
                {
                    <MudAlert Severity="Severity.Info" Dense="true" NoIcon="true">Building and listing…<MudProgressLinear Indeterminate="true" Class="mt-1" aria-label="Building and listing" /></MudAlert>
                }
                @if (listing?.Note is { } note)
                {
                    <MudAlert Severity="@(listing.FromLastGoodBuild ? Severity.Warning : Severity.Info)" Dense="true">@note</MudAlert>
                }
                @if (Projects.RefusedReason(ProjectId) is { } refused)
                {
                    <MudAlert Severity="Severity.Error" Dense="true">The run was not started. @refused</MudAlert>
                }
                @if (launch is { RunId: null } && Page.IsUnlinked(launch))
                {
                    <MudAlert Severity="Severity.Info" Dense="true">Live status is unavailable. The run may use a Precept from before runs kept a record. Output shows everything.</MudAlert>
                }
            </div>

            @* One step, not a build step and a listing step: the SDK localizes its output, so the page cannot tell from it where one ends. *@
            <div class="pv-first" hidden="@(!first)">
                <div class="pv-first-box">
                    <div class="pv-first-title">Building and listing tests…</div>
                    <MudProgressLinear Indeterminate="true" aria-label="Building and listing tests" />
                    <div class="pv-first-meta">
                        <span class="pv-clock">@CatalogText.Clock(DateTimeOffset.UtcNow - (Projects.ListingSince(ProjectId) ?? DateTimeOffset.UtcNow))</span> ·
                        <button type="button" class="link-btn" @onclick="ShowOutput">Show output</button>
                    </div>
                    <div class="pv-first-line">@(output.Count > 0 ? output[^1] : "")</div>
                </div>
            </div>

            <div class="pv-tools" hidden="@first">
                <input @ref="_filter" type="search" class="pv-filter" placeholder="Filter tests  ( / )" aria-label="Filter tests" autocomplete="off"
                       value="@Page.Filter" @oninput="e => { Page.Filter = e.Value as string ?? string.Empty; Schedule.Request(); }">
                <StatusFilter Value="Page.StatusFilterOf(ProjectId)" ValueChanged="@(f => Page.SetStatusFilter(ProjectId, f))" Counts="view.Counts" />
            </div>

            <div class="@(Detail.SelectedFor(ProjectId) is null ? "pv-body" : "pv-body has-panel")" hidden="@first">
                <SuiteList Project="project" Listing="listing" View="view" OnSubShown="ShowSub" />
                <TestsPane @ref="_tests" Project="project" Listing="listing" View="view" />
                <DetailPanel Project="project" />
            </div>

            <details @ref="_output" class="pv-output drawer">
                <summary><span class="pv-output-label">Output</span><span class="pv-last">@(output.Count > 0 ? output[^1] : "No output yet")</span></summary>
                <LogView @ref="_log" Class="pv-log" Lines="output" Version="@OutputVersion(output)" Empty="No output yet." />
            </details>
        </div>
    </div>
}
```

In the same file's `@code`, delete the constant `private const string RunAllKey = "run-all";`. Everything else in `@code` stays.

- [ ] **Step 3: Rebuild the run bar**

Replace `Catalog/RunBar.razor` with:

```razor
@inject ProjectPage Page
@inject ProjectRuns Runs

@* The project's latest launch, from its build to its verdict, until the reader closes it. *@
@if (!Page.BarDismissed(Project.Id, Launch))
{
    var run = Runs.LinkedRun(Launch);
    var counts = run?.Counts();
    var verdict = Page.Verdict(Launch);
    <div class="pv-runbar @StatusStyle.Of(verdict).Tone">
        <StatusIcon Status="verdict" />
        @* First on the bar, in its colour: which environment this run is on is the thing to see at a glance. *@
        <EnvironmentChip Name="@Page.LaunchEnvironment(Project.Id, Launch)" Among="Project.Facts?.Environments" />
        <span class="rb-scope">@Page.ScopeOf(Project.Id, Launch)</span>
        @switch (Launch.State)
        {
            case LaunchState.Building or LaunchState.Running:
                var (phase, fraction) = Launch.State == LaunchState.Building ? ("Building…", (double?)null)
                    : run is null ? (Page.IsUnlinked(Launch) ? "Running" : "Starting…", null)
                    : Page.Progress(Launch);
                <span class="rb-phase">@phase</span>
                <MudProgressLinear Class="rb-progress" Color="Color.Primary" Indeterminate="@(fraction is null)" Value="@((fraction ?? 0) * 100)" aria-label="Run progress" />
                @if (counts is { } c)
                {
                    <span class="rb-counts"><Counts Passed="c.Passed" Failed="c.Failed" Skipped="c.Skipped" /></span>
                }
                <span class="rb-clock" title="Elapsed">@CatalogText.Clock(DateTimeOffset.UtcNow - Launch.StartedAt)</span>
                <span class="rb-actions">
                    <MudButton Size="Size.Small" Variant="Variant.Outlined" Color="Color.Error" Class="needs-connection" StartIcon="@Icons.Material.Filled.Stop"
                               Disabled="Page.IsStopping(Launch)" aria-busy="@(Page.IsStopping(Launch) ? "true" : "false")" OnClick="@(() => Page.Stop(Project.Id, Launch))">@(Page.IsStopping(Launch) ? "Stopping…" : "Stop")</MudButton>
                    @if (run is not null)
                    {
                        <MudButton Size="Size.Small" Variant="Variant.Text" EndIcon="@Icons.Material.Filled.ArrowForward" OnClick="@(() => Page.OpenLiveRun(run.Id))">Open live run</MudButton>
                    }
                </span>
                break;
            case LaunchState.Finished:
                <span class="rb-summary">
                    <span class="rb-verdict">Finished</span>
                    @if (counts is { } done)
                    {
                        <Counts Passed="done.Passed" Failed="done.Failed" Skipped="done.Skipped" Separated="true" />
                        @* A test the run never finished is not a pass: the process that ran it is gone. *@
                        @if (done.Running > 0)
                        {
                            @(" · ")<span class="faint">@done.Running stopped</span>
                        }
                    }
                    @if (run is null && Launch.ExitCode is not null and not 0)
                    {
                        @(" · ")<span class="failed-text">exit code @Launch.ExitCode</span>
                    }
                    @if (Page.RunTime(Project.Id, Launch) is { } took)
                    {
                        @(" · ")<span class="rb-time">@CatalogText.Duration(took)</span>
                    }
                </span>
                <span class="rb-actions">
                    @if (Launch.RunId is { } runId)
                    {
                        <MudButton Size="Size.Small" Variant="Variant.Text" EndIcon="@Icons.Material.Filled.ArrowForward" OnClick="@(() => Page.OpenLiveRun(runId))">Open live run</MudButton>
                    }
                    <MudIconButton Icon="@Icons.Material.Filled.Close" Size="Size.Small" aria-label="Close the run bar" OnClick="@(() => Page.DismissBar(Project.Id, Launch))" />
                </span>
                break;
            case LaunchState.Failed:
                <span class="rb-reason">@(Launch.Reason ?? "The run could not be started.")</span>
                <span class="rb-actions">
                    <MudButton Size="Size.Small" Variant="Variant.Text" OnClick="OnShowOutput">Show output</MudButton>
                    <MudIconButton Icon="@Icons.Material.Filled.Close" Size="Size.Small" aria-label="Close the run bar" OnClick="@(() => Page.DismissBar(Project.Id, Launch))" />
                </span>
                break;
            default:
                <span class="rb-phase">Stopped</span>
                <span class="rb-actions">
                    <MudIconButton Icon="@Icons.Material.Filled.Close" Size="Size.Small" aria-label="Close the run bar" OnClick="@(() => Page.DismissBar(Project.Id, Launch))" />
                </span>
                break;
        }
    </div>
}

@code {
    [Parameter, EditorRequired]
    public ProjectView Project { get; set; } = null!;

    [Parameter, EditorRequired]
    public LaunchView Launch { get; set; } = null!;

    [Parameter]
    public EventCallback OnShowOutput { get; set; }
}
```

Delete `Catalog/CloseBar.razor`: its one button is now written where it is used.

- [ ] **Step 4: Adjust the frame's rules**

In `app.css`:

Replace `.pv-filter { width: 180px; }` with:

```css
/* The filters sit between the page's head and its panes, and wrap under each other on a narrow screen. */
.pv-tools { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; padding: 10px 0; border-bottom: 1px solid var(--line); }
.pv-filter { flex: 0 1 240px; min-width: 140px; }
.pv-status { display: flex; flex-direction: column; gap: 6px; }
.pv-status:not(:empty) { margin-top: 10px; }
```

Delete `.pv-busy { display: flex; flex-direction: column; gap: 6px; }`.

In the run bar's block, replace the tone rules so they use the status words, and make the bar stay in reach:

- change `.pv-runbar.neutral, .pv-runbar.stopped {` to `.pv-runbar.idle, .pv-runbar.stopped {`
- delete `.pv-runbar .dot { margin-right: 0; }`
- replace the two `.pv-runbar .progress` rules with `.pv-runbar .rb-progress { flex: 1 1 120px; min-width: 80px; }`
- delete `.pv-runbar .btn { … }` and `.pv-runbar .icon-btn { … }`
- add after the `.pv-runbar {` rule: `/* It follows the page down: on a narrow screen the page scrolls as a whole, and the run's state has to stay in sight. */` and `.pv-runbar { position: sticky; top: 0; z-index: 4; }`

The classes `.pv-runbar.passed`, `.failed` and `.skipped` already exist and now match `StatusLook.Tone`. A running bar has the class `running`, which has no rule of its own and so keeps the base accent look, as `active` did.

In the 900px media query, change `.pv-filter { flex: 1 1 140px; width: auto; }` to `.pv-filter { flex: 1 1 140px; }`.

Then confirm nothing still names what was removed:

```bash
grep -rn "CloseBar\|pv-env\|pv-busy\|class=\"notice" src/Precept.Dashboard.Client/Catalog/ProjectPageView.razor src/Precept.Dashboard.Client/Catalog/RunBar.razor
grep -n "\.pv-env" src/Precept.Dashboard.Client/wwwroot/css/app.css
```

Expected: no output from the first; delete any rule the second finds.

- [ ] **Step 5: Build and run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes.

- [ ] **Step 6: Check it by hand**

Run the dashboard, open a project that has been listed before.

| Check | Expected |
|---|---|
| Header | Back arrow, name, Precept version, Refresh, and `Run all N on ● env` with its arrow. No separate environment select anywhere. |
| Refresh | Says "Refreshing…" and is off until the listing answers; the "Building and listing…" alert shows meanwhile. |
| Filter row | The name filter and five status chips with counts. `/` focuses the filter. |
| Run all | The run bar appears: status icon, the environment chip, "All tests", "Building…", then progress, counts, the clock, Stop, "Open live run". |
| Pick another environment, run | The bar's chip is that environment from the first moment, and still is once the run links. |
| Stop | "Stopping…", then the bar says "Stopped" in the neutral look with a close button. |
| A finished run | Green, amber or red bar by its verdict; counts, duration, "Open live run", close. Close removes it. |
| A project that cannot build | The red bar with the reason and "Show output", which opens the output drawer at its end. |
| A project opened for the first time | The "Building and listing tests…" box with the bar, the clock, the last output line and "Show output". |
| Scroll at 375px with a run going | The run bar stays at the top of the view. |
| Stop the dashboard | Refresh, Run and Stop are greyed and inert. |

- [ ] **Step 7: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "feat: a project's page names the environment on its run button and on its run bar"
```

---

### Task 4: The groups pane

**Files:**
- Modify: `src/Precept.Dashboard.Client/Catalog/SuiteList.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`

**Interfaces:**
- Consumes: `ExplorerView` (`By`, `Groups`, `Selected`, `Complete`, `Summary`) via the `View` parameter; `RunButton` compact; `StatusIcon`; `OutcomeBar`. Existing: `Page.SetGroupBy`, `Pick`, `Toggle`, `RunGroups`, `RunTagInSuite`, `FocusedSub`; `Runs.StatusOf`; `ProjectRuns.Worst`; `Preferences.SortAlphabetically`, `ListWidth`; `Browser.ResizeSide`.
- Produces: `SuiteList.SubKey(tag, suite)` and `SuiteList.RunKey(by, group)` keep their signatures: `TestsPane` uses them.

- [ ] **Step 1: Rebuild the pane**

In `Catalog/SuiteList.razor`, replace everything above `@code` with:

```razor
@implements IDisposable
@inject ProjectPage Page
@inject ProjectRuns Runs
@inject Preferences Preferences
@inject BrowserPage Browser
@inject RenderSchedule Schedule

@{
    var by = View.By;
    var summary = View.Summary;
}

<div class="pv-side">
    @* How the whole project stands, whatever is filtered or selected below. *@
    @if (summary.Passed + summary.Failed + summary.Skipped + summary.NotRun > 0)
    {
        <div class="pv-summary">
            <OutcomeBar Passed="summary.Passed" Failed="summary.Failed" Skipped="summary.Skipped" NotRun="summary.NotRun" />
        </div>
    }
    <div class="pv-side-bar">
        <div class="seg" role="group" aria-label="Group tests by">
            <button type="button" class="seg-btn" aria-pressed="@Pressed(by == GroupBy.Suite)" @onclick="() => Page.SetGroupBy(Project.Id, GroupBy.Suite)">Suites</button>
            <button type="button" class="seg-btn" aria-pressed="@Pressed(by == GroupBy.Tag)" @onclick="() => Page.SetGroupBy(Project.Id, GroupBy.Tag)">Tags</button>
        </div>
        <div class="seg">
            <button type="button" class="seg-btn" title="Sort suites and tests by name" aria-pressed="@Pressed(Preferences.SortAlphabetically)" @onclick="ToggleSort">A–Z</button>
        </div>
    </div>
    <nav class="pv-suites" aria-label="@(by == GroupBy.Tag ? "Tags" : "Suites")">
        @if (by == GroupBy.Tag && Listing?.NamesOnly == true)
        {
            <p class="faint small pv-side-note">Update Precept to see tags.</p>
        }
        else
        {
            @foreach (var group in View.Groups)
            {
                var on = View.Selected.Contains(group);
                // A row's status and its run are its whole group's, whatever the filters hide.
                var whole = View.Complete[group.Key];
                <div class="pv-suite-row" @key="group.Key">
                    <input type="checkbox" class="pv-check" aria-label="Select @group.Name" checked="@on"
                           @onchange="() => Page.Toggle(Project.Id, View.Selected, group.Key)">
                    <button type="button" class="@(on ? "pv-suite selected" : "pv-suite")" aria-pressed="@Pressed(on)"
                            title="@(group.ClassName is { } cls && cls != group.Name ? cls : null)" @onclick="() => Page.Pick(Project.Id, group.Key)">
                        <StatusIcon Status="StatusOf(whole)" />
                        <span class="pv-suite-name">@group.Name</span>
                        <span class="n">@group.Tests.Count</span>
                    </button>
                    <RunButton Project="Project" Compact="true" Label="@($"Run {group.Name}")" Key="@RunKey(by, group)"
                               Disabled="@(by == GroupBy.Suite && whole.ClassNames.Count == 0)" OnRun="@(() => Page.RunGroups(Project, by, [whole], RunKey(by, group)))" />
                </div>
                @* A selected tag lists its suites beneath it: a click finds that suite among the tests on the right. *@
                @if (by == GroupBy.Tag && on)
                {
                    <div class="pv-children" role="group" aria-label="Suites with @group.Name">
                        @foreach (var suite in TestGroups.Of(group.Tests, GroupBy.Suite, Preferences.SortAlphabetically))
                        {
                            var sub = SubKey(group, suite);
                            var focused = Page.FocusedSub == sub;
                            var runKey = $"run-sub:{group.Key}:{suite.Name}";
                            <div class="pv-suite-row pv-child" @key="sub">
                                <button type="button" class="@(focused ? "pv-suite selected" : "pv-suite")" aria-current="@(focused ? "true" : null)"
                                        title="@(suite.ClassName is { } suiteClass && suiteClass != suite.Name ? suiteClass : null)" @onclick="() => ShowSub(sub)">
                                    <StatusIcon Status="StatusOf(suite)" />
                                    <span class="pv-suite-name">@suite.Name</span>
                                    <span class="n">@suite.Tests.Count</span>
                                </button>
                                <RunButton Project="Project" Compact="true" Label="@($"Run {group.Name} in {suite.Name}")" Key="@runKey"
                                           Disabled="@(suite.ClassNames.Count == 0)" OnRun="@(() => Page.RunTagInSuite(Project, whole, suite, runKey))" />
                            </div>
                        }
                    </div>
                }
            }
        }
    </nav>
    <div @ref="_handle" class="pv-side-handle" role="separator" aria-orientation="vertical" aria-label="Resize the list" tabindex="0"></div>
</div>
```

In `@code`, delete the private `Filtered(...)` method: the page filters now. Keep `StatusOf`, `ToggleSort`, `ShowSub`, `Pressed`, `SubKey`, `RunKey`, `Resized`, `OnAfterRender`, `Dispose` and the `View` parameter from Task 3.

- [ ] **Step 2: Adjust the pane's rules**

In `app.css`:

- after `.pv-side-bar { … }` add: `.pv-summary { margin: 10px 12px 2px 0; }`
- replace `.pv-suite .dot { margin-right: 0; align-self: center; }` with `.pv-suite .mud-icon-root { flex: none; align-self: center; }`
- delete the three rules that styled the old row buttons: `.btn.pv-run { … }`, `.pv-suite-row .btn.pv-run, .pv-row .btn.pv-run { … }` and `.pv-suite-row .btn.pv-run:not(:disabled):hover, .pv-row .btn.pv-run:not(:disabled):hover { … }`

- [ ] **Step 3: Build, run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes.

- [ ] **Step 4: Check it by hand**

| Check | Expected |
|---|---|
| Top of the pane | One outcome bar for the whole project with its counts. It does not change when a filter is typed. |
| Rows | Checkbox, status icon, name, count, and a small run button with the environment's dot. Its tooltip says "Run *name* on *environment*". |
| Click a row's run button | That suite runs; the row is not picked by the click. |
| Suites / Tags, A–Z | Regroup and re-sort as before. A selected tag lists its suites; clicking one scrolls to it on the right and marks both sides. |
| A status filter | Rows with no matching test leave the list; a row's count is of what is left; its icon is still the whole suite's. |
| Drag the handle | The pane resizes and remembers its width after a reload. |

- [ ] **Step 5: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "feat: the groups pane shows how the whole project stands, and each row's run button names its target"
```

---

### Task 5: The tests pane

**Files:**
- Modify: `src/Precept.Dashboard.Client/Catalog/TestsPane.razor`
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectTestRow.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`

**Interfaces:**
- Consumes: `ExplorerView` via `View`; `RunButton` (both forms); `StatusIcon`; `EmptyState`; `Page.ClearFilters`, `Pick`, `RunGroups`, `OpenLog`, `RunTest`, `FocusedSub`; `Detail.Open`, `SelectedFor`; `Runs.StatusOf`, `Latest`; `SuiteList.SubKey`; `Browser.TestRows`, `ShowSection`.
- Produces: nothing new. `TestsPane.ShowSection(sub)`, `RowOpened` and `RowMoved` keep their signatures: the page and the script call them.

- [ ] **Step 1: Rebuild the pane**

In `Catalog/TestsPane.razor`, replace everything above `@code` with:

```razor
@implements IDisposable
@inject ProjectPage Page
@inject ProjectsState Projects
@inject TestDetail Detail
@inject Preferences Preferences
@inject BrowserPage Browser

@{
    var by = View.By;
    var selected = View.Selected;
    var noun = by == GroupBy.Tag ? "tag" : "suite";
}

<section @ref="_pane" class="pv-tests" aria-label="Tests">
    @if (Listing is null)
    {
        @if (!Projects.IsListing(Project.Id) && Project.Facts is not null)
        {
            <EmptyState Icon="@Icons.Material.Outlined.Checklist" Text="Not listed yet." />
        }
    }
    else if (View.Complete.Count == 0)
    {
        <EmptyState Icon="@Icons.Material.Outlined.Checklist" Text="No tests found." />
    }
    else if (selected.Count == 0)
    {
        <EmptyState Icon="@Icons.Material.Outlined.FilterAltOff" Text="No test matches the filters.">
            <MudButton Variant="Variant.Text" OnClick="@(() => Page.ClearFilters(Project.Id))">Clear the filters</MudButton>
        </EmptyState>
    }
    else
    {
        @* Narrow screens show this instead of the list beside it; the stylesheet decides which one is visible. *@
        <select class="pv-suite-select" aria-label="@(by == GroupBy.Tag ? "Tag" : "Suite")" value="@selected[0].Key" @onchange="e => Page.Pick(Project.Id, e.Value as string ?? string.Empty)">
            @foreach (var group in View.Groups)
            {
                <option value="@group.Key">@group.Name (@group.Tests.Count)</option>
            }
        </select>

        <div>
            @foreach (var group in selected)
            {
                var headKey = $"run-group-head:{by}:{group.Key}";
                // A run of the group is of the whole group, whatever the filters hide.
                var whole = View.Complete[group.Key];
                <div class="pv-suite-head" @key="group.Key">
                    <h3>@group.Name</h3>
                    @if (group.ClassName is { } cls && cls != group.Name)
                    {
                        <span class="faint pv-class">@cls</span>
                    }
                    @if (View.Filtered && group.Tests.Count != whole.Tests.Count)
                    {
                        <span class="faint pv-shown">@group.Tests.Count of @whole.Tests.Count shown</span>
                    }
                    <RunButton Project="Project" Compact="true" Label="@($"Run {noun} {group.Name}")" Key="@headKey"
                               Disabled="@(by == GroupBy.Suite && whole.ClassNames.Count == 0)" OnRun="@(() => Page.RunGroups(Project, by, [whole], headKey))" />
                </div>
                @if (by != GroupBy.Tag)
                {
                    <ol class="list">
                        @foreach (var test in group.Tests)
                        {
                            <ProjectTestRow @key="test.Id" Project="Project" Test="test" />
                        }
                    </ol>
                }
                else
                {
                    @* Under a tag, by suite, in the order the list beside shows them. *@
                    @foreach (var suite in TestGroups.Of(group.Tests, GroupBy.Suite, Preferences.SortAlphabetically))
                    {
                        var sub = SuiteList.SubKey(group, suite);
                        <section class="@(Page.FocusedSub == sub ? "pv-sub focused" : "pv-sub")" data-sub="@sub" @key="sub">
                            <div class="pv-sub-head">@suite.Name<span class="n">@suite.Tests.Count</span></div>
                            <ol class="list">
                                @foreach (var test in suite.Tests)
                                {
                                    <ProjectTestRow @key="test.Id" Project="Project" Test="test" />
                                }
                            </ol>
                        </section>
                    }
                }
            }
        </div>

        @* Last in the pane and stuck to its bottom: several rows are selected, and this runs them all. *@
        @if (selected.Count > 1)
        {
            var wholes = selected.Select(g => View.Complete[g.Key]).ToList();
            <div class="pv-selection">
                <span class="pv-selection-text">@selected.Count @(noun)s · @CatalogText.Plural(TestGroups.DistinctTests(wholes), "test")</span>
                <button type="button" class="link-btn" @onclick="() => Page.Pick(Project.Id, selected[0].Key)">Clear</button>
                <RunButton Project="Project" Label="@($"Run {selected.Count} {noun}s")" Key="@RunSelectionKey"
                           Disabled="@(by == GroupBy.Suite && !wholes.Any(g => g.ClassNames.Count > 0))" OnRun="@(() => Page.RunGroups(Project, by, wholes, RunSelectionKey))" />
            </div>
        }
    }
</section>
```

In `@code`, delete the `_rows` field. Keep everything else, the `View` parameter from Task 3 included.

- [ ] **Step 2: Rebuild the row**

Replace `Catalog/ProjectTestRow.razor` with:

```razor
@inject ProjectPage Page
@inject ProjectRuns Runs
@inject TestDetail Detail

@{
    var status = Runs.StatusOf(Project.Id, Test.Id);
    var latest = Runs.Latest(Project.Id, Test.Id);
    var selected = Detail.SelectedFor(Project.Id) == Test.Id;
}

@* aria-current, not aria-selected: a plain list item has no selection state to report. *@
<li class="@(selected ? "pv-row selected" : "pv-row")" tabindex="0" data-row="@Test.Id" aria-current="@(selected ? "true" : null)"
    @onclick="() => Detail.Open(Project.Id, Test.Id)">
    <StatusIcon Status="status" />
    <span class="pv-main">
        <span class="pv-name">@Test.Name</span>
        @foreach (var tag in Test.Tags)
        {
            <span class="tag">@tag</span>
        }
        @if (Test.MaxAttempts > 1)
        {
            <span class="tag">retries @(Test.MaxAttempts - 1)</span>
        }
        @if (Test.File is { } file)
        {
            <span class="pv-where" title="@file">@(Test.Line is { } line ? $"{CatalogText.FileName(file)}:{line}" : CatalogText.FileName(file))</span>
        }
    </span>
    <span class="pv-ran">
        @if (status == TestStatus.Stopped)
        {
            <span class="faint">stopped</span>
        }
        else if (latest?.Test is { IsRunning: false } ran)
        {
            <span class="faint">@ran.DurationMs ms</span>
        }
        @if (latest is not null)
        {
            <a href="#/live" class="pv-log-link" @onclick="() => Page.OpenLog(latest.Run.Id, Test.Id)" @onclick:preventDefault="true" @onclick:stopPropagation="true">Log →</a>
        }
    </span>
    <RunButton Project="Project" Compact="true" Label="@($"Run {Test.Name}")" Key="@($"run-test:{Test.Id}")" OnRun="@(() => Page.RunTest(Project, Test, $"run-test:{Test.Id}"))" />
</li>

@code {
    [Parameter, EditorRequired]
    public ProjectView Project { get; set; } = null!;

    [Parameter, EditorRequired]
    public ListedTestView Test { get; set; } = null!;
}
```

The compact `RunButton` stops its own click, so a run from a row does not open the detail.

- [ ] **Step 3: Adjust the pane's rules**

In `app.css`:

- Replace `.pv-suite-head { display: flex; flex-wrap: wrap; gap: 4px 10px; align-items: baseline; margin: 4px 8px 8px; }` with:

```css
/* A group's head stays at the top of the pane while its tests scroll under it. */
.pv-suite-head { position: sticky; top: -8px; z-index: 1; display: flex; flex-wrap: wrap; gap: 4px 10px; align-items: center; margin: 0 0 4px; padding: 10px 8px 6px; background: var(--bg); }
.pv-shown { font-size: 12px; }
```

- Replace `.pv-suite-head .pv-run { margin-left: auto; }` with `.pv-suite-head .run-compact { margin-left: auto; }`
- Replace the selection rules (`.pv-selection { … }`, `.pv-selection-text { … }`, `.pv-selection .btn { … }`) with:

```css
.pv-selection { position: sticky; bottom: 8px; z-index: 2; display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; margin: 12px 8px 0; padding: 8px 10px; background: var(--bg-2); border: 1px solid var(--line-2); border-radius: var(--r-card); box-shadow: var(--shadow); }
.pv-selection-text { font-weight: 500; }
.pv-selection .run-button { margin-left: auto; }
```

- Replace the five rules that revealed the old `▶` (`.pv-row .btn.pv-run { opacity: 0; }` through the `@media (hover: none)` line) with:

```css
/* A row's run button shows where the pointer or the focus is; a touch screen has no hover to reveal it with. */
.pv-row .run-compact { opacity: 0; }
.pv-row:hover .run-compact, .pv-row:focus-within .run-compact { opacity: 1; }
.pv-row:hover .run-compact:disabled, .pv-row:focus-within .run-compact:disabled { opacity: .5; }
@media (hover: none) { .pv-row .run-compact { opacity: 1; } .pv-row .run-compact:disabled { opacity: .5; } }
```

- Replace `.pv-row .dot { margin-right: 0; }` with `.pv-row .mud-icon-root { flex: none; }`

Then confirm the old selectors are gone:

```bash
grep -n "pv-run\b" src/Precept.Dashboard.Client/wwwroot/css/app.css
grep -rn "ActionButton\|class=\"@ProjectRuns.DotClass" src/Precept.Dashboard.Client/Catalog/TestsPane.razor src/Precept.Dashboard.Client/Catalog/ProjectTestRow.razor src/Precept.Dashboard.Client/Catalog/SuiteList.razor
```

Expected: no output from either.

- [ ] **Step 4: Build, run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes.

- [ ] **Step 5: Check it by hand**

Use `tests/Precept.Tests` (about 1,090 tests) for the size checks.

| Check | Expected |
|---|---|
| A row | Status icon, name, tags, `file:line`, duration, "Log →", and on hover or focus a run button with the environment's dot. |
| Click a row | The detail opens. Click its run button: the test runs and the detail does **not** open or change. |
| ↑ ↓ on a focused row, Enter | Focus moves row to row; Enter opens the detail; once open, the detail follows the arrows. |
| Scroll a long suite | The suite's head stays at the top with its run button. |
| Failed chip | Only failed tests (and any running) are listed; each head says "n of m shown"; "Run suite" on a head still runs the whole suite (the run bar's total says so). |
| A filter with no match | The empty state with "Clear the filters", which restores the list and resets both the chips and the name. |
| Tick three suites | A bar sticks to the bottom: "3 suites · n tests", Clear, and "Run 3 suites on ● env". It runs all three, whole. |
| Tick every suite of Precept.Tests | The page stays usable: typing in the filter and scrolling do not stall. Note roughly how long a keystroke takes to show; it goes in the pull request and into plan 3b. |
| A test selected, then a filter that hides it | The detail stays open on that test. |
| Tags view | Sections per suite under each tag; picking a suite on the left scrolls to its section and flashes it. |
| 375px | The groups are a picker above the tests; rows wrap without overflowing. |

- [ ] **Step 6: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "feat: tests filter by their latest status, and several suites run from a bar that names the target"
```

---

### Task 6: The detail panel and the three widths

**Files:**
- Modify: `src/Precept.Dashboard.Client/Catalog/DetailPanel.razor:14-60`
- Modify: `src/Precept.Dashboard.Client/Catalog/LastRunView.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`

**Interfaces:**
- Consumes: `RunButton`, `StatusIcon`, `StatusStyle`; `Detail.SelectedFor`, `Source`, `Tab`, `ShowTab`, `Close`, `Loading`, `Problem`, `Whole`, `ToggleWhole`; `Runs.StatusOf`, `Latest`, `Pending`; `EditorLinks.For`; `Preferences.Editor`, `Editors`.
- Produces: nothing new.

- [ ] **Step 1: Rebuild the panel's head and tabs**

In `Catalog/DetailPanel.razor`, replace the block from `<div class="dp-head">` through the closing `</div>` of `<div class="dp-tabs" …>` (the head and the tab strip, up to but not including `<div class="dp-body">`) with:

```razor
            <div class="dp-head">
                <div class="dp-title-row">
                    <h3 class="dp-title">@(test?.Name ?? testId)</h3>
                    <MudIconButton Icon="@Icons.Material.Filled.Close" Size="Size.Small" aria-label="Close the detail panel" OnClick="Detail.Close" />
                </div>
                <div class="dp-meta">
                    <span class="dp-status @StatusStyle.Of(status).Tone"><StatusIcon Status="status" />@StatusStyle.Of(status).Label</span>
                    @if (test?.ClassName is { Length: > 0 } cls)
                    {
                        <span class="dp-class">@cls</span>
                    }
                </div>
                <div class="dp-actions">
                    @if (test is not null)
                    {
                        <RunButton Project="Project" Label="Run this test" Key="@runKey" OnRun="@(() => Page.RunTest(Project, test, runKey))" />
                    }
                    @if (link is not null)
                    {
                        <MudButton Href="@link" Variant="Variant.Text" Size="Size.Small" EndIcon="@Icons.Material.Filled.OpenInNew">Open in @Preferences.Editors.First(e => e.Id == Preferences.Editor).Label</MudButton>
                    }
                </div>
            </div>
            @* The tabs only choose; the body below draws, so it keeps its own scrolling. *@
            <MudTabs ActivePanelIndex="@((int)Detail.Tab)" ActivePanelIndexChanged="@(i => Detail.ShowTab((DetailTab)i))" Elevation="0" Class="dp-tabs" aria-label="Test detail">
                <MudTabPanel Text="Source" />
                <MudTabPanel Text="Last run" />
            </MudTabs>
```

`DetailTab.Source` is 0 and `DetailTab.Run` is 1, which is the order of the two panels.

In the body below, replace the three hand-written pieces:

- `<div class="dp-loading"><span class="spinner" aria-hidden="true"></span>Loading source…</div>` with
  `<div class="dp-loading"><MudProgressCircular Size="Size.Small" Indeterminate="true" aria-hidden="true" />Loading source…</div>`
- `<div class="notice">Showing the lines around this test; the method's end could not be found.</div>` with
  `<MudAlert Severity="Severity.Info" Dense="true" Class="mb-2">Showing the lines around this test; the method's end could not be found.</MudAlert>`

In `@code`, delete the private static `Chip(TestStatus status)` method.

- [ ] **Step 2: Rebuild the last-run view's facts**

In `Catalog/LastRunView.razor`, replace the lines from `var status = test.IsRunning ? "running" : test.Status;` through the closing `</div>` of `<div class="dp-facts">` with:

```razor
    var status = Runs.StatusOf(ProjectId, TestId);
    <div class="dp-facts">
        <span class="dp-status @StatusStyle.Of(status).Tone"><StatusIcon Status="status" />@StatusStyle.Of(status).Label</span>
        @if (!test.IsRunning)
        {
            <span>@ShortDuration(test.DurationMs)</span>
        }
        @if (test.MaxAttempts > 1)
        {
            <span>attempt @test.Attempt of @test.MaxAttempts</span>
        }
    </div>
```

Replace `<div class="notice">@reason</div>` with `<MudAlert Severity="Severity.Info" Dense="true">@reason</MudAlert>`.

In `@code`, delete the private static `Chip(string status)` method.

- [ ] **Step 3: Adjust the panel's rules and the three widths**

In `app.css`:

- Replace the old tab rules (`.dp-tabs { … }`, `.dp-tab { … }`, `.dp-tab:hover { … }`, `.dp-tab.selected { … }`) with:

```css
.dp-tabs { flex: none; border-bottom: 1px solid var(--line); }
/* The tabs choose and the body below draws: the library's empty panels take no room. */
.dp-tabs .mud-tabs-panels { display: none; }
.dp-status { display: inline-flex; align-items: center; gap: 4px; font-size: 12px; font-weight: 600; }
.dp-status.passed { color: var(--pass); } .dp-status.failed { color: var(--fail); } .dp-status.skipped { color: var(--skip); } .dp-status.running { color: var(--accent); }
.dp-status.idle, .dp-status.stopped { color: var(--muted); }
```

- Delete `.dp-actions .btn { height: 28px; font-size: 12px; }` and `.btn.dp-editor { text-decoration: none; }`.

- Move the detail's sheet rules out of the 900px media query into a new one at 1280px. In the first `@media (max-width: 900px)` block, delete these five lines:

```css
  .pv-body.has-panel { grid-template-columns: minmax(0, 1fr); }
  .dp-wrap { position: fixed; inset: 0; z-index: 45; justify-content: flex-end; }
  .dp-backdrop { display: block; position: absolute; inset: 0; background: #0009; animation: fade-in var(--fast) ease-out; }
  .detail-panel { flex: none; width: min(560px, 100%); height: 100%; border-left: 1px solid var(--line-2); box-shadow: var(--shadow); animation: slide-in var(--fast) ease-out; }
  .dp-handle { display: none; }
```

  and the comment above them. Before that media query, add:

```css
/* Between a phone and a wide screen there is no room for a third column: the detail is a drawer over
   the right edge, with the view dimmed behind it, and the two panes keep their width. */
@media (max-width: 1280px) {
  .pv-body.has-panel { grid-template-columns: var(--side-w, 300px) minmax(0, 1fr); }
  .dp-wrap { position: fixed; inset: 0; z-index: 45; justify-content: flex-end; }
  .dp-backdrop { display: block; position: absolute; inset: 0; background: #0009; animation: fade-in var(--fast) ease-out; }
  .detail-panel { flex: none; width: min(560px, 100%); height: 100%; border-left: 1px solid var(--line-2); box-shadow: var(--shadow); animation: slide-in var(--fast) ease-out; }
  .dp-handle { display: none; }
}
```

  and inside the 900px block add back the two that are the phone's own:

```css
  /* On a phone the drawer is the whole screen. */
  .pv-body.has-panel { grid-template-columns: minmax(0, 1fr); }
  .detail-panel { width: 100%; }
```

- [ ] **Step 4: Build, run the suite**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj --no-build
```

Expected: no warnings; every test passes.

- [ ] **Step 5: Check it by hand**

| Check | Expected |
|---|---|
| 1440px wide, open a test | A third column: title, status with its icon and word, the class, "Run this test on ● env", "Open in *editor*", the Source and Last run tabs, the body. The handle on its left edge resizes it and the width is remembered. |
| Tabs | Source shows the scenario or method with the test's line marked; Last run shows the status, duration, failure, log and artifacts. A failed test opens on Last run. |
| Run this test | The test runs; the Last run tab follows it live. |
| Escape, and the close button | Close the panel. Escape in the filter field clears the field instead. |
| 1100px wide, open a test | The two panes keep their width; the detail slides in over the right edge with the view dimmed; a click on the dim area closes it. |
| 375px wide, open a test | The detail is the whole screen, above the bottom navigation's content, with its close button in reach. |
| At each of the three widths | The output drawer is reachable at the bottom, and opens to its last line. |
| The app bar at 1100px and 375px with the detail open | The sheet covers it. |
| Light and dark | The status word, the tabs and the code read well in both. |
| Keyboard | Tab reaches close, Run, the editor link, both tabs and the body's links. Arrow keys move between the two tabs. |

- [ ] **Step 6: Commit**

```bash
git add -A src/Precept.Dashboard.Client
git commit -m "feat: a test's detail is a column, a drawer or a full screen as the window allows"
```

---

## Done when

- `dotnet build Precept.slnx` has no warnings and `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj` passes.
- The by-hand tables of Tasks 3 to 6 hold, checked against a project with a finished run, a failing test, and a run in progress.
- No component of the project page builds a run label, names an environment, or filters tests for itself.
- The time a keystroke in the filter takes with every suite of `tests/Precept.Tests` selected is written down for plan 3b.
