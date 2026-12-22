namespace Precept.Tests;

/// <summary>Step definitions that are wrong on purpose. Nothing here uses Reqnroll to run them.</summary>
[global::Reqnroll.Binding]
public class BrokenSteps
{
    [global::Reqnroll.Given("a step nobody awaits")]
    public async void Forgotten() => await Task.Yield();

    [global::Reqnroll.When("I use an {unheard} type")]
    public void Unknown(string value) => _ = value;

    [PoliteGiven("a cup of tea")]
    public void Polite()
    {
    }
}

public sealed class PoliteGivenAttribute(string what) : global::Reqnroll.GivenAttribute("please, " + what);

/// <summary>
/// What the MCP server says about Gherkin steps, read out of the built fixtures assembly the way it
/// is read out of a consumer's. Reqnroll does the matching; what is covered is that it is given
/// what it would have seen in a run.
/// </summary>
[TestSuite("MCP steps")]
[TestCategory("unit")]
public class McpStepsTests
{
    [Test("A sentence finds its definition, with the method and the source line")]
    public async Task FindsDefinition()
    {
        using var project = Shop();

        var answer = await FindAsync(project, "Given I have 5 apples");

        Check.Contains("MATCH", answer, "the verdict");
        Check.Contains("I have {int} apples", answer, "the expression");
        Check.Contains("ShopSteps.HaveApples(Int32 count)", answer, "the method");
        Check.True(Regex.IsMatch(answer, @"StepFixtures\.cs:\d+"), "and where it is, also for an async method: " + answer);
    }

    [Test("Arguments are matched by the project's own types, as in a run")]
    public async Task ProjectTypes()
    {
        using var project = Shop();

        Check.Contains("PickColour", await FindAsync(project, "When I pick the green one"), "an enum by its name");
        Check.Contains("TotalIs(", await FindAsync(project, "Then the total is £5"), "a named transformation");
        Check.Contains("PayBy", await FindAsync(project, "When I pay by invoice"), "a regular expression");
        Check.Contains("BasketHolds", await FindAsync(project, "Then the basket holds"), "a step that takes a table");
        Check.Contains("arguments do not fit", await FindAsync(project, "When I mark it purple"), "purple is no Colour");
    }

    [Test("A sentence bound under another keyword says which")]
    public async Task OtherKeyword()
    {
        using var project = Shop();

        var answer = await FindAsync(project, "Then a clean basket");

        Check.Contains("NO MATCH as Then", answer, "Reqnroll does not match across keywords");
        Check.Contains("matches as Given", answer, "and the method is there to be reused");
        Check.Contains("CleanBasket", await FindAsync(project, "a clean basket"), "with no keyword every one is tried");
    }

    [Test("A sentence that several definitions match is ambiguous, unless a scope decides")]
    public async Task Ambiguity()
    {
        using var project = Shop();

        var answer = await FindAsync(project, "Then the receipt is shown");
        Check.Contains("AMBIGUOUS as Then", answer, "a run fails on it");
        Check.Contains("ReceiptShown", answer, "one");
        Check.Contains("ShopSteps.Shown", answer, "and the other");

        Check.Contains("the scope decides", await FindAsync(project, "When I search"), "two scopes are not a fault");
    }

    [Test("A sentence with no definition gets the closest ones, so none is written twice")]
    public async Task ClosestDefinitions()
    {
        using var project = Shop();

        var answer = await FindAsync(project, "Given the basket is clean");

        Check.Contains("NO MATCH", answer, "nothing binds it");
        Check.Contains("a clean basket", answer, "but this one says the same");
    }

    [Test("The feature files are checked against the definitions, rows and scopes included")]
    public async Task FeatureFiles()
    {
        using var project = Shop().File("Features/Shop.feature", """
            Feature: Shop

            Background:
              Given a clean basket

            Scenario Outline: Apples
              Given I have <count> apples
              And I fly to <place>
              Then the receipt is shown

              Examples:
                | count | place    |
                | 1     | the moon |
                | many  | the moon |

            @web
            Scenario: Search
              When I search
              * I empty the basket

            Scenario: Unscoped search
              When I search
            """);

        var answer = await FindAsync(project);

        Check.Contains("## No definition (2)", answer, "the flight, and the row that is not a number");
        Check.Contains("Shop.feature:8  Given I fly to the moon", answer, "`And` takes the keyword above it");
        Check.Contains("Given I have many apples", answer, "each row is a step of its own");
        Check.Contains("## Ambiguous (1)", answer, "two definitions for the receipt");
        Check.Contains("## Outside its scope (1)", answer, "a search in neither scope");
        Check.Contains("Shop.feature:22", answer, "the untagged one");
        Check.False(answer.Contains("Shop.feature:4", StringComparison.Ordinal), "a step that is bound is no problem");
        Check.Contains("PickColour", answer[answer.IndexOf("## Not used", StringComparison.Ordinal)..], "a definition no feature file uses");
    }

    [Test("A binding Reqnroll rejects is reported first, and one that cannot be read is not passed over")]
    public async Task BrokenBindings()
    {
        using var project = Shop().Property("AssemblyName", "Precept.Tests");

        var answer = await FindAsync(project);
        var broken = answer[..answer.IndexOf("step definition(s)", StringComparison.Ordinal)];

        Check.Contains("BrokenSteps.Forgotten()", broken, "an async void method fails every scenario");
        Check.Contains("BrokenSteps.Unknown(", broken, "and so does an unknown parameter type");
        Check.Contains("[PoliteGivenAttribute] on BrokenSteps.Polite", broken, "its sentence is in the attribute's code");
        Check.False(answer.Contains("already", StringComparison.Ordinal), "an assembly the framework has too is no obstacle");
    }

    [Test("Definitions in another binding assembly count, and a missing one is named")]
    public async Task BindingAssemblies()
    {
        using var shared = Shop()
            .Property("AssemblyName", "Precept.Tests")
            .File("precept.json", """{ "Reqnroll": { "BindingAssemblies": [ "Precept.Tests.Fixtures" ] } }""");

        Check.Contains("ShopSteps.CleanBasket", await FindAsync(shared, "Given a clean basket"), "a shared library's steps");

        using var project = Shop()
            .File("precept.json", """{ "Reqnroll": { "BindingAssemblies": [ "Shared.Steps" ] } }""");

        Check.Contains("Shared.Steps", await FindAsync(project), "a run would fail to load it");
    }

    [Test("A project that is not built says how to build it")]
    public async Task NotBuilt()
    {
        using var project = new McpProject();

        Check.Contains("dotnet build", await FindAsync(project, "a clean basket"), "there is nothing to read yet");
    }

    [Test("Steps written after the last build are said to be missing")]
    public async Task StaleBuild()
    {
        using var project = Shop().File("Steps/NewSteps.cs", "// newer than any build");
        File.SetLastWriteTimeUtc(Path.Combine(project.Root, "Steps", "NewSteps.cs"), DateTime.UtcNow.AddMinutes(5));

        Check.Contains("NewSteps.cs", await FindAsync(project, "a new step"), "or the agent writes it a second time");
    }

    private static async Task<string> FindAsync(McpProject project, string? step = null) =>
        StepTools.Render(await project.LoadAsync(), step);

    /// <summary>A project whose built app is the fixtures assembly, where the test binary has it.</summary>
    private static McpProject Shop() =>
        new McpProject()
            .Property("AssemblyName", "Precept.Tests.Fixtures")
            .Property("OutputPath", AppContext.BaseDirectory);
}
