namespace Precept.Tests;

/// <summary>What the MCP server says about a run, read from records written the way a run writes them.</summary>
[TestSuite("MCP results")]
[TestCategory("unit")]
public class McpResultsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Test("A failed run lists its failures, with the test's own line and its files")]
    public async Task FailuresAreListed()
    {
        using var project = new McpProject();
        Record(project, "aaa", Start, [Passed("Browses"), Failed("Pays", "Expected 1 but got 2")]);

        var answer = await RenderAsync(project);

        Check.Contains("FAILED (1 failed, 1 passed", answer, "the verdict");
        Check.Contains("Expected 1 but got 2", answer, "the reason");
        Check.Contains("/src/ShopTests.cs:42", answer, "the test's line, not the assertion helper's");
        Check.Contains("/artifacts/pays.png", answer, "and what to look at");
        Check.False(answer.Contains("### Browses", StringComparison.Ordinal), "a passed test is only counted");
    }

    [Test("The newest run answers, whichever configuration it was")]
    public async Task NewestRunWins()
    {
        using var project = new McpProject();
        Record(project, "old", Start, [Failed("Pays", "old failure")]);
        Record(project, "new", Start.AddMinutes(5), [Passed("Pays")], configuration: "Release");

        var answer = await RenderAsync(project);

        Check.Contains("Run         : new", answer, "the later one, in Release");
        Check.Contains("no failures", answer, "with its own verdict");
        Check.Contains("- old", answer, "and the other can be asked for");
        Check.Contains("old failure", await RenderAsync(project, run: "ol"), "by the start of its ID");
    }

    [Test("A run of another project in the same output folder is left out")]
    public async Task OtherProjectsRunsAreLeftOut()
    {
        using var project = new McpProject();
        project.Above(Path.Combine("Other", "Other.csproj")).Above(Path.Combine("Copy", "Consumer.csproj"));
        string Above(params string[] path) => Path.Combine([project.RepositoryRoot, .. path]);

        Record(project, "older", Start.AddMinutes(-5), [Passed("Pays")]);
        Record(project, "mine", Start, [Passed("Pays")]);
        Record(project, "other", Start.AddMinutes(1), [Failed("Ships", "no van")], projectPath: Above("Other", "Other.csproj"));
        Record(project, "copy", Start.AddMinutes(2), [Failed("Ships", "no van")], projectPath: Above("Copy", "Consumer.csproj"));
        Record(project, "unknown", Start.AddMinutes(3), [Failed("Ships", "no van")], projectPath: "", assembly: "Other");

        var answer = await RenderAsync(project);
        Check.Contains("Run         : mine", answer, "the newest run of this project, not of the folder");
        Check.False(answer.Contains("- other", StringComparison.Ordinal), "and the others are not offered");
        Check.Contains("No run 'other'", await RenderAsync(project, run: "other"), "nor found by ID");
        Check.Contains("older", await RenderAsync(project, compareTo: "previous"), "nor compared with");
        Check.Equal(
            "Pays",
            string.Join(", ", ResultsTools.RecordedTests(await project.LoadAsync()).Select(t => t.DisplayName)),
            "a filter is matched against this project's tests only");
    }

    [Test("A run is kept when its project is unknown, was moved, or is reached through a link")]
    public async Task OwnRunsAreKept()
    {
        using var project = new McpProject();
        Record(project, "unknown", Start, [Passed("Pays")], projectPath: "");
        Check.Contains("Run         : unknown", await RenderAsync(project), "the same assembly, and nothing says otherwise");

        Record(project, "moved", Start.AddMinutes(1), [Passed("Pays")], projectPath: Path.Combine(project.RepositoryRoot, "Before", "Consumer.csproj"));
        Check.Contains("Run         : moved", await RenderAsync(project), "the folder was renamed since");

        if (!OperatingSystem.IsWindows())
        {
            // Creating a link needs a privilege on Windows.
            var link = Path.Combine(project.RepositoryRoot, "Link");
            Directory.CreateSymbolicLink(link, project.Root);
            Record(project, "linked", Start.AddMinutes(2), [Passed("Pays")], projectPath: Path.Combine(link, "Consumer.csproj"));
            Check.Contains("Run         : linked", await RenderAsync(project), "the same file by another path");
        }
    }

    [Test("One test's answer has its stack trace, its log and a filter that runs it")]
    public async Task OneTestInFull()
    {
        using var project = new McpProject();
        Record(project, "aaa", Start, [Passed("Browses"), Failed("Pays by card", "Expected 1 but got 2")]);

        var answer = await RenderAsync(project, test: "by card");

        Check.Contains("at Shop.Check.Equal", answer, "the whole stack");
        Check.Contains("POST /orders", answer, "the log");
        Check.Contains("--precept-filter \"name:Pays?by?card\"", answer, "and how to run it again");
        Check.True(
            TestFilterExpression.Parse("name:Pays?by?card").Matches(new TestFilterSubject("Pays by card", "ShopTests", "Shop.ShopTests")),
            "a filter that does select it");
    }

    [Test("A name a shell would read is not put into the command")]
    public async Task UnsafeNameIsNotInTheCommand()
    {
        using var project = new McpProject();
        const string Name = "[1431228] Pays $(whoami) \"now\"";
        Record(project, "aaa", Start, [Failed(Name, "no"), Failed("???", "no"), Failed("Two\nlines", "no")]);

        const string Filter = "name:?1431228??Pays???whoami???now?";
        Check.Contains($"--precept-filter \"{Filter}\"", await RenderAsync(project, test: "Pays"), "each such character is a wildcard");
        Check.True(
            TestFilterExpression.Parse(Filter).Matches(new TestFilterSubject(Name, "ShopTests", "Shop.ShopTests")),
            "and the filter still selects this test alone, not its whole class");

        const string Class = "--precept-filter \"class:Shop.ShopTests\"";
        Check.Contains(Class, await RenderAsync(project, test: "???"), "wildcards alone would match any short name");
        Check.Contains(Class, await RenderAsync(project, test: "Two\nlines"), "and none matches a line break");
    }

    [Test("A run that failed outside its tests is not called a pass")]
    public async Task RunFailureIsTheVerdict()
    {
        using var project = new McpProject();
        Record(project, "older", Start.AddMinutes(-5), [Passed("Pays")], failure: "[AfterSuite] threw: the tenant was not deleted");
        Record(project, "aaa", Start, [Passed("Pays")], failure: "[AfterSuite] threw: the tenant was not deleted");

        var answer = await RenderAsync(project);

        Check.Contains("FAILED OUTSIDE ITS TESTS (0 failed, 1 passed", answer, "the verdict");
        Check.Contains("the tenant was not deleted", answer, "and the reason");
        Check.Contains("0 failed, 1 passed, failed outside its tests", answer, "an earlier run says so in the list");
    }

    [Test("A test that left a Playwright trace says how to read it")]
    public async Task TraceCommands()
    {
        using var project = new McpProject();
        var trace = project.Trace("Shop.Pays", "trace.zip");
        project.Playwright("1.66.1");
        Record(project, "aaa", Start, [WithFiles(Failed("Pays", "no heading"), trace)]);

        var answer = await RenderAsync(project, test: "Pays");

        Check.Contains($"cli.js trace open {trace.Replace('\\', '/')}", answer, "the trace, with the app's own Playwright");
        Check.Contains("trace actions", answer, "what the browser did");
        Check.Contains("trace snapshot", answer, "and what was on the page");
        Check.Contains("cookies, tokens and typed passwords", answer, "with what to be careful about");
        Check.False(answer.Contains("Only one trace", StringComparison.Ordinal), "there is only the one");
        Check.Contains("how to read a Playwright trace", await RenderAsync(project), "the summary says where to ask");
    }

    [Test("The traces of several sessions are each named")]
    public async Task SeveralTraces()
    {
        using var project = new McpProject();
        project.Playwright("1.66.1");
        Record(project, "aaa", Start, [WithFiles(Failed("Pays", "no"), project.Trace("Pays", "trace-alice.zip"), project.Trace("Pays", "trace-bob.zip"))]);

        var answer = await RenderAsync(project, test: "Pays");

        Check.Contains("trace-alice.zip", answer, "one user's");
        Check.Contains("trace-bob.zip", answer, "and the other's");
        Check.Contains("Only one trace is open at a time", answer, "since the second replaces the first");
    }

    [Test("No trace command is given that could not work")]
    public async Task NoTraceCommands()
    {
        const string Command = "trace open";

        using (var project = new McpProject())
        {
            Record(project, "aaa", Start, [WithFiles(Failed("Pays", "no"), project.Trace("Pays", "trace.zip"))]);
            Check.False((await RenderAsync(project, test: "Pays")).Contains(Command, StringComparison.Ordinal), "the app has no Playwright");

            project.Playwright("1.58.0");
            Check.False((await RenderAsync(project, test: "Pays")).Contains(Command, StringComparison.Ordinal), "this one has no trace command");
        }

        using (var project = new McpProject())
        {
            project.Playwright("1.66.1");
            Record(project, "aaa", Start, [WithFiles(Failed("Pays", "no"), Path.Combine(project.Root, "gone", "trace.zip"))]);
            Check.False((await RenderAsync(project, test: "Pays")).Contains(Command, StringComparison.Ordinal), "the file was deleted");

            Record(project, "bbb", Start.AddMinutes(1), [Failed("Pays", "no")]);
            Check.False((await RenderAsync(project, test: "Pays")).Contains(Command, StringComparison.Ordinal), "there was only a screenshot");
        }
    }

    [Test("A trace's path is quoted for a shell, or left out")]
    public async Task TracePathsAreSafe()
    {
        using var project = new McpProject();
        project.Playwright("1.66.1");
        Record(project, "aaa", Start,
        [
            WithFiles(Failed("Spaces", "no"), project.Trace("a $(whoami) b", "trace.zip")),
            WithFiles(Failed("Quote", "no"), project.Trace("it's", "trace.zip")),
        ]);

        Check.Contains("$(whoami) b/trace.zip'", await RenderAsync(project, test: "Spaces"), "in single quotes, where nothing is run");
        Check.False(
            (await RenderAsync(project, test: "Spaces")).Contains("In PowerShell", StringComparison.Ordinal),
            "the program's own path needs no quotes");
        Check.False(
            (await RenderAsync(project, test: "Quote")).Contains("trace open", StringComparison.Ordinal),
            "a quote ends the argument in one shell or the other");
    }

    [Test("A Playwright in a folder with a space is quoted, and PowerShell is told how to start it")]
    public void QuotedProgram()
    {
        using var project = new McpProject();
        var app = Path.Combine(project.Root, "web app");
        var driver = Path.Combine("web app", ".playwright");
        project
            .File(Path.Combine(driver, "node", PlaywrightTrace.NodeFolder, PlaywrightTrace.NodeFile))
            .File(Path.Combine(driver, "package", "cli.js"))
            .File(Path.Combine(driver, "package", "package.json"), """{ "version": "1.66.1" }""");

        var text = new StringBuilder();
        PlaywrightTrace.Render(text, app, [new DashboardArtifact { Path = project.Trace("Pays", "trace.zip"), Description = "Playwright trace" }]);

        Check.Contains($"{PlaywrightTrace.NodeFile}' '", text.ToString(), "both paths in quotes");
        Check.Contains("In PowerShell, put & before each line", text.ToString(), "or it prints the path instead");
    }

    [Test("A name that several tests share asks which, failed ones first")]
    public async Task SeveralMatches()
    {
        using var project = new McpProject();
        Record(project, "aaa", Start, [Passed("Pays by card"), Failed("Pays by invoice", "no")]);

        var answer = await RenderAsync(project, test: "Pays");

        Check.Contains("2 tests match", answer, "neither is guessed");
        Check.True(
            answer.IndexOf("Paysbyinvoice", StringComparison.Ordinal) < answer.IndexOf("Paysbycard", StringComparison.Ordinal),
            "the failed one is the likelier");
        Check.Contains("No finished test", await RenderAsync(project, test: "Refunds"), "and an unknown one is said to be unknown");
    }

    [Test("A run whose process is gone is a crash, not a pass")]
    public async Task CrashedRun()
    {
        using var project = new McpProject();
        Record(project, "aaa", Start, [Passed("Browses")], state: RunRecordState.Running, testCount: 9);

        Check.Contains("DID NOT FINISH", await RenderAsync(project), "nothing failed, and it is still no success");
        Check.Contains("1 of 9", await RenderAsync(project), "with how far it got");
        Check.Contains("STILL RUNNING", await RenderAsync(project, running: true), "unless the process is there");
    }

    [Test("Results from before the last build say so")]
    public async Task StaleRun()
    {
        using var project = new McpProject();
        Record(project, "aaa", Start, [Failed("Pays", "no")]);
        project.File(Path.Combine("bin", "Debug", McpProject.Framework, "Consumer.dll"));
        var assembly = Path.Combine(project.OutputDirectory, "Consumer.dll");

        File.SetLastWriteTimeUtc(assembly, Start.UtcDateTime.AddMinutes(-1));
        Check.False((await RenderAsync(project)).Contains("built again", StringComparison.Ordinal), "the run used this build");

        File.SetLastWriteTimeUtc(assembly, Start.UtcDateTime.AddMinutes(1));
        Check.Contains("built again", await RenderAsync(project), "the run knows nothing of this build");
    }

    [Test("A failure every test shares is told once, and a long list is cut")]
    public async Task SharedFailure()
    {
        using var project = new McpProject();
        Record(project, "aaa", Start, [.. Enumerable.Range(1, ResultsTools.MaxFailures + 3).Select(i => Failed($"Test {i}", "the site is down"))]);

        var answer = await RenderAsync(project);

        Check.Equal(2, answer.Split("the site is down").Length, "once");
        Check.Contains("the same as \"Test 1\"", answer, "the rest refer to it");
        Check.Contains("and 3 more failed", answer, "what is left out is counted");
    }

    [Test("A long log keeps its end")]
    public async Task LongLog()
    {
        using var project = new McpProject();
        var log = Enumerable.Range(1, ResultsTools.MaxLogLines + 50).Select(i => $"line-{i}.").ToArray();
        Record(project, "aaa", Start, [Failed("Pays", "no") with { Messages = log }]);

        var answer = await RenderAsync(project, test: "Pays");

        Check.Contains(log[^1], answer, "where the failure is");
        Check.False(answer.Contains("line-50.", StringComparison.Ordinal), "and not its beginning");
        Check.Contains("of 250 lines", answer, "and it says so");
    }

    [Test("With no run on disk the answer is how to get one, and why it may be missing")]
    public async Task NoRuns()
    {
        using var project = new McpProject();
        project.File(Path.Combine("bin", "Debug", McpProject.Framework, RunRecord.FolderName, "broken", RunRecord.HeaderFile), "{ not json");

        var answer = await RenderAsync(project);

        Check.Contains("No run is recorded", answer, "a broken header is no run");
        Check.Contains("dotnet run --project", answer, "the command");
        Check.Contains("build agent", answer, "and the reason that surprises");
    }

    [Test("A run that ran nothing, or lost results, is not reported as good")]
    public async Task EmptyAndIncompleteRuns()
    {
        using var empty = new McpProject();
        Record(empty, "aaa", Start, []);
        Check.Contains("NO TESTS RAN", await RenderAsync(empty), "green and empty is the silent failure");

        using var lossy = new McpProject();
        Record(lossy, "aaa", Start, [Passed("Browses")], missing: 2);
        Check.Contains("2 result(s) could not be written", await RenderAsync(lossy), "a failure may be among them");
    }

    [Test("A record from a newer Precept is refused rather than misread")]
    public async Task NewerFormat()
    {
        using var project = new McpProject();
        Record(project, "aaa", Start, [Passed("Browses")], format: RunRecord.FormatVersion + 1);

        Check.Contains("Update Precept.Mcp", await RenderAsync(project), "and the way out is named");
    }

    [Test("A comparison sorts the tests by what changed since the other run")]
    public async Task ComparisonSortsByChange()
    {
        using var project = new McpProject();
        Record(project, "old", Start, [Passed("Browses"), Passed("Pays"), Failed("Refunds", "no refund"), Failed("Ships", "no van")]);
        Record(project, "new", Start.AddMinutes(5), [Passed("Browses"), Failed("Pays", "Expected 1 but got 2"), Passed("Refunds"), Failed("Ships", "no van"), Failed("Returns", "no label")]);

        var answer = await RenderAsync(project, compareTo: "previous");

        Check.Contains("Compared with: old", answer, "which run it is measured against");
        Check.Contains("ID       : Shop.ShopTests.Pays", Section(answer, "Newly failing (1)"), "a regression");
        Check.Contains("Expected 1 but got 2", Section(answer, "Newly failing (1)"), "told in full");
        Check.Contains("no label", Section(answer, "Failing, and not in the other run (1)"), "nothing says whether it ever passed");
        Check.Contains("Refunds", Section(answer, "Fixed (1)"), "failed, and passes now");
        Check.Contains("Ships", Section(answer, "Still failing (1)"), "neither fixed nor new");
        Check.False(answer.Contains("Browses", StringComparison.Ordinal), "what did not change is not listed");
        Check.Contains("Compared with: old", await RenderAsync(project, compareTo: "ol"), "a run can be named by the start of its ID");
    }

    [Test("A failed test that did not run again, or was skipped, is not called fixed")]
    public async Task NotRunIsNotFixed()
    {
        using var project = new McpProject();
        Record(project, "old", Start, [Passed("Browses"), Failed("Pays", "no"), Failed("Ships", "no van")]);
        Record(project, "new", Start.AddMinutes(5), [Passed("Ships") with { Outcome = PreceptOutcome.Skipped, SkipReason = "no van today" }]);

        var answer = await RenderAsync(project, compareTo: "previous");

        Check.False(answer.Contains("## Fixed", StringComparison.Ordinal), "nothing was shown to work");
        Check.Contains("no van today", Section(answer, "No longer decided (1)"), "a skip hides the failure");
        var absent = Section(answer, "Not in this run (2)");
        Check.Contains("not fixed", absent, "it says what absence means");
        Check.True(
            absent.IndexOf("Pays", StringComparison.Ordinal) < absent.IndexOf("Browses", StringComparison.Ordinal),
            "the one that failed comes first");
    }

    [Test("A test that needed a retry to pass is fixed with a caveat")]
    public async Task FixedOnRetry()
    {
        using var project = new McpProject();
        Record(project, "old", Start, [Failed("Pays", "no")]);
        Record(project, "new", Start.AddMinutes(5), [Passed("Pays") with { Attempts = 2, MaxAttempts = 3 }]);

        Check.Contains("attempt 2 of 3", Section(await RenderAsync(project, compareTo: "previous"), "Fixed (1)"), "it may be luck");
    }

    [Test("A comparison of runs that are not alike says so")]
    public async Task UnlikeRuns()
    {
        using var project = new McpProject();
        Record(project, "old", Start, [Passed("Pays")], state: RunRecordState.Running, testCount: 9, environment: "staging");
        Record(project, "new", Start.AddMinutes(5), [Passed("Pays")]);

        var answer = await RenderAsync(project, compareTo: "previous");
        Check.Contains("different environments", answer, "the difference may be the target's");
        Check.Contains("did not finish", answer, "the other run is not the whole suite");
        Check.Contains("Nothing changed", answer, "and with no change there is still an answer");

        Check.Contains("is the later of the two", await RenderAsync(project, run: "old", compareTo: "new"), "backwards, 'fixed' would mislead");
    }

    [Test("A comparison that cannot be made is not passed off as one")]
    public async Task NothingToCompare()
    {
        using var project = new McpProject();
        Record(project, "aaa", Start, [Failed("Pays", "Expected 1 but got 2")]);

        var first = await RenderAsync(project, compareTo: "previous");
        Check.Contains("no earlier run", first, "the first run has nothing before it");
        Check.Contains("Expected 1 but got 2", first, "its own results are still told");

        Check.Contains("No run 'zzz'", await RenderAsync(project, compareTo: "zzz"), "an unknown ID");
        Check.Contains("the same run", await RenderAsync(project, compareTo: "aaa"), "a run against itself");

        Record(project, "future", Start.AddMinutes(-5), [Passed("Pays")], format: RunRecord.FormatVersion + 1);
        Check.Contains("Update Precept.Mcp", await RenderAsync(project, compareTo: "previous"), "a format this server cannot read");
    }

    [Test("One test's answer says what it did in the other run")]
    public async Task OneTestCompared()
    {
        using var project = new McpProject();
        Record(project, "old", Start, [Passed("Pays")]);
        Record(project, "new", Start.AddMinutes(5), [Failed("Pays", "no"), Failed("Ships", "no van")]);

        Check.Contains("In old", await RenderAsync(project, test: "Pays", compareTo: "previous"), "the other run is named");
        Check.Contains(": Passed", await RenderAsync(project, test: "Pays", compareTo: "previous"), "with its outcome there");
        Check.Contains("not in that run", await RenderAsync(project, test: "Ships", compareTo: "previous"), "or its absence");
    }

    /// <summary>What is under one heading, so a test in the wrong section is not taken for the right one.</summary>
    private static string Section(string answer, string heading)
    {
        var parts = answer.Split($"## {heading}\n");
        Check.Equal(2, parts.Length, $"one section '{heading}' in:\n{answer}");
        return parts[1].Split("\n## ")[0];
    }

    private static async Task<string> RenderAsync(
        McpProject project,
        string? test = null,
        string? run = null,
        bool running = false,
        string? compareTo = null) =>
        ResultsTools.Render(await project.LoadAsync(), test, run, compareTo, _ => running);

    internal static RunRecordResult Passed(string name) => new()
    {
        TestId = "Shop.ShopTests." + name.Replace(" ", "", StringComparison.Ordinal),
        DisplayName = name,
        ClassName = "Shop.ShopTests",
        Outcome = PreceptOutcome.Passed,
        DurationMs = 12,
    };

    private static RunRecordResult Failed(string name, string message) => Passed(name) with
    {
        Outcome = PreceptOutcome.Failed,
        Failure = new DashboardFailure
        {
            Type = "Precept.PreceptAssertionException",
            Message = message,
            StackTrace =
                "   at Shop.Check.Equal(Int32 a, Int32 b) in /src/Check.cs:line 7\n" +
                "   at Shop.ShopTests.Pays() in /src/ShopTests.cs:line 42",
        },
        Messages = ["POST /orders"],
        Artifacts = [new DashboardArtifact { Path = "/artifacts/pays.png", Description = "Screenshot" }],
    };

    private static RunRecordResult WithFiles(RunRecordResult result, params string[] traces) => result with
    {
        Artifacts = [.. traces.Select(path => new DashboardArtifact { Path = path, Description = "Playwright trace" })],
    };

    internal static void Record(
        McpProject project,
        string runId,
        DateTimeOffset start,
        RunRecordResult[] results,
        string configuration = "Debug",
        RunRecordState state = RunRecordState.Finished,
        int? testCount = null,
        int missing = 0,
        int format = RunRecord.FormatVersion,
        string environment = "local",
        string? projectPath = null,
        string assembly = "Consumer",
        string? failure = null)
    {
        var folder = Path.Combine(project.Root, "bin", configuration, McpProject.Framework, RunRecord.FolderName, runId);
        Directory.CreateDirectory(folder);
        RunRecord.WriteHeader(folder, new RunRecordHeader
        {
            Format = format,
            RunId = runId,
            ProjectPath = projectPath ?? project.ProjectFile,
            Assembly = assembly,
            Environment = environment,
            StartTime = start,
            TestCount = testCount ?? results.Length,
            State = state,
            Passed = results.Count(r => r.Outcome == PreceptOutcome.Passed),
            Failed = results.Count(r => r.Outcome == PreceptOutcome.Failed),
            MissingResults = missing,
            Failure = failure,
        });

        using var stream = File.Create(Path.Combine(folder, RunRecord.ResultsFile));
        foreach (var result in results)
        {
            stream.Write(RunRecord.SerializeResult(result));
        }
    }
}
