using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;

namespace Precept.TestPlatform;

/// <summary>
/// Adds Precept's own command line options. The platform only ships <c>--filter-uid</c>, which is fine
/// for an IDE re-running a known test but useless for "run the smoke pack", so Precept provides tag
/// filtering itself.
/// </summary>
public sealed class PreceptCommandLineProvider : ICommandLineOptionsProvider
{
    /// <summary>The option name, used as <c>--precept-filter</c> on the command line.</summary>
    public const string FilterOption = "precept-filter";

    /// <inheritdoc />
    public string Uid => "Precept.CommandLine";

    /// <inheritdoc />
    public string Version => typeof(PreceptCommandLineProvider).Assembly.GetName().Version?.ToString() ?? "0.1.0";

    /// <inheritdoc />
    public string DisplayName => "Precept command line options";

    /// <inheritdoc />
    public string Description => "Tag filtering for Precept tests";

    /// <inheritdoc />
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    /// <inheritdoc />
    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions() =>
    [
        new CommandLineOption(
            FilterOption,
            "Run only tests whose categories match a tag expression, for example \"smoke and not slow\". " +
            "Supports and/or/not and parentheses. The leading @ on a tag is optional, but the value must " +
            "not START with @, because the platform reads a leading @ as a response file: write " +
            "\"smoke and not @slow\" or \"(@smoke and not @slow)\".",
            ArgumentArity.ExactlyOne,
            isHidden: false),
    ];

    /// <inheritdoc />
    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments)
    {
        if (commandOption.Name != FilterOption)
        {
            return ValidationResult.ValidTask;
        }

        // Reject a malformed expression here, while the user is still looking at their command line,
        // rather than failing once the run is already under way.
        return TagExpression.TryParse(arguments[0], out _, out var error)
            ? ValidationResult.ValidTask
            : ValidationResult.InvalidTask(error!);
    }

    /// <inheritdoc />
    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions commandLineOptions) =>
        ValidationResult.ValidTask;

    /// <summary>Reads the tag filter from the parsed command line, if one was supplied.</summary>
    internal static TagExpression? ReadFilter(ICommandLineOptions options)
    {
        if (!options.TryGetOptionArgumentList(FilterOption, out var arguments) || arguments.Length == 0)
        {
            return null;
        }

        return TagExpression.Parse(arguments[0]);
    }
}
