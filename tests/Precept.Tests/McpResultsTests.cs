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
        Record(project, "aaa", Start, [Failed("Pays $(whoami) \"now\"", "no")]);

        Check.Contains("--precept-filter \"class:Shop.ShopTests\"", await RenderAsync(project, test: "Pays"), "its class is used instead");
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

    private static async Task<string> RenderAsync(McpProject project, string? test = null, string? run = null, bool running = false) =>
        ResultsTools.Render(await project.LoadAsync(), test, run, _ => running);

    private static RunRecordResult Passed(string name) => new()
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

    private static void Record(
        McpProject project,
        string runId,
        DateTimeOffset start,
        RunRecordResult[] results,
        string configuration = "Debug",
        RunRecordState state = RunRecordState.Finished,
        int? testCount = null,
        int missing = 0,
        int format = RunRecord.FormatVersion)
    {
        var folder = Path.Combine(project.Root, "bin", configuration, McpProject.Framework, RunRecord.FolderName, runId);
        Directory.CreateDirectory(folder);
        RunRecord.WriteHeader(folder, new RunRecordHeader
        {
            Format = format,
            RunId = runId,
            Assembly = "Consumer",
            Environment = "local",
            StartTime = start,
            TestCount = testCount ?? results.Length,
            State = state,
            Passed = results.Count(r => r.Outcome == PreceptOutcome.Passed),
            Failed = results.Count(r => r.Outcome == PreceptOutcome.Failed),
            MissingResults = missing,
        });

        using var stream = File.Create(Path.Combine(folder, RunRecord.ResultsFile));
        foreach (var result in results)
        {
            stream.Write(RunRecord.SerializeResult(result));
        }
    }
}
