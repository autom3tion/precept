# Run History Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The dashboard keeps its own copy of every run's results for 90 days, the Live runs tab becomes Runs with history below the running runs, and project cards and a test's Last run tab survive a restart.

**Architecture:** A `RunStore` (one SQLite file beside the address file) is fed from one place only: the `RunWatcher`'s settle step, which already reads a run's record when the run is over. The store is never written from live messages, so what it holds is exactly what the record holds. The page keeps its one way of reading a run: a past run is sent to the page that asks for it as the same `session` and `message` payloads a live run produces, so the detail view does not change. History lists, the latest result per test and the retention setting are new page messages answered by a small `HistoryHub`.

**Tech Stack:** .NET 10, Microsoft.Data.Sqlite (already pinned in `Directory.Packages.props`), ASP.NET Core (existing), Blazor WebAssembly page (existing).

**Spec:** `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md` (sections 6.3, 6.4, 7, 8, 11)

**This is plan 4 of 4 for that spec.** Plans 1 to 3 (the record, the pipe, the switch) are done.

**Carried over from plan 3's review:** a test that finishes while a dashboard is mid-handshake reaches the page as a row with no log. Task 2 closes it, because the step that writes a run to the store is also the first moment the run's whole record is known to be on disk.

**What stays in memory:** `SessionStore` still holds up to 20 runs of the current sitting, as the live view's working copy. It is no longer what the page lists as the past; the store is.

## Global Constraints

- The store is `dashboard.db` beside the dashboard's address file (`~/.precept/dashboard.db` by default; `PRECEPT_DASHBOARD_FILE` moves it with the rest). On Unix it is created readable and writable by its owner only.
- The store is written only from run records, in `RunWatcher`. No live message is ever written to it.
- An artifact of a stored run is served only if the record reported it and it lies under the artifact directory the record's header names (`RecordSessions.Finished` already filters this), and only while the file exists.
- Retention is 90 days by default, pruned at start and once a day, and adjustable from the page's settings to 30, 90, 180 or 365 days.
- The dashboard must start and follow live runs when the store cannot be opened. It says why, on its console and on the page. A file that is not a database is kept as `dashboard.db.bak`. A file written by a newer dashboard is left alone and not used.
- A record whose `format` is newer than `RunRecord.FormatVersion` is listed in history as "Written by a newer Precept" with no results.
- A dashboard with no store behaves as it does today: the latest 20 runs are shown from their records at start.
- `PageTab.Live` and the `#/live` and `#/live/grid` fragments keep their names, so saved links keep working. Only the visible name changes, to **Runs**.
- The page renders everything as text. `DashboardClientSecurityTests` fails on `MarkupString`, `innerHTML` and the like.
- `Microsoft.Data.Sqlite` is referenced through central package management; no version goes in a `.csproj`.
- The framework's own tests use `Check` from `tests/Precept.Tests/Assert.cs`.
- Comments explain why. `TreatWarningsAsErrors` is on, and a partly documented method fails the build (CS1573).
- Run a subset with `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.Name"`.
- Do not bump `VersionPrefix`. Commit messages follow Conventional Commits.

## Review Focus

1. **The store cannot be opened, is not a database, or was written by a newer dashboard.** Expected: the dashboard starts, live runs work, the page says history is unavailable and why. Pinned in Task 1 (`ADamagedFileIsKeptAside`, `ANewerStoreIsLeftAlone`) and Task 3 (`WithoutAStoreThePageIsToldWhy`).
2. **The same run is imported twice** (a restart, a rescan, a run settled as crashed that later says finished). Expected: one row, with the later, fuller content. Pinned in Task 1 (`SavingAgainReplaces`) and Task 2 (`ARecordAlreadyStoredIsNotReadAgain`).
3. **The dashboard was closed while a run went on.** Expected: at its next start a run still going is followed, and one that ended meanwhile is in history with every result. Pinned in Task 2 (`RunsThatEndedWhileClosedAreImported`).
4. **A page asks for a run that has been pruned.** Expected: the page is told the run is gone and says so; nothing crashes. Pinned in Task 3 (`APrunedRunIsAnswered`) and Task 4 (`AGoneRunIsSaidToBeGone`).
5. **A past run's artifact was deleted, or was never under the run's artifact folder.** Expected: not served; the tile says the file is no longer on disk and still offers the path. Pinned in Task 3 (`AStoredRunsArtifactIsServedOnlyWhileItExists`).

---

## File Structure

| File | Responsibility |
|---|---|
| `src/Precept.Dashboard/History/RunStore.cs` (new) | The SQLite file: schema, save, queries, retention. Knows nothing of pages or records. |
| `src/Precept.Dashboard/History/StoredRuns.cs` (new) | `StoredRun` and `StoredResult`, and how a record becomes them. |
| `src/Precept.Dashboard/History/HistoryHub.cs` (new) | Answers the page's history commands from the store. |
| `src/Precept.Dashboard/RunWatcher.cs` | Imports a run that is over; heals a run followed live from its record. |
| `src/Precept.Dashboard/DashboardServer.cs`, `UiHub.cs`, `UiMessages.cs`, `ArtifactEndpoint.cs` | Open the store, route commands, serve stored artifacts, prune daily. |
| `src/Precept.Dashboard/Projects/ProjectCatalog.cs`, `CatalogFile.cs` | A card's last run comes from the store. |
| `src/Precept.Dashboard.Shared/History/HistoryViews.cs` (new), `UiMessage.cs`, `UiCommand.cs` | The new page messages and command fields. |
| `src/Precept.Dashboard.Client/State/RunHistory.cs` (new) | The page's history: the list, the filter, what it has asked for, the latest results per project, the settings. |
| `src/Precept.Dashboard.Client/State/RunsState.cs`, `Catalog/ProjectRuns.cs`, `PageController.cs`, `Program.cs` | Stored runs join the page's runs; a test's latest run may be a stored one. |
| `src/Precept.Dashboard.Client/Components/LiveRuns.razor`, `HistoryRow.razor` (new), `TopBar.razor`, `SettingsMenu.razor`, `Catalog/LastRunView.razor`, `Attachments/ArtifactTile.razor`, `ArtifactFiles.cs`, `wwwroot/app.css` | What the reader sees. |
| `docs/site/dashboard.md`, `.claude/CLAUDE.md`, `docs/packages/Precept.Dashboard.md`, `src/Precept.Dashboard/Precept.Dashboard.csproj` (description), the two specs | Say what is now true. |

---

### Task 1: The run store

**Files:**
- Create: `src/Precept.Dashboard/History/StoredRuns.cs`, `src/Precept.Dashboard/History/RunStore.cs`
- Modify: `src/Precept.Dashboard/Precept.Dashboard.csproj`, `Directory.Packages.props` (label only)
- Test: `tests/Precept.Tests/RunStoreTests.cs` (new)

**Interfaces:**
- Consumes: `RunRecordHeader`, `RunRecordState`, `TestFinishedMessage`, `DashboardProtocol.Serialize`, `ArtifactEndpoint.PathComparer`, `LastRun` (existing).
- Produces:
  - `internal sealed record StoredRun(string RunId, string ProjectPath, string Assembly, string Environment, string PreceptVersion, int TestCount, int MaxParallelism, DateTimeOffset StartTime, DateTimeOffset EndTime, bool Finished, string? Detail, int Passed, int Failed, int Skipped, int Inconclusive)`
  - `internal sealed record StoredResult(string TestId, string Outcome, DateTimeOffset EndTime, long DurationMs, int Attempts, int MaxAttempts, byte[] Json, IReadOnlyList<string> Artifacts)`
  - `internal sealed record StoredLatest(string TestId, string RunId, DateTimeOffset RunStartTime, string Outcome, DateTimeOffset EndTime, long DurationMs, int Attempts, int MaxAttempts)`
  - `StoredRuns.From(RunRecordHeader header, bool finished, string? detail, IReadOnlyList<TestFinishedMessage> results)` returning `(StoredRun Run, IReadOnlyList<StoredResult> Results)`
  - `StoredRuns.NewerPrecept` (`const string`)
  - `RunStore.FileName` (`"dashboard.db"`), `RunStore.PathBeside(string addressFile)`, `RunStore.DefaultRetentionDays` (90), `RunStore.AllowedRetentionDays` (`[30, 90, 180, 365]`)
  - `RunStore.TryOpen(string path, out string? problem)` returning `RunStore?`
  - `Save(StoredRun run, IReadOnlyList<StoredResult> results)`, `Contains(string runId)`, `Find(string runId)`, `List(string? projectPath, DateTimeOffset? before, int limit)`, `Results(string runId)` (`IReadOnlyList<byte[]>`), `Reported(string runId, string path)`, `LatestOf(string projectPath)` (`LastRun?`), `LatestResults(string projectPath)` (`IReadOnlyList<StoredLatest>`), `RetentionDays { get; set; }`, `Prune(DateTimeOffset now)` (`int`), `Dispose()`

- [ ] **Step 1: Reference the package**

In `Directory.Packages.props`, the `Microsoft.Data.Sqlite` line sits in an item group labelled `Tests`, under a comment about the data module's tests. Move the line into the item group labelled `Modules` and add above it:

```xml
    <!-- The dashboard's run store, and the provider Precept.Data's own tests run against. -->
```

In `src/Precept.Dashboard/Precept.Dashboard.csproj`, add to the item group that holds the `Microsoft.Playwright` reference:

```xml
    <!-- The run store: one file under ~/.precept, so history needs no service and no setup. -->
    <PackageReference Include="Microsoft.Data.Sqlite" />
```

Run: `dotnet build src/Precept.Dashboard/Precept.Dashboard.csproj`
Expected: Build succeeded, 0 warnings. A NuGet audit warning about SQLitePCLRaw means the transitive pin lower in `Directory.Packages.props` does not reach this project; make it reach it the way it reaches the test project, and say so in the ledger.

- [ ] **Step 2: Write the failing tests**

Create `tests/Precept.Tests/RunStoreTests.cs`:

```csharp
using Precept.Dashboard;
using Precept.Dashboard.History;

namespace Precept.Tests;

[TestSuite("Dashboard run store")]
[TestCategory("unit")]
public class RunStoreTests
{
    private static readonly DateTimeOffset Day = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    private static string TempDb() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-store").FullName, RunStore.FileName);

    private static RunStore Open(string? path = null) =>
        RunStore.TryOpen(path ?? TempDb(), out var problem) ?? throw new PreceptAssertionException($"the store did not open: {problem}");

    private static StoredRun Run(string id, string project = "/src/Acme.Tests/Acme.Tests.csproj", int minutes = 0, bool finished = true) => new(
        id, project, "Acme.Tests", "local", "1.2.3", TestCount: 2, MaxParallelism: 4,
        Day.AddMinutes(minutes), Day.AddMinutes(minutes + 1), finished, finished ? null : "The run ended without finishing.",
        Passed: 1, Failed: 1, Skipped: 0, Inconclusive: 0);

    private static StoredResult Result(string testId, string outcome = "Passed", int minutes = 0, params string[] artifacts) => new(
        testId, outcome, Day.AddMinutes(minutes), DurationMs: 5, Attempts: 1, MaxAttempts: 1,
        System.Text.Encoding.UTF8.GetBytes($$"""{"type":"testFinished","testId":"{{testId}}"}"""), artifacts);

    [Test("A saved run is found again, with its results in the order they were written")]
    public void SavedRunsAreFound()
    {
        using var store = Open();

        store.Save(Run("r1"), [Result("a"), Result("b", "Failed")]);

        Check.True(store.Contains("r1"), "the run is known");
        Check.Equal(Run("r1"), store.Find("r1")!, "every field came back as it went in");
        Check.Equal(2, store.Results("r1").Count, "with both results");
        Check.Contains("\"a\"", System.Text.Encoding.UTF8.GetString(store.Results("r1")[0]), "first written, first read");
        Check.True(store.Find("nope") is null && !store.Contains("nope"), "and a run never saved is not");
    }

    [Test("Saving a run again replaces it rather than adding to it")]
    public void SavingAgainReplaces()
    {
        using var store = Open();
        store.Save(Run("r1", finished: false), [Result("a")]);

        store.Save(Run("r1"), [Result("a"), Result("b")]);

        Check.Equal(1, store.List(null, null, 10).Count, "one run, however often it is imported");
        Check.True(store.Find("r1")!.Finished, "the later import is what is kept");
        Check.Equal(2, store.Results("r1").Count, "with the later results, not both sets");
    }

    [Test("The store survives being closed and opened")]
    public void SurvivesARestart()
    {
        var path = TempDb();
        using (var first = Open(path))
        {
            first.Save(Run("r1"), [Result("a")]);
            first.RetentionDays = 30;
        }

        using var again = Open(path);

        Check.True(again.Contains("r1"), "the run outlived the dashboard that saved it");
        Check.Equal(30, again.RetentionDays, "and so did the setting");
    }

    [Test("Runs are listed newest first, by project, a page at a time")]
    public void ListsByProjectInPages()
    {
        using var store = Open();
        store.Save(Run("old", minutes: 0), []);
        store.Save(Run("mid", "/src/Other/Other.csproj", minutes: 10), []);
        store.Save(Run("new", minutes: 20), []);

        Check.Equal("new,mid,old", string.Join(",", store.List(null, null, 10).Select(r => r.RunId)), "newest first");
        Check.Equal("new,old", string.Join(",", store.List("/src/Acme.Tests/Acme.Tests.csproj", null, 10).Select(r => r.RunId)), "one project's runs");
        Check.Equal("new", string.Join(",", store.List(null, null, 1).Select(r => r.RunId)), "no more than asked for");
        Check.Equal("mid,old", string.Join(",", store.List(null, Day.AddMinutes(20), 10).Select(r => r.RunId)), "and the page before a given start");
    }

    [Test("A project's latest run is its newest finished one")]
    public void LatestRunOfAProject()
    {
        using var store = Open();
        store.Save(Run("r1", minutes: 0), []);
        store.Save(Run("r2", minutes: 10), []);
        store.Save(Run("crashed", minutes: 20, finished: false), []);

        var latest = store.LatestOf("/src/Acme.Tests/Acme.Tests.csproj")!;

        Check.Equal(Day.AddMinutes(11), latest.At, "the newest run that reached its end");
        Check.Equal(1, latest.Passed, "with its counts");
        Check.Equal("local", latest.Environment!, "and where it ran");
        Check.True(store.LatestOf("/src/Never/Never.csproj") is null, "a project never run has none");
    }

    [Test("Each test's latest result is from the newest run that ran it")]
    public void LatestResultPerTest()
    {
        using var store = Open();
        store.Save(Run("r1", minutes: 0), [Result("a", "Failed"), Result("b", "Passed")]);
        store.Save(Run("r2", minutes: 10), [Result("a", "Passed", minutes: 10)]);
        store.Save(Run("other", "/src/Other/Other.csproj", minutes: 20), [Result("a", "Skipped")]);

        var latest = store.LatestResults("/src/Acme.Tests/Acme.Tests.csproj").ToDictionary(r => r.TestId);

        Check.Equal("r2", latest["a"].RunId, "a run of one test moves that test on");
        Check.Equal("Passed", latest["a"].Outcome, "to its newer verdict");
        Check.Equal(Day.AddMinutes(10), latest["a"].RunStartTime, "and says when that run started");
        Check.Equal("r1", latest["b"].RunId, "and leaves the others where they were");
        Check.Equal(2, latest.Count, "another project's run of the same test id is not this project's");
    }

    [Test("An artifact is reported only by the run that reported it")]
    public void ArtifactsBelongToTheirRun()
    {
        using var store = Open();
        store.Save(Run("r1"), [Result("a", artifacts: "/out/PreceptArtifacts/a/failure.png")]);
        store.Save(Run("r2", minutes: 5), [Result("a")]);

        Check.True(store.Reported("r1", "/out/PreceptArtifacts/a/failure.png"), "the run that wrote it");
        Check.False(store.Reported("r2", "/out/PreceptArtifacts/a/failure.png"), "not another run");
        Check.False(store.Reported("r1", "/out/PreceptArtifacts/a/../a/failure.png"), "and only as it was written");
    }

    [Test("Pruning drops runs older than the retention, with everything they held")]
    public void PrunesOldRuns()
    {
        using var store = Open();
        store.Save(Run("old", minutes: 0), [Result("a", artifacts: "/out/a.png")]);
        store.Save(Run("new", minutes: 60 * 24 * 100), [Result("a")]);
        store.RetentionDays = 90;

        var dropped = store.Prune(Day.AddDays(101));

        Check.Equal(1, dropped, "one run was past ninety days");
        Check.False(store.Contains("old"), "it is gone");
        Check.Equal(0, store.Results("old").Count, "with its results");
        Check.False(store.Reported("old", "/out/a.png"), "and its artifacts");
        Check.True(store.Contains("new"), "the newer one stays");
    }

    [Test("Only the offered retentions are taken")]
    public void RetentionIsOneOfTheOffered()
    {
        using var store = Open();

        Check.Equal(RunStore.DefaultRetentionDays, store.RetentionDays, "ninety days unless told otherwise");
        store.RetentionDays = 7;
        Check.Equal(RunStore.DefaultRetentionDays, store.RetentionDays, "a value the page never offers is not stored");
        store.RetentionDays = 365;
        Check.Equal(365, store.RetentionDays, "one it does offer is");
    }

    [Test("A file that is not a database is kept aside and a new store started")]
    public void ADamagedFileIsKeptAside()
    {
        var path = TempDb();
        File.WriteAllText(path, "this is not a database, it is a sentence that is long enough to be read as a header");

        using var store = RunStore.TryOpen(path, out var problem);

        Check.True(store is not null, "the dashboard still has a store");
        Check.Contains(".bak", problem ?? "", "and says what it did with the old file");
        Check.True(File.Exists(path + ".bak"), "which is kept, not deleted");
        store!.Save(Run("r1"), []);
        Check.True(store.Contains("r1"), "the new store works");
    }

    [Test("A store written by a newer dashboard is left alone and not used")]
    public void ANewerStoreIsLeftAlone()
    {
        var path = TempDb();
        using (var first = Open(path))
        {
            first.Save(Run("r1"), []);
            first.SetSchemaVersionForTest(RunStore.SchemaVersion + 1);
        }

        var store = RunStore.TryOpen(path, out var problem);

        Check.True(store is null, "an older dashboard does not guess at a newer layout");
        Check.Contains("newer", problem ?? "", "and says why history is unavailable");
        Check.False(File.Exists(path + ".bak"), "the file is where it was");
    }

    [Test("The store is readable by its owner only")]
    public void OwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var path = TempDb();
        using var store = Open(path);

        Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path), "it holds logs and paths, like the other files beside it");
    }

    [Test("A record becomes a run and its results, and a crashed run counts what it got to")]
    public void FromARecord()
    {
        var header = new RunRecordHeader
        {
            RunId = "r1", ProjectPath = "/src/Acme.Tests/Acme.Tests.csproj", Assembly = "Acme.Tests", Environment = "local",
            PreceptVersion = "1.2.3", TestCount = 3, MaxParallelism = 4, StartTime = Day,
        };
        TestFinishedMessage[] results =
        [
            new() { TestId = "a", Outcome = PreceptOutcome.Passed, EndTime = Day.AddSeconds(1), DurationMs = 5, Attempts = 1, MaxAttempts = 1 },
            new() { TestId = "b", Outcome = PreceptOutcome.Failed, EndTime = Day.AddSeconds(2), Artifacts = [new DashboardArtifact { Path = "/out/b.png" }] },
        ];

        var (run, stored) = StoredRuns.From(header, finished: false, "The run ended without finishing.", results);

        Check.False(run.Finished, "it never said it finished");
        Check.Equal(1, run.Passed, "so its counts are what its results say");
        Check.Equal(1, run.Failed, "one of each");
        Check.Equal(Day.AddSeconds(2), run.EndTime, "and its end is its last result's");
        Check.Equal("Failed", stored[1].Outcome, "an outcome is stored as its name");
        Check.Equal("/out/b.png", stored[1].Artifacts.Single(), "with the paths it reported");
        Check.Contains("\"testFinished\"", System.Text.Encoding.UTF8.GetString(stored[0].Json), "and the message a page reads, as the protocol writes it");
    }
}
```

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, the namespace `Precept.Dashboard.History` does not exist.

- [ ] **Step 4: Write `StoredRuns.cs`**

Create `src/Precept.Dashboard/History/StoredRuns.cs`:

```csharp
namespace Precept.Dashboard.History;

/// <summary>One run as the store keeps it: what its record's header said, and how it ended.</summary>
/// <param name="RunId">The run's own id.</param>
/// <param name="ProjectPath">The project file it was built from, in the catalog's form, or empty when the run could not tell.</param>
/// <param name="Assembly">The test assembly.</param>
/// <param name="Environment">The environment it ran against.</param>
/// <param name="PreceptVersion">The Precept that ran it.</param>
/// <param name="TestCount">How many tests it selected.</param>
/// <param name="MaxParallelism">Its width.</param>
/// <param name="StartTime">When it started.</param>
/// <param name="EndTime">When it ended, or when its last result was written if it never said.</param>
/// <param name="Finished">False for a run whose process went away before it finished.</param>
/// <param name="Detail">What the page says about a run that did not simply finish.</param>
/// <param name="Passed">Tests that passed.</param>
/// <param name="Failed">Tests that failed.</param>
/// <param name="Skipped">Tests that were skipped.</param>
/// <param name="Inconclusive">Tests that were inconclusive.</param>
internal sealed record StoredRun(
    string RunId,
    string ProjectPath,
    string Assembly,
    string Environment,
    string PreceptVersion,
    int TestCount,
    int MaxParallelism,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    bool Finished,
    string? Detail,
    int Passed,
    int Failed,
    int Skipped,
    int Inconclusive);

/// <summary>
/// One finished test of a stored run. <see cref="Json"/> is the <c>testFinished</c> message a page
/// reads, kept as bytes so a past run is shown by the same code that shows a live one.
/// </summary>
internal sealed record StoredResult(
    string TestId,
    string Outcome,
    DateTimeOffset EndTime,
    long DurationMs,
    int Attempts,
    int MaxAttempts,
    byte[] Json,
    IReadOnlyList<string> Artifacts);

/// <summary>A test's newest result in a project, and the run that holds the rest of it.</summary>
internal sealed record StoredLatest(
    string TestId,
    string RunId,
    DateTimeOffset RunStartTime,
    string Outcome,
    DateTimeOffset EndTime,
    long DurationMs,
    int Attempts,
    int MaxAttempts);

internal static class StoredRuns
{
    public const string NewerPrecept = "Written by a newer Precept than this dashboard reads. Update the tool: dotnet tool update --global Precept.Dashboard.";

    /// <summary>A run that is over, as the store keeps it.</summary>
    /// <param name="header">The record's header.</param>
    /// <param name="finished">Whether the record says the run reached its end.</param>
    /// <param name="detail">What to say of a run that did not, or null.</param>
    /// <param name="results">The record's results, already as the messages a page reads.</param>
    public static (StoredRun Run, IReadOnlyList<StoredResult> Results) From(
        RunRecordHeader header, bool finished, string? detail, IReadOnlyList<TestFinishedMessage> results)
    {
        StoredResult[] stored =
        [
            .. results.Select(result => new StoredResult(
                result.TestId,
                result.Outcome.ToString(),
                result.EndTime,
                result.DurationMs,
                result.Attempts,
                result.MaxAttempts,
                DashboardProtocol.Serialize(result),
                [.. result.Artifacts.Select(artifact => artifact.Path)])),
        ];

        // A run that never finished never wrote its counts: they are what its results add up to.
        int Count(PreceptOutcome outcome) => results.Count(result => result.Outcome == outcome);
        var failed = results.Count(result => result.Outcome is not (PreceptOutcome.Passed or PreceptOutcome.Skipped or PreceptOutcome.Inconclusive));

        var run = new StoredRun(
            header.RunId,
            FullPath(header.ProjectPath),
            header.Assembly,
            header.Environment,
            header.PreceptVersion,
            header.TestCount,
            header.MaxParallelism,
            header.StartTime,
            header.EndTime ?? (results.Count > 0 ? results.Max(result => result.EndTime) : header.StartTime),
            finished,
            detail,
            finished ? header.Passed : Count(PreceptOutcome.Passed),
            finished ? header.Failed : failed,
            finished ? header.Skipped : Count(PreceptOutcome.Skipped),
            finished ? header.Inconclusive : Count(PreceptOutcome.Inconclusive));

        return (run, stored);
    }

    // In the catalog's form, so a project's runs are found by comparing strings.
    private static string FullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "";
        }
    }
}
```

- [ ] **Step 5: Write `RunStore.cs`**

Create `src/Precept.Dashboard/History/RunStore.cs`:

```csharp
using System.Globalization;
using Microsoft.Data.Sqlite;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.History;

/// <summary>
/// The dashboard's own copy of every run's results, in one SQLite file beside its address file. A
/// run's record lives beside the built app and goes with the next clean build, or when twenty newer
/// runs have been written; this is what makes a run last.
/// </summary>
/// <remarks>
/// One connection, used under one lock: the watcher writes and page commands read, and neither is
/// frequent enough to be worth a second connection and the locking rules that come with it.
/// </remarks>
internal sealed class RunStore : IDisposable
{
    public const string FileName = "dashboard.db";
    public const int SchemaVersion = 1;
    public const int DefaultRetentionDays = 90;

    public static readonly IReadOnlyList<int> AllowedRetentionDays = [30, 90, 180, 365];

    // SQLite's own codes for "this file is not one of mine".
    private const int Corrupt = 11;
    private const int NotADatabase = 26;

    private const string RetentionKey = "retentionDays";

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS runs (
            run_id TEXT PRIMARY KEY,
            project_path TEXT NOT NULL,
            assembly TEXT NOT NULL,
            environment TEXT NOT NULL,
            precept_version TEXT NOT NULL,
            test_count INTEGER NOT NULL,
            max_parallelism INTEGER NOT NULL,
            started_at INTEGER NOT NULL,
            ended_at INTEGER NOT NULL,
            finished INTEGER NOT NULL,
            detail TEXT NULL,
            passed INTEGER NOT NULL,
            failed INTEGER NOT NULL,
            skipped INTEGER NOT NULL,
            inconclusive INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS runs_by_start ON runs (started_at);
        CREATE INDEX IF NOT EXISTS runs_by_project ON runs (project_path, started_at);
        CREATE TABLE IF NOT EXISTS results (
            run_id TEXT NOT NULL REFERENCES runs (run_id) ON DELETE CASCADE,
            seq INTEGER NOT NULL,
            test_id TEXT NOT NULL,
            outcome TEXT NOT NULL,
            ended_at INTEGER NOT NULL,
            duration_ms INTEGER NOT NULL,
            attempts INTEGER NOT NULL,
            max_attempts INTEGER NOT NULL,
            json BLOB NOT NULL,
            PRIMARY KEY (run_id, seq));
        CREATE INDEX IF NOT EXISTS results_by_test ON results (test_id);
        CREATE TABLE IF NOT EXISTS artifacts (
            run_id TEXT NOT NULL REFERENCES runs (run_id) ON DELETE CASCADE,
            path TEXT NOT NULL,
            PRIMARY KEY (run_id, path));
        CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        """;

    private const string RunColumns =
        "run_id, project_path, assembly, environment, precept_version, test_count, max_parallelism, started_at, ended_at, finished, detail, passed, failed, skipped, inconclusive";

    private readonly Lock _gate = new();
    private readonly SqliteConnection _connection;

    private RunStore(SqliteConnection connection) => _connection = connection;

    public static string PathBeside(string addressFile) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(addressFile))!, FileName);

    /// <summary>
    /// Opens the store, creating it if need be, or returns <see langword="null"/> with why. A file
    /// that is not a database is moved aside and a new store started, and <paramref name="problem"/>
    /// then says so although a store is returned. Never throws: a dashboard without history still
    /// follows runs.
    /// </summary>
    public static RunStore? TryOpen(string path, out string? problem)
    {
        problem = null;
        try
        {
            return Open(path, out problem);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is Corrupt or NotADatabase)
        {
            var backup = path + ".bak";
            try
            {
                SqliteConnection.ClearAllPools();
                File.Move(path, backup, overwrite: true);
                var store = Open(path, out _);
                problem = $"The run history in {path} could not be read ({ex.Message}). It was kept as {backup}, and history starts again from now.";
                return store;
            }
            catch (Exception again) when (again is SqliteException or IOException or UnauthorizedAccessException)
            {
                problem = $"The run history in {path} could not be read ({ex.Message}) and could not be replaced ({again.Message}). Runs are shown while the dashboard is open and not kept.";
                return null;
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException)
        {
            problem = $"The run history in {path} could not be opened ({ex.Message}). Runs are shown while the dashboard is open and not kept.";
            return null;
        }
    }

    private static RunStore? Open(string path, out string? problem)
    {
        problem = null;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        // Made before SQLite touches it, so it is never, even for a moment, a file others can read:
        // it holds test logs and the paths of someone's code.
        if (!OperatingSystem.IsWindows() && !File.Exists(path))
        {
            using var created = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }

        // Not pooled: the file must be free to move the moment this connection is closed.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA foreign_keys = ON;");

            var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
            if (version > SchemaVersion)
            {
                connection.Dispose();
                problem = $"The run history in {path} was written by a newer dashboard. This one leaves it alone, shows runs while it is open and keeps none. Update the tool: dotnet tool update --global Precept.Dashboard.";
                return null;
            }

            Execute(connection, Schema);
            Execute(connection, $"PRAGMA user_version = {SchemaVersion};");
            return new RunStore(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>How long a run is kept. Only a value in <see cref="AllowedRetentionDays"/> is taken.</summary>
    public int RetentionDays
    {
        get
        {
            lock (_gate)
            {
                using var command = Command("SELECT value FROM meta WHERE key = $key;", ("$key", RetentionKey));
                return command.ExecuteScalar() is string text
                       && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
                       && AllowedRetentionDays.Contains(days)
                    ? days
                    : DefaultRetentionDays;
            }
        }

        set
        {
            if (!AllowedRetentionDays.Contains(value))
            {
                return;
            }

            lock (_gate)
            {
                using var command = Command(
                    "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;",
                    ("$key", RetentionKey),
                    ("$value", value.ToString(CultureInfo.InvariantCulture)));
                command.ExecuteNonQuery();
            }
        }
    }

    /// <summary>Stores a run and its results, replacing whatever was stored under its id.</summary>
    public void Save(StoredRun run, IReadOnlyList<StoredResult> results)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();

            // The run's rows go first and take its results and artifacts with them: an import after a
            // fuller record replaces, it does not add.
            using (var delete = Command("DELETE FROM runs WHERE run_id = $id;", ("$id", run.RunId)))
            {
                delete.Transaction = transaction;
                delete.ExecuteNonQuery();
            }

            using (var insert = Command(
                $"INSERT INTO runs ({RunColumns}) VALUES ($id, $project, $assembly, $environment, $version, $count, $width, $started, $ended, $finished, $detail, $passed, $failed, $skipped, $inconclusive);",
                ("$id", run.RunId),
                ("$project", run.ProjectPath),
                ("$assembly", run.Assembly),
                ("$environment", run.Environment),
                ("$version", run.PreceptVersion),
                ("$count", run.TestCount),
                ("$width", run.MaxParallelism),
                ("$started", run.StartTime.ToUnixTimeMilliseconds()),
                ("$ended", run.EndTime.ToUnixTimeMilliseconds()),
                ("$finished", run.Finished ? 1 : 0),
                ("$detail", (object?)run.Detail ?? DBNull.Value),
                ("$passed", run.Passed),
                ("$failed", run.Failed),
                ("$skipped", run.Skipped),
                ("$inconclusive", run.Inconclusive)))
            {
                insert.Transaction = transaction;
                insert.ExecuteNonQuery();
            }

            for (var seq = 0; seq < results.Count; seq++)
            {
                var result = results[seq];
                using (var insert = Command(
                    "INSERT INTO results (run_id, seq, test_id, outcome, ended_at, duration_ms, attempts, max_attempts, json) VALUES ($id, $seq, $test, $outcome, $ended, $duration, $attempts, $max, $json);",
                    ("$id", run.RunId),
                    ("$seq", seq),
                    ("$test", result.TestId),
                    ("$outcome", result.Outcome),
                    ("$ended", result.EndTime.ToUnixTimeMilliseconds()),
                    ("$duration", result.DurationMs),
                    ("$attempts", result.Attempts),
                    ("$max", result.MaxAttempts),
                    ("$json", result.Json)))
                {
                    insert.Transaction = transaction;
                    insert.ExecuteNonQuery();
                }

                foreach (var path in result.Artifacts.Distinct(StringComparer.Ordinal))
                {
                    using var artifact = Command(
                        "INSERT OR IGNORE INTO artifacts (run_id, path) VALUES ($id, $path);", ("$id", run.RunId), ("$path", path));
                    artifact.Transaction = transaction;
                    artifact.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }
    }

    public bool Contains(string runId)
    {
        lock (_gate)
        {
            using var command = Command("SELECT 1 FROM runs WHERE run_id = $id;", ("$id", runId));
            return command.ExecuteScalar() is not null;
        }
    }

    public StoredRun? Find(string runId)
    {
        lock (_gate)
        {
            using var command = Command($"SELECT {RunColumns} FROM runs WHERE run_id = $id;", ("$id", runId));
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRun(reader) : null;
        }
    }

    /// <summary>Runs, newest first.</summary>
    /// <param name="projectPath">Only this project's runs, or every run when null.</param>
    /// <param name="before">Only runs that started before this, or from the newest when null.</param>
    /// <param name="limit">How many at most.</param>
    public IReadOnlyList<StoredRun> List(string? projectPath, DateTimeOffset? before, int limit)
    {
        lock (_gate)
        {
            using var command = Command(
                $"""
                 SELECT {RunColumns} FROM runs
                 WHERE ($project IS NULL OR project_path = $project) AND ($before IS NULL OR started_at < $before)
                 ORDER BY started_at DESC, run_id LIMIT $limit;
                 """,
                ("$project", (object?)projectPath ?? DBNull.Value),
                ("$before", before is { } at ? at.ToUnixTimeMilliseconds() : DBNull.Value),
                ("$limit", limit));
            using var reader = command.ExecuteReader();
            var runs = new List<StoredRun>();
            while (reader.Read())
            {
                runs.Add(ReadRun(reader));
            }

            return runs;
        }
    }

    /// <summary>A run's <c>testFinished</c> messages, in the order the run wrote them.</summary>
    public IReadOnlyList<byte[]> Results(string runId)
    {
        lock (_gate)
        {
            using var command = Command("SELECT json FROM results WHERE run_id = $id ORDER BY seq;", ("$id", runId));
            using var reader = command.ExecuteReader();
            var results = new List<byte[]>();
            while (reader.Read())
            {
                results.Add((byte[])reader[0]);
            }

            return results;
        }
    }

    /// <summary>Whether <paramref name="runId"/> reported <paramref name="path"/>, spelled exactly so.</summary>
    public bool Reported(string runId, string path)
    {
        // The disk's own rule, as ArtifactEndpoint.PathComparer has it. NOCASE folds ASCII only, which
        // errs towards refusing a path, never towards serving one that was not reported.
        var collate = OperatingSystem.IsLinux() ? "" : " COLLATE NOCASE";
        lock (_gate)
        {
            using var command = Command(
                $"SELECT 1 FROM artifacts WHERE run_id = $id AND path = $path{collate};", ("$id", runId), ("$path", path));
            return command.ExecuteScalar() is not null;
        }
    }

    /// <summary>What a project's card shows: its newest run that reached its end.</summary>
    public LastRun? LatestOf(string projectPath)
    {
        lock (_gate)
        {
            using var command = Command(
                $"SELECT {RunColumns} FROM runs WHERE project_path = $project AND finished = 1 ORDER BY started_at DESC LIMIT 1;",
                ("$project", projectPath));
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var run = ReadRun(reader);
            return new LastRun(
                run.Passed, run.Failed, run.Skipped + run.Inconclusive, run.EndTime,
                string.IsNullOrEmpty(run.Environment) ? null : run.Environment, run.StartTime);
        }
    }

    /// <summary>Each test's newest result among a project's runs: a run of a few tests leaves the others' alone.</summary>
    public IReadOnlyList<StoredLatest> LatestResults(string projectPath)
    {
        lock (_gate)
        {
            using var command = Command(
                """
                SELECT test_id, run_id, started_at, outcome, ended_at, duration_ms, attempts, max_attempts FROM (
                    SELECT r.test_id, r.run_id, u.started_at, r.outcome, r.ended_at, r.duration_ms, r.attempts, r.max_attempts,
                           ROW_NUMBER() OVER (PARTITION BY r.test_id ORDER BY u.started_at DESC, r.seq DESC) AS newest
                    FROM results r JOIN runs u ON u.run_id = r.run_id
                    WHERE u.project_path = $project)
                WHERE newest = 1;
                """,
                ("$project", projectPath));
            using var reader = command.ExecuteReader();
            var latest = new List<StoredLatest>();
            while (reader.Read())
            {
                latest.Add(new StoredLatest(
                    reader.GetString(0), reader.GetString(1), Time(reader.GetInt64(2)), reader.GetString(3),
                    Time(reader.GetInt64(4)), reader.GetInt64(5), reader.GetInt32(6), reader.GetInt32(7)));
            }

            return latest;
        }
    }

    /// <summary>Drops every run that started more than <see cref="RetentionDays"/> before <paramref name="now"/>; returns how many.</summary>
    public int Prune(DateTimeOffset now)
    {
        var cutoff = now.AddDays(-RetentionDays).ToUnixTimeMilliseconds();
        lock (_gate)
        {
            using var command = Command("DELETE FROM runs WHERE started_at < $cutoff;", ("$cutoff", cutoff));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>For the test of an older dashboard meeting a newer store.</summary>
    internal void SetSchemaVersionForTest(int version)
    {
        lock (_gate)
        {
            Execute(_connection, $"PRAGMA user_version = {version};");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _connection.Dispose();
        }
    }

    private static StoredRun ReadRun(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetInt32(5),
        reader.GetInt32(6),
        Time(reader.GetInt64(7)),
        Time(reader.GetInt64(8)),
        reader.GetInt64(9) != 0,
        reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.GetInt32(11),
        reader.GetInt32(12),
        reader.GetInt32(13),
        reader.GetInt32(14));

    private static DateTimeOffset Time(long unixMilliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds);

    // Called with the gate held.
    private SqliteCommand Command(string sql, params (string Name, object Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
```

`SqliteConnection.ClearAllPools()` in `TryOpen` is harmless with pooling off, and is there for a build of the provider that pools regardless.

- [ ] **Step 6: Run the tests**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj && tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunStoreTests"`
Expected: PASS, 13 tests. If `SavedRunsAreFound` fails on the times, the test's `Day` has no sub-millisecond part, so the cause is elsewhere: read the failure, do not round in the test.

- [ ] **Step 7: Commit**

```bash
git add Directory.Packages.props src/Precept.Dashboard tests/Precept.Tests/RunStoreTests.cs
git commit -m "feat: a store that keeps the dashboard's own copy of each run"
```

---

### Task 2: The watcher feeds the store

A run is written to the store at the one moment the watcher already has its whole record in hand: when it settles the run. A run followed live to its end is also healed there: any result its record holds and the session does not is added, which closes the gap where a test finished while a dashboard was mid-handshake.

**Files:**
- Modify: `src/Precept.Dashboard/RunWatcher.cs`
- Test: `tests/Precept.Tests/RunWatcherTests.cs`

**Interfaces:**
- Consumes: `RunStore`, `StoredRuns.From`, `StoredRuns.NewerPrecept` (Task 1); `RunRecord.ReadResults`, `RecordSessions.Finished` (existing).
- Produces:
  - `RunWatcher.History` (`RunStore?`, `init`)
  - `RunWatcher.HistoryChanged` (`Action?`, `init`), raised after each import

- [ ] **Step 1: Write the failing tests**

In `tests/Precept.Tests/RunWatcherTests.cs`, add `using Precept.Dashboard.History;` and, inside the class:

```csharp
    private static RunStore Store() =>
        RunStore.TryOpen(Path.Combine(Directory.CreateTempSubdirectory("precept-watch-store").FullName, RunStore.FileName), out _)!;

    [Test("Runs that ended while the dashboard was closed are imported, and shown as history rather than as sessions")]
    public async Task RunsThatEndedWhileClosedAreImported()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        var changes = 0;
        await using var done = FakeRun.Create("done", withPipe: false);
        done.Append(FakeRun.Result("a"), FakeRun.Result("b", PreceptOutcome.Failed));
        done.Finish(passed: 1, failed: 1);
        await using var crashed = FakeRun.Create("crashed", withPipe: false, pid: int.MaxValue - 7, root: done.Root);
        crashed.Append(FakeRun.Result("a"));
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [done.Root], None, isAlive: _ => false)
        {
            History = history,
            HistoryChanged = () => changes++,
        };

        watcher.Scan();

        Check.True(history.Find("done") is { Finished: true, Passed: 1, Failed: 1 }, "the finished run is in the store with its counts");
        Check.Equal(2, history.Results("done").Count, "and every result");
        Check.True(history.Find("crashed") is { Finished: false, Detail: RunWatcher.EndedWithoutFinishing, Passed: 1 }, "the one that crashed is there too, saying so");
        Check.True(Session(server, "done") is null && Session(server, "crashed") is null, "neither is put on the page as a run of this sitting");
        Check.Equal(2, changes, "and the pages are told history changed, once per run");
    }

    [Test("A record that is already in the store is not read again")]
    public async Task ARecordAlreadyStoredIsNotReadAgain()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        await using var done = FakeRun.Create("done", withPipe: false);
        done.Append(FakeRun.Result("a"));
        done.Finish(passed: 1);
        new RunWatcher(server.Store, server.Hub, server.Projects, () => [done.Root], None) { History = history }.Scan();

        // A second dashboard start: the record has grown since, which it cannot have for a run that
        // finished, so a difference shows a second read.
        done.Append(FakeRun.Result("b"));
        var changes = 0;
        new RunWatcher(server.Store, server.Hub, server.Projects, () => [done.Root], None) { History = history, HistoryChanged = () => changes++ }.Scan();

        Check.Equal(1, history.Results("done").Count, "what was imported is what is kept");
        Check.Equal(0, changes, "and nothing was announced");
    }

    [Test("A run that ends while the dashboard is open is shown and stored")]
    public async Task ARunThatEndsWhileOpenIsShownAndStored()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();

        // No pipe: a run that cannot be followed is left alone until its record says it is over.
        await using var run = FakeRun.Create("late", withPipe: false);
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None) { History = history };
        watcher.Scan();
        Check.False(history.Contains("late"), "a run still going is not history yet");

        run.Append(FakeRun.Result("a"));
        run.Finish(passed: 1);
        watcher.Scan();

        Check.Equal(SessionStatus.Finished, Session(server, "late")?.Status, "the page that was open sees it end");
        Check.True(history.Find("late") is { Finished: true }, "and it is kept");
    }

    [Test("A run followed live to its end gets, from its record, any result the connection missed")]
    public async Task AFollowedRunIsHealedFromItsRecord()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        await using var run = FakeRun.Create("live");
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None) { History = history };
        watcher.Scan();
        var connection = await run.AcceptAsync();
        connection.Post(new TestFinishedMessage { TestId = "a", DisplayName = "Test a", Outcome = PreceptOutcome.Passed });
        connection.Post(new RunFinishedMessage { EndTime = DateTimeOffset.UtcNow, Passed = 2 });
        await connection.CompleteAsync(TimeSpan.FromSeconds(5));
        await Eventually.Until(() => Session(server, "live")?.Status == SessionStatus.Finished, "the run was followed to its end");
        await Eventually.Until(() => !watcher.IsFollowing("live"), "and the conversation is over, so the next look reads its record");

        // "b" finished in the moment the dashboard was connecting: in the run's record, in no message.
        run.Append(FakeRun.Result("a"), FakeRun.Result("b"));
        run.Finish(passed: 2);
        watcher.Scan();

        Check.Equal("testFinished,runFinished,testFinished", Kinds(server, "live"), "the missing result reaches the pages, after what they already had");
        Check.Equal(2, history.Results("live").Count, "and the store holds the record's two, not the connection's one");
    }

    [Test("A record written by a newer Precept is listed, with no results")]
    public async Task ANewerRecordIsListedNotRead()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        using var history = Store();
        await using var run = FakeRun.Create("future", withPipe: false);
        run.Append(FakeRun.Result("a"));
        run.Finish(passed: 1);
        run.Rewrite(header => header with { Format = RunRecord.FormatVersion + 1 });
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [run.Root], None) { History = history };

        watcher.Scan();

        Check.True(history.Find("future") is { Finished: false, Detail: StoredRuns.NewerPrecept }, "it is listed, and says what to do");
        Check.Equal(0, history.Results("future").Count, "its results may mean something else by the same words, so none are read");
    }

    [Test("With no store the newest runs are still shown from their records")]
    public async Task WithoutAStoreRecordsAreShown()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var done = FakeRun.Create("done", withPipe: false);
        done.Append(FakeRun.Result("a"));
        done.Finish(passed: 1);
        var watcher = new RunWatcher(server.Store, server.Hub, server.Projects, () => [done.Root], None);

        watcher.Scan();

        Check.Equal(SessionStatus.Finished, Session(server, "done")?.Status, "a dashboard that could not open its history still shows what the records hold");
    }
```

If `RunRecordHeader.Format` is not settable with `with` (it is an `init` property in plan 1), write the header file by hand in that test instead: read `run.json`, replace `"format":1` with `"format":2`, write it back.

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `'RunWatcher' does not contain a definition for 'History'`.

- [ ] **Step 3: Import a run that is over**

In `src/Precept.Dashboard/RunWatcher.cs`:

Add `using Precept.Dashboard.History;` and, after `RunSeen`:

```csharp
    /// <summary>The dashboard's own copy of results, or null when it could not be opened: runs are then only shown.</summary>
    public RunStore? History { get; init; }

    /// <summary>Raised after a run is written to <see cref="History"/>, so the pages can ask for the list again.</summary>
    public Action? HistoryChanged { get; init; }
```

Add a field beside `_looked`:

```csharp
    private bool _historyFailed;
```

Add after `Show`:

```csharp
    /// <summary>
    /// Writes a run that is over into the store, from its record alone. Never from the session: what
    /// a connection carried is not kept, so what the store holds is what the run itself wrote down.
    /// </summary>
    private void Import(RunRecordHeader header, bool finished, string? detail, IReadOnlyList<TestFinishedMessage> results)
    {
        if (History is not { } history)
        {
            return;
        }

        try
        {
            var (run, stored) = StoredRuns.From(header, finished, detail, results);
            history.Save(run, stored);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or ObjectDisposedException)
        {
            // A full disk, or the file taken away. The run is still on the page; say once that
            // nothing is being kept, not once per run.
            if (!_historyFailed)
            {
                _historyFailed = true;
                Console.Error.WriteLine($"[Precept] Run history could not be written: {ex.Message}");
            }

            return;
        }

        HistoryChanged?.Invoke();
    }

    private static List<TestFinishedMessage> ReadResults(string folder, RunRecordHeader header) =>
        [.. RunRecord.ReadResults(folder).Select(result => RecordSessions.Finished(result, header))];
```

- [ ] **Step 4: Decide, per record, between importing, showing and healing**

Still in `RunWatcher.cs`.

In `ScanOnce`, the folder loop skips a record whose format is newer. Replace:

```csharp
                // A format newer than this dashboard knows may mean something else by the same words.
                if (RunRecord.TryReadHeader(folder) is not { RunId.Length: > 0 } header || header.Format > RunRecord.FormatVersion)
                {
                    continue;
                }
```

with:

```csharp
                if (RunRecord.TryReadHeader(folder) is not { RunId.Length: > 0 } header)
                {
                    continue;
                }
```

and move the format rule into `Handle`, as its first lines:

```csharp
        // A format newer than this dashboard knows may mean something else by the same words: the
        // run is listed once it is over, so it is not simply missing, and none of it is read.
        if (header.Format > RunRecord.FormatVersion)
        {
            if (IsOver(header))
            {
                if (History is { } known && !known.Contains(header.RunId))
                {
                    Import(header, finished: false, StoredRuns.NewerPrecept, []);
                }

                Settle(header.RunId);
            }

            return;
        }
```

In `ScanOnce`, replace the whole `if (!_looked) { ... }` block with:

```csharp
        if (!_looked)
        {
            _looked = true;
            var over = ordered.Where(run => run.Header.Format <= RunRecord.FormatVersion && IsOver(run.Header)).ToList();

            if (History is { } history)
            {
                // Every run that ended while the dashboard was closed goes into the store, and none
                // onto the page: history is where a run of another sitting is looked for.
                foreach (var ended in over)
                {
                    try
                    {
                        if (!history.Contains(ended.Header.RunId))
                        {
                            var finished = ended.Header.State == RunRecordState.Finished;
                            Import(ended.Header, finished, finished ? null : EndedWithoutFinishing, ReadResults(ended.Folder, ended.Header));
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
                    {
                        // One record that cannot be read does not stop the others being imported.
                    }

                    Settle(ended.Header.RunId);
                    ordered.Remove(ended);
                }
            }
            else
            {
                // With no store the page is all there is. A folder can hold twenty runs per project;
                // reading every one to show the last twenty overall would be wasted on the rest.
                foreach (var skipped in over.Take(Math.Max(0, over.Count - SessionStore.MaxSessions)))
                {
                    Settle(skipped.Header.RunId);
                    ordered.Remove(skipped);
                }
            }
        }
```

Change `Show` so it reads the record once, heals a run that was followed to its end, and imports. Replace the method from its signature down to (not including) the comment "Only a run that ended while this dashboard was open" with:

```csharp
    /// <summary>
    /// Shows a run that is over from its record and writes it to the store. A run followed live to
    /// its end is already shown: it is given whatever its record holds that the connection missed.
    /// </summary>
    private void Show(string folder, RunRecordHeader header, bool finished)
    {
        // Everything that can fail is done before the session is touched: a record that cannot be
        // read must not leave a run on the page that looks live and never ends.
        var hello = RecordSessions.Hello(header);
        var summary = RecordSessions.Summary(header);
        var messages = ReadResults(folder, header);
        var results = messages.ConvertAll(message => (Message: message, Json: DashboardProtocol.Serialize(message)));
        var summaryJson = DashboardProtocol.Serialize(summary);
        var healed = false;

        lock (store.Gate)
        {
            if (store.Sessions.FirstOrDefault(known => known.Id == header.RunId) is { Status: SessionStatus.Finished } followed)
            {
                // A test that finished while a dashboard was mid-handshake is in the run's snapshot as
                // a row and in no message; its result reached the record a moment after the catch-up
                // read it. The record is whole now, so the page gets what it lacks.
                foreach (var (message, json) in results)
                {
                    if (!followed.FinishedTests.Add(message.TestId))
                    {
                        continue;
                    }

                    followed.ArtifactPaths.UnionWith(message.Artifacts.Select(artifact => artifact.Path));
                    store.Append(followed, json, isLog: false);
                    hub.Broadcast(UiMessages.Message(followed.Id, json));
                }

                healed = true;
            }
            else
            {
                var evicted = new List<string>();

                // Opened as running so the store, making room, cannot pick this very run to drop.
                var session = store.Open(hello, SessionStatus.Running, null, evicted);
                foreach (var id in evicted)
                {
                    hub.Broadcast(UiMessages.Removed(id));
                }

                // Whatever a lost connection left is replaced: the record is the whole of what the run wrote.
                session.Messages.Clear();
                session.LogCount = 0;
                session.ArtifactPaths.Clear();
                session.FinishedTests.Clear();
                hub.Broadcast(UiMessages.Session(session.View()));

                foreach (var (message, json) in results)
                {
                    session.ArtifactPaths.UnionWith(message.Artifacts.Select(artifact => artifact.Path));
                    session.FinishedTests.Add(message.TestId);
                    store.Append(session, json, isLog: false);
                    hub.Broadcast(UiMessages.Message(session.Id, json));
                }

                if (finished)
                {
                    store.Append(session, summaryJson, isLog: false);
                    hub.Broadcast(UiMessages.Message(session.Id, summaryJson));
                    store.Finish(session);
                }
                else
                {
                    session.Status = SessionStatus.Disconnected;
                    session.Detail = EndedWithoutFinishing;
                }

                hub.Broadcast(UiMessages.Session(session.View()));
            }
        }

        // Outside the gate: a save of a large run takes a moment, and no page should wait on it.
        Import(header, finished, finished ? null : EndedWithoutFinishing, messages);

        if (healed)
        {
            return;
        }
```

The rest of `Show` (the `if (finished && header.EndTime >= _startedAt)` block calling `projects.OnRunFinished`) stays as it is, and `IsShownFinished` is now unused: delete it.

`Show` used to return early for a run already shown finished, before reading anything. It no longer does, and `Handle` settles the run right after, so a finished record is still read exactly once.

- [ ] **Step 5: Run the tests**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj && tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunWatcherTests or class:*.RunConversationTests or class:*.DashboardServerTests"`
Expected: PASS. The existing watcher tests build a watcher with no `History`, so they see the behaviour they always did.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.Dashboard/RunWatcher.cs tests/Precept.Tests/RunWatcherTests.cs
git commit -m "feat: a run that is over is written to the dashboard's store from its record"
```

---
### Task 3: The dashboard answers the page from the store

**Files:**
- Create: `src/Precept.Dashboard.Shared/History/HistoryViews.cs`, `src/Precept.Dashboard/History/HistoryHub.cs`
- Modify: `src/Precept.Dashboard.Shared/UiMessage.cs`, `UiCommand.cs`
- Modify: `src/Precept.Dashboard/UiMessages.cs`, `UiHub.cs`, `ArtifactEndpoint.cs`, `DashboardServer.cs`
- Modify: `src/Precept.Dashboard/Projects/ProjectCatalog.cs`
- Test: `tests/Precept.Tests/DashboardHistoryServerTests.cs` (new), `tests/Precept.Tests/ProjectCatalogTests.cs`

**Interfaces:**
- Consumes: `RunStore` and its records (Task 1); `RunWatcher.History`, `HistoryChanged` (Task 2); `UiHub`, `UiMessages`, `SessionStore`, `ProjectCatalog.Find` (existing).
- Produces:
  - Shared: `RunSummaryView(string Id, string Assembly, string Environment, string? ProjectPath, DateTimeOffset StartTime, DateTimeOffset EndTime, bool Finished, string? Detail, int TestCount, int Passed, int Failed, int Skipped)`; `LatestResultView(string TestId, string RunId, DateTimeOffset RunStartTime, string Outcome, DateTimeOffset EndTime, long DurationMs, int Attempts, int MaxAttempts)`
  - Shared messages, with their `kind`: `HistoryMessage(string? ProjectPath, DateTimeOffset? Before, IReadOnlyList<RunSummaryView> Runs, bool More)` `history`; `HistoryChangedMessage()` `historyChanged`; `StoredSessionMessage(SessionView Session)` `storedSession`; `RunGoneMessage(string Id)` `runGone`; `ProjectResultsMessage(string Id, IReadOnlyList<LatestResultView> Results)` `projectResults`; `SettingsMessage(int RetentionDays, bool HistoryKept, string? Problem)` `settings`
  - `UiCommand.Before` (`DateTimeOffset?`), `UiCommand.Days` (`int?`)
  - Page commands: `history` (`Path` = a project file or null, `Before`), `openRun` (`Run`), `projectResults` (`Id`), `setRetention` (`Days`)
  - `HistoryHub(RunStore? store, string? problem, Func<string, string?> projectPath, Action<byte[]> broadcast)` with `PageSize` (50), `Settings()`, `Handles(string? kind)`, `Handle(UiCommand command, Action<byte[]> reply)`, `Changed()`, `Prune(DateTimeOffset now)`
  - `UiHub.History` (`HistoryHub?`, set once), `DashboardServer.History` (`RunStore?`, for tests)
  - `ArtifactEndpoint.IsServable(SessionStore store, RunStore? history, string? run, string? path)`, and the same extra parameter on `Serve` and `IssueTrace`
  - `ProjectCatalog(..., Action? foldersChanged = null, Func<string, LastRun?>? latestRun = null)`

- [ ] **Step 1: Add the shared records**

Create `src/Precept.Dashboard.Shared/History/HistoryViews.cs`:

```csharp
namespace Precept.Dashboard;

/// <summary>One past run as the history list shows it. <c>Skipped</c> counts inconclusive tests too, as a run's card does.</summary>
public sealed record RunSummaryView(
    string Id,
    string Assembly,
    string Environment,
    string? ProjectPath,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    bool Finished,
    string? Detail,
    int TestCount,
    int Passed,
    int Failed,
    int Skipped);

/// <summary>
/// A test's newest result in a project, without its log: enough for a status dot, and the run to ask
/// for when the reader wants the rest.
/// </summary>
public sealed record LatestResultView(
    string TestId,
    string RunId,
    DateTimeOffset RunStartTime,
    string Outcome,
    DateTimeOffset EndTime,
    long DurationMs,
    int Attempts,
    int MaxAttempts);
```

In `src/Precept.Dashboard.Shared/UiMessage.cs`, add to the attribute list:

```csharp
[JsonDerivedType(typeof(HistoryMessage), "history")]
[JsonDerivedType(typeof(HistoryChangedMessage), "historyChanged")]
[JsonDerivedType(typeof(StoredSessionMessage), "storedSession")]
[JsonDerivedType(typeof(RunGoneMessage), "runGone")]
[JsonDerivedType(typeof(ProjectResultsMessage), "projectResults")]
[JsonDerivedType(typeof(SettingsMessage), "settings")]
```

and before `FrameMeta`:

```csharp
/// <summary>
/// A page of past runs, newest first, sent to the page that asked. <see cref="ProjectPath"/> and
/// <see cref="Before"/> repeat the question, so an answer to a filter the reader has since changed is
/// told from the one they are waiting for, and a later page is added rather than shown in place of the first.
/// </summary>
public sealed record HistoryMessage(string? ProjectPath, DateTimeOffset? Before, IReadOnlyList<RunSummaryView> Runs, bool More) : UiMessage;

/// <summary>A run was added to history, or runs were dropped from it. The page asks for what it shows again.</summary>
public sealed record HistoryChangedMessage : UiMessage;

/// <summary>
/// A past run the page asked to open. Its messages follow as <c>message</c>, exactly as a live run's
/// do. A kind of its own because the page must not take it for a run that has just appeared.
/// </summary>
public sealed record StoredSessionMessage(SessionView Session) : UiMessage;

/// <summary>The run the page asked for is not kept any more.</summary>
public sealed record RunGoneMessage(string Id) : UiMessage;

/// <summary>Each test's newest stored result in one project.</summary>
public sealed record ProjectResultsMessage(string Id, IReadOnlyList<LatestResultView> Results) : UiMessage;

/// <summary>
/// The dashboard's own settings, which every page shares. <see cref="HistoryKept"/> is false when the
/// store could not be opened; <see cref="Problem"/> then says why.
/// </summary>
public sealed record SettingsMessage(int RetentionDays, bool HistoryKept, string? Problem) : UiMessage;
```

In `src/Precept.Dashboard.Shared/UiCommand.cs`, add inside the record:

```csharp
    /// <summary>For <c>history</c>: only runs that started before this. Null asks for the newest.</summary>
    public DateTimeOffset? Before { get; init; }

    /// <summary>For <c>setRetention</c>: how many days a run is kept.</summary>
    public int? Days { get; init; }
```

The page reads `UiMessage` through a source-generated context (`src/Precept.Dashboard.Client/Wire/WireJson.cs`). If the build of the client reports a type missing from that context, add a `[JsonSerializable(typeof(...))]` line for it there, following the lines already present.

- [ ] **Step 2: Write the failing tests**

Create `tests/Precept.Tests/DashboardHistoryServerTests.cs`:

```csharp
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Precept.Dashboard;
using Precept.Dashboard.History;

namespace Precept.Tests;

/// <summary>The real tool with a real store, and a page socket asking it about the past.</summary>
[TestSuite("Dashboard history")]
[TestCategory("unit")]
public class DashboardHistoryServerTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-history").FullName, "dashboard.json");

    private static StoredRun Run(string id, int minutesAgo, string project = "/src/Acme.Tests/Acme.Tests.csproj", bool finished = true) => new(
        id, project, "Acme.Tests", "local", "1.2.3", TestCount: 2, MaxParallelism: 4,
        Now.AddMinutes(-minutesAgo), Now.AddMinutes(-minutesAgo).AddSeconds(30), finished, finished ? null : RunWatcher.EndedWithoutFinishing,
        Passed: 1, Failed: 1, Skipped: 0, Inconclusive: 0);

    private static StoredResult Result(string testId, PreceptOutcome outcome = PreceptOutcome.Passed, params string[] artifacts)
    {
        var message = new TestFinishedMessage
        {
            TestId = testId, DisplayName = $"Test {testId}", ClassName = "Acme.CheckoutTests", Outcome = outcome, EndTime = Now,
            Messages = [$"log of {testId}"], Artifacts = [.. artifacts.Select(path => new DashboardArtifact { Path = path, Description = "Screenshot" })],
        };
        return new StoredResult(testId, outcome.ToString(), Now, 5, 1, 1, DashboardProtocol.Serialize(message), artifacts);
    }

    private static Task SendAsync(ClientWebSocket page, object command) =>
        WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(command), CancellationToken.None);

    private static async Task<List<JsonElement>> ReadUntil(ClientWebSocket page, Func<JsonElement, bool> stop)
    {
        var seen = new List<JsonElement>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var bytes = await WebSocketText.ReceiveAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token)
                ?? throw new PreceptAssertionException("the page socket closed");
            var element = JsonDocument.Parse(bytes).RootElement.Clone();
            seen.Add(element);
            if (stop(element))
            {
                return seen;
            }
        }
    }

    private static string Kind(JsonElement message) => message.GetProperty("kind").GetString() ?? "";

    [Test("A page that opens is told the settings, and no past run is pushed at it")]
    public async Task ThePageIsToldTheSettings()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        server.History!.Save(Run("r1", 5), [Result("a")]);

        using var page = await DashboardTestPage.OpenAsync(server);
        var replay = await ReadUntil(page, m => Kind(m) == "replayed");

        var settings = replay.Single(m => Kind(m) == "settings");
        Check.Equal(RunStore.DefaultRetentionDays, settings.GetProperty("retentionDays").GetInt32(), "ninety days until someone says otherwise");
        Check.True(settings.GetProperty("historyKept").GetBoolean(), "and history is being kept");
        Check.False(replay.Any(m => Kind(m) is "session" or "storedSession" or "history"), "a page opens light: the past is sent when it is asked for");
    }

    [Test("History is listed newest first, a page at a time, and by project")]
    public async Task HistoryIsListedInPages()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        for (var i = 0; i < HistoryHub.PageSize + 5; i++)
        {
            server.History!.Save(Run($"r{i:000}", minutesAgo: i), []);
        }

        server.History!.Save(Run("other", 1000, "/src/Other/Other.csproj"), []);
        using var page = await DashboardTestPage.OpenAsync(server);

        await SendAsync(page, new { kind = "history" });
        var first = (await ReadUntil(page, m => Kind(m) == "history")).Last();
        var runs = first.GetProperty("runs").EnumerateArray().ToList();
        Check.Equal(HistoryHub.PageSize, runs.Count, "one page");
        Check.Equal("r000", runs[0].GetProperty("id").GetString()!, "newest first");
        Check.True(first.GetProperty("more").GetBoolean(), "and it says there is more");

        await SendAsync(page, new { kind = "history", before = runs[^1].GetProperty("startTime").GetString() });
        var second = (await ReadUntil(page, m => Kind(m) == "history")).Last();
        Check.Equal(6, second.GetProperty("runs").GetArrayLength(), "the rest: five more of the project and the other project's one");
        Check.False(second.GetProperty("more").GetBoolean(), "and that is all");

        await SendAsync(page, new { kind = "history", path = "/src/Other/Other.csproj" });
        var filtered = (await ReadUntil(page, m => Kind(m) == "history")).Last();
        Check.Equal("other", filtered.GetProperty("runs")[0].GetProperty("id").GetString()!, "one project's runs alone");
        Check.Equal("/src/Other/Other.csproj", filtered.GetProperty("projectPath").GetString()!, "and the answer says which question it answers");
    }

    [Test("A past run is sent to the page that asks, as the messages a live run sends")]
    public async Task APastRunIsReplayedToThePageThatAsks()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        server.History!.Save(Run("r1", 5), [Result("a"), Result("b", PreceptOutcome.Failed)]);
        using var page = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(page, m => Kind(m) == "replayed");

        await SendAsync(page, new { kind = "openRun", run = "r1" });
        var seen = await ReadUntil(page, m => Kind(m) == "message" && m.GetProperty("message").GetProperty("type").GetString() == "runFinished");

        Check.Equal("storedSession", Kind(seen[0]), "the run first, marked as one from the store");
        Check.Equal("finished", seen[0].GetProperty("session").GetProperty("status").GetString()!, "with how it ended");
        Check.Equal("testFinished,testFinished,runFinished", string.Join(",", seen.Skip(1).Select(m => m.GetProperty("message").GetProperty("type").GetString())), "then its results and its summary");
        Check.Contains("log of a", seen[1].GetRawText(), "logs included");
    }

    [Test("A run that ended without finishing is opened as one, with no summary")]
    public async Task ACrashedRunIsOpenedAsOne()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        server.History!.Save(Run("crashed", 5, finished: false), [Result("a")]);
        using var page = await DashboardTestPage.OpenAsync(server);

        await SendAsync(page, new { kind = "openRun", run = "crashed" });
        var session = (await ReadUntil(page, m => Kind(m) == "storedSession")).Last().GetProperty("session");

        Check.Equal("disconnected", session.GetProperty("status").GetString()!, "it is not shown as finished");
        Check.Equal(RunWatcher.EndedWithoutFinishing, session.GetProperty("detail").GetString()!, "and says what happened");
    }

    [Test("Asking for a run that is not kept is answered, not ignored")]
    public async Task APrunedRunIsAnswered()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        await SendAsync(page, new { kind = "openRun", run = "long-gone" });
        var gone = (await ReadUntil(page, m => Kind(m) == "runGone")).Last();

        Check.Equal("long-gone", gone.GetProperty("id").GetString()!, "the page can stop waiting and say so");
    }

    [Test("Setting the retention prunes at once and tells every page")]
    public async Task RetentionIsSetAndPrunes()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        server.History!.Save(Run("old", minutesAgo: 60 * 24 * 40), []);
        server.History!.Save(Run("new", 5), []);
        using var page = await DashboardTestPage.OpenAsync(server);
        await ReadUntil(page, m => Kind(m) == "replayed");

        await SendAsync(page, new { kind = "setRetention", days = 7 });
        await SendAsync(page, new { kind = "setRetention", days = 30 });
        var seen = await ReadUntil(page, m => Kind(m) == "historyChanged");

        Check.Equal(30, seen.Single(m => Kind(m) == "settings").GetProperty("retentionDays").GetInt32(), "seven days is not offered, so only thirty was taken");
        Check.False(server.History!.Contains("old"), "a run forty days old went at once");
        Check.True(server.History!.Contains("new"), "a recent one stayed");
    }

    [Test("A stored run's artifact is served only while it exists, and only if that run reported it")]
    public async Task AStoredRunsArtifactIsServedOnlyWhileItExists()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        var folder = Directory.CreateTempSubdirectory("precept-history-artifacts");
        var file = Path.Combine(folder.FullName, "failure.png");
        var neighbour = Path.Combine(folder.FullName, "secret.txt");
        File.WriteAllBytes(file, [1, 2, 3]);
        File.WriteAllText(neighbour, "not reported");
        server.History!.Save(Run("r1", 5), [Result("a", PreceptOutcome.Failed, file)]);
        using var http = DashboardTestPage.Http(server);
        string Url(string run, string path) => $"{server.Address.PageUrl}api/artifact?run={Uri.EscapeDataString(run)}&path={Uri.EscapeDataString(path)}";

        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url("r1", file))).StatusCode, "a past run's file opens, long after the run");
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url("r1", neighbour))).StatusCode, "a file it did not report does not");
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url("r2", file))).StatusCode, "nor does its file under another run");

        File.Delete(file);
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url("r1", file))).StatusCode, "and a file that is gone is gone");
    }

    [Test("Without a store the dashboard still starts, and the page is told why there is no history")]
    public async Task WithoutAStoreThePageIsToldWhy()
    {
        var file = TempFile();

        // A folder where the store's file should be: nothing can open it as a database or replace it.
        Directory.CreateDirectory(Path.Combine(RunStore.PathBeside(file), "in-the-way"));
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await DashboardTestPage.OpenAsync(server);

        var settings = (await ReadUntil(page, m => Kind(m) == "settings")).Last();
        Check.False(settings.GetProperty("historyKept").GetBoolean(), "history is not being kept");
        Check.True(settings.GetProperty("problem").GetString() is { Length: > 0 }, "and the page can say why");

        await SendAsync(page, new { kind = "history" });
        var history = (await ReadUntil(page, m => Kind(m) == "history")).Last();
        Check.Equal(0, history.GetProperty("runs").GetArrayLength(), "a question about the past still gets an answer");

        var run = await TestRun.StartAsync(server);
        run.Feed.TestFinished(DashboardTestData.Report("a", PreceptOutcome.Passed), 1);
        await run.CompleteAsync();
        await ReadUntil(page, m => Kind(m) == "message" && m.GetProperty("message").GetProperty("type").GetString() == "runFinished");
    }
}
```

In `tests/Precept.Tests/ProjectCatalogTests.cs`, add:

```csharp
    [Test("With a store a card's last run comes from it, and the project list no longer carries one")]
    public async Task LastRunComesFromTheStore()
    {
        var root = Root();
        var home = Root();
        var project = Project(root, "Acme.Tests/Acme.Tests.csproj");
        var stored = new LastRun(7, 1, 0, DateTimeOffset.UnixEpoch.AddMinutes(9), "dev", DateTimeOffset.UnixEpoch);
        var catalog = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName), Facts, _ => { }, _ => { },
            latestRun: path => path == project ? stored : null);
        await catalog.StartAsync(CancellationToken.None);

        await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
        await Settled(catalog, "inspected");
        catalog.RecordRun(project, new LastRun(1, 0, 0, DateTimeOffset.UnixEpoch.AddMinutes(20)));

        var saved = CatalogFile.Read(Path.Combine(home.FullName, CatalogFile.FileName), out _);
        Check.True(saved.Projects.Single().LastRun is null, "the store is where a run is remembered; the list keeps none");

        var again = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName), Facts, _ => { }, _ => { },
            latestRun: path => path == project ? stored : null);
        await again.StartAsync(CancellationToken.None);
        Check.Equal(stored, again.Projects.Single().LastRun!, "and a restart reads it back from the store");
    }
```

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL: `DashboardServer` has no `History`, `HistoryHub` does not exist, `ProjectCatalog` has no `latestRun`.

- [ ] **Step 4: Write the page messages and `HistoryHub`**

In `src/Precept.Dashboard/UiMessages.cs`, add after `Replayed`:

```csharp
    public static byte[] History(string? projectPath, DateTimeOffset? before, IReadOnlyList<RunSummaryView> runs, bool more) =>
        Write(new HistoryMessage(projectPath, before, runs, more));

    public static byte[] HistoryChanged() =>
        Write(new HistoryChangedMessage());

    /// <summary>A past run, for the one page that asked to open it.</summary>
    public static byte[] StoredSession(SessionView view) =>
        Write(new StoredSessionMessage(view));

    public static byte[] RunGone(string id) =>
        Write(new RunGoneMessage(id));

    public static byte[] ProjectResults(string id, IReadOnlyList<LatestResultView> results) =>
        Write(new ProjectResultsMessage(id, results));

    public static byte[] Settings(int retentionDays, bool historyKept, string? problem) =>
        Write(new SettingsMessage(retentionDays, historyKept, problem));
```

Create `src/Precept.Dashboard/History/HistoryHub.cs`:

```csharp
using Microsoft.Data.Sqlite;

namespace Precept.Dashboard.History;

/// <summary>
/// Answers what a page asks about the past: the list of runs, one run in full, a project's latest
/// results, and how long runs are kept. With no store every question still gets an answer, an empty
/// one, so a page never waits on a dashboard that has nothing to say.
/// </summary>
/// <param name="store">The store, or null when it could not be opened.</param>
/// <param name="problem">What went wrong opening the store, if anything, for the page to show.</param>
/// <param name="projectPath">A listed project's file, by its id; null for an id the catalog does not know.</param>
/// <param name="broadcast">Sends to every open page. Takes the pages' gate itself.</param>
internal sealed class HistoryHub(RunStore? store, string? problem, Func<string, string?> projectPath, Action<byte[]> broadcast)
{
    public const int PageSize = 50;

    private bool _failed;

    public byte[] Settings() =>
        UiMessages.Settings(Days(), store is not null, problem);

    public bool Handles(string? kind) => kind is "history" or "openRun" or "projectResults" or "setRetention";

    /// <summary>A run was written to the store: pages showing history ask for it again.</summary>
    public void Changed() => broadcast(UiMessages.HistoryChanged());

    /// <summary>Drops what is past its retention; tells the pages only when something went.</summary>
    public int Prune(DateTimeOffset now)
    {
        try
        {
            var dropped = store?.Prune(now) ?? 0;
            if (dropped > 0)
            {
                Changed();
            }

            return dropped;
        }
        catch (Exception ex) when (ex is SqliteException or ObjectDisposedException)
        {
            Report(ex);
            return 0;
        }
    }

    /// <summary>Answers one page command through <paramref name="reply"/>, which reaches the asking page only.</summary>
    public void Handle(UiCommand command, Action<byte[]> reply)
    {
        try
        {
            switch (command.Kind)
            {
                case "history":
                    // One more than a page, which is how "there is more" is known without counting.
                    var found = store?.List(string.IsNullOrEmpty(command.Path) ? null : command.Path, command.Before, PageSize + 1) ?? [];
                    reply(UiMessages.History(
                        string.IsNullOrEmpty(command.Path) ? null : command.Path,
                        command.Before,
                        [.. found.Take(PageSize).Select(Summary)],
                        found.Count > PageSize));
                    break;

                case "openRun" when !string.IsNullOrEmpty(command.Run):
                    Open(command.Run, reply);
                    break;

                case "projectResults" when !string.IsNullOrEmpty(command.Id):
                    var latest = projectPath(command.Id) is { } path && store is not null ? store.LatestResults(path) : [];
                    reply(UiMessages.ProjectResults(command.Id, [.. latest.Select(result => new LatestResultView(
                        result.TestId, result.RunId, result.RunStartTime, result.Outcome, result.EndTime, result.DurationMs, result.Attempts, result.MaxAttempts))]));
                    break;

                case "setRetention" when command.Days is { } days && store is not null && RunStore.AllowedRetentionDays.Contains(days):
                    store.RetentionDays = days;
                    broadcast(Settings());

                    // Said whether or not anything went, so a page that changed the setting sees its list settle.
                    store.Prune(DateTimeOffset.UtcNow);
                    Changed();
                    break;
            }
        }
        catch (Exception ex) when (ex is SqliteException or ObjectDisposedException)
        {
            Report(ex);
        }
    }

    private void Open(string runId, Action<byte[]> reply)
    {
        if (store?.Find(runId) is not { } run)
        {
            reply(UiMessages.RunGone(runId));
            return;
        }

        reply(UiMessages.StoredSession(new SessionView(
            run.RunId,
            run.Assembly,
            run.Environment,
            run.PreceptVersion,
            DashboardProtocol.Version,
            run.TestCount,
            run.MaxParallelism,
            run.StartTime,
            run.Finished ? SessionStatus.Finished : SessionStatus.Disconnected,
            run.Detail,
            Truncated: false,
            run.ProjectPath.Length > 0 ? run.ProjectPath : null)));

        foreach (var json in store.Results(runId))
        {
            reply(UiMessages.Message(runId, json));
        }

        // Only a run that reached its end has a summary. One that did not is shown as it was left.
        if (run.Finished)
        {
            reply(UiMessages.Message(runId, DashboardProtocol.Serialize(new RunFinishedMessage
            {
                EndTime = run.EndTime,
                Passed = run.Passed,
                Failed = run.Failed,
                Skipped = run.Skipped,
                Inconclusive = run.Inconclusive,
            })));
        }
    }

    private int Days()
    {
        try
        {
            return store?.RetentionDays ?? RunStore.DefaultRetentionDays;
        }
        catch (Exception ex) when (ex is SqliteException or ObjectDisposedException)
        {
            return RunStore.DefaultRetentionDays;
        }
    }

    private static RunSummaryView Summary(StoredRun run) => new(
        run.RunId,
        run.Assembly,
        run.Environment,
        run.ProjectPath.Length > 0 ? run.ProjectPath : null,
        run.StartTime,
        run.EndTime,
        run.Finished,
        run.Detail,
        run.TestCount,
        run.Passed,
        run.Failed,
        run.Skipped + run.Inconclusive);

    private void Report(Exception ex)
    {
        // Once: a store that has gone wrong goes wrong on every question after.
        if (!_failed)
        {
            _failed = true;
            Console.Error.WriteLine($"[Precept] Run history could not be read: {ex.Message}");
        }
    }
}
```

- [ ] **Step 5: Route the commands, replay the settings, serve stored artifacts**

In `src/Precept.Dashboard/UiHub.cs`:

Add `using Precept.Dashboard.History;` and, after the `Projects` property:

```csharp
    /// <summary>Set once, by <see cref="DashboardServer.StartAsync"/>. Null only in a test with no use for history.</summary>
    public HistoryHub? History { get; set; }
```

In `HandleAsync`, directly before `client.Replay(UiMessages.Replayed());`, add:

```csharp
            if (History is { } settings)
            {
                client.Replay(settings.Settings());
            }
```

In `Command`, directly before the comment that begins "Everything else is the catalog's", add:

```csharp
        if (History is { } history && history.Handles(command.Kind))
        {
            // Off the page's read loop: a past run can be thousands of results read from disk.
            _ = Task.Run(() => history.Handle(command, payload => Send(page, payload)));
            return;
        }
```

In `src/Precept.Dashboard/ArtifactEndpoint.cs`, add `using Precept.Dashboard.History;`, give `Serve`, `IssueTrace` and `IsServable` a `RunStore? history` parameter after `store`, pass it through, and replace the body of `IsServable` from `bool reported;` to the end with:

```csharp
        bool reported;
        lock (store.Gate)
        {
            reported = store.Sessions.FirstOrDefault(s => s.Id == run)?.ArtifactPaths.Contains(path) == true;
        }

        // A run the page no longer holds is still a run: its record said which files it wrote, and
        // the store kept that list.
        if (!reported && history is not null)
        {
            try
            {
                reported = history.Reported(run, path);
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException)
            {
                reported = false;
            }
        }

        // One answer for an unknown run, an unreported path and a deleted file, so the route never
        // tells anyone which files exist. The path is matched as sent and never normalized, so a
        // detour through ".." cannot turn into a match.
        return reported && File.Exists(path);
```

- [ ] **Step 6: The card's last run comes from the store**

In `src/Precept.Dashboard/Projects/ProjectCatalog.cs`:

Add the last constructor parameter and document it in the class summary's remarks, or in a comment above it if the class has no param tags:

```csharp
    Action? foldersChanged = null,
    Func<string, LastRun?>? latestRun = null)
```

```csharp
    // latestRun reads a project's newest finished run from the dashboard's store. With one, the store
    // is where a run is remembered and the project list carries none; without one the list does, as before.
```

In `StartAsync`, where a saved entry is made, replace `LastRun = saved.LastRun,` with:

```csharp
                    LastRun = ReadLatest(saved.Path) ?? saved.LastRun,
```

At the other `new Entry(path, ProjectSource.Folder)` (in the folder scan), give the new entry its last run the same way:

```csharp
                    entry = new Entry(path, ProjectSource.Folder) { LastRun = ReadLatest(path) };
```

In `Save`, replace `e.LastRun` in the `new CatalogEntry(...)` with `latestRun is null ? e.LastRun : null`.

Add beside the other private helpers:

```csharp
    private LastRun? ReadLatest(string path)
    {
        try
        {
            return latestRun?.Invoke(path);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException)
        {
            // A card without its last run is a small loss; a catalog that will not start is not.
            return null;
        }
    }
```

- [ ] **Step 7: Open the store when the dashboard starts**

In `src/Precept.Dashboard/DashboardServer.cs`:

Add `using Precept.Dashboard.History;`. Give the class a field and property, and the private constructor one more parameter that sets it:

```csharp
    private readonly RunStore? _history;
```

```csharp
    /// <summary>The run store, or null when it could not be opened.</summary>
    internal RunStore? History => _history;
```

In `StartAsync`, directly after `var hub = new UiHub(store, stopping);`, add:

```csharp
        // Before anything that reads it. A dashboard whose history cannot be opened still follows
        // runs: it says why here, and on the page, and keeps nothing.
        var history = RunStore.TryOpen(RunStore.PathBeside(addressFile), out var historyProblem);
        if (historyProblem is not null)
        {
            await Console.Error.WriteLineAsync($"[Precept] {historyProblem}").ConfigureAwait(false);
        }
```

Pass `latestRun: history is null ? null : history.LatestOf` as the last argument of `new ProjectCatalog(...)`.

Directly after `hub.Projects = projects;`, add:

```csharp
        var historyHub = new HistoryHub(history, historyProblem, id => catalog.Find(id)?.Path, broadcastProjects);
        hub.History = historyHub;
```

Change the watcher's initializer to:

```csharp
        {
            RunSeen = projects.OnRunSeen,
            History = history,
            HistoryChanged = historyHub.Changed,
        };
```

Pass `history` to the two `ArtifactEndpoint` calls, after `store`.

Where the watcher's loop is started (`_ = Task.Run(watcher.RunAsync);`), add after it:

```csharp
        _ = PruneDailyAsync(historyHub, stopping);
```

Pass `history` to `new DashboardServer(...)`, and add the method:

```csharp
    /// <summary>
    /// Drops runs past their retention when the dashboard starts and once a day after: a dashboard
    /// left running for weeks must not keep everything it ever saw.
    /// </summary>
    private static async Task PruneDailyAsync(HistoryHub history, CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                history.Prune(DateTimeOffset.UtcNow);
                await Task.Delay(TimeSpan.FromDays(1), stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
```

In `DisposeAsync`, as the last statement:

```csharp
        // Last: the watcher and the pages have stopped, so nothing is mid-write.
        _history?.Dispose();
```

If `StartAsync` has a `catch` that disposes `app` and rethrows when Kestrel cannot bind, dispose `history` there too.

- [ ] **Step 8: Run the tests**

Run: `dotnet build Precept.slnx`
Expected: Build succeeded, 0 warnings.

Run: `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.DashboardHistoryServerTests or class:*.ProjectCatalogTests or class:*.DashboardArtifactTests or class:*.DashboardServerTests or class:*.DashboardUiMessagesTests"`
Expected: PASS.

Run: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`
Expected: PASS. Every test that starts a `DashboardServer` now also opens a store in its own temp folder; a failure here that names SQLite is a store left open by a test that does not dispose its server.

- [ ] **Step 9: Commit**

```bash
git add src/Precept.Dashboard src/Precept.Dashboard.Shared tests/Precept.Tests
git commit -m "feat: the dashboard answers its page from the run store"
```

---

### Task 4: The page's history state

Everything the page decides about history lives in one class, `RunHistory`, so it is tested without a browser the way `RunsState` and `ProjectRuns` are. The views in Task 5 only draw what it holds.

**Files:**
- Create: `src/Precept.Dashboard.Client/State/RunHistory.cs`
- Modify: `src/Precept.Dashboard.Client/State/RunsState.cs`, `RunView.cs`
- Modify: `src/Precept.Dashboard.Client/Catalog/ProjectRuns.cs`
- Modify: `src/Precept.Dashboard.Client/PageController.cs`, `Program.cs`
- Test: `tests/Precept.Tests/DashboardClientHistoryTests.cs` (new)

**Interfaces:**
- Consumes: the shared messages and command fields of Task 3; `ICommandChannel`, `RunsState`, `ProjectsState`, `ProjectRuns`, `PageController` (existing).
- Produces:
  - `RunView.Stored` (`bool`)
  - `RunsState.Forget(string id)`; `RunsState.Runs` ordered by start time, newest first
  - `RunHistory(ICommandChannel connection, RunsState runs)` with `MaxOpened` (8), `RetentionChoices`, `Changed`, `Runs`, `More`, `Loaded`, `ProjectFilter`, `RetentionDays`, `Kept`, `Problem`, `Has(string)`, `IsGone(string)`, `IsNow(RunView)`, `Latest(string projectId, string testId)`, `LatestVersion(string projectId)`, `FilterBy(string?)`, `LoadOlder()`, `Want(string runId)`, `SetRetention(int)`, `Apply(UiMessage)`, `Sync(bool showingRuns, string? selectedRun, string? openProject)`, `Clear()`
  - `ProjectRuns(ProjectsState projects, RunsState runs, RunHistory history)` with `Pending(string projectId, string testId)` (`string?`: the stored run to load)

- [ ] **Step 1: Write the failing tests**

Create `tests/Precept.Tests/DashboardClientHistoryTests.cs`. It follows `DashboardClientStateTests`: every message is built by the server's own `UiMessages` and read by the page's `PageMessages`, so a field the two sides name differently fails here.

```csharp
extern alias client;

using Precept.Dashboard;
using Precept.Dashboard.Projects;
using ICommandChannel = client::Precept.Dashboard.Client.Connection.ICommandChannel;
using PageMessages = client::Precept.Dashboard.Client.Wire.PageMessages;
using ProjectRuns = client::Precept.Dashboard.Client.Catalog.ProjectRuns;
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

        page.Receive(UiMessages.Settings(90, historyKept: false, "The run history could not be opened."));
        Check.Equal("done,going,refused", Now(), "with no history kept, the top list is all there is");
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
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `RunHistory` does not exist in the client.

- [ ] **Step 3: Stored runs join the page's runs**

In `src/Precept.Dashboard.Client/State/RunView.cs`, add after `Session`:

```csharp
    /// <summary>Opened from history rather than seen in this sitting: it is not a run that has just appeared.</summary>
    public bool Stored { get; set; }
```

In `src/Precept.Dashboard.Client/State/RunsState.cs`:

Replace the `Runs` property with:

```csharp
    /// <summary>
    /// The runs the dashboard has described, newest first by when they started. Not by when the page
    /// heard of them: a past run opened from history arrives last and is not the newest run.
    /// </summary>
    public IEnumerable<RunView> Runs =>
        Enumerable.Reverse(_order).Where(r => r.Session is not null).OrderByDescending(r => r.Session!.StartTime);
```

In `Apply(UiMessage)`, add a case after `SessionMessage`:

```csharp
            case StoredSessionMessage m:
            {
                var stored = GetOrAddRun(m.Session.Id);
                stored.Session = m.Session;
                stored.Stored = true;
                break;
            }
```

Add after `Clear`:

```csharp
    /// <summary>Drops a run the page no longer needs to hold, as a <c>removed</c> message does.</summary>
    public void Forget(string id)
    {
        if (_runs.Remove(id, out var removed))
        {
            _order.Remove(removed);
            FramesEnded?.Invoke(id, null);
            Changed?.Invoke();
        }
    }
```

- [ ] **Step 4: Write `RunHistory`**

Create `src/Precept.Dashboard.Client/State/RunHistory.cs`:

```csharp
using Precept.Dashboard.Client.Connection;

namespace Precept.Dashboard.Client.State;

/// <summary>
/// What the page knows of the past: the list of runs the dashboard keeps, the past runs the reader
/// opened, each open project's latest results, and the dashboard's settings. It asks for all of it,
/// and only when something on screen needs it: a page that opens is sent none of it.
/// </summary>
internal sealed class RunHistory(ICommandChannel connection, RunsState runs)
{
    /// <summary>Opened past runs held at once. Each can be thousands of results with their logs.</summary>
    public const int MaxOpened = 8;

    /// <summary>The retentions the settings menu offers; the dashboard takes no other.</summary>
    public static readonly IReadOnlyList<int> RetentionChoices = [30, 90, 180, 365];

    private readonly List<RunSummaryView> _runs = [];
    private readonly Dictionary<string, Dictionary<string, LatestResultView>> _latest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _latestVersions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _latestAsked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _asked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _gone = new(StringComparer.Ordinal);

    // Oldest opened first.
    private readonly List<string> _opened = [];
    private bool _listAsked;
    private int _generation = -1;

    public event Action? Changed;

    /// <summary>Past runs, newest first, under the current filter.</summary>
    public IReadOnlyList<RunSummaryView> Runs => _runs;

    /// <summary>The dashboard has older runs than the ones listed.</summary>
    public bool More { get; private set; }

    /// <summary>False until the first answer under the current filter: "no runs" and "not asked yet" look different.</summary>
    public bool Loaded { get; private set; }

    /// <summary>A project file whose runs alone are listed, or null for every project's.</summary>
    public string? ProjectFilter { get; private set; }

    public int RetentionDays { get; private set; } = 90;

    /// <summary>False when the dashboard could not open its store: runs are shown and not kept.</summary>
    public bool Kept { get; private set; } = true;

    public string? Problem { get; private set; }

    public bool Has(string runId) => _runs.Any(run => run.Id == runId);

    public bool IsGone(string runId) => _gone.Contains(runId);

    /// <summary>
    /// Whether a run the page holds belongs at the top, above history: one still going, one the
    /// dashboard refused, and one that was lost and is not in history yet. With no history kept,
    /// every run of this sitting does.
    /// </summary>
    public bool IsNow(RunView run)
    {
        if (run.Stored || run.Session is not { } session)
        {
            return false;
        }

        return !Kept || session.Status switch
        {
            SessionStatus.Running or SessionStatus.Rejected => true,
            SessionStatus.Disconnected => !Has(run.Id),
            _ => false,
        };
    }

    /// <summary>The test's newest stored result in a project, or null when the store has none or was not asked yet.</summary>
    public LatestResultView? Latest(string projectId, string testId) =>
        _latest.TryGetValue(projectId, out var results) ? results.GetValueOrDefault(testId) : null;

    /// <summary>Goes up when a project's stored results arrive, so the project page knows to redraw.</summary>
    public int LatestVersion(string projectId) => _latestVersions.GetValueOrDefault(projectId);

    public void FilterBy(string? projectPath)
    {
        var filter = string.IsNullOrEmpty(projectPath) ? null : projectPath;
        if (filter == ProjectFilter)
        {
            return;
        }

        ProjectFilter = filter;
        _runs.Clear();
        More = false;
        Loaded = false;
        _listAsked = false;
        Changed?.Invoke();
    }

    public void LoadOlder()
    {
        if (More && _runs.Count > 0)
        {
            connection.Send(new UiCommand("history", null, null, null, null, ProjectFilter, null) { Before = _runs[^1].StartTime });
        }
    }

    /// <summary>Asks for a past run in full, once per connection, unless the page holds it or knows it is gone.</summary>
    public void Want(string runId)
    {
        if (runs.Run(runId)?.Session is not null || _gone.Contains(runId) || !_asked.Add(runId))
        {
            return;
        }

        if (!connection.Send(new UiCommand("openRun", runId, null, null, null, null, null)))
        {
            _asked.Remove(runId);
        }
    }

    public void SetRetention(int days) =>
        connection.Send(new UiCommand("setRetention", null, null, null, null, null, null) { Days = days });

    public void Apply(UiMessage message)
    {
        switch (message)
        {
            case HistoryMessage m:
                // An answer to a filter the reader has since changed.
                if (m.ProjectPath != ProjectFilter)
                {
                    return;
                }

                if (m.Before is null)
                {
                    _runs.Clear();
                }

                _runs.AddRange(m.Runs.Where(run => !Has(run.Id)));
                More = m.More;
                Loaded = true;
                break;

            case HistoryChangedMessage:
                // Asked for again by the next Sync, and only by a page that is showing it.
                _listAsked = false;
                _latestAsked.Clear();
                break;

            case StoredSessionMessage m:
                _opened.Remove(m.Session.Id);
                _opened.Add(m.Session.Id);
                break;

            case RunGoneMessage m:
                _gone.Add(m.Id);
                break;

            case ProjectResultsMessage m:
                _latest[m.Id] = m.Results.ToDictionary(result => result.TestId, StringComparer.Ordinal);
                _latestVersions[m.Id] = LatestVersion(m.Id) + 1;
                break;

            case SettingsMessage m:
                RetentionDays = m.RetentionDays;
                Kept = m.HistoryKept;
                Problem = m.Problem;
                break;

            default:
                return;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Sends whatever what is on screen still lacks. Called after every redraw, so it must ask for
    /// each thing once: again only on a new connection, or when the dashboard says history changed.
    /// </summary>
    /// <param name="showingRuns">The Runs tab's list is on screen.</param>
    /// <param name="selectedRun">The run picked on the Runs tab, if any.</param>
    /// <param name="openProject">The project whose page is open, if any.</param>
    public void Sync(bool showingRuns, string? selectedRun, string? openProject)
    {
        if (!connection.IsOpen)
        {
            return;
        }

        // Every answer owed on the old connection died with it.
        if (connection.Generation != _generation)
        {
            _generation = connection.Generation;
            _listAsked = false;
            _asked.Clear();
            _latestAsked.Clear();
        }

        if (showingRuns && !_listAsked)
        {
            _listAsked = connection.Send(new UiCommand("history", null, null, null, null, ProjectFilter, null));
        }

        if (selectedRun is not null)
        {
            Want(selectedRun);
        }

        if (openProject is not null && _latestAsked.Add(openProject) &&
            !connection.Send(new UiCommand("projectResults", null, null, null, null, null, openProject)))
        {
            _latestAsked.Remove(openProject);
        }

        // The oldest opened goes first, but never the one on screen.
        while (_opened.Count > MaxOpened && _opened.FirstOrDefault(id => id != selectedRun) is { } oldest)
        {
            _opened.Remove(oldest);
            _asked.Remove(oldest);
            runs.Forget(oldest);
        }
    }

    /// <summary>The connection closed: the dashboard answers everything again on the next one.</summary>
    public void Clear()
    {
        _runs.Clear();
        _latest.Clear();
        _opened.Clear();
        _gone.Clear();
        More = false;
        Loaded = false;
        Changed?.Invoke();
    }
}
```

- [ ] **Step 5: A test's latest run may be a stored one**

In `src/Precept.Dashboard.Client/Catalog/ProjectRuns.cs`:

Change the constructor to `internal sealed class ProjectRuns(ProjectsState projects, RunsState runs, RunHistory history)`.

Replace `Latest` and the start of `StatusOf` with:

```csharp
    /// <summary>
    /// The test's latest run in this project, whoever started it: a run of a few tags leaves the others
    /// alone. Null when it has none, and also while its latest is a stored run the page has not been
    /// sent yet; <see cref="Pending"/> tells the two apart.
    /// </summary>
    public LatestRun? Latest(string projectId, string testId)
    {
        var held = Of(projectId).Select(r => r.Test(testId) is { } test ? new LatestRun(r, test) : null).FirstOrDefault(found => found is not null);
        if (history.Latest(projectId, testId) is not { } stored)
        {
            return held;
        }

        // What the page holds wins when it is that very run or a newer one: a run of this sitting is
        // not in the store until it ends, so it is newer than anything the store has.
        if (held is not null && (held.Run.Id == stored.RunId || held.Run.Session!.StartTime >= stored.RunStartTime))
        {
            return held;
        }

        return runs.Run(stored.RunId) is { Session: not null } run && run.Test(testId) is { } result ? new LatestRun(run, result) : null;
    }

    /// <summary>The stored run that holds the test's latest result and has yet to be sent to the page, or null.</summary>
    public string? Pending(string projectId, string testId) =>
        Latest(projectId, testId) is null && history.Latest(projectId, testId) is { } stored && !history.IsGone(stored.RunId)
            ? stored.RunId
            : null;

    public TestStatus StatusOf(string projectId, string testId)
    {
        if (Latest(projectId, testId) is not { } found)
        {
            // The dot needs the verdict, not the log: the store's summary is enough, and the whole
            // run is fetched only when the reader opens the test.
            return history.Latest(projectId, testId)?.Outcome switch
            {
                null => TestStatus.Idle,
                nameof(PreceptOutcome.Passed) => TestStatus.Passed,
                nameof(PreceptOutcome.Failed) => TestStatus.Failed,
                _ => TestStatus.Skipped,
            };
        }
```

(The rest of `StatusOf`, from `var (run, test) = (found.Run, found.Test);`, is unchanged.)

In `Signature`, add before `return hash.ToHashCode();`:

```csharp
        hash.Add(history.LatestVersion(projectId));
```

- [ ] **Step 6: Wire it into the page**

In `src/Precept.Dashboard.Client/Program.cs`, add after the `RunsState` registration:

```csharp
builder.Services.AddSingleton<RunHistory>();
```

`ProjectRuns` is registered by type, so its new parameter is resolved for it.

In `src/Precept.Dashboard.Client/PageController.cs`:

Add `RunHistory history` to the constructor's parameters, after `runs`.

In `Start`, add after `runs.Changed += schedule.Request;`:

```csharp
        history.Changed += schedule.Request;
```

In `OnMessage`, add after `projects.Apply(message);`:

```csharp
        history.Apply(message);
```

(`StoredSessionMessage` has no case in the `switch` there on purpose: `selection.Offer` is for a run that has just appeared, and a run the reader opened from history is already their pick.)

In `OnClosed`, add after `runs.Clear();`:

```csharp
        history.Clear();
```

In `SyncWatches`, add after `projectPage.Sync();`:

```csharp
        // What the page shows of the past is asked for, never pushed: the Runs list while it is on
        // screen, the run picked there, and the open project's latest results.
        var onRuns = router.Current is { Tab: PageTab.Live, Layout: LiveLayout.List };
        history.Sync(onRuns, onRuns ? selection.RunId : null, router.Current is { Tab: PageTab.Projects } ? router.Current.ProjectId : null);
```

- [ ] **Step 7: Run the tests**

Run: `dotnet build Precept.slnx && tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.DashboardClientHistoryTests or class:*.DashboardClientStateTests or class:*.DashboardClientCatalogTests or class:*.DashboardClientPageTests"`
Expected: PASS. Tests elsewhere that build a `ProjectRuns` or a `PageController` by hand need the new argument: give them `new RunHistory(channel, runs)` with the channel and runs they already have.

- [ ] **Step 8: Commit**

```bash
git add src/Precept.Dashboard.Client tests/Precept.Tests
git commit -m "feat: the page asks for the past it shows, and holds it"
```

---
### Task 5: What the reader sees

No rule lives in these files: each draws what `RunHistory`, `RunsState` and `ProjectRuns` already decided in Task 4. They are checked by building, by the page's security tests, and by looking at the real page.

**Files:**
- Create: `src/Precept.Dashboard.Client/Components/HistoryRow.razor`
- Modify: `src/Precept.Dashboard.Client/Components/LiveRuns.razor`, `TopBar.razor`, `SettingsMenu.razor`
- Modify: `src/Precept.Dashboard.Client/Catalog/LastRunView.razor`
- Modify: `src/Precept.Dashboard.Client/Attachments/ArtifactFiles.cs`, `ArtifactTile.razor`
- Modify: `src/Precept.Dashboard.Client/wwwroot/css/app.css`
- Test: `tests/Precept.Tests/DashboardClientHistoryTests.cs` (one test for `ArtifactFiles`), existing `DashboardClientSecurityTests`

**Interfaces:**
- Consumes: `RunHistory`, `RunView.Stored`, `ProjectRuns.Pending` (Task 4).
- Produces: `ArtifactFiles.IsMissing(string run, string path)`; the visible name **Runs**.

- [ ] **Step 1: The tab is called Runs**

In `src/Precept.Dashboard.Client/Components/TopBar.razor`, replace the link text `Live runs` with `Runs`, and the summary on `RunningCount` with:

```csharp
    /// <summary>Runs going now, shown on the Runs tab so a run is noticed from Projects.</summary>
```

- [ ] **Step 2: A row for a past run**

Create `src/Precept.Dashboard.Client/Components/HistoryRow.razor`:

```razor
@inject LiveSelection Selection

@*
    A past run in the Runs list. Drawn from the store's summary alone: the run itself is asked for
    only when the reader picks the row.
*@
<li class="card run-card history-row @(Selected ? "selected" : "")">
    <button type="button" class="run-select" aria-pressed="@(Selected ? "true" : "false")"
            @onclick="() => Selection.SelectRun(Run.Id)">
        <span class="run-name"><span class="dot @Status"></span>@Name</span>
        <span class="run-meta">
            <span class="chip env">@Run.Environment</span>
            <span class="faint">@Run.StartTime.ToLocalTime().ToString("MMM d, HH:mm")</span>
        </span>
        <span class="chips">
            @if (Run.Passed > 0)
            {
                <span class="chip pass">@Run.Passed passed</span>
            }
            @if (Run.Failed > 0)
            {
                <span class="chip fail">@Run.Failed failed</span>
            }
            @if (Run.Skipped > 0)
            {
                <span class="chip skip">@Run.Skipped skipped</span>
            }
            @if (!Run.Finished)
            {
                <span class="faint small">@(Run.Detail ?? "Did not finish")</span>
            }
        </span>
    </button>
</li>

@code {
    [Parameter, EditorRequired]
    public RunSummaryView Run { get; set; } = null!;

    [Parameter]
    public bool Selected { get; set; }

    // A run that did not finish is a failed run, as its card says while it is on the page.
    private string Status => !Run.Finished || Run.Failed > 0 ? "failed" : Run.Passed > 0 ? "passed" : "idle";

    // The project's file name, as the Grid names a run; the assembly for a run that could not tell.
    private string Name => string.IsNullOrEmpty(Run.ProjectPath)
        ? Run.Assembly
        : System.IO.Path.GetFileNameWithoutExtension(Run.ProjectPath.Replace('\\', '/').Split('/')[^1]);
}
```

If the build cannot find `RunSummaryView` or `LiveSelection`, add the `@using` that `RunCard.razor` or `_Imports.razor` uses for its neighbours; do not fully qualify in the markup.

- [ ] **Step 3: Runs going now above, history below**

In `src/Precept.Dashboard.Client/Components/LiveRuns.razor`:

Add after the other `@inject` lines:

```razor
@inject RunHistory History
@inject ProjectsState Projects
```

Replace the first code block's `var runs = Runs.Runs.ToList();` with:

```razor
    // Above: what is going on now. Below: what the dashboard keeps. A finished run of this sitting
    // is in the store within moments, and is history's from then on.
    var runs = Runs.Runs.Where(History.IsNow).ToList();
    var nothing = runs.Count == 0 && History.Loaded && History.Runs.Count == 0 && History.ProjectFilter is null;
```

Change the section's opening tag and title:

```razor
<section class="live-view @(nothing ? "no-runs" : "")" aria-label="Runs">
```

```razor
        <h1 class="page-title">Runs</h1>
```

Replace the block from `@if (runs.Count == 0)` through the closing `</section>` of the pane labelled `Runs` with:

```razor
        @if (nothing)
        {
            <div class="empty live-empty">
                <p>No runs yet. Start one from <a href="@Route.Projects.ToFragment()">Projects</a>, or run your tests as usual. Runs of the projects on your list appear here by themselves.</p>
            </div>
        }
        <section class="pane" aria-label="Runs">
            @if (runs.Count > 0)
            {
                <h2>Now</h2>
                <ol id="sessions" class="list">
                    @foreach (var r in runs)
                    {
                        <RunCard @key="r.Id" Run="r" Selected="r.Id == Selection.RunId" />
                    }
                </ol>
            }
            <div class="history-head">
                <h2>History</h2>
                <select aria-label="Show runs of" value="@(History.ProjectFilter ?? "")"
                        @onchange="e => History.FilterBy(e.Value as string)">
                    <option value="">All projects</option>
                    @foreach (var project in Projects.Projects.OrderBy(p => p.Facts?.Name ?? p.Path, StringComparer.OrdinalIgnoreCase))
                    {
                        <option value="@project.Path">@(project.Facts?.Name ?? project.Path)</option>
                    }
                </select>
            </div>
            @if (History.Problem is { } problem)
            {
                <div class="notice">@problem</div>
            }
            @if (History.Kept)
            {
                <ol id="history" class="list">
                    @foreach (var past in History.Runs)
                    {
                        <HistoryRow @key="past.Id" Run="past" Selected="past.Id == Selection.RunId" />
                    }
                </ol>
                @if (History.Loaded && History.Runs.Count == 0)
                {
                    <p class="faint small history-none">@(History.ProjectFilter is null ? "No past runs are kept yet." : "No past runs of this project are kept.")</p>
                }
                @if (History.More)
                {
                    <button type="button" class="btn ghost history-more" @onclick="History.LoadOlder">Show older runs</button>
                }
            }
        </section>
```

In the pane labelled `Tests`, replace:

```razor
            @if (run is not null)
            {
                <TestList Run="run" />
            }
```

with:

```razor
            @if (run is not null)
            {
                <TestList Run="run" />
            }
            else if (Selection.RunId is { } picked)
            {
                @* A past run is sent only when it is picked, so there is a moment with nothing to draw. *@
                <p class="faint small">@(History.IsGone(picked) ? "This run is no longer kept." : "Loading the run…")</p>
            }
```

Update the comment in `OnAfterRenderAsync` that says `"/" moves the cursor here while Live runs is on screen.` to say `Runs`.

In `src/Precept.Dashboard.Client/wwwroot/css/app.css`, add after the `.run-from` rules:

```css
.history-head { display: flex; align-items: center; justify-content: space-between; gap: 8px; margin-top: 12px; }
.history-head select { height: 28px; max-width: 60%; }
.history-more { margin-top: 8px; width: 100%; }
.history-none { padding: 4px 2px; }
```

- [ ] **Step 4: The Last run tab waits for a stored run**

In `src/Precept.Dashboard.Client/Catalog/LastRunView.razor`:

Add `@inject RunHistory History` after the existing `@inject`.

Replace:

```razor
@if (Runs.Latest(ProjectId, TestId) is not { } found)
{
    <div class="empty">This test hasn't run here yet.</div>
}
```

with:

```razor
@if (Runs.Latest(ProjectId, TestId) is not { } found)
{
    @* Its latest result may be in a run the dashboard keeps and this page has not been sent yet. *@
    <div class="empty">@(Runs.Pending(ProjectId, TestId) is null ? "This test hasn't run here yet." : "Loading the last run…")</div>
}
```

Add to the `@code` block:

```csharp
    // After the draw, not during it: asking is a command, and a draw must not send one.
    protected override void OnAfterRender(bool firstRender)
    {
        if (Runs.Pending(ProjectId, TestId) is { } run)
        {
            History.Want(run);
        }
    }
```

If `LiveComponent` already overrides `OnAfterRender`, call `base.OnAfterRender(firstRender);` first.

- [ ] **Step 5: A tile for a file that is gone**

Write the failing test first. In `tests/Precept.Tests/DashboardClientHistoryTests.cs`, add (with the `using` aliases the file needs for `ArtifactFiles`, following the aliases at its top):

```csharp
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
```

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `MissingFiles` does not exist.

In `src/Precept.Dashboard.Client/Attachments/ArtifactFiles.cs`, add at the end of the file:

```csharp
/// <summary>
/// The files the dashboard answered 404 for. A past run's screenshots and traces stay where the run
/// wrote them, and a clean build takes them: the tile then says so instead of offering to open nothing.
/// </summary>
internal sealed class MissingFiles
{
    private readonly HashSet<(string Run, string Path)> _missing = [];

    public bool Contains(string run, string path) => _missing.Contains((run, path));

    public void Note(string run, string path, int status)
    {
        if (status == 404)
        {
            _missing.Add((run, path));
        }
    }
}
```

In `ArtifactFiles`:

Add a field and a method:

```csharp
    private readonly MissingFiles _missing = new();
```

```csharp
    /// <summary>Whether the dashboard has already said it has no such file for this run.</summary>
    public bool IsMissing(string run, string path) => _missing.Contains(run, path);
```

In `FetchUrlAsync`, inside `if (fetched.Url is null)`, add as the first line `_missing.Note(run, path, fetched.Status);`. Do the same in `FetchTextAsync` inside `if (fetched.Text is null)`. In `TraceUrlAsync`, inside `if (!response.IsSuccessStatusCode)`, add `_missing.Note(run, path, (int)response.StatusCode);` first.

In `Say`, change the 404 text:

```csharp
                404 => "This file is no longer on disk.",
```

In `src/Precept.Dashboard.Client/Attachments/ArtifactTile.razor`:

Change the button's `disabled` and the sub line:

```razor
            disabled="@(_busy || Missing)" @onclick="OpenAsync">
```

```razor
            <span class="at-sub">
                @if (Missing)
                {
                    <span>No longer on disk</span>
                }
                else
                {
                    @Facts
                    @if (Artifact.Kind == ArtifactKind.Trace)
                    {
                        <Icon Name="external" Class="at-icon tiny" />
                    }
                }
            </span>
```

and add to the `@code` block:

```csharp
    // The path stays copyable beside the tile: the file may only have moved.
    private bool Missing => Files.IsMissing(RunId, Artifact.Path);
```

Add `class="at-tile @(Missing ? "missing" : "")"` to the `<li>`, and in `app.css` after the `.at-sub` rule:

```css
.at-tile.missing .at-open { opacity: 0.6; cursor: default; }
```

- [ ] **Step 6: How long runs are kept**

In `src/Precept.Dashboard.Client/Components/SettingsMenu.razor`:

Add `@inject RunHistory History` after the existing `@inject`, and after the `Open tests in` label (before the documentation link):

```razor
        @* The dashboard's, not this browser's: one store, however many pages are open on it. *@
        <label class="menu-field" for="retention-choice">
            <span>Keep runs for</span>
            <select id="retention-choice" value="@History.RetentionDays" disabled="@(!History.Kept)" @onchange="OnRetention">
                @foreach (var days in RunHistory.RetentionChoices)
                {
                    <option value="@days">@(days == 365 ? "1 year" : $"{days} days")</option>
                }
            </select>
        </label>
```

and to the `@code` block:

```csharp
    private void OnRetention(ChangeEventArgs e)
    {
        if (int.TryParse(e.Value as string, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var days))
        {
            History.SetRetention(days);
        }
    }
```

- [ ] **Step 7: Build and run the page's tests**

Run: `dotnet build Precept.slnx`
Expected: Build succeeded, 0 warnings.

Run: `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.DashboardClientSecurityTests or class:*.DashboardClientHistoryTests or class:*.DashboardClientPageTests or class:*.DashboardClientCatalogTests"`
Expected: PASS. The security tests read every `.razor` and `.cs` of the page; a failure there names the construct it refuses.

- [ ] **Step 8: Look at the real page**

A view has no test of its own, so this step is the check. Use a scratch address file so the dashboard under test is not your own:

```bash
export PRECEPT_DASHBOARD_FILE="$(mktemp -d)/dashboard.json"
dotnet run --project src/Precept.Dashboard -- --no-browser --port 5123
```

Open the printed link. Then, in this order, and note each result in the ledger:

1. **Projects → + Add folder**, add this repository's `tests` folder. Its card appears.
2. In another terminal run `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunRecordTests"` twice. Expected: the **Runs** tab shows each run under **Now** while it goes and under **History** once it ends, newest first.
3. Click a history row. Expected: its tests fill the Tests pane, and a test's log opens in the detail pane.
4. Pick this project in the **History** filter, then **All projects**. Expected: the list follows.
5. Stop the dashboard (Ctrl+C), run the suite subset once more, start the dashboard again and open the new link. Expected: **History** holds all three runs, including the one made while it was closed. The project's card shows its latest run. Open the project and a test: **Last run** shows its log after a moment.
6. **⚙ → Keep runs for**. Expected: it shows 90 days and can be changed; the choice survives a restart.

Stop the dashboard. If any expectation fails, fix the cause in the state class with a test that pins it, not in the markup alone.

- [ ] **Step 9: Commit**

```bash
git add src/Precept.Dashboard.Client tests/Precept.Tests
git commit -m "feat: the Runs tab shows history, and a past run opens like a live one"
```

---

### Task 6: Say what is now true

**Files:**
- Modify: `docs/site/dashboard.md` (rewritten)
- Modify: `docs/site/artifacts-and-logging.md` (one sentence)
- Modify: `docs/packages/Precept.Dashboard.md`, `src/Precept.Dashboard/Precept.Dashboard.csproj` (description)
- Modify: `.claude/CLAUDE.md`
- Modify: `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md`, `docs/superpowers/specs/2026-10-02-dashboard-azure-devops-pipelines-design.md`

**Interfaces:**
- Consumes: the behaviour of Tasks 1 to 5.
- Produces: documentation only.

The page is for someone who installed the tool and wants to use it. Write it plainly: short sentences, the reader's words, no internals. Every statement below is a fact the code now has; none may be softened into something the code does not do.

- [ ] **Step 1: Rewrite `docs/site/dashboard.md`**

Keep the file's title, `# Watching a run`, because other pages link to it. Rebuild the page in this order. A heading marked *kept* keeps its text as it is today, apart from the corrections listed under it; a heading marked *new* is written from the facts given.

1. **Opening paragraph and tab list** (*rewritten*). The page shows local test runs as they happen, keeps them, and runs tests for you. Two tabs: **Runs** (what is going now, and every run of the last 90 days) and **Projects**.
2. `## Install it` (*kept*).
3. `## Start it` (*kept*), with these corrections:
   - The paragraph about leaving it running says: your test project needs no changes and knows nothing about the dashboard; every local run leaves a record beside its built app; the dashboard finds the runs of the projects on its list.
   - Replace the paragraph that begins "A run is usually picked up within two seconds" with: a run is usually picked up within two seconds of starting; the first run from a build output folder the dashboard has not seen yet can take up to half a minute; runs that ended while the dashboard was closed are added to history when it next starts.
   - `### Keep it running` (*kept*): the bullet about runs kept in memory becomes "Runs are kept on disk for 90 days. See [History](#history)."
4. `## How it finds runs` (*new*, replaces what "What it costs a run" and "Switch it off" used to explain about connecting). Three short paragraphs:
   - Every local run writes a small record beside its built app and opens a pipe only your account can use. Link to [the run record](artifacts-and-logging.md#the-run-record).
   - The dashboard looks in the output folders of the projects on its list. A run of a project that is not on the list is not shown: add its folder under **Projects**.
   - A run on a build agent, or with `IsContinuousIntegration` set, opens no pipe. It is not followed live and appears in history when it ends.
5. `## Runs` (*new name for* `## What you see`). Its content:
   - **Now**: runs that are going, with live counts. A run started from **Projects** says so on its card.
   - **History**: every run the dashboard keeps, newest first, with its environment, start time and counts. The filter shows one project's runs. **Show older runs** loads more. A run that ended without finishing says so.
   - Clicking any run, going or past, shows its tests and, for a test, its log, failure and artifacts, in the same panes.
   - The existing bullets about **Tests** and **Detail** (*kept*), and `### Filtering tests` (*kept*).
   - The empty state: "No runs yet", and the pointer to [When a run does not appear](#when-a-run-does-not-appear).
6. `### History` (*new*), under `## Runs`:
   - Runs are kept in `~/.precept/dashboard.db`, which only you can read, for 90 days. **⚙ → Keep runs for** changes that to 30, 90, 180 days or a year. It is the dashboard's setting, not the browser's.
   - What is kept: each test's outcome, duration, failure and log, and the paths of its artifacts. Screenshots, videos and traces are not copied: they stay where the run wrote them. If one has been deleted since, for example by a clean build, its tile says "No longer on disk" and still offers the path.
   - If the file cannot be opened, the dashboard says why when it starts and on the **Runs** tab, shows runs while it is open and keeps none. A file that is not a database is kept as `dashboard.db.bak`. A file written by a newer dashboard is left alone.
   - A run written by a newer Precept than the dashboard reads is listed with "Written by a newer Precept" and no results. Update the tool.
7. `## Grid` (*kept*).
8. `## Projects` and everything under it (*kept*), with these corrections:
   - In "What a card shows", the **Latest run** row gains: "It is read from history, so it is still there after a restart."
   - In "The detail panel", where the **Last run** tab is described, add: "The last run may be from days ago; its log is loaded from history when you open the tab."
   - In "Artifacts", replace the paragraph that begins "The dashboard opens only files a run reported" with: the dashboard opens only files a run reported, for as long as it keeps that run and the file is still on disk.
   - "Where it keeps the list" (*kept*), with one added sentence: "A project's latest run is not in this file; it comes from history."
9. `## What it costs a run` (*kept as plan 3 left it*).
10. `## Security` (*kept*), with one added bullet: "**History** is one file, `~/.precept/dashboard.db`, readable only by you. It holds what your tests logged."
11. `## When a run does not appear` (*kept*), with two added rows in the first table:

```markdown
| **History** says it is unavailable | The dashboard could not open `~/.precept/dashboard.db`. The message says why. Runs are shown while the dashboard is open and not kept. |
| A past run's screenshot says "No longer on disk" | The file was deleted after the run, often by a clean build. History keeps the path, not the file. |
```

Then check every statement on the page against these, and correct any that disagree:

- The tab is called **Runs**, never "Live runs".
- Nothing says runs are kept in memory, are gone after a restart, or that the dashboard "remembers the last 20".
- Nothing says a run looks for, finds or connects to the dashboard.

Run: `grep -n "Live runs\|last 20\|in memory\|gone after a restart\|looks for the dashboard" docs/site/dashboard.md`
Expected: no output.

Run: `dotnet run --project eng/DocsBuilder`
Expected: exits 0. Other pages link to headings here (`#projects`, `#what-you-see`, `#what-it-costs-a-run`); a link the rename broke fails the build. `docs/site/browsers.md` links to `dashboard.md#what-you-see`: change it to `dashboard.md#runs`.

- [ ] **Step 2: The pages around it**

In `docs/site/artifacts-and-logging.md`, in the section "The run record", add one sentence where it says what reads the record: the dashboard copies a finished run's results into its own history, so a record that a clean build removes is not the end of the run.

Replace the last two paragraphs of `docs/packages/Precept.Dashboard.md` (from "It opens a link with a key") with:

```markdown
It opens a link with a key; the page opens only with that key. Add the folder that holds your test
projects, leave it running, and run your tests as usual. The dashboard finds the runs of the
projects on its list and keeps them for 90 days. A run knows nothing about it.

See [Watching a run](https://autom3tion.github.io/precept-docs/dashboard.html) for what it shows
and keeps, and
[Projects](https://autom3tion.github.io/precept-docs/dashboard.html#projects) for running tests from
it.
```

In `src/Precept.Dashboard/Precept.Dashboard.csproj`, the `<Description>` ends "Start it with `precept-dashboard`; local runs find it on their own." Replace that last sentence with "Start it with `precept-dashboard`; it finds the runs of the projects you list and keeps them." In the comment under `PackAsTool`, "and the suite finds it" becomes "and it finds the suite's runs".

Run: `grep -rn "find it on their own\|finds it on its own\|how to switch it off" docs src/Precept.Dashboard/Precept.Dashboard.csproj .github`
Expected: no output.

- [ ] **Step 3: `CLAUDE.md`**

In `.claude/CLAUDE.md`, in the "Load-bearing details" list, add this bullet after the one that begins "**The dashboard reaches a run; a run never reaches the dashboard.**":

```markdown
- **The dashboard's history is written from records, never from a connection.** `RunStore` is one SQLite file beside the address file (`dashboard.db`, owner-only, one connection under one lock), and `RunWatcher` writes a run into it at the one moment it already holds the run's whole record: when it settles the run. What a pipe carried is never stored, so what the store holds is what the run itself wrote down, and an artifact of a past run is served only if the record reported it under the folder its own header names. The same step heals a run that was followed live: a test that finished while a dashboard was mid-handshake is a row in the run's snapshot and in no message, and its result is in the record by the time the header says finished. Runs that ended while the dashboard was closed are imported at its first look and not put on the page; with no store (it could not be opened, or a newer dashboard wrote it) the watcher shows the newest twenty from their records as it did before, and nothing is kept. The page is sent none of the past unasked: `HistoryHub` answers `history`, `openRun`, `projectResults` and `setRetention`, and a past run goes to the one page that asked as a `storedSession` followed by the same `message` payloads a live run produces, because the page has one way of reading a run and it is the protocol's. `storedSession` is a kind of its own so the page does not take an old run for one that has just appeared. `RunStore.SchemaVersion` goes up only for a change an older dashboard would misread, and an older dashboard leaves a newer file alone rather than move it aside.
```

In the bullet that begins "**The dashboard runs projects, so its page needs a key.**", nothing changes.

In the "Commands" block at the top, nothing changes.

- [ ] **Step 4: The specs**

In `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md`, replace the status line at the top with:

```markdown
Status: **implemented** (plans 1 to 4: the record, the pipe, the switch, history). The Windows and
Linux cells of section 9 are still not run. Date: 2026-10-12.
```

In the same file, section 6.1 says the watcher uses the operating system's file notifications with a rescan. Add under that paragraph:

```markdown
*As built:* a scan every two seconds, and every tenth of a second for half a minute after the
dashboard starts a run. File notifications were not needed and are not used.
```

In `docs/superpowers/specs/2026-10-02-dashboard-azure-devops-pipelines-design.md`, under the heading `## 7. Open questions, in order`, add as the first paragraph:

```markdown
Questions 5 and 6 are answered by `2026-10-12-dashboard-connects-to-runs-design.md`, which is
implemented: local runs are kept, in the dashboard's own store (its section 6.3), and a run on a
build agent writes the same record a local run does (its section 5.1), which is what this part will
read.
```

- [ ] **Step 5: Final checks and commit**

Run: `dotnet build Precept.slnx && dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`
Expected: Build succeeded with 0 warnings; the suite passes.

Run: `dotnet run --project eng/DocsBuilder && eng/schema.sh --check && eng/set-version.sh --check`
Expected: all exit 0.

Run: `eng/verify-packages.sh`
Expected: passes. It installs the packed dashboard as a tool and starts it, which is the only check that the tool package carries SQLite's native library for this machine. If the dashboard starts there with "The run history ... could not be opened", the package is missing it: that is a failure of this plan, not a warning to pass over.

Run: `eng/dashboard-benchmark.sh`
Expected: PASS on the three limited conditions. The dashboard now writes each run to its store when the run ends, which the benchmark's timed runs include.

```bash
git add docs .claude/CLAUDE.md src/Precept.Dashboard/Precept.Dashboard.csproj
git commit -m "docs: the dashboard keeps runs, and the page is written around that"
```
