using Precept.Mcp.Diagnostics;
using Precept.Mcp.Projects;
using Precept.Tooling.Projects;

namespace Precept.Tests;

/// <summary>
/// Covers the MCP server's project checks — the ones a coding agent acts on.
/// </summary>
/// <remarks>
/// Every case here is asserted twice over: that the check fires when the fault is present, and that
/// it stays silent when it is not. The second half is the half that matters. A diagnostic tool is
/// read by an agent that will apply the fix it is given, so a false positive does not merely waste a
/// reader's time — it edits a project that was working.
/// </remarks>
[TestSuite("MCP diagnostics")]
[TestCategory("unit")]
public class McpDiagnosticsTests
{
    private static Diagnostic Reported(IReadOnlyList<Diagnostic> diagnostics, string code, string because)
    {
        var found = diagnostics.FirstOrDefault(diagnostic => diagnostic.Code == code);

        Check.True(found is not null, $"{because} (reported: {Codes(diagnostics)})");

        return found!;
    }

    private static void Silent(IReadOnlyList<Diagnostic> diagnostics, string code, string because) =>
        Check.False(diagnostics.Any(diagnostic => diagnostic.Code == code), $"{because} (reported: {Codes(diagnostics)})");

    private static string Codes(IReadOnlyList<Diagnostic> diagnostics) =>
        diagnostics.Count == 0 ? "nothing" : string.Join(", ", diagnostics.Select(diagnostic => diagnostic.Code));

    // PMCP001 — feature files that compile to nothing. The worst of these, because every signal
    // points at success: the build is green, the run is green, and the suite is empty.

    [Test("A feature file with nothing to generate its code-behind is an error")]
    public async Task FeaturesWithNoGenerator()
    {
        using var project = new McpProject().File("Checkout.feature", "Feature: Checkout");

        var diagnostics = ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine());
        var finding = Reported(diagnostics, "PMCP001", "nothing in the project generates code-behind");

        Check.Equal(Severity.Error, finding.Severity, "an empty suite that reports success is an error");
        Check.Contains("Precept.Reqnroll", finding.Fix!, "the fix names the package that carries the generator");
    }

    [Test("Either package that carries the generator satisfies the check")]
    public async Task FeaturesWithTheGeneratorPackage()
    {
        using var project = new McpProject()
            .Referencing("Reqnroll.Tools.MsBuild.Generation")
            .File("Checkout.feature", "Feature: Checkout")
            .File("Checkout.feature.cs", "// generated")
            .Built();

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP001",
            "the generator package is referenced directly rather than through Precept.Reqnroll");
    }

    [Test("A built project with a feature file and no code-behind is an error")]
    public async Task FeaturesWithNoCodeBehind()
    {
        using var project = new McpProject()
            .Referencing("Precept.Reqnroll")
            .File("Checkout.feature", "Feature: Checkout")
            .File("Search.feature", "Feature: Search")
            .File("Search.feature.cs", "// generated")
            .Built();

        var diagnostics = ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine());
        var finding = Reported(diagnostics, "PMCP001", "one of the two features generated nothing");

        Check.Contains("Checkout.feature", finding.Detail, "the finding names the feature that generated nothing");
        Check.False(
            finding.Detail.Contains("Search.feature", StringComparison.Ordinal),
            "the feature that did generate is not listed as missing");
    }

    [Test("A feature file with its code-behind beside it is not reported")]
    public async Task FeaturesWithCodeBehind()
    {
        using var project = new McpProject()
            .Referencing("Precept.Reqnroll")
            .File("Checkout.feature", "Feature: Checkout")
            .File("Checkout.feature.cs", "// generated")
            .Built();

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP001",
            "the generator ran");
    }

    [Test("A project that has never been built is not accused of generating nothing")]
    public async Task UnbuiltProjectIsNotAFault()
    {
        using var project = new McpProject()
            .Referencing("Precept.Reqnroll")
            .File("Checkout.feature", "Feature: Checkout");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP001",
            "on a fresh clone nothing is generated yet, and saying so on every first run is noise");
    }

    [Test("A suite with no feature files is not told to add a generator")]
    public async Task NoFeatureFilesNothingToCheck()
    {
        using var project = new McpProject().File("CheckoutTests.cs", "[TestSuite] class CheckoutTests;").Built();

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP001",
            "a hand-written suite needs no Gherkin generator");
    }

    [Test("A project MSBuild could not evaluate is not accused of missing the generator")]
    public async Task UnevaluatedProjectSkipsTheWiringCheck()
    {
        using var project = new McpProject()
            .NotEvaluated()
            .File("Checkout.feature", "Feature: Checkout")
            .File("Checkout.feature.cs", "// generated")
            .Built();

        var context = await project.LoadAsync();

        Silent(
            ProjectDiagnostics.Run(context, McpProject.Machine()),
            "PMCP001",
            "with no evaluated package list, 'nothing generates code-behind' would be a guess");

        Check.True(context.Notes.Count > 0, "what was lost to the failed evaluation is carried as a caveat");
    }

    // PMCP002 — Reqnroll globs **\*.feature with no exclude, so a copy under an output path is a
    // second code-behind and a second copy of every scenario in it.

    [Test("A feature file under an output path is an error where nothing removes it")]
    public async Task StrayFeatureUnderOutputIsAnError()
    {
        using var project = new McpProject()
            .Built()
            .File(Path.Combine("bin", "Debug", McpProject.Framework, "Checkout.feature"), "Feature: Checkout");

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP002",
            "a stray feature file under bin is a live duplicate");

        Check.Equal(Severity.Error, finding.Severity, "nothing in this project drops it from Reqnroll's item");
        Check.Contains("Checkout.feature", finding.Detail, "the finding names the file");
    }

    [Test("Precept.Reqnroll's targets drop the duplicate, so it is only a warning")]
    public async Task StrayFeatureIsOnlyAWarningWhenTheTargetsGuardIt()
    {
        using var project = new McpProject()
            .Referencing("Precept.Reqnroll")
            .Built()
            .File(Path.Combine("obj", "Debug", "Checkout.feature"), "Feature: Checkout");

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP002",
            "a stale file is still worth reporting");

        Check.Equal(Severity.Warning, finding.Severity, "the current build is not affected by it");
    }

    // PMCP003 — `dotnet test` with no runner declared. Every test here writes a global.json of its
    // own, so an ancestor of the temp directory cannot decide the answer.

    [Test("`dotnet test` with no runner declared is reported")]
    public async Task DotnetTestNotPointedAtThePlatform()
    {
        using var project = new McpProject().File("global.json", "{}");

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP003",
            "`dotnet test` fails on the .NET 10 SDK without the runner declared");

        Check.Contains("global.json", finding.Fix!, "the fix names the file");
        Check.Contains("repository root", finding.Fix!, "and where it goes, since beside the project is the common mistake");
    }

    [Test("A global.json naming the platform runner settles it")]
    public async Task GlobalJsonRunnerSilencesIt()
    {
        using var project = new McpProject()
            .File("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");

        var findings = ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine());

        Silent(findings, "PMCP003", "the runner is declared");
        Silent(findings, "PMCP010", "and the project is a repository of its own, so beside it is the root");
    }

    [Test("The project property no longer counts as an opt-in")]
    public async Task ProjectPropertyDoesNotSilenceIt()
    {
        // TestingPlatformDotnetTestSupport routed `dotnet test` on earlier SDKs; on .NET 10 the
        // platform's targets fail the VSTest path before it is read, so a project holding it is no
        // better off — and a check that accepted it would never fire for a package consumer, since
        // the props used to set it for everyone.
        using var project = new McpProject()
            .Property("TestingPlatformDotnetTestSupport", "true")
            .File("global.json", "{}");

        Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP003",
            "the property does not point `dotnet test` anywhere on this SDK");
    }

    [Test("An unevaluated project is still checked, since global.json needs no MSBuild")]
    public async Task UnevaluatedIsStillChecked()
    {
        using var project = new McpProject().NotEvaluated().File("global.json", "{}");

        Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP003",
            "nothing this check reads comes from MSBuild");
    }

    // PMCP010 — the runner is declared, in a file the SDK will not read from the repository root.

    [Test("A global.json inside a project that sits under a repository root is reported")]
    public async Task GlobalJsonBelowTheRootIsReported()
    {
        using var project = new McpProject()
            .InRepository()
            .File("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");

        var findings = ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine());
        var finding = Reported(findings, "PMCP010", "run from the root, `dotnet test` never sees this file");

        Silent(findings, "PMCP003", "the runner is declared, only in the wrong place");
        Check.Equal(Path.Combine(project.Root, "global.json"), finding.Location, "the finding points at the nested file");
        Check.Contains(Path.Combine(project.RepositoryRoot, "global.json"), finding.Fix!, "the fix names the file at the root to move it to");
        Check.Contains("SDK version pinned at the root", finding.Detail, "and says what else a nested file shadows");
    }

    [Test("A global.json at the repository root settles both")]
    public async Task GlobalJsonAtTheRootSilencesBoth()
    {
        using var project = new McpProject()
            .InRepository()
            .Above("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");

        var findings = ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine());

        Silent(findings, "PMCP003", "the runner is declared");
        Silent(findings, "PMCP010", "where `dotnet test` reads it from");
    }

    [Test("A solution file above the project counts as the root too")]
    public async Task SolutionFileMarksTheRoot()
    {
        using var project = new McpProject()
            .Above("Checkout.slnx", "<Solution />")
            .File("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""");

        Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP010",
            "a solution above the project is where `dotnet test --project` gets run from");
    }

    // PMCP004 — settings are read from beside the test binary, so a file left in the project
    // directory changes nothing about the run and says nothing about it either.

    [Test("A settings file that never reached the output directory is reported")]
    public async Task SettingsThatNeverReachTheOutput()
    {
        using var project = new McpProject().File("precept.json", "{}").Built();

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP004",
            "the suite is running on defaults and not saying so");

        Check.Contains("precept.json", finding.Detail, "the finding names the file");
    }

    [Test("A settings file that was copied is not reported")]
    public async Task SettingsCopiedToOutput()
    {
        using var project = new McpProject().File("precept.json", "{}").Built("precept.json");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP004",
            "the settings reach the run");
    }

    [Test("An unbuilt project says nothing about settings not being copied")]
    public async Task UnbuiltProjectSaysNothingAboutSettings()
    {
        using var project = new McpProject().File("precept.json", "{}");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP004",
            "nothing has been copied anywhere yet");
    }

    [Test("A project that turned the copy off is told so")]
    public async Task CopyDisabledIsCalledOut()
    {
        using var project = new McpProject()
            .Property("EnablePreceptSettingsCopy", "false")
            .File("precept.json", "{}")
            .Built();

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP004",
            "the file is still missing from the output");

        Check.Contains("EnablePreceptSettingsCopy", finding.Detail, "the project's own setting is the cause, not a stale build");
    }

    // PMCP005

    private const string OnlyVariables =
        "<RunSettings><RunConfiguration><EnvironmentVariables><TOKEN>hunter2</TOKEN></EnvironmentVariables></RunConfiguration></RunSettings>";

    [Test("A .runsettings file with only variables is a note")]
    public async Task RunSettingsWithVariables()
    {
        using var project = new McpProject().File("local.runsettings", OnlyVariables);

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP005",
            "a run from a shell does not get these");

        Check.Contains("Visual Studio", finding.Detail, "who does apply the file");
        Check.Equal(Severity.Info, finding.Severity, "it is how Visual Studio gets its secrets, and nothing is wrong");
        Check.Contains("--precept-variables", finding.Fix!, "how any other run gets them");
    }

    [Test("A .runsettings file with other settings is a warning")]
    public async Task RunSettingsWithOtherSettings()
    {
        using var project = new McpProject()
            .File("ci.runsettings", "<RunSettings><MSTest /></RunSettings>")
            .File("local.runsettings", OnlyVariables);

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP005",
            "the settings are ignored");

        Check.Contains("ci.runsettings", finding.Detail, "the file at fault");
        Check.Contains("local.runsettings", finding.Detail, "and the other one, in the same finding");
        Check.Equal(Severity.Warning, finding.Severity, "those settings are not in effect, and nothing else says so");
        Check.Contains("testconfig.json", finding.Fix!, "the fix names the replacement");
    }

    [Test("A diagnosis reads no .env file")]
    public async Task DotEnvIsNotRead()
    {
        // Unreadable content would be no proof, since only .runsettings files are reported; the source list is.
        using var project = new McpProject().File(".env", "TOKEN=hunter2").File("local.runsettings", OnlyVariables);

        var read = VariableSources.Find(await project.LoadAsync(), requested: null, ".runsettings");

        Check.Equal("local.runsettings", Path.GetFileName(read.Single().Path), "it has no use for the other, which holds secrets");
    }

    [Test("A malformed .runsettings file is a warning without its content")]
    public async Task RunSettingsMalformed()
    {
        using var project = new McpProject().File("local.runsettings", "<RunSettings><hunter2></RunSettings>");

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP005",
            "the file cannot be read");

        Check.Contains("not valid XML", finding.Detail, "what is wrong with it");
        Check.Equal(Severity.Warning, finding.Severity, "no run can use it");
        Check.False(finding.Detail.Contains("hunter2", StringComparison.Ordinal), "and the file may hold secrets");
    }

    [Test("A .runsettings file beside the solution is found")]
    public async Task RunSettingsBesideTheSolution()
    {
        using var project = new McpProject().Above("App.slnx").Above("local.runsettings", OnlyVariables);

        Reported(ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()), "PMCP005", "Visual Studio selects one per solution");
    }

    [Test("A .env file is not a .runsettings finding")]
    public async Task DotEnvIsNotRunSettings()
    {
        using var project = new McpProject().File(".env", "TOKEN=hunter2");

        Silent(ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()), "PMCP005", "nobody expects a tool to read .env by itself");
    }

    [Test("A project with no .runsettings is not told about them")]
    public async Task NoRunSettingsNothingToSay()
    {
        using var project = new McpProject();

        Silent(ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()), "PMCP005", "there is no such file");
    }

    // PMCP006 — an environment with no overlay looks exactly like a working run against the wrong
    // target.

    [Test("An environment with no overlay file is reported")]
    public async Task EnvironmentWithNoOverlay()
    {
        using var project = new McpProject().File("precept.json", """{ "Environment": "staging" }""");

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP006",
            "precept.staging.json does not exist");

        Check.Contains("staging", finding.Title, "the finding names the environment");
        Check.Contains("precept.json", finding.Detail, "and the source that decided it");
    }

    [Test("An environment whose overlay exists is not reported")]
    public async Task EnvironmentWithOverlay()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "Environment": "staging" }""")
            .File("precept.staging.json", "{}");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP006",
            "the overlay is there");
    }

    [Test("The default environment needs no overlay of its own")]
    public async Task DefaultEnvironmentNeedsNoOverlay()
    {
        using var project = new McpProject().File("precept.json", "{}");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP006",
            "precept.json is the whole configuration in the normal case");
    }

    [Test("An environment variable outranks the settings file, and the check follows it")]
    public async Task EnvironmentFromTheMachineWins()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "Environment": "staging" }""")
            .File("precept.staging.json", "{}");

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine(("PRECEPT_ENVIRONMENT", "qa"))),
            "PMCP006",
            "the run resolves to qa, whose overlay is missing, however complete staging's is");

        Check.Contains("qa", finding.Title, "the finding names the environment that actually wins");
    }

    // PMCP007 — the designed CI gate, reported because "my reporter is configured and nothing
    // arrived" has this cause most of the time.

    [Test("Reporters configured on a machine that is not CI are explained")]
    public async Task ReportersOnALocalMachine()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "Reporting": { "ReportPortal": { "Endpoint": "https://rp.example.com" } } }""");

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP007",
            "a local run posts nothing and does not complain");

        Check.Equal(Severity.Info, finding.Severity, "this is the designed behaviour, not a misconfiguration");
        Check.Contains("ReportPortal", finding.Title + finding.Detail, "the finding names the reporters it means");
    }

    [Test("The same project on CI has nothing to explain")]
    public async Task ReportersOnCiAreNotWorthMentioning()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "Reporting": { "ReportPortal": { "Endpoint": "https://rp.example.com" } } }""");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine(("CI", "true"))),
            "PMCP007",
            "the reporter will run here, so the gate explains nothing");
    }

    [Test("A Reporting section holding no reporters is not reported")]
    public async Task ReportingSectionWithoutReporters()
    {
        using var project = new McpProject().File("precept.json", """{ "Reporting": { "Enabled": true } }""");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP007",
            "a scalar in the section is a setting, not a reporter");
    }

    // PMCP009 — data files are the one kind of Precept file the targets do not copy, so this is the
    // module's silent failure: the tests fail red, on a message about the keys they asked for.

    [Test("A data file that never reached the output directory is reported")]
    public async Task TestDataThatNeverReachesTheOutput()
    {
        using var project = new McpProject()
            .Referencing("Precept.TestData")
            .File("testdata.json", """{ "users": { "admin": {} } }""")
            .Built();

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP009",
            "the data is read from beside the binary, and it is not there");

        Check.Contains("testdata.json", finding.Detail, "the finding names the file");
        Check.Contains("CopyToOutputDirectory", finding.Fix!, "and the fix is the copy step nobody was told to write");
    }

    [Test("A data file that was copied is not reported")]
    public async Task TestDataCopiedToOutput()
    {
        using var project = new McpProject()
            .Referencing("Precept.TestData")
            .File("testdata.json", """{ "users": { "admin": {} } }""")
            .Built("testdata.json");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP009",
            "the data reaches the run");
    }

    [Test("An overlay for the resolved environment is checked alongside its base file")]
    public async Task TestDataOverlayIsCheckedToo()
    {
        using var project = new McpProject()
            .Referencing("Precept.TestData")
            .File("testdata.json", "{}")
            .File("testdata.staging.json", "{}")
            .Built("testdata.json");

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine(("PRECEPT_ENVIRONMENT", "staging"))),
            "PMCP009",
            "the overlay the run would load is missing from the output");

        Check.Contains("testdata.staging.json", finding.Detail, "the finding names the overlay");
        Check.False(
            finding.Detail.Contains("- testdata.json", StringComparison.Ordinal),
            "the base file was copied and is not listed as missing");
    }

    [Test("An unbuilt project says nothing about data files not being copied")]
    public async Task UnbuiltProjectSaysNothingAboutTestData()
    {
        using var project = new McpProject()
            .Referencing("Precept.TestData")
            .File("testdata.json", "{}");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP009",
            "nothing has been copied anywhere yet");
    }

    [Test("A project that does not use the module is not told to copy a file nothing reads")]
    public async Task TestDataFileInAProjectThatDoesNotUseIt()
    {
        using var project = new McpProject().File("testdata.json", "{}").Built();

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP009",
            "the module is neither referenced, registered nor configured, so the file is read by nothing");
    }

    [Test("A configured data set is enough to check, without a reference the evaluation can see")]
    public async Task TestDataConfiguredInSettings()
    {
        using var project = new McpProject()
            .File("precept.json", """{ "TestData": { "Files": [ "vehicles.json" ] } }""")
            .File("vehicles.json", "{}")
            .Built("precept.json");

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP009",
            "a project that names its data files is using them");

        Check.Contains("vehicles.json", finding.Detail, "the configured name is the one checked, not the default");
    }

    // PMCP008 — the finding about the tool rather than about the project. The versions here are
    // derived from the server's own rather than written down, so that a release does not silently
    // turn the pair into two versions that no longer diverge.

    private static string Bumped(string version, int majors = 0, int minors = 0)
    {
        var parts = version.Split('-')[0].Split('.');

        return $"{int.Parse(parts[0]) + majors}.{int.Parse(parts[1]) + minors}.0";
    }

    [Test("A project restored against a different Precept than the server carries is reported")]
    public async Task VersionSkewIsReported()
    {
        using var project = new McpProject().Restored(Bumped(PreceptVersions.Server, majors: 1));

        var finding = Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP008",
            "the server answers out of the Precept.Core its own package bundled");

        Check.Contains(PreceptVersions.Server, finding.Title, "the finding names both versions");
        Check.Contains("dnx", finding.Fix!, "the fix is to run the server at the project's version");
    }

    [Test("A minor difference is a divergence while the major is 0")]
    public async Task MinorSkewDivergesBeforeOneZero()
    {
        using var project = new McpProject().Restored(Bumped(PreceptVersions.Server, minors: 1));

        var diagnostics = ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine());

        if (PreceptVersions.Server.StartsWith("0.", StringComparison.Ordinal))
        {
            Reported(diagnostics, "PMCP008", "at 0.x it is the minor that carries a breaking change");
        }
        else
        {
            Silent(diagnostics, "PMCP008", "past 1.0 a minor is additive and cannot change an answer");
        }
    }

    [Test("A patch difference is not worth a warning")]
    public async Task PatchSkewIsNotADivergence()
    {
        var parts = PreceptVersions.Server.Split('-')[0].Split('.');

        using var project = new McpProject().Restored($"{parts[0]}.{parts[1]}.{int.Parse(parts[2]) + 7}");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP008",
            "a patch cannot change the rules this server reports, and a warning on every run is noise");
    }

    [Test("A matching version is not reported")]
    public async Task MatchingVersionIsSilent()
    {
        using var project = new McpProject().Restored(PreceptVersions.Server);

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP008",
            "the server and the project agree");
    }

    [Test("A project referencing Precept's own source is compared just the same")]
    public async Task SourceReferencedPreceptIsStillCompared()
    {
        using var project = new McpProject().Restored(Bumped(PreceptVersions.Server, majors: 2), type: "project");

        Reported(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP008",
            "a source checkout on another version is the same hazard as a package on one");
    }

    [Test("A project whose version cannot be read is not guessed at")]
    public async Task UnknownVersionIsNotReported()
    {
        using var project = new McpProject().Built();

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP008",
            "nothing has been restored, so there is no version to disagree with");
    }

    [Test("A version neither side can parse is not called a divergence")]
    public async Task UnparseableVersionIsNotADivergence()
    {
        using var project = new McpProject().Restored("not-a-version");

        Silent(
            ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine()),
            "PMCP008",
            "crying wolf here would cost the warning what makes it worth reading");
    }

    // The whole surface, in both directions.

    [Test("A project with nothing wrong with it produces no findings at all")]
    public async Task ACorrectProjectIsSilent()
    {
        using var project = new McpProject()
            .Referencing("Precept.Reqnroll", "Precept.TestPlatform")
            .File("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""")
            .File("precept.json", """{ "Environment": "staging" }""")
            .File("precept.staging.json", """{ "MaxParallelism": 4 }""")
            .File("Checkout.feature", "Feature: Checkout")
            .File("Checkout.feature.cs", "// generated")
            .Built("precept.json", "precept.staging.json");

        var diagnostics = ProjectDiagnostics.Run(await project.LoadAsync(), McpProject.Machine());

        Check.Equal(0, diagnostics.Count, $"a correct project must be silent, and reported: {Codes(diagnostics)}");
    }

    [Test("A malformed settings file is a caveat rather than a crash")]
    public async Task UnparseableSettingsAreNoted()
    {
        using var project = new McpProject().File("precept.json", "{ this is not json");

        var context = await project.LoadAsync();
        var diagnostics = ProjectDiagnostics.Run(context, McpProject.Machine());

        Check.True(context.Notes.Count > 0, "the file that could not be read is named in the caveats");
        Silent(diagnostics, "PMCP007", "nothing can be said about reporters in a file that does not parse");
    }

    // Rendering: what the agent actually receives.

    [Test("Findings are rendered worst-first")]
    public async Task RenderedWorstFirst()
    {
        using var project = new McpProject()
            .File("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }""")
            .File("Checkout.feature", "Feature: Checkout")
            .File("ci.runsettings", "<RunSettings><MSTest /></RunSettings>")
            .File("precept.json", """{ "Reporting": { "Teams": { "WebhookUrl": "https://example.com" } } }""");

        var context = await project.LoadAsync();
        var rendered = Diagnostic.Render(context.ProjectFile.FullName, ProjectDiagnostics.Run(context, McpProject.Machine()), context.Notes);

        var error = rendered.IndexOf("PMCP001", StringComparison.Ordinal);
        var warning = rendered.IndexOf("PMCP005", StringComparison.Ordinal);
        var info = rendered.IndexOf("PMCP007", StringComparison.Ordinal);

        Check.True(error >= 0 && warning > error, "the error comes before the warning");
        Check.True(info > warning, "the note comes last");
        Check.Contains("1 error(s), 1 warning(s), 1 note(s).", rendered, "the summary counts each severity");
    }

    [Test("A clean project renders as a clean project")]
    public void RenderedWithNoFindings() =>
        Check.Contains(
            "No problems found.",
            Diagnostic.Render("/tmp/Consumer.csproj", [], []),
            "an empty list has to say so, not render as an empty document");

    [Test("Caveats are rendered alongside the findings")]
    public void RenderedCaveats() =>
        Check.Contains(
            "- precept.json could not be parsed",
            Diagnostic.Render("/tmp/Consumer.csproj", [], ["precept.json could not be parsed"]),
            "an answer must never look more authoritative than it is");
}
