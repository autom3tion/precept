using System.Text.Json;
using Precept.Mcp.Projects;
using Precept.Tooling.Projects;

namespace Precept.Mcp.Diagnostics;

/// <summary>
/// The checks. Every one of these is a failure mode that does not announce itself — a green build
/// with no tests, a run against the wrong environment, a reporter that posts nothing. A consumer can
/// find a compiler error on their own; these are the ones where nothing goes red and the answer is
/// quietly wrong.
/// </summary>
internal static class ProjectDiagnostics
{
    /// <summary>Runs every check against a project.</summary>
    /// <param name="context">The project.</param>
    /// <param name="variable">
    /// Environment-variable lookup, the server's own process by default. Two checks read the machine
    /// rather than the project — which environment wins, and whether this is CI — and taking the
    /// lookup as a parameter is what keeps their answers a function of the arguments.
    /// </param>
    public static IReadOnlyList<Diagnostic> Run(ProjectContext context, Func<string, string?>? variable = null)
    {
        variable ??= System.Environment.GetEnvironmentVariable;

        List<Diagnostic> diagnostics = [];

        FeatureCodeBehind(context, diagnostics);
        StrayFeatureFiles(context, diagnostics);
        DotnetTestRunner(context, diagnostics);
        SettingsReachOutput(context, diagnostics);
        RunSettings(context, diagnostics);
        EnvironmentOverlay(context, diagnostics, variable);
        ReportingCiGate(context, diagnostics, variable);
        TestDataReachesOutput(context, diagnostics, variable);
        VersionSkew(context, diagnostics);

        return diagnostics;
    }

    /// <summary>
    /// PMCP001 — feature files that produced no code-behind. This is the worst failure Precept has,
    /// because every signal points at success: the build is green, the run is green, and the suite
    /// is empty.
    /// </summary>
    private static void FeatureCodeBehind(ProjectContext context, List<Diagnostic> diagnostics)
    {
        var features = context.FeatureFiles;

        if (features.Count == 0)
        {
            return;
        }

        var wired = context.References("Precept.Reqnroll") ||
                    context.References("Reqnroll.Tools.MsBuild.Generation");

        if (context.Evaluated && !wired)
        {
            diagnostics.Add(new Diagnostic(
                Severity.Error,
                "PMCP001",
                $"{features.Count} feature file(s), but nothing generates code-behind for them",
                "Reqnroll's MSBuild generator is what turns a .feature file into a [TestSuite] class. " +
                "Without it the feature files are inert content: the project compiles, the run is " +
                "green, and not one scenario is discovered.",
                "Add <PackageReference Include=\"Precept.Reqnroll\" /> to the project. It flows " +
                "Reqnroll.Tools.MsBuild.Generation with IncludeAssets=\"all\", which is what carries " +
                "the generator's targets across the package boundary.",
                context.ProjectFile.FullName));

            return;
        }

        // Only meaningful once something has been built — on a fresh clone nothing is generated yet,
        // and reporting that as a fault would be noise on every first run.
        if (!System.IO.Directory.Exists(context.OutputDirectory))
        {
            return;
        }

        var missing = features
            .Where(feature => !File.Exists(feature + ".cs"))
            .ToArray();

        if (missing.Length > 0)
        {
            diagnostics.Add(new Diagnostic(
                Severity.Error,
                "PMCP001",
                $"{missing.Length} of {features.Count} feature file(s) have no generated code-behind",
                "The project has been built, so a .feature with no sibling .feature.cs means the " +
                "generator did not run for it and its scenarios are not in the suite. Nothing fails: " +
                "the build is green and the run just has fewer tests than it should.\n\n" +
                string.Join('\n', missing.Select(file => $"  - {Relative(context, file)}")) + "\n\n" +
                "Reqnroll caches code-behind against the feature file, so a generator change does not " +
                "regenerate anything by itself.",
                "Delete **/*.feature.cs and rebuild. If they are still missing, check that the " +
                "Reqnroll.Tools.MsBuild.Generation assets are not being excluded — the generator " +
                "ships its targets in build/, so an ExcludeAssets that covers Build silently disables it.",
                context.ProjectFile.FullName));
        }
    }

    /// <summary>PMCP002 — feature files under an output path, each one a duplicate of every scenario in it.</summary>
    private static void StrayFeatureFiles(ProjectContext context, List<Diagnostic> diagnostics)
    {
        var stray = context.StrayFeatureFiles;

        if (stray.Count == 0)
        {
            return;
        }

        var guarded = context.References("Precept.Reqnroll");

        diagnostics.Add(new Diagnostic(
            guarded ? Severity.Warning : Severity.Error,
            "PMCP002",
            $"{stray.Count} feature file(s) under bin/ or obj/",
            "Reqnroll globs **\\*.feature with no exclude, so a copy under an output path is generated " +
            "a second time into a class named after the path it was found at — and every scenario in " +
            "it is discovered twice, once under each namespace.\n\n" +
            string.Join('\n', stray.Select(file => $"  - {Relative(context, file)}")) +
            (guarded
                ? "\n\nPrecept.Reqnroll's targets drop these from the item, so the current build is not " +
                  "affected. They are still stale files that will confuse the next person to grep."
                : "\n\nNothing in this project removes them from Reqnroll's item, so the duplicates are live."),
            "Delete them, and check what copied them there — an over-broad CopyToOutputDirectory on a " +
            "None glob is the usual cause.",
            context.Directory.FullName));
    }

    /// <summary>
    /// PMCP003 — <c>dotnet test</c> with no runner declared. On the .NET 10 SDK this does not fall
    /// back to VSTest and quietly do the wrong thing; it fails outright, which at least is loud. It
    /// is here because the message does not name the fix — and because the thing that once stood
    /// in for it, <c>TestingPlatformDotnetTestSupport</c>, no longer does: the platform's targets
    /// fail the VSTest path before that property is consulted, so a project holding it is no
    /// better off than one without.
    /// </summary>
    private static void DotnetTestRunner(ProjectContext context, List<Diagnostic> diagnostics)
    {
        if (context.GlobalJson is { } globalJson && DeclaresPlatformRunner(globalJson))
        {
            GlobalJsonBelowTheRoot(context, globalJson, diagnostics);
            return;
        }

        diagnostics.Add(new Diagnostic(
            Severity.Warning,
            "PMCP003",
            "`dotnet test` is not pointed at Microsoft.Testing.Platform",
            "Precept runs on Microsoft.Testing.Platform, not VSTest. Without a global.json declaring the " +
            "runner, `dotnet test` fails on the .NET 10 SDK with \"Testing with VSTest target is no " +
            "longer supported\". `dotnet run --project` works either way, which is why this can go " +
            "unnoticed until CI runs the other command.\n\n" +
            "The SDK reads global.json from the directory `dotnet test` is run in and the directories " +
            "above it — not from the project's — so the file belongs at the repository root, beside the " +
            "solution, rather than beside the project. A project property is not an alternative: " +
            "TestingPlatformDotnetTestSupport is ignored on this SDK.",
            "Add {\"test\": {\"runner\": \"Microsoft.Testing.Platform\"}} to the global.json at the " +
            "repository root, creating the file if there is none.",
            context.GlobalJson?.FullName ?? context.ProjectFile.FullName));
    }

    /// <summary>
    /// PMCP010 — a global.json that declares the runner but sits inside the project directory, under
    /// a repository or solution root. The SDK resolves global.json from the working directory upward,
    /// so this file is honoured only when <c>dotnet test</c> is run from inside the project. Run from
    /// the root — a pipeline's checkout, a solution-level <c>dotnet test --project</c> — the command
    /// falls back to VSTest and fails. Precept's own templates shipped exactly this layout, so it is
    /// a common one.
    /// </summary>
    private static void GlobalJsonBelowTheRoot(ProjectContext context, FileInfo globalJson, List<Diagnostic> diagnostics)
    {
        if (globalJson.Directory is not { } directory || !SameDirectory(directory, context.Directory))
        {
            return;
        }

        if (RepositoryRoot.Find(context.Directory.Parent) is not { } root)
        {
            return;
        }

        var rootFile = Path.Combine(root.FullName, "global.json");

        diagnostics.Add(new Diagnostic(
            Severity.Warning,
            "PMCP010",
            "global.json is inside the project, below where `dotnet test` is run from",
            "The .NET SDK reads global.json from the current directory and the directories above it, " +
            "not from the project's. This one is honoured only when `dotnet test` is run from inside " +
            $"'{context.Directory.Name}'. From '{root.FullName}' — a pipeline's checkout, a solution-level " +
            "`dotnet test --project` — the command falls back to VSTest and fails with \"Unknown switch " +
            "--project\" or \"Testing with VSTest target is no longer supported\".\n\n" +
            "A nested global.json also replaces the outer one for everything beneath it, so an SDK " +
            "version pinned at the root no longer applies to this project.",
            $"Move the \"test\" section into '{rootFile}', merging it into the file already there if " +
            "one exists, and delete this one unless it pins something only this project needs.",
            globalJson.FullName));
    }

    private static bool SameDirectory(DirectoryInfo left, DirectoryInfo right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(left.FullName),
            Path.TrimEndingDirectorySeparator(right.FullName),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool DeclaresPlatformRunner(FileInfo globalJson)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(globalJson.FullName));

            return document.RootElement.TryGetProperty("test", out var test) &&
                   test.TryGetProperty("runner", out var runner) &&
                   string.Equals(runner.GetString(), "Microsoft.Testing.Platform", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// PMCP004 — settings files that never reach the test binary. <c>PreceptSettings.Load</c> reads
    /// them from beside the assembly, so a precept.json that stays in the project directory is a
    /// suite silently running on defaults.
    /// </summary>
    private static void SettingsReachOutput(ProjectContext context, List<Diagnostic> diagnostics)
    {
        var settings = context.SettingsFiles;

        if (settings.Count == 0 || !System.IO.Directory.Exists(context.OutputDirectory))
        {
            return;
        }

        var missing = settings
            .Where(file => !File.Exists(Path.Combine(context.OutputDirectory, Path.GetFileName(file))))
            .ToArray();

        if (missing.Length == 0)
        {
            return;
        }

        var disabled = context
            .Property("EnablePreceptSettingsCopy")
            .Equals("false", StringComparison.OrdinalIgnoreCase);

        diagnostics.Add(new Diagnostic(
            Severity.Warning,
            "PMCP004",
            $"{missing.Length} settings file(s) are not in the output directory",
            "Settings are read from beside the test binary. A file that stays behind in the project " +
            "directory changes nothing about the run — the suite uses the defaults and says nothing.\n\n" +
            string.Join('\n', missing.Select(file => $"  - {Path.GetFileName(file)}")) +
            (disabled
                ? "\n\nEnablePreceptSettingsCopy is false in this project, which is what turns off " +
                  "Precept.TestPlatform's copy."
                : "\n\nPrecept.TestPlatform's targets copy precept.json and precept.*.json for you, so " +
                  "this usually means the project is not referencing that package, or the last build " +
                  "predates the file."),
            "Rebuild first. If they still do not appear, add " +
            "<None Update=\"precept*.json\" CopyToOutputDirectory=\"PreserveNewest\" /> to the project.",
            context.OutputDirectory));
    }

    /// <summary>
    /// PMCP005 — a .runsettings file. Visual Studio's Test Explorer applies its environment variables,
    /// and nothing applies the rest, so the same suite has its secrets in one place and not in another.
    /// </summary>
    private static void RunSettings(ProjectContext context, List<Diagnostic> diagnostics)
    {
        var files = VariableSources.Find(context, requested: null)
            .Where(source => source.Path.EndsWith(".runsettings", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (files.Length == 0)
        {
            return;
        }

        var unreadable = files.Any(file => file.Content.Error is not null);
        var ignored = files.Any(file => file.Content.HasOtherSettings);

        diagnostics.Add(new Diagnostic(
            unreadable || ignored ? Severity.Warning : Severity.Info,
            "PMCP005",
            unreadable ? "A .runsettings file cannot be read"
            : ignored ? "Settings in a .runsettings file are not applied"
            : "A .runsettings file is applied by Visual Studio only",
            "Visual Studio's Test Explorer applies the environment variables in a .runsettings file. " +
            "`dotnet test` and `dotnet run` do so only when the file is passed with --precept-variables. " +
            "No other setting in it applies to a Precept run, wherever it is started — parallelism, " +
            "timeouts, data collectors, a results directory — and nothing warns that it was skipped.\n\n" +
            string.Join('\n', files.Select(file => $"  - {file.Path}: {Contents(file.Content)}")),
            "To run with the file's variables, use the command precept_explain_secrets gives, which passes " +
            "--precept-variables." +
            (ignored
                ? " Move the other settings into precept.json, and anything that has to be a command-line " +
                  "option into testconfig.json under \"commandLineOptions\"."
                : string.Empty),
            files[0].Path));

        static string Contents(VariablesFileResult content) => content switch
        {
            { Error: { } error } => error,
            { HasOtherSettings: true, Variables.Count: 0 } => "settings that are not applied",
            { HasOtherSettings: true } => "environment variables, and settings that are not applied",
            _ => "environment variables",
        };
    }

    /// <summary>
    /// PMCP006 — an environment with no overlay. Usually a typo in the name, and the symptom is a
    /// suite running happily against the defaults from precept.json.
    /// </summary>
    private static void EnvironmentOverlay(
        ProjectContext context,
        List<Diagnostic> diagnostics,
        Func<string, string?> variable)
    {
        var winner = EnvironmentResolution.Resolve(context, requested: null, variable);
        var environment = winner.Value!;
        var overlay = $"precept.{environment}.json";

        if (File.Exists(Path.Combine(context.Directory.FullName, overlay)))
        {
            return;
        }

        // The default environment having no overlay is the normal case, not a finding.
        if (environment.Equals(PreceptSettings.DefaultEnvironment, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var available = context.SettingsFiles
            .Select(Path.GetFileName)
            .Where(name => name is not null && name != PreceptSettings.BaseFileName)
            .ToArray();

        diagnostics.Add(new Diagnostic(
            Severity.Warning,
            "PMCP006",
            $"Environment '{environment}' has no overlay file",
            $"The run resolves to '{environment}' (from {winner.Source}), so it would load {overlay} — " +
            "and there is no such file. The run does not fail; it uses precept.json unchanged, which " +
            "looks exactly like a working run against the wrong target.\n\n" +
            (available.Length > 0
                ? "Overlays that do exist: " + string.Join(", ", available)
                : "There are no overlay files in this project."),
            $"Create {overlay}, or correct the environment name at its source ({winner.Origin}).",
            context.Directory.FullName));
    }

    /// <summary>
    /// PMCP007 — a reporter configured on a machine the CI gate will drop it from. Not a fault: it
    /// is the designed behaviour, and it is the first thing someone asks about when a local run
    /// posts nothing.
    /// </summary>
    private static void ReportingCiGate(
        ProjectContext context,
        List<Diagnostic> diagnostics,
        Func<string, string?> variable)
    {
        using var document = context.ReadSettings(PreceptSettings.BaseFileName);

        if (document is null ||
            !document.RootElement.TryGetProperty(PreceptReportingSettings.SectionName, out var reporting) ||
            reporting.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var reporters = reporting
            .EnumerateObject()
            .Where(property => property.Value.ValueKind == JsonValueKind.Object)
            .Select(property => property.Name)
            .ToArray();

        if (reporters.Length == 0)
        {
            return;
        }

        if (PreceptSettings.DetectContinuousIntegration(variable))
        {
            return;
        }

        diagnostics.Add(new Diagnostic(
            Severity.Info,
            "PMCP007",
            $"{reporters.Length} reporter(s) configured, and this machine is not CI",
            $"Configured: {string.Join(", ", reporters)}.\n\n" +
            "The shipped reporters default to CiOnly, and the dispatcher drops a CiOnly reporter " +
            "before starting it when IsContinuousIntegration is false. So a local run posts nothing — " +
            "and, deliberately, does not complain about the API key this machine was never given.\n\n" +
            "This is the designed behaviour, not a misconfiguration. It is reported because 'my " +
            "reporter is configured and nothing arrived' has exactly this cause most of the time.",
            "To exercise a reporter locally, set PRECEPT_ISCONTINUOUSINTEGRATION=true for the run, or " +
            "set \"CiOnly\": false in that reporter's section.",
            Path.Combine(context.Directory.FullName, PreceptSettings.BaseFileName)));
    }

    /// <summary>
    /// PMCP009 — test data files that never reach the test binary. The module's counterpart to
    /// PMCP004, and the reason it is a separate check: <c>Precept.TestPlatform.targets</c> copies
    /// <c>precept*.json</c> but deliberately not data files, whose names are the consumer's to
    /// choose — so this one is not a stale build, it is a copy step nobody was told to write.
    /// </summary>
    private static void TestDataReachesOutput(
        ProjectContext context,
        List<Diagnostic> diagnostics,
        Func<string, string?> variable)
    {
        // Nothing has been copied anywhere on a fresh clone, and reporting that as a fault would be
        // noise on every first run — the same rule PMCP004 follows.
        if (!System.IO.Directory.Exists(context.OutputDirectory))
        {
            return;
        }

        var environment = EnvironmentResolution.Resolve(context, requested: null, variable).Value!;
        var layout = TestDataLayout.For(context, environment);

        if (!layout.InUse(context))
        {
            return;
        }

        var missing = layout.NotCopied;

        if (missing.Count == 0)
        {
            return;
        }

        diagnostics.Add(new Diagnostic(
            Severity.Warning,
            "PMCP009",
            $"{missing.Count} test data file(s) are not in the output directory",
            "Test data is read from beside the test binary, like settings. A data file left behind in " +
            "the project directory is loaded by nothing, and every lookup into it fails with 'no test " +
            "data at ...' — which reads like a data set with the wrong keys rather than a file that " +
            "was never there.\n\n" +
            string.Join('\n', missing.Select(file => $"  - {file.Name}")) + "\n\n" +
            "Precept.TestPlatform's targets copy precept*.json for you and deliberately do not copy " +
            "these: the names are yours to choose, and a glob broad enough to catch them would catch " +
            "a consumer's own JSON too. The 'Data files loaded:' list in the exception is what " +
            "confirms it — an empty one is this.",
            "Rebuild first, in case the last build predates the file. If they still do not appear, add " +
            "<None Update=\"testdata*.json\" CopyToOutputDirectory=\"PreserveNewest\" /> to the project " +
            "— and match the pattern to the file names if they are not the default. " +
            "precept_explain_testdata reports the same files with what is in them.",
            layout.DataDirectory));
    }

    /// <summary>
    /// PMCP008 — a server answering about a project built against a different Precept. This one is
    /// about the tool rather than about the project, and it is here because every other finding is
    /// only as good as the rules behind it: a diagnostic tool that cannot tell you it may be out of
    /// date is the one that misleads you.
    /// </summary>
    private static void VersionSkew(ProjectContext context, List<Diagnostic> diagnostics)
    {
        var project = PreceptVersions.ForProject(context);

        if (project is null || !PreceptVersions.Diverge(PreceptVersions.Server, project.Version))
        {
            return;
        }

        diagnostics.Add(new Diagnostic(
            Severity.Warning,
            "PMCP008",
            $"This server answers out of Precept {PreceptVersions.Server}; the project is built against {project.Version}",
            "A tool package bundles its dependencies, so this server carries a copy of Precept.Core and " +
            "answers out of it. precept_validate_filter parses with that copy's parser, and the " +
            "environment order, settings names and defaults reported here are that copy's too — none of " +
            "which is necessarily what the project's own version does.\n\n" +
            "The checks that read the project's files are unaffected; it is the explanations that can be " +
            "confidently wrong. A globally installed tool is one version for the whole machine, which is " +
            "how a second repository on a second Precept version ends up being answered for by the first.",
            $"Run the server at the project's version rather than installing it once for the machine: in " +
            $".mcp.json use \"command\": \"dnx\" with \"args\": [\"Precept.Mcp@{project.Version}\", \"--yes\"], " +
            $"which fetches and runs that version per invocation. A global install pins with " +
            $"`dotnet tool update --global Precept.Mcp --version {project.Version}`.",
            Path.Combine(context.Directory.FullName, project.Origin)));
    }

    private static string Relative(ProjectContext context, string path) =>
        Path.GetRelativePath(context.Directory.FullName, path);
}
