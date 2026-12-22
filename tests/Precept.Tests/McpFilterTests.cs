namespace Precept.Tests;

/// <summary>What the MCP server says a filter selects, measured against the tests that runs recorded.</summary>
[TestSuite("MCP filter")]
[TestCategory("unit")]
public class McpFilterTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    [Test("A filter is answered with the recorded tests it matches")]
    public async Task MatchesAreListed()
    {
        using var project = Suite();

        var answer = FilterTools.ValidateFilter("smoke and not slow", await project.LoadAsync());

        Check.Contains("VALID: smoke and not slow", answer, "the verdict on the syntax stays");
        Check.Contains("Matches 1 of 3 recorded tests", answer, "with what it selects");
        Check.Contains("- Pays (Shop.ShopTests.Pays)", answer, "by name");
        Check.False(answer.Contains("- Browses", StringComparison.Ordinal), "and nothing it leaves out");
        Check.False(answer.Contains("WARNING", StringComparison.Ordinal), "every term is known");
    }

    [Test("A misspelled tag is named, also where it silently excludes nothing")]
    public async Task UnknownTermIsNamed()
    {
        using var project = Suite();
        var context = await project.LoadAsync();

        var none = FilterTools.ValidateFilter("smokee", context);
        Check.Contains("Matches 0 of 3", none, "it parses, and runs nothing");
        Check.Contains("`smokee`", none, "the term to look at");
        Check.Contains("Recorded tags: slow, smoke", none, "and what it may have meant");

        var negated = FilterTools.ValidateFilter("smoke and not (slwo or name:Refund*)", context);
        Check.Contains("Matches 2 of 3", negated, "the count alone looks right");
        Check.Contains("`slwo`, `name:Refund*`", negated, "so the terms that did nothing are named");
        Check.False(negated.Contains("`smoke`", StringComparison.Ordinal), "and only those");
    }

    [Test("A class is matched by its name and by its full name, as in a run")]
    public async Task ClassNames()
    {
        using var project = new McpProject();
        McpResultsTests.Record(project, "aaa", Start,
        [
            McpResultsTests.Passed("Pays"),
            McpResultsTests.Passed("Nested") with { ClassName = "Shop.Outer+InnerTests" },
        ]);
        var context = await project.LoadAsync();

        Check.Contains("Matches 1 of 2", FilterTools.ValidateFilter("class:ShopTests", context), "the short name");
        Check.Contains("Matches 1 of 2", FilterTools.ValidateFilter("class:Shop.ShopTests", context), "the full name");
        Check.Contains("Matches 1 of 2", FilterTools.ValidateFilter("class:InnerTests", context), "a nested class goes by its own name");
    }

    [Test("Every run on disk counts, and a test is taken as it was last recorded")]
    public async Task AllRunsCount()
    {
        using var project = Suite();
        McpResultsTests.Record(project, "later", Start.AddMinutes(5), [McpResultsTests.Passed("Pays") with { Tags = ["checkout"] }]);
        var context = await project.LoadAsync();

        Check.Contains("Matches 1 of 3", FilterTools.ValidateFilter("checkout", context), "a filtered run does not hide the rest");
        Check.Contains("Matches 1 of 3", FilterTools.ValidateFilter("smoke", context), "and the tag Pays had before is gone");
    }

    [Test("With no recorded run the syntax is still answered, and nothing is claimed about tests")]
    public async Task NoRuns()
    {
        using var project = new McpProject();

        var answer = FilterTools.ValidateFilter("smoke", await project.LoadAsync());

        Check.Contains("VALID: smoke", answer, "the parser needs no run");
        Check.Contains("No run is recorded", answer, "why there is no list");
        Check.False(answer.Contains("Matches 0", StringComparison.Ordinal), "an unknown is not a zero");
    }

    [Test("A project that cannot be read does not cost the verdict")]
    public async Task UnreadableProject()
    {
        var answer = await FilterTools.ValidateAsync("smoke", Path.Combine(Path.GetTempPath(), "precept-no-such-project"));

        Check.Contains("VALID: smoke", answer, "the syntax was checked");
        Check.Contains("does not exist", answer, "and the path is the problem");
    }

    private static McpProject Suite()
    {
        var project = new McpProject();
        McpResultsTests.Record(project, "aaa", Start,
        [
            McpResultsTests.Passed("Pays") with { Tags = ["@smoke"] },
            McpResultsTests.Passed("Ships") with { Tags = ["smoke", "slow"] },
            McpResultsTests.Passed("Browses"),
        ]);

        return project;
    }
}
