namespace Precept.TestPlatform;

/// <summary>
/// Adds Precept's own command line options. The platform only ships <c>--filter-uid</c>, which is fine
/// for an IDE re-running a known test but useless for "run the smoke pack", so Precept provides tag
/// filtering itself — and nothing at all for choosing which environment a run is against.
/// </summary>
public sealed class PreceptCommandLineProvider : ICommandLineOptionsProvider
{
    /// <summary>The option name, used as <c>--precept-filter</c> on the command line.</summary>
    public const string FilterOption = "precept-filter";

    /// <summary>The option name, used as <c>--precept-environment</c> on the command line.</summary>
    public const string EnvironmentOption = "precept-environment";

    /// <summary>The option name, used as <c>--precept-list-tests-json</c> on the command line.</summary>
    public const string ListTestsJsonOption = "precept-list-tests-json";

    /// <summary>The option name, used as <c>--precept-tests-file</c> on the command line.</summary>
    public const string TestsFileOption = "precept-tests-file";

    /// <summary>The option name, used as <c>--precept-variables</c> on the command line.</summary>
    internal const string VariablesOption = "precept-variables";

    private VariablesFileResult? _variables;
    private SavedVariables? _saved;
    private IReadOnlySet<string>? _testIds;

    // The platform's own option; the listing file is written only by a listing.
    private const string ListTestsOption = "list-tests";

    /// <inheritdoc />
    public string Uid => "Precept.CommandLine";

    /// <inheritdoc />
    public string Version => typeof(PreceptCommandLineProvider).Assembly.GetName().Version?.ToString() ?? "0.1.0";

    /// <inheritdoc />
    public string DisplayName => "Precept command line options";

    /// <inheritdoc />
    public string Description => "Tag filtering and environment selection for Precept tests";

    /// <inheritdoc />
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    /// <inheritdoc />
    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions() =>
    [
        new CommandLineOption(
            FilterOption,
            "Run only tests matching a filter expression, for example \"smoke and not slow\" or " +
            "\"name:*checkout*\". Supports and/or/not, parentheses, the tag:/name:/class: predicates and " +
            "* / ? wildcards. The leading @ on a tag is optional, but the value must not START with @, " +
            "because the platform reads a leading @ as a response file: write " +
            "\"smoke and not @slow\" or \"(@smoke and not @slow)\".",
            ArgumentArity.ExactlyOne,
            isHidden: false),

        new CommandLineOption(
            EnvironmentOption,
            "Environment to run against, selecting the precept.{environment}.json overlay. Overrides " +
            "PRECEPT_ENVIRONMENT and any environment named in precept.json. Settable from a file, " +
            "for an IDE with nowhere to type it: testconfig.json, under \"commandLineOptions\".",
            ArgumentArity.ExactlyOne,
            isHidden: false),

        new CommandLineOption(
            ListTestsJsonOption,
            "With --list-tests, also write the listed tests as JSON to this file. Each test has id, " +
            "name, suite, className, tags, file, line and maxAttempts.",
            ArgumentArity.ExactlyOne,
            isHidden: false),

        new CommandLineOption(
            TestsFileOption,
            "Run only the tests whose ids are listed in this file, one per line. An id with a " +
            "line break is written as a JSON string. Combines with --precept-filter.",
            ArgumentArity.ExactlyOne,
            isHidden: false),

        new CommandLineOption(
            VariablesOption,
            "Set environment variables for this run from a file: a .runsettings file's " +
            "EnvironmentVariables section, or KEY=VALUE lines as in .env. " +
            "\"dashboard:<path to the .csproj>\" takes the ones saved in the dashboard for that project " +
            "and the run's environment. A variable that is already set is left alone.",
            ArgumentArity.ExactlyOne,
            isHidden: false),
    ];

    /// <inheritdoc />
    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments)
    {
        // Reject bad input here, while the user is still looking at their command line, rather than
        // failing once the run is already under way.
        if (commandOption.Name == FilterOption)
        {
            return TestFilterExpression.TryParse(arguments[0], out _, out var error)
                ? ValidationResult.ValidTask
                : ValidationResult.InvalidTask(error!);
        }

        if (commandOption.Name == EnvironmentOption)
        {
            return ValidateEnvironment(arguments[0]);
        }

        if (commandOption.Name == ListTestsJsonOption)
        {
            return ValidateListTestsJson(arguments[0]);
        }

        if (commandOption.Name == TestsFileOption)
        {
            return ValidateTestsFile(arguments[0]);
        }

        if (commandOption.Name == VariablesOption)
        {
            // Kept for the run, because a file may be readable only once: a pipe from the command
            // that decrypts it is empty the second time.
            if (DashboardProject(arguments[0]) is { } project)
            {
                _saved = DashboardVariables.For(project, Environment.GetEnvironmentVariable);
            }
            else
            {
                _variables = VariablesFile.Read(arguments[0]);
            }

            return (_saved?.Error ?? _variables?.Error) is { } problem
                ? ValidationResult.InvalidTask(problem)
                : ValidationResult.ValidTask;
        }

        return ValidationResult.ValidTask;
    }

    /// <inheritdoc />
    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions commandLineOptions) =>
        commandLineOptions.IsOptionSet(ListTestsJsonOption) && !commandLineOptions.IsOptionSet(ListTestsOption)
            // Without --list-tests the tests run and no file is written, which looks like a bug in
            // whatever was waiting for the file rather than a missing option.
            ? ValidationResult.InvalidTask($"--{ListTestsJsonOption} is written only when listing tests: add --{ListTestsOption}.")
            : ValidationResult.ValidTask;

    /// <summary>Reads the tag filter from the parsed command line, if one was supplied.</summary>
    internal static TestFilterExpression? ReadFilter(ICommandLineOptions options) =>
        TryReadValue(options, FilterOption) is { } value ? TestFilterExpression.Parse(value) : null;

    /// <summary>Reads the requested environment from the parsed command line, if one was supplied.</summary>
    internal static string? ReadEnvironment(ICommandLineOptions options) => TryReadValue(options, EnvironmentOption);

    /// <summary>The source of variables named on the parsed command line and what it holds, if one was supplied.</summary>
    /// <param name="options">The parsed command line.</param>
    /// <param name="environment">
    /// The environment the run is against, asked for only when the dashboard is the source: it holds
    /// a set for each, and never a variable that would change the answer.
    /// </param>
    internal (string Path, VariablesFileResult Content)? ReadVariables(ICommandLineOptions options, Func<string> environment)
    {
        if (TryReadValue(options, VariablesOption) is not { } value)
        {
            return null;
        }

        if (DashboardProject(value) is not { } project)
        {
            return (Path.GetFullPath(value), _variables ?? VariablesFile.Read(value));
        }

        var saved = _saved ?? DashboardVariables.For(project, Environment.GetEnvironmentVariable);
        return (
            DashboardVariables.Prefix + saved.Project,
            saved.Error is { } error ? VariablesFileResult.Refused(error) : saved.On(environment()));
    }

    private static string? DashboardProject(string value) =>
        value.StartsWith(DashboardVariables.Prefix, StringComparison.OrdinalIgnoreCase) ? value[DashboardVariables.Prefix.Length..] : null;

    /// <summary>Reads the path to write the discovered-tests JSON to, if one was supplied.</summary>
    internal static string? ReadListTestsJson(ICommandLineOptions options) => TryReadValue(options, ListTestsJsonOption);

    /// <summary>Reads the set of test ids to run from the parsed command line, if one was supplied.</summary>
    internal IReadOnlySet<string>? ReadTestsFile(ICommandLineOptions options) =>
        TryReadValue(options, TestsFileOption) is { } path ? _testIds ?? TestIdsFile.Read(path) : null;

    private static string? TryReadValue(ICommandLineOptions options, string name) =>
        options.TryGetOptionArgumentList(name, out var arguments) && arguments.Length > 0
            ? arguments[0]
            : null;

    /// <summary>
    /// The name becomes part of a file name — <c>precept.{name}.json</c> — so a value that cannot be
    /// one is rejected rather than quietly matching no overlay.
    /// </summary>
    private static Task<ValidationResult> ValidateEnvironment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ValidationResult.InvalidTask($"--{EnvironmentOption} needs an environment name.");
        }

        if (value.AsSpan().Trim().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return ValidationResult.InvalidTask(
                $"'{value}' is not a usable environment name: it becomes part of 'precept.{{environment}}.json'.");
        }

        return ValidationResult.ValidTask;
    }

    /// <summary>The folder must exist so a typo is caught here rather than at the end of discovery.</summary>
    private static Task<ValidationResult> ValidateListTestsJson(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ValidationResult.InvalidTask($"--{ListTestsJsonOption} needs a file path.");
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(value));
        if (directory is not null && !Directory.Exists(directory))
        {
            return ValidationResult.InvalidTask($"'{directory}' does not exist.");
        }

        return ValidationResult.ValidTask;
    }

    private Task<ValidationResult> ValidateTestsFile(string value)
    {
        if (!File.Exists(value))
        {
            return ValidationResult.InvalidTask($"'{value}' does not exist.");
        }

        try
        {
            // Kept for the run, for the reason the variables are: a pipe is empty the second time.
            _testIds = TestIdsFile.Read(value);
            return ValidationResult.ValidTask;
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            return ValidationResult.InvalidTask($"'{value}' cannot be read: {ex.Message}");
        }
    }
}
