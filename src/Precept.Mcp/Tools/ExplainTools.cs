namespace Precept.Mcp.Tools;

/// <summary>
/// Answers for behaviour that is correct but invisible — a resolution order with five sources, a
/// parallelism limit that is a ceiling and not a target, an exception whose message names the
/// symptom and not the cause.
/// </summary>
[McpServerToolType]
internal static class ExplainTools
{
    [McpServerTool(Name = "precept_explain_environment", ReadOnly = true)]
    [Description("""
        Shows which environment a Precept run will use, which of the five sources decided it, and
        which precept.{environment}.json overlay that loads.

        Call this when a suite behaves as though it is pointed at the wrong target — wrong base URL,
        wrong connection string, settings that seem to be ignored — or before changing an environment
        so you know what currently wins. The resolution order is five deep and every layer of it is
        silent, so guessing from precept.json alone is usually wrong.
        """)]
    public static async Task<string> ExplainEnvironment(
        [Description("Path to the test project's .csproj, or a directory containing exactly one.")]
        string projectPath,
        [Description("A --precept-environment value to simulate. Omit to see what a plain run resolves to.")]
        string? requestedEnvironment = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var context = await ProjectContext.LoadAsync(projectPath, cancellationToken);

            return RenderEnvironment(context, requestedEnvironment);
        }
        catch (ArgumentException ex)
        {
            return $"Could not inspect '{projectPath}': {ex.Message}";
        }
    }

    /// <summary>The body of <see cref="ExplainEnvironment"/>, once the project has been loaded.</summary>
    /// <param name="context">The project.</param>
    /// <param name="requestedEnvironment">A <c>--precept-environment</c> value to simulate.</param>
    /// <param name="variable">Environment-variable lookup; the server's own process by default.</param>
    internal static string RenderEnvironment(
        ProjectContext context,
        string? requestedEnvironment = null,
        Func<string, string?>? variable = null)
    {
        var candidates = EnvironmentResolution.Candidates(context, requestedEnvironment, variable);
        var winner = candidates.First(candidate => !string.IsNullOrWhiteSpace(candidate.Value));

        var text = new StringBuilder();
        text.AppendLine($"# Environment for {context.ProjectFile.Name}");
        text.AppendLine();
        text.AppendLine($"Resolves to **{winner.Value}**, from {winner.Source} ({winner.Origin}).");
        text.AppendLine();
        text.AppendLine("Sources, in precedence order — the first with a value wins:");
        text.AppendLine();

        foreach (var candidate in candidates)
        {
            var mark = candidate == winner ? "->" : "  ";
            var value = candidate.Value is { } set ? $"'{set}'" : "(not set)";
            text.AppendLine($"{mark} {candidate.Source,-32} {value}   [{candidate.Origin}]");
        }

        var overlay = Path.Combine(context.Directory.FullName, $"precept.{winner.Value}.json");
        text.AppendLine();
        var isDefault = winner.Value!.Equals(PreceptSettings.DefaultEnvironment, StringComparison.OrdinalIgnoreCase);

        text.AppendLine(File.Exists(overlay)
            ? $"Overlay: {Path.GetFileName(overlay)} exists and is layered over precept.json."
            : isDefault
                ? $"Overlay: {Path.GetFileName(overlay)} does not exist, which is the normal case for the " +
                  "default environment — precept.json is the whole configuration."
                : $"Overlay: {Path.GetFileName(overlay)} does NOT exist, so the run uses precept.json " +
                  "unchanged. For an environment that was named deliberately this is usually a typo, and " +
                  "it looks exactly like a working run against the wrong target.");

        text.AppendLine();
        text.AppendLine("PRECEPT_* environment variables are read last of all and override anything a file set.");
        text.AppendLine("Secrets are normally in no settings file; precept_explain_secrets finds where they are kept.");
        text.AppendLine();
        text.AppendLine("Note: environment variables above are this server's own process, which is the same " +
                        "machine a local run would use — but not the same as a CI agent's.");
        text.AppendLine($"Note: {PreceptVersions.Provenance(context)}");

        foreach (var note in context.Notes)
        {
            text.AppendLine($"Note: {note}");
        }

        return text.ToString().TrimEnd();
    }

    [McpServerTool(Name = "precept_explain_parallelism", ReadOnly = true)]
    [Description("""
        Explains how wide a Precept run will actually go, and why raising MaxParallelism may change
        nothing.

        Call this when a suite runs slower than the configured parallelism suggests it should, when
        raising MaxParallelism had no effect, or when deciding between class-scoped and test-scoped
        parallelism. MaxParallelism is a ceiling on units in flight, not a target — and with the
        default class scope a suite of two feature files has two units however high the limit is set.
        """)]
    public static async Task<string> ExplainParallelism(
        [Description("Path to the test project's .csproj, or a directory containing exactly one.")]
        string projectPath,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var context = await ProjectContext.LoadAsync(projectPath, cancellationToken);

            return RenderParallelism(context);
        }
        catch (ArgumentException ex)
        {
            return $"Could not inspect '{projectPath}': {ex.Message}";
        }
    }

    /// <summary>The body of <see cref="ExplainParallelism"/>, once the project has been loaded.</summary>
    /// <param name="context">The project.</param>
    /// <param name="processors">
    /// The core count standing in for <see cref="System.Environment.ProcessorCount"/>. It is the
    /// default for an unset limit, so an assertion about the effective width cannot be written
    /// against it without saying what it is.
    /// </param>
    internal static string RenderParallelism(ProjectContext context, int? processors = null)
    {
        var cores = processors ?? System.Environment.ProcessorCount;
        using var settings = MergedSettings(context);

        var scope = Read(settings, "ParallelScope") ?? nameof(PreceptParallelScope.Class);
        var configured = Read(settings, "MaxParallelism");
        var limit = int.TryParse(configured, out var parsed) && parsed > 0
            ? parsed
            : cores;
        var limitOrigin = configured is null
            ? $"defaulted to Environment.ProcessorCount ({cores}) on this machine"
            : "from settings";

        var features = context.FeatureFiles.Count;
        var suites = CountTestSuites(context);
        var classes = features + suites;

        var text = new StringBuilder();
        text.AppendLine($"# Parallelism for {context.ProjectFile.Name}");
        text.AppendLine();
        text.AppendLine($"MaxParallelism : {limit} ({limitOrigin})");
        text.AppendLine($"ParallelScope  : {scope}");
        text.AppendLine();
        text.AppendLine($"Units of work available (estimated by counting sources, not by discovery):");
        text.AppendLine($"  {features} feature file(s)      -> Reqnroll emits one class per feature");
        text.AppendLine($"  {suites} [TestSuite] class(es) in hand-written .cs");
        text.AppendLine($"  {classes} class(es) in total");
        text.AppendLine();

        if (scope.Equals(nameof(PreceptParallelScope.Test), StringComparison.OrdinalIgnoreCase))
        {
            text.AppendLine($"With Test scope a unit is one test, so the run can reach the full limit of {limit} " +
                            "as long as there are that many tests. Scenarios of the same feature may then run at " +
                            "the same time: anything one scenario leaves behind for the next — a static field, a " +
                            "shared row, Reqnroll's FeatureContext — is no longer sequenced. [BeforeSuite] still " +
                            "completes before any of the class's tests and [AfterSuite] still runs after the last.");
        }
        else
        {
            var effective = Math.Min(limit, classes);
            text.AppendLine($"With Class scope a unit is a whole class, so the effective width is " +
                            $"min({limit}, {classes}) = **{effective}**. Tests inside one class run one after " +
                            "another.");

            if (classes > 0 && classes < limit)
            {
                text.AppendLine();
                text.AppendLine($"Raising MaxParallelism above {classes} will change nothing here: there are only " +
                                $"{classes} units to schedule. To use the whole limit, either split the work " +
                                "across more classes/features, or set \"ParallelScope\": \"Test\" and accept that " +
                                "scenarios of one feature no longer run in order.");
            }
        }

        text.AppendLine();
        text.AppendLine("Anything marked [NonParallelizable] is held back and run afterwards, alone, whatever the " +
                        "scope. The runner reports the effective width at startup — that line is the ground truth " +
                        "if this estimate looks wrong.");
        text.AppendLine();
        text.AppendLine($"Note: {PreceptVersions.Provenance(context)}");

        foreach (var note in context.Notes)
        {
            text.AppendLine($"Note: {note}");
        }

        return text.ToString().TrimEnd();
    }

    [McpServerTool(Name = "precept_explain_failure", ReadOnly = true)]
    [Description("""
        Maps a Precept or Reqnroll error message, exception or symptom onto its known cause.

        Call this with the text of a failure before investigating it by hand — several of Precept's
        failure modes report a symptom that points nowhere near the cause, and a few report nothing
        at all. Pass the exception message, the console output, or a plain description of what went
        wrong ("no tests were found", "every scenario runs twice").
        """)]
    public static string ExplainFailure(
        [Description("The error message, exception text, or a description of the symptom.")]
        string symptom)
    {
        if (string.IsNullOrWhiteSpace(symptom))
        {
            return "Describe the failure, or paste its message.";
        }

        var matches = KnownFailures
            .Where(failure => failure.Matches(symptom))
            .ToArray();

        if (matches.Length == 0)
        {
            return $"""
                No known Precept failure mode matches that.

                It is most likely an ordinary test or product failure rather than a framework
                configuration fault. If the project misbehaves without a clear error — a green build
                with no tests, duplicated scenarios, settings that seem ignored — run
                precept_diagnose_project against it, which checks the silent failure modes directly.
                """;
        }

        var text = new StringBuilder();
        text.AppendLine($"{matches.Length} known cause(s) match.");

        foreach (var match in matches)
        {
            text.AppendLine();
            text.AppendLine($"## {match.Title}");
            text.AppendLine();
            text.AppendLine(match.Cause);
            text.AppendLine();
            text.AppendLine($"Fix: {match.Fix}");
        }

        return text.ToString().TrimEnd();
    }

    // Signals are regular expressions, each specific enough to be the symptom by itself. An agent
    // pastes whole console outputs here, so a pattern that is one ordinary word ("attempt", "double",
    // "0 tests" inside "10 tests") answers a product failure with a framework cause.
    private sealed record KnownFailure(string[] Signals, string Title, string Cause, string Fix)
    {
        /// <summary>A symptom that has another cause already, although a signal is in it.</summary>
        public string? Unless { get; init; }

        public bool Matches(string symptom) =>
            Signals.Any(signal => Found(symptom, signal)) && (Unless is null || !Found(symptom, Unless));

        private static bool Found(string symptom, string pattern) =>
            Regex.IsMatch(symptom, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>The runner refused the suite, so that no test ran says nothing about how it was built.</summary>
    private const string DidNotStart = @"failed to start the session for|\bexit(ed with)? code:? 10\b";

    private static readonly KnownFailure[] KnownFailures =
    [
        new(
            [@"\bexit(ed with)? code:? 10\b"],
            "The suite did not start",
            "Exit code 10 means that the runner refused the suite before any test ran: a test or a hook it " +
            "cannot run, a startup class it cannot use, or an assembly that did not load. `dotnet test` does " +
            "not print the reason. It says only \"Zero tests ran\".",
            "Run `dotnet run --project <path> -- --list-tests`, which prints the reason after \"Precept failed " +
            "to start the session\". Then call this tool again with that message.")
        {
            // The reason is there already, and has an answer of its own.
            Unless = "failed to start the session for|failed outside its tests",
        },

        new(
            [@"\bfailed outside its tests\b", @"\[AfterSuite\] hook of '[^']+' failed\b", @"--precept-tests-file asks for\b"],
            "The run failed outside its tests",
            "Every verdict stands, but the run exits with code 10 because something other than a test failed: an " +
            "[AfterSuite] hook, the startup's AfterRunAsync, or an id in --precept-tests-file that no test has. " +
            "Before 1.0.0 a failed [AfterSuite] and an unknown id did not fail the run, so this often appears " +
            "with an upgrade.",
            "Fix what the message names. For [AfterSuite] and AfterRunAsync that is the cleanup itself: what it " +
            "was to remove may still be there. For an unknown id, list the tests again with --list-tests " +
            "--precept-list-tests-json, in the same environment, and write an id with a line break as a JSON string."),

        new(
            [@"\bis async void\b", @"\basync void (tests?|hooks?|methods?)\b"],
            "An async void test or hook",
            "Nothing can wait for an `async void` method, so a failure after its first await would be missed. " +
            "Precept refuses the whole suite because of one. Before 1.0.0 it ran the method and could report a " +
            "pass, so this often appears with an upgrade.",
            "Change the method named in the message to `async Task`. Search the project for \"async void\" as " +
            "well, because only the first one is reported. A test that then fails was already failing unseen."),

        new(
            [@"\bhas more than one \[\w+\] hook\b", @"\bdeclares more than one \[\w+\] hook\b"],
            "Two hooks of the same kind",
            "A class has at most one [BeforeTest], [AfterTest], [BeforeSuite] and [AfterSuite], counting those " +
            "of its base classes. Since 1.0.0 a private hook in a base class counts too. Before, it was ignored " +
            "without a message, so this often appears with an upgrade.",
            "To keep what the suite did before, remove the attribute from the base class's method. To run both, " +
            "make that method protected, remove its attribute, and call it from the hook of the derived class."),

        new(
            [
                @"\bmarked with \[\w+\] must be (static|an instance method|parameterless)\b",
                "must return void, Task or ValueTask to be used by Precept",
                "is generic and cannot be used as a Precept test or hook",
            ],
            "A test or hook with the wrong shape",
            "[BeforeSuite] and [AfterSuite] are static, [BeforeTest] and [AfterTest] are instance methods, and " +
            "no hook takes a parameter. A test or a hook returns void, Task or ValueTask and is not generic. " +
            "One that does not fit stops the suite, rather than being left out without a message.",
            "Change the method named in the message. Only the first one is reported, so run again afterwards."),

        new(
            [
                @"takes parameters but has no \[TestCase\]",
                @"\bbut a \[TestCase\] supplies \d+",
                @"\bCannot convert row value\b",
                "cannot accept a null row value",
            ],
            "A [TestCase] that does not fit its test",
            "A [TestCase] supplies one value for each parameter of its test, and each value has to convert to " +
            "the parameter's type. This is checked before the run, so one bad row stops the whole suite. In a " +
            "Gherkin suite the rows are the Examples table of a scenario outline.",
            "Compare the test named in the message with its rows: the number of values, their types, and a " +
            "null for a parameter that is not nullable."),

        new(
            [@"\btype\(s\) in '[^']+' could not be loaded\b"],
            "An assembly is missing or has the wrong version",
            "The test assembly refers to another one that is not in the output directory, or is there in a " +
            "different version. A mixed set of Precept packages does this: all of them have to be on the same " +
            "version, also in a library of shared steps.",
            "The lines below the message name what did not load. Run `dotnet list package` for the solution, " +
            "move every Precept.* package to one version, then delete bin and obj and build again."),

        new(
            [@"\bBeforeRunAsync failed in\b"],
            "BeforeRunAsync failed",
            "IPreceptStartup.BeforeRunAsync threw, so no test ran and every selected one is reported with that " +
            "same exception. The tests themselves are not the cause.",
            "Read what comes after \"failed in '<class>':\". That is the exception the project's own setup threw, " +
            "usually a system it could not reach or a credential it did not have. precept_explain_environment " +
            "says which environment it was pointed at, and precept_explain_secrets where its secrets are."),

        new(
            [@"\bthe run exceeded its [\d.,]+ minute limit\b"],
            "The run was over its time limit",
            "RunTimeoutMinutes ended the run. A test that says \"cut off\" was running at that moment, and one " +
            "that says \"did not run\" had not started. Usually one test or hook hung and the others waited for it. " +
            "BeforeRunAsync and AfterRunAsync are not covered by the limit.",
            "Look at the tests that were cut off first. precept_read_results gives each one's log, which ends " +
            "where it hung. Give that wait a limit of its own, and raise RunTimeoutMinutes only when the suite " +
            "really needs longer."),

        new(
            ["response file", @"could not find file \W?smoke", @"--precept-filter[\s=]+\W?@"],
            "A filter value starting with '@' was read as a response file",
            "Microsoft.Testing.Platform treats a leading '@' on an argument as a response file, so " +
            "`--precept-filter \"@smoke\"` never reaches Precept's parser — the platform tries to open " +
            "a file instead.",
            "Drop the leading '@' or wrap the expression in parentheses: \"smoke and not @slow\" or " +
            "\"(@smoke and not @slow)\". Both select the same tests. Use precept_validate_filter to check."),

        new(
            [
                "ObjectContainerException(?!.*cannot be resolved)",
                "ITraceListener",
                @"\b(object|interface|type)\b.{0,40}\balready (been )?resolved",
            ],
            "A Reqnroll container registration came too late",
            "BoDi throws when an interface it has already resolved is registered again. Reqnroll " +
            "resolves ITraceListener out of the global container while it is still building it — that " +
            "is what writes the 'Loading plugin' lines — so anything replacing it there is a re-registration.",
            "Register the listener on the test-thread container, not the global one. That is where " +
            "Precept's own PreceptTraceListener is registered."),

        new(
            [
                // MSBuild prints the switch on a line of its own. The command line above it names
                // --project too, whichever switch was the unknown one.
                @"MSB1001[\s\S]*:[ \t]*--project[ \t]*(\r?\n|$)",
                @"\bunknown switch\W{0,5}--project\b",
                "Testing with VSTest target is no longer supported",
            ],
            "`dotnet test` is not using the Microsoft.Testing.Platform runner",
            "On the .NET 10 SDK `dotnet test` runs VSTest unless a global.json names the other runner, and " +
            "VSTest's command has no --project. The SDK looks for global.json from the working directory " +
            "upward, never from the project, so a copy beside the project is not read when the command " +
            "runs somewhere else. `dotnet build` has no --project at all and fails with the same MSB1001.",
            "Put { \"test\": { \"runner\": \"Microsoft.Testing.Platform\" } } in the global.json at the " +
            "repository root, and run the command from inside the repository. For `dotnet build`, pass the " +
            "project's path without --project."),

        new(
            ["MSB1011", "more than one project", "specify which project"],
            "`dotnet test` was given a positional path",
            "MTP's `dotnet test` is not VSTest's: it takes --project <csproj>, not a positional path. " +
            "A positional argument is interpreted as something else entirely.",
            "Run `dotnet test --project <path>/<name>.csproj`, or `dotnet run --project <path>` which " +
            "works regardless of the runner setting."),

        new(
            [
                @"\bno (tests?|scenarios?) (((was|were|are|is|get|gets|being) )?(found|discovered|listed|executed|run)|ran)\b",
                @"(?<![\d.,])(0|zero) tests?\b(?! (failed|skipped))",
                @"\b(finds?|found|discovers?|discovered|with) no (tests|scenarios)\b",
                "nothing (was|is|gets) discovered",
                @"\b(tests?|scenarios?|features?)\b.{0,20}\bnot (being )?(discovered|found by)\b",
                "empty suite|suite is empty",
                @"\bexit(ed with)? code:? 8\b",
            ],
            "Feature files that compile to nothing",
            "Reqnroll's MSBuild generator turns .feature files into [TestSuite] classes. When its " +
            "targets do not reach the project — the assets are excluded, or Precept.Reqnroll is not " +
            "referenced — the features become inert content. The build stays green and the suite is empty.\n\n" +
            "A second possibility: a filter left nothing to run, either --precept-filter or the Filter " +
            "section of precept.json. The latter is applied during discovery, so excluded tests are " +
            "never published as nodes at all.",
            "Run precept_diagnose_project, which checks both directly: whether each .feature has a " +
            "generated .feature.cs beside it, and what the settings filter excludes. For a filter on the " +
            "command line, use precept_validate_filter.")
        {
            Unless = DidNotStart,
        },

        new(
            [
                @"\b(scenarios?|tests?|features?|everything)\b.{0,20}\b(runs?|ran|appears?|shows? up|listed|discovered|executed|reported|found|generated)( \w+)? twice\b",
                @"\b(scenarios?|tests?|features?) (is|are|was|were|gets?|being) (being )?(duplicated|doubled)\b",
                @"\b(duplicated?|doubled) (scenarios?|features?|feature files?|tests)\b",
                @"\btwo copies of (each |every |the |all )?(scenarios?|tests?|features?)\b",
            ],
            "Scenarios discovered twice",
            "Reqnroll globs **\\*.feature with no exclude. A feature file that ended up under bin/ or " +
            "obj/ is generated a second time into a class named after its path, so every scenario in " +
            "it appears once under each namespace.",
            "Delete the .feature files under output paths, and find what copied them there — an " +
            "over-broad CopyToOutputDirectory on a None glob is the usual cause. " +
            "precept_diagnose_project lists them."),

        new(
            ["runsettings"],
            ".runsettings is applied by Visual Studio only, and only its environment variables",
            "Visual Studio's Test Explorer applies the environment variables in a .runsettings file. " +
            "`dotnet test` and `dotnet run` do so only when it is passed with --precept-variables, so a run " +
            "from a shell is missing whatever secrets it holds. No other setting in it applies to a Precept " +
            "run, with no warning that it was skipped.",
            "Call precept_explain_secrets for the command that passes the file with --precept-variables. " +
            "Move any other run configuration into precept.json. Anything that has to be a command-line option " +
            "goes in testconfig.json under \"commandLineOptions\" — that is how an IDE with nowhere to " +
            "type it supplies --precept-environment."),

        new(
            [
                @"\breporters?\b",
                "report ?portal",
                "nothing (was|is|gets) (posted|reported)",
                "no results (were|are) (sent|posted|reported)",
            ],
            "A reporter that never started",
            "The shipped reporters default to CiOnly, and PreceptReportDispatcher.CreateAsync drops a " +
            "CiOnly reporter from a run where IsContinuousIntegration is false — before it is started. " +
            "So a laptop run posts nothing, and deliberately does not throw about the credentials that " +
            "machine was never given. Once a run has established that it should report, a missing key " +
            "is a throw, and that is the right behaviour.",
            "For a local run set PRECEPT_ISCONTINUOUSINTEGRATION=true, or \"CiOnly\": false in that " +
            "reporter's section. On an agent, check that the agent's own CI variable is set — " +
            "IsContinuousIntegration is detected from them and is an ordinary bound setting."),

        new(
            [
                "wrong environment",
                "wrong (base ?)?url",
                @"\bsettings?\b.{0,20}\b(ignored|no effect|not appl(y|ied))\b",

                // The name alone is no symptom: the runner's own advice about ParallelScope has it.
                @"\bprecept(\.[\w-]+)?\.json\b.{0,40}\b(ignored|missing|not|never|no effect|wrong|beside the test binary)\b",
            ],
            "Settings that are not where the run reads them",
            "PreceptSettings.Load reads precept.json from beside the test binary, not from the project " +
            "directory. A file that is not copied to the output directory changes nothing, and the run " +
            "uses the defaults without comment.\n\n" +
            "The other half of this is environment resolution: five sources decide which overlay " +
            "loads, and an environment with no overlay file silently means precept.json unchanged.",
            "Run precept_diagnose_project for the copy check, and precept_explain_environment to see " +
            "which of the five sources is deciding the environment."),

        new(
            [
                @"\b(no|missing) test data\b",
                @"\btest data (files? )?((is|are|was|were) )?(not|never|missing|empty|ignored)\b",
                @"\btestdata(\.\w+)?\.json\b",
                "AddPreceptTestData",
                "TestDataStore",
            ],
            "Test data that was never loaded, or was looked for under the wrong name",
            "Data files are read from beside the test binary, and Precept's targets copy precept*.json " +
            "but not testdata*.json — a data file left behind in the project directory loads nothing, " +
            "and every lookup into it fails as though the keys were wrong. 'Data files loaded:' in the " +
            "message is the thing to read: an empty list means the file never arrived.\n\n" +
            "The other half is the set name. Get<T>(\"admin\") reads the set T maps to, which is the " +
            "plural of the type name with a Test prefix and a Data/Dto/Model suffix dropped — so " +
            "VehicleDto reads 'vehicles', not 'vehicleDtos'.",
            "Run precept_explain_testdata against the project: it lists which data files reach the " +
            "output directory, what sets are in them, and — given a type name — which set that type " +
            "reads."),

        new(
            [
                "only the last attempt",
                @"\[Retry\b",
                "DefaultRetries",
                "MaxAttempts",
                @"\bnumber of (retries|reruns|attempts)\b",
                @"\b(tests?|scenarios?)\b.{0,20}\b(retried|rerun|reruns|retries)\b",
                @"\bflaky\b",
            ],
            "Retry attempts and what reaches the report",
            "Each retry attempt gets its own DI scope and its own PreceptTestContext, so on its own only " +
            "the last attempt's log would reach the result — a scenario that failed twice and passed on " +
            "the third would report one clean green run. PreceptTestExecutor merges the attempts for " +
            "exactly that reason: each block opens with an [Attempt n of m] label and closes with the " +
            "same label and that attempt's verdict.\n\n" +
            "[Retry(n)] and DefaultRetries count reruns, not runs: 0 means no rerun. The discoverer adds " +
            "the one run every test makes to get MaxAttempts, and attempts is what the executor, the " +
            "banner and PreceptTestReport.Attempts all speak in.",
            "Read the merged log on the failing result. If you are comparing a count against a config " +
            "value, remember the config is reruns and the report is attempts — they differ by one."),

        new(
            [
                @"\b(missing|forgot(ten)?|without)( an?| the| to)?\W+await\b",
                @"\b(not|never|isn't|wasn't) (being )?awaited\b|\bunawaited\b",
                "CS4014",
                @"\b(tests?|assertions?)\b.{0,20}\bpass(es|ed)?\b.{0,40}\b(wrong|incorrect|whatever|should (not|have failed|fail))\b",
            ],
            "An assertion that is not awaited",
            "Every Precept assertion returns a task, and a task nobody awaits cannot fail the test. The " +
            "build reports each one as warning PRECEPT001. The compiler's own warning (CS4014) covers async " +
            "methods only, so a version of Precept older than the rule says nothing about one in a method " +
            "that returns void, or a Task without being async.",
            "Make the test `async Task` and write `await` before every `Assert.That(...)` and " +
            "`Assert.Eventually(...)`."),
    ];

    private static JsonDocument? MergedSettings(ProjectContext context)
    {
        // Only the base file: the overlay is layered by the configuration builder at run time, and
        // reproducing that merge here would be a second implementation of it to keep in step. The
        // two keys this reads are run-wide and are almost always set in the base file.
        return context.ReadSettings(PreceptSettings.BaseFileName);
    }

    private static string? Read(JsonDocument? settings, string key) =>
        settings is not null && settings.RootElement.TryGetProperty(key, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    private static int CountTestSuites(ProjectContext context) =>
        context.SourceFiles.Sum(file => CountOccurrences(file, "[TestSuite"));

    private static int CountOccurrences(string path, string token)
    {
        try
        {
            var count = 0;

            foreach (var line in File.ReadLines(path))
            {
                if (line.Contains(token, StringComparison.Ordinal))
                {
                    count++;
                }
            }

            return count;
        }
        catch (IOException)
        {
            return 0;
        }
    }
}
