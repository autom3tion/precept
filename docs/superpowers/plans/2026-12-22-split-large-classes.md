# Split the Large Classes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `PreceptTestFramework`, `ProjectsHub` and `AzureDevOpsReporter` each keep one job, and nothing a suite or a page can see changes.

**Architecture:** Code moves into internal classes that own their own state. Tests that record a run's order of events are written first, against today's code, and have to pass unchanged after every move.

**Tech Stack:** C#, Microsoft.Testing.Platform, Precept's own test suite.

**Spec:** `docs/superpowers/specs/2026-12-22-road-to-1.0-design.md`, part 3

## What stays and what moves

| Class | Today | Moves out | Stays |
| --- | --- | --- | --- |
| `PreceptTestFramework` | 944 lines | platform nodes; the run's observers; the lines about the run itself | the platform's contract, choosing tests, running a request, setup verdicts |
| `ProjectsHub` | 783 lines | folder previews; the throttled "folders" message | page commands, listings, launches |
| `AzureDevOpsReporter` | 841 lines | the HTTP calls; the test plan lookup | the reporter's contract, batching, reading ids, shaping results |

- The spec names two jobs to move out of `PreceptTestFramework`. The third, writing the lines about the run, is an addition: the observers need it, and without a class for it they would call back into the framework.
- Listings and launches stay together in `ProjectsHub`. Both are guarded by the lock that page broadcasts are taken under, and "no listing while a launch builds" is a check across the two. The parts that move have locks and state of their own.
- Reading Test Case ids stays in `AzureDevOpsReporter`, because `TestCaseIds`, `TestCaseIdsInTitle` and `Outcome` are public there.

## Global Constraints

- No public API changes. Package validation against 0.16.0 passes with no suppression. Every new class is `internal sealed`.
- The order of events in a run does not change, with one exception, Task 4.
- Comments move with the code they explain. None is dropped or shortened.
- Primary constructors only where the type is internal and the constructor only assigns.
- Work happens on `feat/release_10`, with `chore:` commits, except Task 4 (`fix:`).

## Review Focus

- The platform accepts nodes and output only from the registered extension: every `PublishAsync` and `DisplayAsync` still passes the `PreceptTestFramework` instance as the producer, never one of the new classes.
- With no output device, `ReportAsync` falls back to the console, but the banner and the "Reporting to …" line print nothing. The two must not become one method.
- A run whose record, pipe, feed or reporters fail to start or close still finishes and reports its tests.
- `--list-tests` starts no reporter, record or pipe, and calls neither run hook.
- A page that closes while its preview is being dispatched starts no search.

## What a trial of this showed

The tests of Task 1 were tried on a copy of the branch at `c406bff`; the moves themselves were not.

- A test can drive the framework directly. `TestSessionContext`, `CreateTestSessionContext` and `CloseTestSessionContext` have no public constructor, so the test creates them by reflection.
- A startup class declared in `tests/Precept.Tests` is taken for that suite's own startup and stops it from starting. `RecordingStartup` in the fixtures project is the one to use.
- Reporters run on a queue of their own. Their events can land anywhere between the platform's, so each is compared as a sequence of its own.
- Two run requests in one session leave the first run's reporters started and never finished. This is a bug in today's code, and Task 4 fixes it.

---

### Task 1: Pin what a run does

**Files:**
- Create: `tests/Precept.Tests/FrameworkRunTests.cs`
- Modify: `tests/Precept.Tests.Fixtures/Fixtures.cs` (`RecordingStartup`)
- Modify: `src/Precept.TestPlatform/PreceptTestFramework.cs` (internal constructor, `StartRecordAsync`)

**Interfaces:**
- Produces: `RecordingStartup.Write` (`Action<string>`, init, default `Journal.Add`), which both hooks write through.
- Produces: the internal constructor's last parameter, `string? recordDirectory = null`; null means `AppContext.BaseDirectory`. Without it a test's record would land beside the suite, where an open dashboard would show it.

- [ ] **Step 1: Add the two seams above**

- [ ] **Step 2: Write the tests**

They run `BasicFixture` through `CreateTestSessionAsync`, `ExecuteRequestAsync` and `CloseTestSessionAsync`, with the command-line filter `class:*BasicFixture and (name:Passes or name:Fails)`, `MaxParallelism = 1`, `IsContinuousIntegration = false`, and `Dashboard = Never` unless stated. A fake message bus, output device, completion notifier and reporter write to one log. Each entry for the bus and the output device includes the producer.

| Test | Asserts |
| --- | --- |
| A run's events come in order | bus: Passes in progress, Passes passed, Fails in progress, Fails failed. Reporter: starting (2), Passes, Fails, finished (1 passed, 1 failed). `before-run` is before the first bus entry; `complete` is after the last; `after-run` is before the reporter's `finished` |
| Everything is published by the framework | every producer is the `PreceptTestFramework` instance |
| A failed setup is published for every test | the error line names the hook's exception; bus: Passes failed, Fails failed, with no in-progress node; `Journal` gains no `passes`; the reporter gets both tests and `finished`; `after-run` still runs |
| Listing tests starts nothing | a `DiscoverTestExecutionRequest` publishes two discovered nodes; no hook, no reporter event, no record folder |
| The record names the pipe the run opened | with `Dashboard = Always` and a temporary `recordDirectory`: one `PreceptRuns/<id>` folder; its header has a pipe name that starts with `precept-`, state finished, 1 passed, 1 failed; two results |
| No output device, no banner | with a null device the run completes and the bus sequence is the same |

- [ ] **Step 3: Run them against today's code**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*FrameworkRunTests*"`
Expected: all pass. These describe what is there, so they are not seen failing first. Prove that they can fail instead: swap the record and pipe lines in `RunAsync`, publish with another producer, and return early from the failed-setup loop. Each has to break the test that covers it. Undo each one.

- [ ] **Step 4: Commit** as `chore: pin the order of events in a run`

### Task 2: Platform nodes

**Files:**
- Create: `src/Precept.TestPlatform/Execution/PreceptTestNodeFactory.cs`
- Modify: `src/Precept.TestPlatform/PreceptTestFramework.cs`, `tests/Precept.Tests/ReportingTests.cs`

**Interfaces:**
- Produces: `PreceptTestNodeFactory(PreceptTrxReportCapability? trxReport)` with `TestNode Discovered(PreceptTestCase test)`, `TestNode InProgress(PreceptTestCase test)`, `TestNode Finished(PreceptTestCase test, PreceptTestResult result)`, and static `AddTrxResultProperties` and `AddArtifacts` with today's signatures.

- [ ] **Step 1:** Point the three calls in `ReportingTests` at the new class. Build. Expected: fails, no such type.
- [ ] **Step 2:** Move `CreateNode`, `AddTrxResultProperties`, `AddArtifacts`, `BuildFailureExplanation`, `WritesTrx` and the node half of `PublishResultAsync`. Whether TRX is enabled is read for each node, as today, not once in the constructor. Properties are added in the same order.
- [ ] **Step 3:** Run the full suite. Expected: all pass, `FrameworkRunTests` untouched.
- [ ] **Step 4:** Commit as `chore: move platform nodes out of the framework class`

### Task 3: The run's output and its observers

**Files:**
- Create: `src/Precept.TestPlatform/Reporting/PreceptRunOutput.cs`, `src/Precept.TestPlatform/Reporting/PreceptRunObservers.cs`
- Modify: `src/Precept.TestPlatform/PreceptTestFramework.cs`, `tests/Precept.Tests/ReportPipelineTests.cs`, `.claude/CLAUDE.md`

**Interfaces:**
- Produces: `PreceptRunOutput(IOutputDeviceDataProducer producer, IOutputDevice? device, PreceptSettings settings, RunVariables? variables)`
  - `Task ReportAsync(string message, PreceptReportSeverity severity, CancellationToken cancellationToken)`: falls back to the console with no device
  - `Task InformAsync(string message, CancellationToken cancellationToken)`: prints nothing with no device
  - `Task ReportConfigurationAsync(IReadOnlyList<PreceptTestClass> classes, int excluded, CancellationToken cancellationToken)`
- Produces: `PreceptRunObservers(PreceptSettings settings, IServiceProvider services, string assemblyName, string recordDirectory, PreceptRunOutput output)`
  - `Task StartRunAsync(int testCount)`: one run id, then the pipe, the record, the feed, in that order
  - `ITestAttemptObserver? AttemptObserver`: the feed, for the executor
  - `Task StartReportingAsync(int testCount, CancellationToken cancellationToken)`
  - `void TestStarting(PreceptTestCase test)`, `void TestFinished(PreceptTestCase test, PreceptTestResult result)`
  - `Task CompleteRunAsync()`: the feed, then the record
  - `Task CompleteReportingAsync(CancellationToken cancellationToken)`
  - `static PreceptTestReport BuildReport(PreceptTestCase test, PreceptTestResult result)`

- [ ] **Step 1:** Point `ReportPipelineTests` at `PreceptRunObservers.BuildReport`. Build. Expected: fails, no such type.
- [ ] **Step 2:** Move the code. `RunAsync` keeps the sequence visible: `StartRunAsync`, the project's before hook, `StartReportingAsync`, the tests, and `CompleteRunAsync` in the `finally`. `CloseTestSessionAsync` keeps its order: after hook, reporters, container.
- [ ] **Step 3:** Run the full suite. Expected: all pass, `FrameworkRunTests` untouched.
- [ ] **Step 4:** In `CLAUDE.md`, the notes that say where the pipeline, the record and the feed are started name the new classes.
- [ ] **Step 5:** Commit as `chore: move the run's observers and output out of the framework class`

### Task 4: Finish the previous run's reporters

The one change in behaviour. The framework's own comments say that the platform may send several run requests in one session. Each starts its own reporters, but only the last run's are finished, so an earlier run would send no summary and leave its ReportPortal launch or Azure DevOps run open. A session with one run request behaves as before.

**Files:**
- Modify: `src/Precept.TestPlatform/Reporting/PreceptRunObservers.cs`
- Test: `tests/Precept.Tests/FrameworkRunTests.cs`

- [ ] **Step 1:** Write the test "Two runs in one session each finish their reporters": two run requests, then close. The reporter gets starting, Passes, Fails, finished, twice, with one run id in each half and a different id between them.
- [ ] **Step 2:** Run it. Expected: fails, the first run has no `finished`.
- [ ] **Step 3:** `StartReportingAsync` calls `CompleteReportingAsync` before it creates the next dispatcher.
- [ ] **Step 4:** Run the full suite. Expected: all pass.
- [ ] **Step 5:** Commit as `fix: finish each run's reporters when a session runs tests more than once`

### Task 5: ProjectsHub

**Files:**
- Create: `src/Precept.Dashboard/Projects/FolderPreviews.cs`, `src/Precept.Dashboard/Projects/FoldersBroadcast.cs`
- Modify: `src/Precept.Dashboard/Projects/ProjectsHub.cs`
- Test: `tests/Precept.Tests/DashboardUxServerTests.cs`

**Interfaces:**
- Produces: `FolderPreviews` with `Task RunAsync(UiPage page, string previewId, string? path, CancellationToken ct)` and `void PageClosed(Guid page)`.
- Produces: `FoldersBroadcast(ProjectCatalog catalog, Action<byte[]> broadcast, CancellationToken stopping)` with `void Changed()` (throttled) and `void SendNow(string? note)`.
- `ProjectsHub` keeps its constructor and every public member. `PageClosed` and `FoldersChanged` pass the call on.

- [ ] **Step 1:** Write the test "A preview asked for by a page that has already closed searches nothing": `PageClosed(id)`, then `previewFolder` from that page over a folder with one project. No message is sent. Today this case has no test. It passes on today's code; prove it can fail by removing the first check of `_closedPages` and the second, together, then undo that.
- [ ] **Step 2:** Move the previews, their closed-page table and its pruning to `FolderPreviews`; the throttle, its lock and its timer to `FoldersBroadcast`. Reading `FolderViews` and sending stay under the one lock in both paths. Neither class takes the page gate itself: `broadcast` does, so the order of the two locks stays as it is.
- [ ] **Step 3:** Run the full suite. Expected: all pass, the existing dashboard tests untouched.
- [ ] **Step 4:** Commit as `chore: move folder previews and progress out of the projects hub`

### Task 6: AzureDevOpsReporter

**Files:**
- Create: `src/Precept.Reporting.AzureDevOps/AzureDevOpsClient.cs`, `src/Precept.Reporting.AzureDevOps/TestPlanLookup.cs`
- Modify: `src/Precept.Reporting.AzureDevOps/AzureDevOpsReporter.cs`

**Interfaces:**
- Produces: `AzureDevOpsClient(HttpClient client, PreceptAzureDevOpsSettings settings)`: signing in, project and organization addresses, `PostAsync<T>`, get, patch, `EnsureSuccessAsync`, `Shorten`, the JSON options. It never disposes the `HttpClient`; the reporter still does that, and only for one it created.
- Produces: `TestPlanLookup(AzureDevOpsClient client, int plan, int? suite)`
  - `Task<IReadOnlyDictionary<int, int[]>> PointsAsync(CancellationToken cancellationToken)`: read once; a failed read is not remembered
  - `Task ReadRevisionsAsync(IEnumerable<int> testCaseIds, CancellationToken cancellationToken)`
  - `int RevisionOf(int testCaseId)`: 1 when it is not known
  - `bool RevisionsUnreadable`
- The lookup is created once per reporter, the first time it is needed. The response records move with the class that reads them.

- [ ] **Step 1:** Move the code. The existing tests, which go through a fake HTTP handler and compare calls, bodies and paging, are the check; none is edited.
- [ ] **Step 2:** Run the full suite. Expected: all pass.
- [ ] **Step 3:** Commit as `chore: move the HTTP calls and the test plan lookup out of the Azure DevOps reporter`

### Task 7: Check the whole

- [ ] **Step 1:** Build `Precept.slnx` with `--no-incremental -nodeReuse:false`. Expected: 0 warnings.
- [ ] **Step 2:** At the same time: the full suite, `eng/verify-packages.sh` (which packs, and so compares the API with 0.16.0), `eng/schema.sh --check`, `eng/set-version.sh --check`, `eng/release-notes.sh --check`, `eng/test-versioning.sh` and the docs build. Expected: all pass.
- [ ] **Step 3:** Compare the comments. Collect the comment lines of the three files at `c406bff` and look for each in the files it could have moved to. Expected: every one is found, or its absence is explained in the ledger.
- [ ] **Step 4:** Start the dashboard from source, run the sample's `Calculator` feature from it, and see the run appear live and stay in the history after it ends.
- [ ] **Step 5:** A fresh reviewer reads the whole part.
