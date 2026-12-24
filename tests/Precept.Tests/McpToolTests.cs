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
        Check.Contains("precept_explain_secrets", answer, "secrets are in no overlay, and this is the tool that finds them");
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

    // Test data. The guide is prose and is not asserted as prose; what is asserted is the part that
    // is a claim about the project in front of it, and the naming convention, which an agent will
    // write a data file against.

    [Test("The guide stands on its own, with no project to read")]
    public void TestDataGuideNeedsNoProject()
    {
        var answer = TestDataTools.Render(context: null);

        Check.Contains("AddPreceptTestData", answer, "nothing works before the module is registered");
        Check.Contains("CopyToOutputDirectory", answer, "and the data files reach the run no other way");
        Check.Contains("PRECEPT_TESTDATA__", answer, "which is how a password stays out of the repository");
        Check.Contains(PreceptVersions.Server, answer, "the version behind the answer is part of the answer");
    }

    [Test("A type name is resolved to its set by the module's own convention")]
    public void TestDataSetNameFollowsTheConvention()
    {
        Check.Contains("`VehicleDto` gives `Vehicles`", TestDataTools.Render(null, "VehicleDto"), "a Dto suffix is dropped");
        Check.Contains("`TestUser` gives `Users`", TestDataTools.Render(null, "TestUser"), "and so is a Test prefix");
        Check.Contains("`Company` gives `Companies`", TestDataTools.Render(null, "Company"), "y after a consonant pluralises to ies");
        Check.Contains("TestDataSet", TestDataTools.Render(null, "Company"), "and the overrides a bare name cannot show are named");
    }

    [Test("Data files are reported with the environment overlay the run would look for")]
    public async Task TestDataFilesFollowTheEnvironment()
    {
        using var project = new McpProject().File("testdata.json", """{ "users": { "admin": {} } }""");

        var answer = TestDataTools.Render(
            await project.LoadAsync(),
            variable: McpProject.Machine(("PRECEPT_ENVIRONMENT", "staging")));

        Check.Contains("testdata.staging.json", answer, "each file is followed by its overlay for the resolved environment");
        Check.Contains("has not been built", answer, "and an unbuilt project is not accused of failing to copy anything");
    }

    [Test("A data file that never reached the output directory is the finding, not the data in it")]
    public async Task TestDataFileNotCopiedToOutput()
    {
        using var project = new McpProject()
            .File("testdata.json", """{ "users": { "admin": {} } }""")
            .Built();

        var answer = TestDataTools.Render(await project.LoadAsync(), variable: McpProject.Machine());

        Check.Contains("NOT in the output directory", answer, "which is where the run reads them from");
        Check.Contains("CopyToOutputDirectory=\"PreserveNewest\"", answer, "and the edit that fixes it");
    }

    [Test("A data file that was copied is not reported at all")]
    public async Task TestDataFileCopiedToOutput()
    {
        using var project = new McpProject()
            .File("testdata.json", """{ "users": { "admin": {} } }""")
            .Built("testdata.json");

        var answer = TestDataTools.Render(await project.LoadAsync(), variable: McpProject.Machine());

        Check.False(answer.Contains("NOT in the output directory", StringComparison.Ordinal),
            "a false positive here is acted on by an agent, so the silent case is the one that matters");
        Check.Contains("in the output directory — loaded", answer, "and the file is reported as loaded");
    }

    [Test("A configured file that does not exist is reported as adding nothing, not as an error")]
    public async Task TestDataConfiguredFileIsMissing()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "TestData": { "Files": [ "testdata.json", "vehicles.json" ] } }""")
            .File("testdata.json", "{}");

        var answer = TestDataTools.Render(await project.LoadAsync(), variable: McpProject.Machine());

        Check.Contains("vehicles.json", answer, "the settings named it, so the answer accounts for it");
        Check.Contains("not an error", answer, "a missing data file is how one environment carries data another does not");
    }

    [Test("A set written as an array is reported as the pool it can be")]
    public async Task TestDataArraySetIsAPool()
    {
        using var project = new McpProject().File(
            "testdata.json",
            """{ "users": { "admin": {}, "editor": {} }, "drivers": [ { "username": "one" }, { "username": "two" } ] }""");

        var answer = TestDataTools.Render(await project.LoadAsync(), variable: McpProject.Machine());

        Check.Contains("2 item(s): admin, editor", answer, "an object set is its keys");
        Check.Contains("array of 2", answer, "and an array is a candidate pool");
        Check.Contains("LeaseAsync", answer, "with the call that takes one from it");
    }

    [Test("A token nothing will expand is reported, and a registered one is not")]
    public async Task TestDataUnknownToken()
    {
        using var project = new McpProject()
            .File("testdata.json", """{ "vehicles": { "van": { "vin": "{{vin}}", "plate": "{{unqiue}}", "note": "\\{{literal}}" } } }""")
            .File("Startup.cs", """services.AddPreceptTestData(data => data.AddToken("vin", c => Vin.Generate()));""");

        var answer = TestDataTools.Render(await project.LoadAsync(), variable: McpProject.Machine());

        Check.Contains("{{unqiue}} is not a built-in token", answer, "the typo throws when a test reads that value");
        Check.Contains("{{vin}} is not built in; this project registers it", answer, "and the one the project added does not");
        Check.False(answer.Contains("{{unique}} is not", StringComparison.Ordinal), "a built-in token is not questioned");
        Check.False(answer.Contains("{{literal}}", StringComparison.Ordinal), "and an escaped \\{{ is text for the system under test, not a token");
    }

    [Test("A project that never registers the module is told so")]
    public async Task TestDataIsNotRegistered()
    {
        using var project = new McpProject().File("testdata.json", "{}");

        var answer = TestDataTools.Render(await project.LoadAsync(), variable: McpProject.Machine());

        Check.Contains("not called anywhere", answer, "the data files are read by nothing until it is");
    }

    // The module catalogue. The server references every module so that these answers come out of the
    // assemblies rather than out of a list someone kept up to date by hand — so what is asserted is
    // that the reflected parts are really reflected, not that a particular sentence was written.

    [Test("A module's settings keys and defaults are read from the settings type")]
    public void ModuleSettingsComeFromTheType()
    {
        var answer = ModuleTools.Render("Web", context: null);
        var defaults = new PreceptWebSettings();

        Check.Contains("\"Web\" section", answer, "the section name comes from PreceptSettings.SectionNameFor");
        Check.Contains($"Browser                      \"{defaults.Browser}\"", answer, "and the default from the type itself");
        Check.Contains($"TimeoutMilliseconds          {defaults.TimeoutMilliseconds}", answer, "not from a copy of it here");
    }

    [Test("A module's assertions are found by their shape, not listed by hand")]
    public void ModuleAssertionsAreReflected()
    {
        var answer = ModuleTools.Render("Api", context: null);

        Check.Contains("Subject<ApiResponse>", answer, "the subject an assertion extends is the grouping");
        Check.Contains("ToHaveStatusAsync", answer, "and the real method names are what an agent will call");
    }

    [Test("A module's screenplay surface is found by its shape, not listed by hand")]
    public void ModuleScreenplayIsReflected()
    {
        var answer = ModuleTools.Render("Screenplay", context: null);

        Check.Contains("Abilities   : BrowseTheWeb.In/InTheirOwnSession", answer, "what an actor is granted, and how");
        Check.Contains("Click.On", answer, "an interaction and the factory it is built through");
        Check.Contains("Reload.ThePage", answer, "including the single instance a parameterless one exposes");
        Check.Contains("Enter.The/TheSecret", answer, "both ways of typing, so the masking one is discoverable");
        Check.Contains("Do.On/OnThePage", answer, "and the escape hatch, which is what the list not being exhaustive rests on");
        Check.Contains("Questions   : Count.Of", answer, "and what an actor can be asked");
        Check.Contains("Text.Of, Texts.Of", answer, "one element or all of them");
        Check.Contains("On an actor : PageAsync, Sees", answer, "plus what the module hangs off Actor itself");
    }

    [Test("A module with no screenplay surface reports none")]
    public void ModulesWithoutScreenplaySaySoByOmission()
    {
        var answer = ModuleTools.Render("Api", context: null);

        Check.False(answer.Contains("Abilities", StringComparison.Ordinal), "the API module has no ability yet");
        Check.False(answer.Contains("On an actor", StringComparison.Ordinal), "and nothing on an actor");
    }

    [Test("Values the run computes are not reported as settings")]
    public void ModuleSettingsExcludeComputedValues()
    {
        var answer = ModuleTools.Render("TestPlatform", context: null);

        Check.Contains("MaxParallelism", answer, "a bound setting is listed");
        Check.False(answer.Contains("BasePath", StringComparison.Ordinal),
            "a read-only path belongs to whichever process is asking, and this one is the server");
        Check.False(answer.Contains("EnvironmentFilePath", StringComparison.Ordinal),
            "same for the file path derived from it");
    }

    [Test("A module a project has not taken up is reported as missing, not assumed")]
    public async Task ModuleStatusInAProject()
    {
        using var project = new McpProject()
            .Referencing("Precept.Api")
            .File("Startup.cs", "services.AddPreceptApi();");

        var answer = ModuleTools.Render("Api", await project.LoadAsync());

        Check.Contains("referenced; registered in Startup.cs", answer, "both halves are read from the project");
        Check.Contains("no \"Api\" section", answer, "and the settings section it has not got");
    }

    [Test("A configured section for a module nobody registered is called out")]
    public async Task ModuleConfiguredButNotRegistered()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "Api": { "BaseUrl": "https://api.example.com" } }""");

        var answer = ModuleTools.Render("Api", await project.LoadAsync());

        Check.Contains("never called, so none of it is read", answer,
            "settings bound by nothing are the quietest way to be pointed at the wrong host");
    }

    [Test("Core is reported as arriving with the runner, not as a missing package")]
    public async Task CoreIsNotSomethingToAdd()
    {
        using var project = new McpProject();

        var answer = ModuleTools.Render("Precept.Core", await project.LoadAsync());

        Check.Contains("arrives with Precept.TestPlatform", answer,
            "a project has every one of Core's types without listing it, so 'NOT referenced' would be false");
    }

    [Test("A name that matches no module says so and lists what there is")]
    public void UnknownModule()
    {
        var answer = ModuleTools.Render("Selenium", context: null);

        Check.Contains("No Precept module matches", answer, "inventing one would be worse than saying no");
        Check.Contains("Precept.Web", answer, "and the list is the answer to what was probably meant");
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

    [Test("A missing data item is mapped onto the file that never reached the output directory")]
    public void FailureLookupExplainsMissingTestData()
    {
        var answer = ExplainTools.ExplainFailure("There is no test data at 'users:admin'. Data files loaded: none.");

        Check.Contains("Data files loaded:", answer, "an empty list there is the file never arriving, not the keys being wrong");
        Check.Contains("precept_explain_testdata", answer, "and the tool that checks it against the project");
    }

    [Test("An ordinary test failure is not given a framework explanation")]
    public void FailureLookupDeclinesToGuess()
    {
        var answer = ExplainTools.ExplainFailure("Expected status 200 but the response was 500.");

        Check.Contains("No known Precept failure mode matches", answer, "inventing a configuration cause here would mislead");
        Check.Contains("precept_diagnose_project", answer, "and the answer points at the check that would settle it");
    }

    [Test("A failure that only shares a word with a known symptom is not given its cause")]
    public void FailureLookupIgnoresSharedWords()
    {
        string[] ordinary =
        [
            "10 tests failed: expected total to be equal to 42 but found 41",
            "1,000 tests ran and 0 tests failed",
            "Expected a double equal to 1.5",
            "Test failed: duplicate key value violates unique constraint \"users_email\"",
            "The test clicked the button twice and the order was sent again",
            "Login failed after the first attempt with 401 Unauthorized",
            "503 Service Unavailable, please retry later",
            "[Attempt 1 of 3] Expected status 200 but the response was 500.",
            "401: the api key is invalid",
            "Created test data, then the service answered 500",
            "The process ended with exit code 80",
            "Ran with --precept-filter \"smoke\" and one assertion failed",
            "ObjectContainerException: Interface cannot be resolved: IOrderClient",
            "MSBUILD : error MSB1001: Unknown switch.\n    Full command line: 'MSBuild --project a.csproj --colour'\nSwitch: --colour\n",
        ];

        foreach (var symptom in ordinary)
        {
            Check.Contains("No known Precept failure mode matches", ExplainTools.ExplainFailure(symptom), symptom);
        }
    }

    [Test("The ways a symptom is commonly put all reach its cause")]
    public void FailureLookupUnderstandsCommonWordings()
    {
        (string Symptom, string Title)[] wordings =
        [
            ("exit code 8", "Feature files that compile to nothing"),
            ("Zero tests ran", "Feature files that compile to nothing"),
            ("0 tests", "Feature files that compile to nothing"),
            ("the build is green but no tests are discovered", "Feature files that compile to nothing"),
            ("my scenarios are not discovered", "Feature files that compile to nothing"),
            ("every scenario runs twice", "Scenarios discovered twice"),
            ("Every scenario is listed twice", "Scenarios discovered twice"),
            ("duplicated scenarios", "Scenarios discovered twice"),
            ("two copies of every test", "Scenarios discovered twice"),
            ("dotnet run --precept-filter \"@smoke\" fails", "read as a response file"),
            ("An object has been already resolved for this interface.", "registration came too late"),
            ("MSB1011: specify which project to use", "given a positional path"),
            ("MSBUILD : error MSB1001: Unknown switch.\n    Full command line: 'MSBuild --project a.csproj'\nSwitch: --project\n\nFor switch syntax", "not using the Microsoft.Testing.Platform runner"),
            ("MSB1001: Unknown switch --project", "not using the Microsoft.Testing.Platform runner"),
            ("error : Testing with VSTest target is no longer supported by Microsoft.Testing.Platform", "not using the Microsoft.Testing.Platform runner"),
            ("the ReportPortal api key is missing", "A reporter that never started"),
            ("nothing was posted to Teams", "A reporter that never started"),
            ("settings seem ignored", "Settings that are not where the run reads them"),
            ("testdata.json is not loaded", "Test data that was never loaded"),
            ("the test data is missing", "Test data that was never loaded"),
            ("a flaky test shows only the last attempt", "Retry attempts"),
            ("[Retry(2)] runs three times", "Retry attempts"),
            ("the test passes although the value is wrong", "An assertion that is not awaited"),
            ("a missing await makes my assertion pass", "An assertion that is not awaited"),
        ];

        foreach (var (symptom, title) in wordings)
        {
            Check.Contains(title, ExplainTools.ExplainFailure(symptom), symptom);
        }
    }

    [Test("Every error that stops a suite from starting reaches its cause")]
    public async Task FailureLookupKnowsTheRunnersOwnErrors()
    {
        // The messages come from the runner, so one that is reworded cannot leave its signal behind.
        (string Message, string Title)[] errors =
        [
            (Refused(typeof(AsyncVoid)), "An async void test or hook"),
            (Refused(typeof(TwoHooks)), "Two hooks of the same kind"),
            (Refused(typeof(InstanceSuiteHook)), "A test or hook with the wrong shape"),
            (Refused(typeof(HookWithParameter)), "A test or hook with the wrong shape"),
            (Refused(typeof(ReturnsInt)), "A test or hook with the wrong shape"),
            (Refused(typeof(GenericTest)), "A test or hook with the wrong shape"),
            (Refused(typeof(NoRows)), "A [TestCase] that does not fit its test"),
            (Refused(typeof(WrongRow)), "A [TestCase] that does not fit its test"),
            (Refused(typeof(UnconvertibleValue)), "A [TestCase] that does not fit its test"),
            (Refused(typeof(NullValue)), "A [TestCase] that does not fit its test"),
            (
                PreceptTestDiscoverer.DescribeLoadFailure(
                    typeof(McpToolTests).Assembly, new ReflectionTypeLoadException([null], [new FileNotFoundException("Shop.dll")])),
                "An assembly is missing or has the wrong version"),
            (await FailedStartupAsync(), "BeforeRunAsync failed"),
            (OverTheLimit(), "The run was over its time limit"),
        ];

        foreach (var (message, title) in errors)
        {
            var answer = ExplainTools.ExplainFailure(message);

            Check.Contains(title, answer, message);
            Check.Contains("1 known cause(s) match", answer, $"and nothing else is blamed for: {message}");
        }
    }

    [Test("A suite that did not start is not also explained as an empty one")]
    public void FailureLookupReadsTheWholeConsole()
    {
        var answer = ExplainTools.ExplainFailure(
            $"Precept failed to start the session for 'Shop.Tests': System.InvalidOperationException: {Refused(typeof(AsyncVoid))}\n" +
            "Test run summary: Zero tests ran\n  total: 0");

        Check.Contains("An async void test or hook", answer, "the cause");
        Check.Contains("1 known cause(s) match", answer, "and nothing else");

        // All that `dotnet test` prints of the same failure.
        var hidden = ExplainTools.ExplainFailure("Shop.Tests.dll (net10.0|arm64) Zero tests ran (67ms)\nExit code: 10\n  total: 0");

        Check.Contains("The suite did not start", hidden, "the exit code tells it from an empty suite");
        Check.Contains("dotnet run", hidden, "with the command that prints the reason");
        Check.Contains("1 known cause(s) match", hidden, "and no empty suite");

        // The same exit code, after tests that ran.
        var after = ExplainTools.ExplainFailure(
            "[Precept] The run failed outside its tests. [AfterSuite] hook of 'Shop.Checkout' failed: the environment was not cleaned up\nExit code: 10");

        Check.Contains("The run failed outside its tests", after, "a suite that ran did start");
        Check.Contains("1 known cause(s) match", after, "and nothing says it did not");
    }

    [Test("What the runner prints on an ordinary run is not taken for a symptom")]
    public void FailureLookupIgnoresTheRunnersOwnLines()
    {
        const string Console =
            "[Precept] Environment 'local'. Up to 12 classes in parallel.\n" +
            "[Precept] Only 1 test class has tests to run, so at most 1 of the 12 slots can be used. " +
            "Set \"ParallelScope\": \"Test\" in precept.json to schedule scenarios individually.\n" +
            "failed Checkout (3ms)\n  Expected status 200 but the response was 500.";

        Check.Contains("No known Precept failure mode matches", ExplainTools.ExplainFailure(Console), "precept.json is only mentioned");
        Check.Contains(
            "Settings that are not where the run reads them",
            ExplainTools.ExplainFailure("There is no 'precept.stagign.json' beside the test binary, so the run is using 'precept.json' alone."),
            "and here it is the symptom");
        Check.Contains(
            "Settings that are not where the run reads them",
            ExplainTools.ExplainFailure("my precept.json is not copied"),
            "as it is when somebody says so");
    }

    private static string Refused(Type type) =>
        Check.Throws<InvalidOperationException>(
            () => PreceptTestDiscoverer.DiscoverType(type, new PreceptSettings()), $"{type.Name} is refused").Message;

    private static async Task<string> FailedStartupAsync()
    {
        using var services = new ServiceCollection().BuildServiceProvider();

        try
        {
            await new PreceptRunHooks(new RecordingStartup { FailBeforeRun = true, Write = _ => { } }, services).StartAsync();
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }

        throw new InvalidOperationException("The hook was expected to fail.");
    }

    private static string OverTheLimit()
    {
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMinutes(720), debuggerAttached: false, CancellationToken.None);
        return deadline.Failure("Test was cut off").Message;
    }

    // Without [TestSuite], so that this suite's own discovery passes them by.
    private class AsyncVoid
    {
        [Test]
        public async void Scenario() => await Task.Yield();
    }

    private class TwoHooks
    {
        [BeforeTest]
        public void First()
        {
        }

        [BeforeTest]
        public void Second()
        {
        }
    }

    private class InstanceSuiteHook
    {
        [BeforeSuite]
        public void Setup()
        {
        }
    }

    private class HookWithParameter
    {
        [BeforeTest]
        public void Setup(int value)
        {
        }
    }

    private class ReturnsInt
    {
        [Test]
        public int Scenario() => 1;
    }

    private class GenericTest
    {
        [Test]
        public void Scenario<T>()
        {
        }
    }

    private class NoRows
    {
        [Test]
        public void Scenario(int value)
        {
        }
    }

    private class WrongRow
    {
        [TestCase(1, 2)]
        public void Scenario(int value)
        {
        }
    }

    private class UnconvertibleValue
    {
        [TestCase("abc")]
        public void Scenario(int value)
        {
        }
    }

    private class NullValue
    {
        [TestCase(1, null)]
        public void Scenario(int first, int second)
        {
        }
    }

    [Test("A .runsettings symptom is answered with the option that takes its variables")]
    public void FailureLookupExplainsRunSettings()
    {
        var answer = ExplainTools.ExplainFailure("my .runsettings file seems to be ignored");

        Check.Contains("--precept-variables", answer, "its environment variables can be used");
        Check.Contains("testconfig.json", answer, "and everything else in it has a replacement");
    }

    [Test("An empty symptom asks for one rather than matching everything")]
    public void FailureLookupNeedsASymptom() =>
        Check.Contains("Describe the failure", ExplainTools.ExplainFailure(""), "there is nothing to match against");
}
