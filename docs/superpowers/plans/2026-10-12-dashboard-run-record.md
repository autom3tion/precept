# Run Record and Option Renames Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Every Precept run leaves a record of itself on disk, the two dashboard-facing command line options get their final names, and the pipe the next plan depends on is proven to work.

**Architecture:** A run writes `PreceptRuns/<run id>/run.json` (a header, rewritten at the end) and `results.jsonl` (one line per finished test) beside the built app. The record's types and its reading and writing of JSON live in `Precept.Core` so the dashboard can share them; a `RunRecordWriter` in `Precept.TestPlatform` owns a queue and one writer task, so a test never waits for the disk. Nothing in the dashboard reads the record yet, and the existing dial-in is untouched.

**Tech Stack:** .NET 10, Microsoft.Testing.Platform 2.4.0, System.Text.Json, System.Threading.Channels, System.IO.Pipes (spike only).

**Spec:** `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md`

**This is plan 1 of 3 for that spec.** It covers the spec's work items 1 and 2 (section 12). Each plan leaves working software:

| Plan | Covers | Written when |
|---|---|---|
| 1. This one | The spike, the renames, the run record | Now |
| 2. The pipe | Run-side listener, dashboard watcher and run client, removal of the dial-in | After Task 1's findings are in the spec, since they choose the transport |
| 3. History | The run store, the Runs tab, the rewrite of `docs/site/dashboard.md` | After plan 2 |

## Global Constraints

- The record lives at `PreceptRuns/<run id>/` in the build output folder (`AppContext.BaseDirectory`). The location is fixed; there is no setting for it.
- Files are `run.json` and `results.jsonl`.
- The record is written on every run request, build agents included. Never for `--list-tests` or a discovery request.
- Log limits per test: 5,000 lines, 256,000 characters, 4,000 characters per line. Failure fields: 16,000 characters each. These are `DashboardFeed.MaxLogLines`, `MaxLogChars`, `MaxLineLength`, `MaxFailureFieldChars`; reuse them, do not restate the numbers.
- A run keeps the newest 20 record folders in its output folder.
- A test never waits for the disk. A failed write costs one warning and the tests carry on.
- No new setting. No new package: versions live in `Directory.Packages.props` and this plan adds none.
- New option names, exactly: `--precept-list-tests-json`, `--precept-tests-file`.
- The framework's own tests use `Check` from `tests/Precept.Tests/Assert.cs`, never Precept's assertions.
- Comments explain why, usually a platform constraint. No comment that restates the code.
- Do not bump `VersionPrefix`. Commit messages follow Conventional Commits.
- `dotnet test` takes `--project <csproj>`, not a positional path.

Two things in this plan go beyond the spec's wording, both small:

- The header has a `missingResults` count: results that never reached `results.jsonl` because the queue was full or the disk failed. A record missing results has to be able to say so, the same reasoning as the reporting pipeline's dropped count.
- `run.json` is written with `OwnerOnlyFile.Write`, the repository's existing write-then-rename helper, which also makes it owner-only on Unix. That is stricter than the "ordinary permissions" the spec describes and saves a second atomic-write helper.

## Review Focus

1. **The output folder cannot be written when the run starts** (a read-only install, a path that is a file). Expected: the run starts with no record and one warning. Pinned in Task 4, `AnUnwritableFolderStartsNoRecord`.
2. **The disk stops accepting writes mid-run.** Expected: one warning, every test still gets its verdict, the header ends with `missingResults` set. Pinned in Task 4, `AFailingDiskCostsOneWarning`.
3. **A test logs far more than the limits, or fails with a huge message.** Expected: the record line stays bounded and says what was trimmed. Pinned in Task 4, `ALongLogIsTrimmed`.
4. **Names and log lines hold newlines, quotes and non-ASCII text.** Expected: still exactly one line per result, read back unchanged. Pinned in Task 3, `AResultIsOneLine`.
5. **The run was killed while writing a line.** Expected: a reader skips the half line and returns the rest. Pinned in Task 3, `AHalfWrittenLastLineIsSkipped`.

---

## File Structure

| File | Responsibility |
|---|---|
| `src/Precept.Core/Dashboard/RunRecord.cs` (new) | The record's types, file names, format version, and reading and writing of its JSON. Internal, namespace `Precept.Dashboard`, shared by `InternalsVisibleTo`. |
| `src/Precept.TestPlatform/Dashboard/RunRecordWriter.cs` (new) | Starts a record, queues results, writes them from one task, prunes old records, finishes the header. |
| `src/Precept.TestPlatform/PreceptTestFramework.cs` (modify) | Creates one run id per run request, starts and completes the writer, hands it each report. |
| `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs` (modify) | Takes the run id instead of making its own; `Trim` becomes internal so the writer shares it. |
| `src/Precept.TestPlatform/PreceptCommandLineProvider.cs` (modify) | The two renamed options. |
| `src/Precept.Dashboard/Projects/TestLister.cs`, `RunLauncher.cs` (modify) | Pass the new option names. |
| `tests/Precept.Tests/RunRecordTests.cs` (new) | The format: round trips, one line per result, half lines. |
| `tests/Precept.Tests/RunRecordWriterTests.cs` (new) | The writer: results, counts, limits, failures, pruning. |
| `docs/site/filtering.md`, `docs/site/artifacts-and-logging.md`, `.claude/CLAUDE.md` (modify) | The renamed options; what the new folder is. |

---

### Task 1: Prove the pipe (spike, throwaway)

This task produces an answer, not code that is kept. It needs a person for two steps: running as a second account, and running on Windows. Do everything else, then hand those steps over with the exact commands below.

**Files:**
- Create (outside the repository, not committed): `<scratch>/pipe-probe/pipe-probe.csproj`, `<scratch>/pipe-probe/Program.cs`
- Modify: `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md` (section 9, findings)

**Interfaces:**
- Consumes: nothing.
- Produces: a "Findings" subsection in the spec's section 9 that plan 2 is written from.

- [ ] **Step 1: Write the probe**

Use a scratch directory outside the repository, so the root `Directory.Build.props` does not apply.

`pipe-probe.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
</Project>
```

`Program.cs`:

```csharp
using System.IO.Pipes;

// Modes:
//   server <name>      listen with CurrentUserOnly, answer every connection with one line, for ever
//   crash <name>       listen, then die without cleaning up
//   client <name>      connect with CurrentUserOnly on the client side too
//   client-any <name>  connect without it, as a client that does not care who owns the pipe
var mode = args[0];
var name = args[1];

if (mode is "server" or "crash")
{
    await using var server = new NamedPipeServerStream(
        name,
        PipeDirection.InOut,
        maxNumberOfServerInstances: 1,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    Console.WriteLine($"listening on {name} as {Environment.UserName}, temp {Path.GetTempPath()}");

    if (mode == "crash")
    {
        Environment.FailFast("crashed on purpose");
    }

    while (true)
    {
        await server.WaitForConnectionAsync();
        Console.WriteLine("a client connected");
        await using (var writer = new StreamWriter(server, leaveOpen: true))
        {
            await writer.WriteLineAsync($"hello from {Environment.UserName}");
        }

        server.Disconnect();
    }
}

var options = mode == "client" ? PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly : PipeOptions.Asynchronous;
try
{
    await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, options);
    await client.ConnectAsync(2000);
    using var reader = new StreamReader(client);
    Console.WriteLine($"CONNECTED as {Environment.UserName}: {await reader.ReadLineAsync()}");
}
catch (Exception ex)
{
    Console.WriteLine($"REFUSED as {Environment.UserName}: {ex.GetType().Name}: {ex.Message}");
}
```

- [ ] **Step 2: Publish it**

Run: `dotnet publish <scratch>/pipe-probe -c Release -o <scratch>/pipe-probe/out`
Expected: `pipe-probe.dll` in `out`.

- [ ] **Step 3: Same account, this machine**

In one terminal: `dotnet <scratch>/pipe-probe/out/pipe-probe.dll server precept-run-probe1`
In another, twice: `dotnet <scratch>/pipe-probe/out/pipe-probe.dll client precept-run-probe1`
Expected: `CONNECTED` both times, which also shows a run can accept a second connection after the first disconnects. Record the result.

- [ ] **Step 4: What a crash leaves behind, this machine**

Run: `dotnet <scratch>/pipe-probe/out/pipe-probe.dll crash precept-run-probe2`
Then: `ls "$TMPDIR" | grep CoreFxPipe` (on macOS and Linux .NET keeps the socket file as `CoreFxPipe_<name>` in the temp folder).
Then: `dotnet <scratch>/pipe-probe/out/pipe-probe.dll client precept-run-probe2`
Then: `dotnet <scratch>/pipe-probe/out/pipe-probe.dll server precept-run-probe2` and stop it with Ctrl+C.

Record: whether the socket file is left behind, what the client reports against a dead server (it must be `REFUSED`, quickly, not a hang), and whether a new server can reuse the name.

- [ ] **Step 5: Another account (needs a person)**

Ask the person to run these and paste the output. Do not run `sudo` yourself.

macOS or Linux, with the server from Step 3 still running:

```bash
sudo -u nobody dotnet <scratch>/pipe-probe/out/pipe-probe.dll client-any precept-run-probe1
sudo -u nobody dotnet <scratch>/pipe-probe/out/pipe-probe.dll client precept-run-probe1
```

Windows, in a terminal, with a second local account named in place of `OtherUser`, after repeating Steps 2 to 4 there:

```powershell
runas /user:OtherUser "cmd /k dotnet <scratch>\pipe-probe\out\pipe-probe.dll client-any precept-run-probe1"
```

Expected on both systems: `REFUSED`. On macOS the temp folder is per-user, so the refusal may be "not found" and not "access denied"; record which.

- [ ] **Step 6: Write the findings into the spec**

Add a subsection `### Findings` at the end of section 9 of the spec, with one line per question and system:

```markdown
### Findings

Probed on <date> with .NET <version>.

| Question | macOS | Windows |
|---|---|---|
| Same account connects, and again after a disconnect | … | … |
| Another account is refused | … | … |
| A crashed run leaves a socket file | … | not applicable |
| A client against a dead run fails quickly | … | … |
| A new server can reuse a crashed run's name | … | … |

Decision: <the pipe as designed | the loopback fallback>, because <one sentence>.
```

Fill every cell from what was observed. If a cell cannot be filled because a step was not run, say "not run" in it and say so in the hand-off; do not guess.

- [ ] **Step 7: Commit**

```bash
git add docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md
git commit -m "docs: findings of the run pipe spike"
```

---

### Task 2: Rename the two options

**Files:**
- Modify: `src/Precept.TestPlatform/PreceptCommandLineProvider.cs`
- Modify: `src/Precept.TestPlatform/PreceptTestApplication.cs:74-75`
- Modify: `src/Precept.Dashboard/Projects/TestLister.cs:75,91`
- Modify: `src/Precept.Dashboard/Projects/RunLauncher.cs:127,324`
- Modify: `docs/site/filtering.md:24-29`
- Test: `tests/Precept.Tests/TestListingTests.cs`, `TestListerTests.cs`, `RunLauncherTests.cs`, `DashboardUxServerTests.cs`

**Interfaces:**
- Consumes: nothing.
- Produces: `PreceptCommandLineProvider.ListTestsJsonOption` (`"precept-list-tests-json"`), `PreceptCommandLineProvider.TestsFileOption` (`"precept-tests-file"`), `PreceptCommandLineProvider.ReadListTestsJson(ICommandLineOptions)`, `PreceptCommandLineProvider.ReadTestsFile(ICommandLineOptions)`.

- [ ] **Step 1: Write the failing test**

In `tests/Precept.Tests/TestListingTests.cs`, add inside the class:

```csharp
    [Test("The listing and test-id options carry the names the documentation gives them")]
    public void OptionNames()
    {
        Check.Equal("precept-list-tests-json", PreceptCommandLineProvider.ListTestsJsonOption, "the JSON form of --list-tests");
        Check.Equal("precept-tests-file", PreceptCommandLineProvider.TestsFileOption, "a file of test ids, and the name says so");
    }
```

In the same file, in `ListJsonNeedsListTests`, replace the three uses of `PreceptCommandLineProvider.ListJsonOption` with `PreceptCommandLineProvider.ListTestsJsonOption`, and change the test's title to `"--precept-list-tests-json without --list-tests is refused, and its help names the fields it writes"`.

- [ ] **Step 2: Run it to see it fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `'PreceptCommandLineProvider' does not contain a definition for 'ListTestsJsonOption'`.

- [ ] **Step 3: Rename in the provider**

In `src/Precept.TestPlatform/PreceptCommandLineProvider.cs`, replace the two constants:

```csharp
    /// <summary>The option name, used as <c>--precept-list-tests-json</c> on the command line.</summary>
    public const string ListTestsJsonOption = "precept-list-tests-json";

    /// <summary>The option name, used as <c>--precept-tests-file</c> on the command line.</summary>
    public const string TestsFileOption = "precept-tests-file";
```

Then, in the same file, rename every remaining use: `ListJsonOption` to `ListTestsJsonOption`, `TestsOption` to `TestsFileOption`, `ReadListJson` to `ReadListTestsJson`, `ReadTests` to `ReadTestsFile`, `ValidateListJson` to `ValidateListTestsJson`, `ValidateTests` to `ValidateTestsFile`. Be careful that `ListTestsOption` (the platform's `list-tests`) is a different constant and stays as it is.

In `src/Precept.TestPlatform/PreceptTestApplication.cs`, lines 74 and 75 become:

```csharp
                    PreceptCommandLineProvider.ReadListTestsJson(options),
                    PreceptCommandLineProvider.ReadTestsFile(options),
```

- [ ] **Step 4: Rename the literal option strings**

These two commands touch the dashboard's callers, the tests and the user documentation, and leave the spec alone. The second uses a lookahead so it cannot rename twice, and the leading `--` keeps it away from temp file names such as `precept-tests-{Guid}`.

```bash
grep -rl -- "--precept-list-json" src tests docs/site --include='*.cs' --include='*.md' | xargs perl -pi -e 's/--precept-list-json/--precept-list-tests-json/g'
grep -rlE -- "--precept-tests\b" src tests docs/site --include='*.cs' --include='*.md' | xargs perl -pi -e 's/--precept-tests(?!-file)\b/--precept-tests-file/g'
```

Then check nothing was missed:

Run: `grep -rnE -- "--precept-list-json|--precept-tests\b[^-]|ListJsonOption|[^a-zA-Z]TestsOption" src tests docs/site --include='*.cs' --include='*.md' | grep -v "/bin/\|/obj/"`
Expected: no output.

- [ ] **Step 5: Run the tests**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/TestListingTests/*"`
Expected: PASS.
Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/TestListerTests/*"`
Expected: PASS.
Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/RunLauncherTests/*"`
Expected: PASS.
Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardUxServerTests/*"`
Expected: PASS.

- [ ] **Step 6: Check the documentation still builds**

Run: `dotnet run --project eng/DocsBuilder`
Expected: exits 0. `docs/site/filtering.md` now shows `--precept-tests-file <file>` and `--precept-list-tests-json <file>` in its table and in both example commands.

- [ ] **Step 7: Commit**

```bash
git add -A src tests docs/site
git commit -m "feat: name the listing and test-id options for what they do"
```

---

### Task 3: The record's format

**Files:**
- Create: `src/Precept.Core/Dashboard/RunRecord.cs`
- Test: `tests/Precept.Tests/RunRecordTests.cs`

**Interfaces:**
- Consumes: `DashboardProtocol.Json`, `DashboardFailure`, `DashboardArtifact`, `OwnerOnlyFile.Write(string, Action<Stream>)`, `PreceptOutcome`, all already in `Precept.Core`.
- Produces, all `internal` in namespace `Precept.Dashboard`:
  - `enum RunRecordState { Running, Finished }`
  - `sealed record RunRecordHeader` with `Format`, `RunId`, `Pid`, `Pipe`, `PreceptVersion`, `ProjectPath`, `Assembly`, `Environment`, `TestCount`, `MaxParallelism`, `StartTime`, `ArtifactDirectory`, `State`, `EndTime`, `Passed`, `Failed`, `Skipped`, `Inconclusive`, `MissingResults`
  - `sealed record RunRecordResult` with `TestId`, `DisplayName`, `ClassName`, `Suite`, `Tags`, `Outcome`, `StartTime`, `EndTime`, `DurationMs`, `Attempts`, `MaxAttempts`, `SkipReason`, `Failure`, `Messages`, `Artifacts`
  - `static class RunRecord` with `FormatVersion`, `FolderName`, `HeaderFile`, `ResultsFile`, `void WriteHeader(string folder, RunRecordHeader header)`, `RunRecordHeader? TryReadHeader(string folder)`, `byte[] SerializeResult(RunRecordResult result)`, `IReadOnlyList<RunRecordResult> ReadResults(string folder)`

- [ ] **Step 1: Write the failing tests**

Create `tests/Precept.Tests/RunRecordTests.cs`:

```csharp
using System.Text;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Run record")]
[TestCategory("unit")]
public class RunRecordTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 9, 0, 0, TimeSpan.Zero);

    private static string NewFolder() => Directory.CreateTempSubdirectory("precept-run-record").FullName;

    private static RunRecordHeader Header() => new()
    {
        RunId = "run1",
        Pid = 42,
        PreceptVersion = "1.2.3",
        ProjectPath = "/src/Acme.Tests/Acme.Tests.csproj",
        Assembly = "Acme.Tests",
        Environment = "local",
        TestCount = 3,
        MaxParallelism = 4,
        StartTime = Start,
        ArtifactDirectory = "/src/Acme.Tests/bin/PreceptArtifacts",
    };

    private static RunRecordResult Result(string id, string name = "A test") => new()
    {
        TestId = id,
        DisplayName = name,
        ClassName = "Acme.CheckoutTests",
        Suite = "Checkout",
        Tags = ["smoke"],
        Outcome = PreceptOutcome.Passed,
        StartTime = Start,
        EndTime = Start.AddSeconds(1),
        DurationMs = 1000,
        Messages = ["Given a basket"],
    };

    private static void Append(string folder, params RunRecordResult[] results)
    {
        using var stream = new FileStream(Path.Combine(folder, RunRecord.ResultsFile), FileMode.Append);
        foreach (var result in results)
        {
            stream.Write(RunRecord.SerializeResult(result));
        }
    }

    [Test("A header written is the header read back")]
    public void AHeaderRoundTrips()
    {
        var folder = NewFolder();
        var finished = Header() with { State = RunRecordState.Finished, EndTime = Start.AddMinutes(1), Passed = 2, Failed = 1 };

        RunRecord.WriteHeader(folder, finished);

        Check.Equal(finished, RunRecord.TryReadHeader(folder), "every field survives the file");
    }

    [Test("A new header says it is running and which format wrote it")]
    public void AHeaderStartsAsRunning()
    {
        var header = Header();

        Check.Equal(RunRecordState.Running, header.State, "a record is of a run in progress until its end is written");
        Check.Equal(RunRecord.FormatVersion, header.Format, "a reader can tell a format it does not know");
        Check.True(header.Pipe is null, "no pipe is named until a run opens one");
    }

    [Test("The state is written as a word, not a number")]
    public void TheStateIsAWord()
    {
        var folder = NewFolder();

        RunRecord.WriteHeader(folder, Header());

        Check.Contains("\"state\":\"running\"", File.ReadAllText(Path.Combine(folder, RunRecord.HeaderFile)), "a person reading the file can tell what it says");
    }

    [Test("A folder with no header, or one that is not JSON, reads as no header")]
    public void AMissingOrBrokenHeaderIsNoHeader()
    {
        var empty = NewFolder();
        var broken = NewFolder();
        File.WriteAllText(Path.Combine(broken, RunRecord.HeaderFile), "{ not json");

        Check.True(RunRecord.TryReadHeader(empty) is null, "nothing was written");
        Check.True(RunRecord.TryReadHeader(broken) is null, "a file that cannot be parsed is not a record");
    }

    [Test("A result is one line, whatever its text holds")]
    public void AResultIsOneLine()
    {
        var folder = NewFolder();
        var awkward = Result("t1", "Оплата \"картой\"\nвторая строка") with { Messages = ["line one\nline two", "<b>&'+"] };

        var bytes = RunRecord.SerializeResult(awkward);
        Append(folder, awkward);
        var read = RunRecord.ReadResults(folder);

        Check.Equal(1, bytes.Count(b => b == (byte)'\n'), "one newline");
        Check.Equal((byte)'\n', bytes[^1], "and it ends the line");
        Check.Equal(1, read.Count, "one line is one result");
        Check.Equal(awkward.DisplayName, read[0].DisplayName, "the name comes back unchanged");
        Check.Equal("line one\nline two", read[0].Messages[0], "and so does a log line with a newline in it");
        Check.Equal("<b>&'+", read[0].Messages[1], "and markup-shaped text");
    }

    [Test("Results are read back in the order they were written")]
    public void ResultsKeepTheirOrder()
    {
        var folder = NewFolder();

        Append(folder, Result("a"), Result("b"), Result("c"));

        Check.Equal("a,b,c", string.Join(",", RunRecord.ReadResults(folder).Select(r => r.TestId)), "the order tests finished in");
    }

    [Test("A half-written last line is skipped and the rest is read")]
    public void AHalfWrittenLastLineIsSkipped()
    {
        var folder = NewFolder();
        Append(folder, Result("a"), Result("b"));
        var half = RunRecord.SerializeResult(Result("c"));
        using (var stream = new FileStream(Path.Combine(folder, RunRecord.ResultsFile), FileMode.Append))
        {
            stream.Write(half, 0, half.Length / 2);
        }

        var read = RunRecord.ReadResults(folder);

        Check.Equal("a,b", string.Join(",", read.Select(r => r.TestId)), "a run killed mid-line loses that line only");
    }

    [Test("A folder with no results file reads as no results")]
    public void NoResultsFileIsNoResults() =>
        Check.Equal(0, RunRecord.ReadResults(NewFolder()).Count, "a run that finished no test wrote no file");

    [Test("Results can be read while the run still has the file open")]
    public void ResultsAreReadableWhileBeingWritten()
    {
        var folder = NewFolder();
        using var writer = new FileStream(Path.Combine(folder, RunRecord.ResultsFile), FileMode.Append, FileAccess.Write, FileShare.Read);
        writer.Write(RunRecord.SerializeResult(Result("a")));
        writer.Flush();

        Check.Equal(1, RunRecord.ReadResults(folder).Count, "the dashboard reads a record the run is still appending to");
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `The type or namespace name 'RunRecordHeader' could not be found`.

- [ ] **Step 3: Write the format**

Create `src/Precept.Core/Dashboard/RunRecord.cs`:

```csharp
using System.Text.Json;

namespace Precept.Dashboard;

internal enum RunRecordState
{
    Running,
    Finished,
}

/// <summary>
/// <c>run.json</c>: what a run is and how it ended. Written when the run starts and once more when
/// it ends, so a header still saying <see cref="RunRecordState.Running"/> for a process that is gone
/// is a run that crashed.
/// </summary>
internal sealed record RunRecordHeader
{
    public int Format { get; init; } = RunRecord.FormatVersion;

    public string RunId { get; init; } = "";

    public int Pid { get; init; }

    /// <summary>The pipe a tool can connect to while the run is going, or null when the run opened none.</summary>
    public string? Pipe { get; init; }

    public string PreceptVersion { get; init; } = "";

    /// <summary>The project file the run was built from, or empty when it could not be told.</summary>
    public string ProjectPath { get; init; } = "";

    public string Assembly { get; init; } = "";

    public string Environment { get; init; } = "";

    public int TestCount { get; init; }

    public int MaxParallelism { get; init; }

    public DateTimeOffset StartTime { get; init; }

    /// <summary>
    /// Where this run's tests wrote their files. A project setting a reader does not load, and the
    /// only folder a reader should open an artifact from.
    /// </summary>
    public string ArtifactDirectory { get; init; } = "";

    public RunRecordState State { get; init; }

    public DateTimeOffset? EndTime { get; init; }

    public int Passed { get; init; }

    public int Failed { get; init; }

    public int Skipped { get; init; }

    public int Inconclusive { get; init; }

    /// <summary>Results the counts include and the results file does not: the disk failed, or fell behind.</summary>
    public int MissingResults { get; init; }
}

/// <summary>One line of <c>results.jsonl</c>: a finished test.</summary>
internal sealed record RunRecordResult
{
    public string TestId { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string ClassName { get; init; } = "";

    public string Suite { get; init; } = "";

    public IReadOnlyList<string> Tags { get; init; } = [];

    public PreceptOutcome Outcome { get; init; }

    public DateTimeOffset StartTime { get; init; }

    public DateTimeOffset EndTime { get; init; }

    public long DurationMs { get; init; }

    public int Attempts { get; init; } = 1;

    public int MaxAttempts { get; init; } = 1;

    public string? SkipReason { get; init; }

    public DashboardFailure? Failure { get; init; }

    public IReadOnlyList<string> Messages { get; init; } = [];

    public IReadOnlyList<DashboardArtifact> Artifacts { get; init; } = [];
}

/// <summary>
/// The record a run leaves beside the built app, in a folder a tool can find from what MSBuild says
/// about the project. The run writes it and never reads it; whatever shows runs reads it and never
/// writes it, which is why both sides share this one definition.
/// </summary>
internal static class RunRecord
{
    /// <summary>Raised only for a change an older reader would misread. A new field is not such a change.</summary>
    public const int FormatVersion = 1;

    public const string FolderName = "PreceptRuns";

    public const string HeaderFile = "run.json";

    public const string ResultsFile = "results.jsonl";

    public static void WriteHeader(string folder, RunRecordHeader header) =>
        OwnerOnlyFile.Write(Path.Combine(folder, HeaderFile), stream => JsonSerializer.Serialize(stream, header, DashboardProtocol.Json));

    public static RunRecordHeader? TryReadHeader(string folder)
    {
        try
        {
            return JsonSerializer.Deserialize<RunRecordHeader>(File.ReadAllBytes(Path.Combine(folder, HeaderFile)), DashboardProtocol.Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The result as one line, newline included, so an append is one write.</summary>
    public static byte[] SerializeResult(RunRecordResult result)
    {
        // The serializer escapes every control character, so the only newline is the one added here.
        var json = JsonSerializer.SerializeToUtf8Bytes(result, DashboardProtocol.Json);
        var line = new byte[json.Length + 1];
        json.CopyTo(line, 0);
        line[^1] = (byte)'\n';
        return line;
    }

    public static IReadOnlyList<RunRecordResult> ReadResults(string folder)
    {
        var path = Path.Combine(folder, ResultsFile);
        if (!File.Exists(path))
        {
            return [];
        }

        var results = new List<RunRecordResult>();

        // The run holds the file open for appending, so the reader must allow that or it cannot open it.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            try
            {
                if (JsonSerializer.Deserialize<RunRecordResult>(line, DashboardProtocol.Json) is { } result)
                {
                    results.Add(result);
                }
            }
            catch (JsonException)
            {
                // The last line of a run that was killed while writing it.
            }
        }

        return results;
    }
}
```

- [ ] **Step 4: Run the tests**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/RunRecordTests/*"`
Expected: PASS, 9 tests.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Core/Dashboard/RunRecord.cs tests/Precept.Tests/RunRecordTests.cs
git commit -m "feat: the format of a run's record on disk"
```

---

### Task 4: The record writer

**Files:**
- Create: `src/Precept.TestPlatform/Dashboard/RunRecordWriter.cs`
- Modify: `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs:799` (`Trim` becomes `internal`)
- Test: `tests/Precept.Tests/RunRecordWriterTests.cs`

**Interfaces:**
- Consumes: everything Task 3 produces; `PreceptTestReport`; `PreceptReportDiagnostic(string message, PreceptReportSeverity severity, CancellationToken cancellationToken)`; `DashboardFeed.Cut(string, int)`, `DashboardFeed.Trim(IReadOnlyList<string>)`, `DashboardFeed.MaxFailureFieldChars`; `RunOrigin.ProjectPath()`.
- Produces, `internal sealed class RunRecordWriter` in namespace `Precept.TestPlatform.Dashboard`:
  - `const int KeptRecords = 20`
  - `static RunRecordHeader HeaderFor(PreceptSettings settings, string runId, string assemblyName, int testCount, DateTimeOffset startTime)`
  - `static Task<RunRecordWriter?> StartAsync(RunRecordHeader header, string outputDirectory, PreceptReportDiagnostic diagnostic, Func<string, Stream>? openResults = null)`
  - `string Folder { get; }`
  - `void TestFinished(PreceptTestReport report, int maxAttempts)`
  - `Task CompleteAsync()`

- [ ] **Step 1: Write the failing tests**

Create `tests/Precept.Tests/RunRecordWriterTests.cs`:

```csharp
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using Precept.TestPlatform.Reporting;

namespace Precept.Tests;

[TestSuite("Run record writer")]
[TestCategory("unit")]
public class RunRecordWriterTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 9, 0, 0, TimeSpan.Zero);

    private sealed class Warnings
    {
        public List<string> Lines { get; } = [];

        public Task Report(string message, PreceptReportSeverity severity, CancellationToken cancellationToken)
        {
            lock (Lines)
            {
                Lines.Add(message);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>A results file on a disk with no room: it opens, and every write fails.</summary>
    private sealed class FullDisk : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => 0;

        public override long Position { get; set; }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("No space left on device");
    }

    private static string NewOutput() => Directory.CreateTempSubdirectory("precept-run-writer").FullName;

    private static RunRecordHeader Header(string runId = "run1") => new()
    {
        RunId = runId,
        Pid = 42,
        Assembly = "Acme.Tests",
        Environment = "local",
        TestCount = 3,
        StartTime = Start,
    };

    private static PreceptTestReport Report(
        string id,
        PreceptOutcome outcome = PreceptOutcome.Passed,
        IReadOnlyList<string>? messages = null,
        Exception? failure = null,
        IReadOnlyList<PreceptArtifact>? artifacts = null) => new()
    {
        TestId = id,
        DisplayName = $"Test {id}",
        ClassName = "Acme.CheckoutTests",
        SuiteName = "Checkout",
        MethodName = id,
        Outcome = outcome,
        StartTime = Start,
        EndTime = Start.AddSeconds(2),
        Duration = TimeSpan.FromSeconds(2),
        Categories = ["smoke", "checkout"],
        Attempts = 2,
        Messages = messages ?? [],
        Failure = failure,
        Artifacts = artifacts ?? [],
    };

    [Test("While the run is going, its header says running and its folder is named after the run")]
    public async Task ARunInProgressHasARunningHeader()
    {
        var output = NewOutput();

        var writer = await RunRecordWriter.StartAsync(Header("abc"), output, new Warnings().Report);

        Check.True(writer is not null, "a writable folder gets a record");
        Check.Equal(Path.Combine(output, RunRecord.FolderName, "abc"), writer!.Folder, "PreceptRuns/<run id> beside the app");
        Check.Equal(RunRecordState.Running, RunRecord.TryReadHeader(writer.Folder)!.State, "the header is on disk before the first test");

        await writer.CompleteAsync();
    }

    [Test("A finished run's record holds every result and a header with the counts")]
    public async Task AFinishedRunIsRecorded()
    {
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), new Warnings().Report))!;

        writer.TestFinished(Report("a"), maxAttempts: 3);
        writer.TestFinished(Report("b", PreceptOutcome.Failed, failure: new InvalidOperationException("boom")), maxAttempts: 1);
        writer.TestFinished(Report("c", PreceptOutcome.Skipped), maxAttempts: 1);
        writer.TestFinished(Report("d", PreceptOutcome.Inconclusive), maxAttempts: 1);
        await writer.CompleteAsync();

        var header = RunRecord.TryReadHeader(writer.Folder)!;
        var results = RunRecord.ReadResults(writer.Folder);

        Check.Equal(RunRecordState.Finished, header.State, "the end is written");
        Check.True(header.EndTime is not null, "with when it ended");
        Check.Equal("1/1/1/1", $"{header.Passed}/{header.Failed}/{header.Skipped}/{header.Inconclusive}", "and one of each outcome");
        Check.Equal(0, header.MissingResults, "nothing was lost");
        Check.Equal("a,b,c,d", string.Join(",", results.Select(r => r.TestId)), "every result, in order");
    }

    [Test("A result carries the test's suite, tags, attempts and failure")]
    public async Task AResultCarriesTheTestsFacts()
    {
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), new Warnings().Report))!;

        writer.TestFinished(Report("a", PreceptOutcome.Failed, ["Given a basket"], new InvalidOperationException("boom")), maxAttempts: 3);
        await writer.CompleteAsync();

        var result = RunRecord.ReadResults(writer.Folder).Single();

        Check.Equal("Checkout", result.Suite, "the suite");
        Check.Equal("smoke,checkout", string.Join(",", result.Tags), "the tags");
        Check.Equal(2, result.Attempts, "how many times it ran");
        Check.Equal(3, result.MaxAttempts, "out of how many");
        Check.Equal(2000L, result.DurationMs, "how long it took");
        Check.Equal(typeof(InvalidOperationException).FullName, result.Failure?.Type, "what it failed with");
        Check.Equal("boom", result.Failure?.Message, "and the message");
        Check.Equal("Given a basket", result.Messages.Single(), "and its log");
    }

    [Test("An artifact's path is recorded in full")]
    public async Task ArtifactPathsAreAbsolute()
    {
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), new Warnings().Report))!;

        writer.TestFinished(Report("a", artifacts: [new PreceptArtifact("shot.png", "Screenshot")]), maxAttempts: 1);
        await writer.CompleteAsync();

        var artifact = RunRecord.ReadResults(writer.Folder).Single().Artifacts.Single();

        Check.True(Path.IsPathRooted(artifact.Path), "a reader in another working directory can still find the file");
        Check.Equal("Screenshot", artifact.Description, "with its description");
    }

    [Test("A log past the limits is trimmed and a huge failure message is cut")]
    public async Task ALongLogIsTrimmed()
    {
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), new Warnings().Report))!;
        string[] log = [.. Enumerable.Range(0, DashboardFeed.MaxLogLines + 500).Select(i => $"line {i}")];
        var huge = new string('x', DashboardFeed.MaxFailureFieldChars * 3);

        writer.TestFinished(Report("a", PreceptOutcome.Failed, log, new InvalidOperationException(huge)), maxAttempts: 1);
        await writer.CompleteAsync();

        var result = RunRecord.ReadResults(writer.Folder).Single();

        Check.True(result.Messages.Count <= DashboardFeed.MaxLogLines + 1, "the newest lines, plus one saying what was left out");
        Check.Contains("trimmed", result.Messages[0], "the first line says so");
        Check.Equal($"line {log.Length - 1}", result.Messages[^1], "the end of the log is what is kept");
        Check.True(result.Failure!.Message.Length <= DashboardFeed.MaxFailureFieldChars + 1, "the failure is cut to its limit");
    }

    [Test("A disk that stops taking writes costs one warning and no test")]
    public async Task AFailingDiskCostsOneWarning()
    {
        var warnings = new Warnings();
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), warnings.Report, _ => new FullDisk()))!;

        writer.TestFinished(Report("a"), maxAttempts: 1);
        writer.TestFinished(Report("b", PreceptOutcome.Failed), maxAttempts: 1);
        writer.TestFinished(Report("c"), maxAttempts: 1);
        await writer.CompleteAsync();

        var header = RunRecord.TryReadHeader(writer.Folder)!;

        Check.Equal(1, warnings.Lines.Count, "said once, not once per test");
        Check.Contains("No space left on device", warnings.Lines[0], "with the reason");
        Check.Equal(RunRecordState.Finished, header.State, "the run still ends");
        Check.Equal("2/1", $"{header.Passed}/{header.Failed}", "the counts are still right");
        Check.Equal(3, header.MissingResults, "and the record says how many results it does not hold");
    }

    [Test("A folder that cannot be written starts no record and says so once")]
    public async Task AnUnwritableFolderStartsNoRecord()
    {
        var warnings = new Warnings();
        var notAFolder = Path.Combine(NewOutput(), "app.dll");
        await File.WriteAllTextAsync(notAFolder, "");

        var writer = await RunRecordWriter.StartAsync(Header(), notAFolder, warnings.Report);

        Check.True(writer is null, "the run carries on without a record");
        Check.Equal(1, warnings.Lines.Count, "and says why");
        Check.Contains("run record", warnings.Lines[0], "in words that name what is missing");
    }

    [Test("Starting a run keeps the newest 20 records, itself included")]
    public async Task OldRecordsArePruned()
    {
        var output = NewOutput();
        var root = Path.Combine(output, RunRecord.FolderName);
        for (var i = 0; i < 25; i++)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, $"old{i:00}"));
            folder.LastWriteTimeUtc = DateTime.UtcNow.AddHours(-100 + i);
        }

        var writer = (await RunRecordWriter.StartAsync(Header("new"), output, new Warnings().Report))!;
        await writer.CompleteAsync();

        string[] kept = [.. Directory.GetDirectories(root).Select(path => Path.GetFileName(path)!)];

        Check.Equal(RunRecordWriter.KeptRecords, kept.Length, "twenty folders");
        Check.True(kept.Contains("new"), "the run's own");
        Check.True(kept.Contains("old24"), "and the newest of the old ones");
        Check.False(kept.Contains("old05"), "but not the oldest");
    }

    [Test("The header for a run carries the run's facts")]
    public void TheHeaderCarriesTheRunsFacts()
    {
        var settings = new PreceptSettings
        {
            Environment = "dev",
            MaxParallelism = 6,
            ArtifactDirectory = Path.Combine(Path.GetTempPath(), "precept-tests"),
            IsContinuousIntegration = true,
        };

        var header = RunRecordWriter.HeaderFor(settings, "abc", "Acme.Tests", 12, Start);

        Check.Equal("abc", header.RunId, "the run's id");
        Check.Equal(System.Environment.ProcessId, header.Pid, "the process a reader can check is alive");
        Check.Equal("Acme.Tests", header.Assembly, "the assembly");
        Check.Equal("dev", header.Environment, "the environment");
        Check.Equal(12, header.TestCount, "how many tests are coming");
        Check.Equal(6, header.MaxParallelism, "how wide it runs");
        Check.Equal(settings.ArtifactDirectory, header.ArtifactDirectory, "where its tests write their files");
        Check.Equal(Start, header.StartTime, "when it started");
        Check.False(header.PreceptVersion.Contains('+', StringComparison.Ordinal), "the version without the commit suffix");
        Check.Equal(RunRecordState.Running, header.State, "and that it is running");
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `The type or namespace name 'RunRecordWriter' could not be found`.

- [ ] **Step 3: Let the writer share the feed's trimming**

In `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs`, change the declaration of `Trim` from `private static` to `internal static`:

```csharp
    /// <summary>The end of a log, within the limits, with a first line saying what was left out.</summary>
    internal static IReadOnlyList<string> Trim(IReadOnlyList<string> messages)
```

Nothing else in that method changes.

- [ ] **Step 4: Write the writer**

Create `src/Precept.TestPlatform/Dashboard/RunRecordWriter.cs`:

```csharp
using System.Reflection;
using System.Threading.Channels;
using Precept.Dashboard;
using Precept.TestPlatform.Reporting;

namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// Writes a run's record: the header when it starts, a line per finished test, and the header again
/// when it ends. A test thread only counts an outcome and makes one non-blocking write into a queue;
/// one task owns the file, so a slow or failing disk delays no test.
/// </summary>
/// <remarks>
/// Not an <see cref="IPreceptReporter"/>, for the reasons the dashboard feed is not: the reporting
/// pipeline does not exist when <c>Reporting:Enabled</c> is false, and the record is not optional.
/// </remarks>
internal sealed class RunRecordWriter
{
    public const int KeptRecords = 20;

    public const int QueueCapacity = 4096;

    // Wait with TryWrite, not DropWrite: both refuse to block the writer, but this pair says which
    // it did, and a record missing results has to be able to say so.
    private readonly Channel<(PreceptTestReport Report, int MaxAttempts)> _queue =
        Channel.CreateBounded<(PreceptTestReport, int)>(
            new BoundedChannelOptions(QueueCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    private readonly RunRecordHeader _header;
    private readonly PreceptReportDiagnostic _diagnostic;
    private readonly Func<string, Stream> _openResults;
    private readonly Task _pump;

    private int _passed;
    private int _failed;
    private int _skipped;
    private int _inconclusive;
    private int _missing;

    // Touched by the pump only, and by CompleteAsync once the pump has ended.
    private bool _writeFailed;

    private RunRecordWriter(RunRecordHeader header, string folder, PreceptReportDiagnostic diagnostic, Func<string, Stream> openResults)
    {
        _header = header;
        Folder = folder;
        _diagnostic = diagnostic;
        _openResults = openResults;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>The record's own folder, <c>PreceptRuns/&lt;run id&gt;</c> under the output folder.</summary>
    public string Folder { get; }

    public static RunRecordHeader HeaderFor(PreceptSettings settings, string runId, string assemblyName, int testCount, DateTimeOffset startTime)
    {
        var version = typeof(RunRecordWriter).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = version.IndexOf('+', StringComparison.Ordinal);

        return new RunRecordHeader
        {
            RunId = runId,
            Pid = System.Environment.ProcessId,
            PreceptVersion = plus < 0 ? version : version[..plus],
            ProjectPath = RunOrigin.ProjectPath(),
            Assembly = assemblyName,
            Environment = settings.Environment,
            TestCount = testCount,
            MaxParallelism = settings.MaxParallelism > 0 ? settings.MaxParallelism : System.Environment.ProcessorCount,
            StartTime = startTime,
            ArtifactDirectory = settings.ArtifactDirectory,
        };
    }

    /// <summary>
    /// Starts a record under <paramref name="outputDirectory"/>, or returns <see langword="null"/>
    /// after one warning when that folder cannot be written. Never throws for the disk: a run that
    /// cannot leave a record still runs.
    /// </summary>
    /// <param name="openResults">Opens the results file for appending; a test passes a stream that fails.</param>
    public static async Task<RunRecordWriter?> StartAsync(
        RunRecordHeader header,
        string outputDirectory,
        PreceptReportDiagnostic diagnostic,
        Func<string, Stream>? openResults = null)
    {
        try
        {
            var root = Path.Combine(outputDirectory, RunRecord.FolderName);
            Prune(root, KeptRecords - 1);

            var folder = Path.Combine(root, header.RunId);
            Directory.CreateDirectory(folder);
            RunRecord.WriteHeader(folder, header);

            return new RunRecordWriter(header, folder, diagnostic, openResults ?? OpenForAppend);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await WarnAsync(diagnostic, $"[Precept] The run record could not be started: {ex.Message} The run carries on without it.").ConfigureAwait(false);
            return null;
        }
    }

    public void TestFinished(PreceptTestReport report, int maxAttempts)
    {
        switch (report.Outcome)
        {
            case PreceptOutcome.Passed:
                Interlocked.Increment(ref _passed);
                break;
            case PreceptOutcome.Skipped:
                Interlocked.Increment(ref _skipped);
                break;
            case PreceptOutcome.Inconclusive:
                Interlocked.Increment(ref _inconclusive);
                break;
            default:
                Interlocked.Increment(ref _failed);
                break;
        }

        // The report is queued as it is; trimming its log is the pump's work, not a test thread's.
        if (!_queue.Writer.TryWrite((report, maxAttempts)))
        {
            Interlocked.Increment(ref _missing);
        }
    }

    /// <summary>Writes what is queued, then the header with how the run ended.</summary>
    public async Task CompleteAsync()
    {
        _queue.Writer.TryComplete();
        await _pump.ConfigureAwait(false);

        try
        {
            RunRecord.WriteHeader(Folder, _header with
            {
                State = RunRecordState.Finished,
                EndTime = DateTimeOffset.UtcNow,
                Passed = _passed,
                Failed = _failed,
                Skipped = _skipped,
                Inconclusive = _inconclusive,
                MissingResults = _missing,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Said only if the disk had not been reported already: one warning a run, not two.
            if (!_writeFailed)
            {
                await WarnAsync(_diagnostic, $"[Precept] The run record's end could not be written: {ex.Message}").ConfigureAwait(false);
            }
        }
    }

    /// <summary>Deletes all but the <paramref name="keep"/> most recently written folders under <paramref name="root"/>.</summary>
    internal static void Prune(string root, int keep)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var old in new DirectoryInfo(root).GetDirectories().OrderByDescending(folder => folder.LastWriteTimeUtc).Skip(keep))
        {
            try
            {
                old.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Something has a file in it open. The next run tries again.
            }
        }
    }

    internal static RunRecordResult ResultFrom(PreceptTestReport report, int maxAttempts) => new()
    {
        TestId = report.TestId,
        DisplayName = report.DisplayName,
        ClassName = report.ClassName,
        Suite = report.SuiteName,
        Tags = report.Categories,
        Outcome = report.Outcome,
        StartTime = report.StartTime,
        EndTime = report.EndTime,
        DurationMs = (long)report.Duration.TotalMilliseconds,
        Attempts = report.Attempts,
        MaxAttempts = maxAttempts,
        SkipReason = report.SkipReason,
        Failure = report.Failure is { } failure
            ? new DashboardFailure
            {
                Type = failure.GetType().FullName ?? failure.GetType().Name,
                Message = DashboardFeed.Cut(failure.Message, DashboardFeed.MaxFailureFieldChars),
                StackTrace = failure.StackTrace is { } trace ? DashboardFeed.Cut(trace, DashboardFeed.MaxFailureFieldChars) : null,
            }
            : null,
        Messages = DashboardFeed.Trim(report.Messages),
        Artifacts = [.. report.Artifacts.Select(a => new DashboardArtifact { Path = Path.GetFullPath(a.Path), Description = a.Description })],
    };

    // Others may read while the run appends: that is how a tool follows a run in progress.
    private static Stream OpenForAppend(string path) =>
        new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);

    private async Task PumpAsync()
    {
        Stream? stream = null;
        try
        {
            await foreach (var (report, maxAttempts) in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                // Still reading after a failure: a reader that walks away lets the queue fill, and
                // every later result would then be counted as one the queue had no room for.
                if (_writeFailed)
                {
                    Interlocked.Increment(ref _missing);
                    continue;
                }

                try
                {
                    stream ??= _openResults(Path.Combine(Folder, RunRecord.ResultsFile));
                    await stream.WriteAsync(RunRecord.SerializeResult(ResultFrom(report, maxAttempts))).ConfigureAwait(false);

                    // Per result, so a run that crashes has on disk every test it finished.
                    await stream.FlushAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _writeFailed = true;
                    Interlocked.Increment(ref _missing);
                    await WarnAsync(_diagnostic, $"[Precept] The run record stopped being written: {ex.Message} The run carries on.").ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (stream is not null)
            {
                try
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Closing a file on a failed disk fails too, and has already been reported.
                }
            }
        }
    }

    private static async Task WarnAsync(PreceptReportDiagnostic diagnostic, string message)
    {
        try
        {
            await diagnostic(message, PreceptReportSeverity.Warning, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A broken diagnostic sink must not turn a missing record into a failed run.
        }
    }
}
```

- [ ] **Step 5: Run the tests**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/RunRecordWriterTests/*"`
Expected: PASS, 9 tests.

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardFeedTests/*"`
Expected: PASS. `Trim` only changed its visibility.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.TestPlatform/Dashboard/RunRecordWriter.cs src/Precept.TestPlatform/Dashboard/DashboardFeed.cs tests/Precept.Tests/RunRecordWriterTests.cs
git commit -m "feat: a writer for the run record that never holds a test up"
```

---

### Task 5: Every run writes its record

**Files:**
- Modify: `src/Precept.TestPlatform/PreceptTestFramework.cs` (fields near line 38; `RunAsync` near 373-458; `PublishResultAsync` near 507-512; helpers near 596-645)
- Modify: `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs:102-136` (`Create` takes the run id)
- Modify: `tests/Precept.Tests/DashboardFeedTests.cs:95`
- Modify: `docs/site/artifacts-and-logging.md`, `.claude/CLAUDE.md`

**Interfaces:**
- Consumes: `RunRecordWriter.HeaderFor`, `RunRecordWriter.StartAsync`, `TestFinished`, `CompleteAsync` from Task 4.
- Produces: `DashboardFeed.Create(PreceptSettings settings, string runId, string assemblyName, int testCount, PreceptReportDiagnostic diagnostic, LiveViewRegistry? registry)`. The run id in `run.json` and the run id in the feed's `hello` are the same value, which plan 2 relies on.

- [ ] **Step 1: Write the failing test**

In `tests/Precept.Tests/DashboardFeedTests.cs`, find the call at line 95:

```csharp
            DashboardFeed.Create(settings, "Acme.Tests", 1, (_, _, _) => Task.CompletedTask, registry: null);
```

Replace it with a call that passes a run id:

```csharp
            DashboardFeed.Create(settings, "run-abc", "Acme.Tests", 1, (_, _, _) => Task.CompletedTask, registry: null);
```

- [ ] **Step 2: Run it to see it fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, an argument mismatch on `DashboardFeed.Create` (CS1503 or CS7036).

- [ ] **Step 3: The feed takes the run id**

In `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs`, change `Create`'s signature and the one line that made the id:

```csharp
    /// <summary>A feed for this run, or <see langword="null"/> on a build agent or when switched off.</summary>
    /// <param name="runId">The run's one id, the same the run record is written under.</param>
    public static DashboardFeed? Create(
        PreceptSettings settings,
        string runId,
        string assemblyName,
        int testCount,
        PreceptReportDiagnostic diagnostic,
        LiveViewRegistry? registry)
```

and inside the `HelloMessage` initializer:

```csharp
            RunId = runId,
```

- [ ] **Step 4: The framework starts, feeds and completes the writer**

In `src/Precept.TestPlatform/PreceptTestFramework.cs`:

Add a field beside `_dashboard`:

```csharp
    private RunRecordWriter? _record;
```

In `RunAsync`, replace the line that starts the dashboard:

```csharp
        _dashboard = await StartDashboardAsync(selected.Length, context.CancellationToken).ConfigureAwait(false);
```

with:

```csharp
        // One id for the run, wherever it is written down: the record on disk and the live feed
        // describe the same run, and whatever reads both matches them by it.
        var runId = Guid.NewGuid().ToString("N");
        _record = await StartRecordAsync(runId, selected.Length).ConfigureAwait(false);
        _dashboard = await StartDashboardAsync(runId, selected.Length, context.CancellationToken).ConfigureAwait(false);
```

In the same method's `finally` block, after `await CompleteDashboardAsync().ConfigureAwait(false);`, add:

```csharp
            await CompleteRecordAsync().ConfigureAwait(false);
```

In `PublishResultAsync`, replace the block that hands the report on:

```csharp
        if (_reports is not null || _dashboard is not null)
        {
            var report = BuildReport(test, result);
            _reports?.TestFinished(report);
            _dashboard?.TestFinished(report, test.MaxAttempts);
        }
```

with:

```csharp
        if (_reports is not null || _dashboard is not null || _record is not null)
        {
            var report = BuildReport(test, result);
            _reports?.TestFinished(report);
            _dashboard?.TestFinished(report, test.MaxAttempts);
            _record?.TestFinished(report, test.MaxAttempts);
        }
```

Change `StartDashboardAsync` to take and pass the id. Its signature becomes:

```csharp
    private async Task<DashboardFeed?> StartDashboardAsync(string runId, int testCount, CancellationToken cancellationToken)
```

and its call to `Create` becomes:

```csharp
            var feed = DashboardFeed.Create(
                _settings,
                runId,
                _testAssembly.GetName().Name ?? "tests",
                testCount,
                ReportAsync,
                _services.GetService<LiveViewRegistry>());
```

Add two methods beside `CompleteDashboardAsync`:

```csharp
    /// <summary>
    /// Starts the run's record, for a run and never for a discovery request: this is called from
    /// <see cref="RunAsync"/> only. A build agent writes one too. It is a file beside the app, and
    /// whatever collects a pipeline's results can pick it up.
    /// </summary>
    private async Task<RunRecordWriter?> StartRecordAsync(string runId, int testCount)
    {
        try
        {
            var header = RunRecordWriter.HeaderFor(_settings, runId, _testAssembly.GetName().Name ?? "tests", testCount, DateTimeOffset.UtcNow);
            return await RunRecordWriter.StartAsync(header, AppContext.BaseDirectory, ReportAsync).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The writer handles the disk itself. Anything else here would leave ExecuteRequestAsync,
            // which the platform treats as a crash, for a run that only failed to write a note.
            await ReportAsync($"[Precept] The run record could not be started: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
            return null;
        }
    }

    private async Task CompleteRecordAsync()
    {
        if (_record is not { } record)
        {
            return;
        }

        _record = null;

        try
        {
            await record.CompleteAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await ReportAsync($"[Precept] Closing the run record failed: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }
```

- [ ] **Step 5: Build and run the affected suites**

Run: `dotnet build Precept.slnx`
Expected: Build succeeded, 0 warnings.

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardFeedTests/*"`
Expected: PASS.

- [ ] **Step 6: Check a real run end to end**

The framework's own suite is a Precept run, so it is the subject.

```bash
rm -rf tests/Precept.Tests/bin/Debug/net10.0/PreceptRuns
tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --list-tests > /dev/null
ls tests/Precept.Tests/bin/Debug/net10.0/PreceptRuns
```

Expected: `ls` reports no such directory. Listing writes no record.

```bash
tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --treenode-filter "/*/*/RunRecordTests/*"
cat tests/Precept.Tests/bin/Debug/net10.0/PreceptRuns/*/run.json
wc -l tests/Precept.Tests/bin/Debug/net10.0/PreceptRuns/*/results.jsonl
```

Expected: one folder; `run.json` has `"state":"finished"`, `"passed":9`, `"failed":0`, `"missingResults":0`, a non-empty `projectPath` ending in `Precept.Tests.csproj`, and an `artifactDirectory`; `results.jsonl` has 9 lines.

```bash
PRECEPT_ISCONTINUOUSINTEGRATION=true tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --treenode-filter "/*/*/RunRecordTests/*"
ls tests/Precept.Tests/bin/Debug/net10.0/PreceptRuns | wc -l
```

Expected: `2`. A run that believes it is on a build agent writes a record as well.

- [ ] **Step 7: Document the folder**

In `docs/site/artifacts-and-logging.md`, add this section at the end of the file:

```markdown
## The run record

Every run also writes a small record of itself, in `PreceptRuns` next to the built test app, for
example `bin/Debug/net10.0/PreceptRuns`. Each run gets a folder there named after its run ID.

| File | What it holds |
| --- | --- |
| `run.json` | The run: its environment, start and end time, and how many tests passed, failed and were skipped. |
| `results.jsonl` | One line per finished test: its name, outcome, duration, attempts, failure, log and the paths of its files. |

The record is for tools that show runs. You do not need to read it or configure it.

- It is written on a build agent too.
- Listing tests with `--list-tests` writes none.
- A run keeps the newest 20 records in the folder and deletes older ones when it starts.
- A test's log is trimmed to its last 5,000 lines in the record. The TRX has the whole log.
- If the record cannot be written, the run prints one warning and carries on.
```

In `.claude/CLAUDE.md`, in the "Load-bearing details" list, add this bullet directly before the one that begins "**The dashboard feed is not a reporter.**":

```markdown
- **Every run leaves a record beside the app, and nothing in the run reads it.** `RunRecordWriter` writes `PreceptRuns/<run id>/run.json` and `results.jsonl` under `AppContext.BaseDirectory`: a fixed place, not a setting, so a tool finds it from what MSBuild says about a project without loading the project's settings — which is also why the header carries `ArtifactDirectory`. It is started in `RunAsync`, never for a discovery request, and on a build agent too. Like the feed it is not an `IPreceptReporter`: the pipeline does not exist when `Reporting:Enabled` is false. A test thread counts an outcome and makes one `TryWrite`; the pump trims the log, appends and flushes per result, so a crashed run has every finished test on disk, and after a failed write it keeps reading for the same reason the report dispatcher's pump does. The run id is made once in `RunAsync` and given to both the record and the feed. The types are internal in `Precept.Core` under `Precept.Dashboard`, shared the way the protocol records are; `RunRecord.FormatVersion` goes up only for a change an older reader would misread.
```

Run: `dotnet run --project eng/DocsBuilder`
Expected: exits 0.

- [ ] **Step 8: Run the whole suite**

Run: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`
Expected: PASS, no failures.

Run: `eng/schema.sh --check`
Expected: exits 0. No setting changed.

- [ ] **Step 9: Commit**

```bash
git add src/Precept.TestPlatform tests/Precept.Tests/DashboardFeedTests.cs docs/site/artifacts-and-logging.md .claude/CLAUDE.md
git commit -m "feat: every run leaves a record of itself beside the app"
```
