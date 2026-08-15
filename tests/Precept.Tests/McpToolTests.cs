using Precept.Mcp.Projects;
using Precept.Mcp.Tools;

namespace Precept.Tests;

/// <summary>
/// Covers what the MCP server's remaining tools answer: a filter checked before it is used, the
/// environment a run will resolve to, how wide it will actually go, and the cause behind a symptom.
/// </summary>
/// <remarks>
/// These answers are prose, and prose is not worth asserting word for word. What is asserted is the
/// part an agent acts on: the verdict, the value that won, the arithmetic, and — where a wrong
/// answer would be confidently wrong — that the rejected case is rejected.
/// </remarks>
[TestSuite("MCP tools")]
[TestCategory("unit")]
public class McpToolTests
{
    // The filter language. The parser is Core's, and is covered by TestFilterExpressionTests; what
    // is covered here is the answer built around it.

    [Test("A valid filter is accepted and echoed back parsed")]
    public void ValidFilter()
    {
        var answer = FilterTools.ValidateFilter("smoke and not slow");

        Check.Contains("VALID", answer, "the verdict comes first");
        Check.Contains("--precept-filter", answer, "and the answer shows how to use it");
    }

    [Test("A filter that does not parse is rejected with the parser's own reason")]
    public void InvalidFilter()
    {
        var answer = FilterTools.ValidateFilter("smoke and");

        Check.Contains("REJECTED", answer, "an expression ending in an operator cannot parse");
        Check.False(answer.Contains("VALID:", StringComparison.Ordinal), "and is not also called valid");
    }

    [Test("A leading '@' is rejected before parsing, because the platform eats it first")]
    public void LeadingAtIsRejected()
    {
        var answer = FilterTools.ValidateFilter("@smoke");

        Check.Contains("REJECTED (before parsing)", answer, "the platform reads a leading '@' as a response file");
        Check.Contains("response file", answer, "the answer names the mechanism rather than just refusing");
        Check.Contains("(@smoke)", answer, "and offers the parenthesised form, which is the same filter");
    }

    [Test("An '@' anywhere but the front is fine")]
    public void AtInsideAnExpressionIsFine()
    {
        var answer = FilterTools.ValidateFilter("smoke and not @slow");

        Check.Contains("VALID", answer, "only the first character is read as a response file");
    }

    [Test("An empty filter is refused rather than parsed")]
    public void EmptyFilter() =>
        Check.Contains("cannot be empty", FilterTools.ValidateFilter("   "), "there is nothing to check");

    // Environment resolution, replayed against a project on disk.

    [Test("With nothing selecting an environment the answer is the default")]
    public async Task EnvironmentDefaults()
    {
        using var project = new McpProject();

        var answer = ExplainTools.RenderEnvironment(await project.LoadAsync(), variable: McpProject.Machine());

        Check.Contains($"Resolves to **{PreceptSettings.DefaultEnvironment}**", answer, "nothing else supplied one");
        Check.Contains("normal case for the default environment", answer, "and a missing overlay is not a fault there");
    }

    [Test("precept.json is consulted, and its overlay reported as present")]
    public async Task EnvironmentFromSettings()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "Environment": "staging" }""")
            .File("precept.staging.json", "{}");

        var answer = ExplainTools.RenderEnvironment(await project.LoadAsync(), variable: McpProject.Machine());

        Check.Contains("Resolves to **staging**", answer, "the settings file named it");
        Check.Contains("precept.staging.json exists", answer, "and the overlay it loads is there");
    }

    [Test("The five sources are reported in precedence order, with the winner marked")]
    public async Task EnvironmentPrecedence()
    {
        using var project = new McpProject().File("precept.json", """{ "Environment": "staging" }""");

        var answer = ExplainTools.RenderEnvironment(
            await project.LoadAsync(),
            requestedEnvironment: "qa",
            variable: McpProject.Machine(("PRECEPT_ENVIRONMENT", "dev"), ("DOTNET_ENVIRONMENT", "prod")));

        Check.Contains("Resolves to **qa**", answer, "the command line outranks everything below it");
        Check.Contains("-> --precept-environment", answer, "and the winning source is marked in the list");
        Check.Contains("'dev'", answer, "the sources that lost are still shown, with what they said");
        Check.Contains("'staging'", answer, "the sources that lost are still shown, with what they said");
    }

    [Test("An environment whose overlay is missing is called out as the likely typo it is")]
    public async Task EnvironmentWithoutOverlay()
    {
        using var project = new McpProject();

        var answer = ExplainTools.RenderEnvironment(
            await project.LoadAsync(),
            variable: McpProject.Machine(("PRECEPT_ENVIRONMENT", "stagng")));

        Check.Contains("does NOT exist", answer, "there is no precept.stagng.json");
        Check.Contains("wrong target", answer, "which looks exactly like a working run against the wrong one");
    }

    [Test("A built runtimeconfig.json outranks the property it came from")]
    public async Task EnvironmentFromTheLastBuild()
    {
        using var project = new McpProject().Property("PreceptEnvironment", "qa");

        project.File(
            Path.Combine("bin", "Debug", McpProject.Framework, "Consumer.runtimeconfig.json"),
            $$"""
              { "runtimeOptions": { "configProperties": { "{{PreceptSettings.EnvironmentBuildProperty}}": "staging" } } }
              """);

        var answer = ExplainTools.RenderEnvironment(await project.LoadAsync(), variable: McpProject.Machine());

        Check.Contains("Resolves to **staging**", answer, "the run reads the built file, not the edited property");
        Check.Contains("PreceptEnvironment (built)", answer, "and the answer says which of the two it took");
    }

    // Parallelism. The point of the tool is the arithmetic, so that is what is asserted.

    [Test("With class scope the effective width is bounded by the number of classes")]
    public async Task ParallelismIsBoundedByUnits()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "MaxParallelism": 16 }""")
            .File("Checkout.feature", "Feature: Checkout")
            .File("Search.feature", "Feature: Search");

        var answer = ExplainTools.RenderParallelism(await project.LoadAsync(), processors: 4);

        Check.Contains("min(16, 2) = **2**", answer, "two features are two units, however high the limit");
        Check.Contains("Raising MaxParallelism above 2 will change nothing", answer, "which is the thing worth saying");
    }

    [Test("Hand-written suites are counted alongside features")]
    public async Task ParallelismCountsTestSuiteClasses()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "MaxParallelism": 8 }""")
            .File("Checkout.feature", "Feature: Checkout")
            .File("ApiTests.cs", "[TestSuite(\"Api\")]\npublic class ApiTests;")
            .File("DataTests.cs", "[TestSuite(\"Data\")]\npublic class DataTests;");

        var answer = ExplainTools.RenderParallelism(await project.LoadAsync(), processors: 4);

        Check.Contains("min(8, 3) = **3**", answer, "one feature and two [TestSuite] classes are three units");
    }

    [Test("Generated code-behind is not counted as a second unit")]
    public async Task ParallelismIgnoresGeneratedCodeBehind()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "MaxParallelism": 8 }""")
            .File("Checkout.feature", "Feature: Checkout")
            .File("Checkout.feature.cs", "[TestSuite(\"Checkout\")]\npublic partial class CheckoutFeature;");

        var answer = ExplainTools.RenderParallelism(await project.LoadAsync(), processors: 4);

        Check.Contains("min(8, 1) = **1**", answer, "a feature and its own code-behind are one unit, not two");
    }

    [Test("An unset limit is reported as the machine's core count")]
    public async Task ParallelismDefaultsToProcessorCount()
    {
        using var project = new McpProject().File("Checkout.feature", "Feature: Checkout");

        var answer = ExplainTools.RenderParallelism(await project.LoadAsync(), processors: 7);

        Check.Contains("MaxParallelism : 7", answer, "the default is Environment.ProcessorCount");
        Check.Contains("defaulted to", answer, "and the answer says it was defaulted rather than configured");
    }

    [Test("Test scope is explained as reaching the limit, with what it costs")]
    public async Task ParallelismUnderTestScope()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "ParallelScope": "Test", "MaxParallelism": 16 }""")
            .File("Checkout.feature", "Feature: Checkout");

        var answer = ExplainTools.RenderParallelism(await project.LoadAsync(), processors: 4);

        Check.Contains("full limit of 16", answer, "a unit is one test, so the class count stops bounding it");
        Check.Contains("FeatureContext", answer, "and what a scenario used to be able to leave for the next one");
    }

    // Provenance. Every answer built out of the server's own copy of Precept says so, because the
    // reader cannot otherwise tell whose rules they are reading.

    [Test("An answer names the Precept it was produced by")]
    public async Task AnswersNameTheirVersion()
    {
        using var project = new McpProject();

        var answer = ExplainTools.RenderEnvironment(await project.LoadAsync(), variable: McpProject.Machine());

        Check.Contains(PreceptVersions.Server, answer, "the version behind the answer is part of the answer");
        Check.Contains("could not be read", answer, "and an unrestored project is said to be uncompared, not assumed to match");
    }

    [Test("An answer about a project on another Precept says whose rules it is quoting")]
    public async Task AnswersDisclaimTheirVersionOnSkew()
    {
        var major = int.Parse(PreceptVersions.Server.Split('-')[0].Split('.')[0]) + 1;

        using var project = new McpProject().Restored($"{major}.0.0");

        var answer = ExplainTools.RenderParallelism(await project.LoadAsync(), processors: 4);

        Check.Contains($"{major}.0.0", answer, "the project's own version is named");
        Check.Contains("the project's version is what the run obeys", answer, "and which of the two decides");
    }

    [Test("An answer about a project on the same Precept says the two agree")]
    public async Task AnswersConfirmAgreement()
    {
        using var project = new McpProject().Restored(PreceptVersions.Server);

        var answer = ExplainTools.RenderParallelism(await project.LoadAsync(), processors: 4);

        Check.Contains("agrees with the project's", answer, "an answer that can be trusted should say so too");
    }

    [Test("A filter verdict names the parser that gave it")]
    public void FilterVerdictNamesItsParser()
    {
        Check.Contains(PreceptVersions.Server, FilterTools.ValidateFilter("smoke"), "a pass is a pass in this version");
        Check.Contains(PreceptVersions.Server, FilterTools.ValidateFilter("smoke and"), "and so is a rejection");
    }

    // Symptom lookup.

    [Test("A known symptom is mapped onto its cause")]
    public void FailureLookupFindsTheCause()
    {
        var answer = ExplainTools.ExplainFailure("The run finished but no tests were found.");

        Check.Contains("Feature files that compile to nothing", answer, "the classic green-and-empty run");
        Check.Contains("Fix:", answer, "an answer an agent can act on");
    }

    [Test("A symptom matching several causes returns all of them")]
    public void FailureLookupReturnsEveryMatch()
    {
        var answer = ExplainTools.ExplainFailure("every scenario is duplicated and runs twice");

        Check.Contains("Scenarios discovered twice", answer, "the cause of a duplicate");
        Check.Contains("cause(s) match", answer, "and the count of what matched");
    }

    [Test("An ordinary test failure is not given a framework explanation")]
    public void FailureLookupDeclinesToGuess()
    {
        var answer = ExplainTools.ExplainFailure("Expected status 200 but the response was 500.");

        Check.Contains("No known Precept failure mode matches", answer, "inventing a configuration cause here would mislead");
        Check.Contains("precept_diagnose_project", answer, "and the answer points at the check that would settle it");
    }

    [Test("An empty symptom asks for one rather than matching everything")]
    public void FailureLookupNeedsASymptom() =>
        Check.Contains("Describe the failure", ExplainTools.ExplainFailure(""), "there is nothing to match against");
}
