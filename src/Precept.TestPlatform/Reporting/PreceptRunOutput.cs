namespace Precept.TestPlatform.Reporting;

/// <summary>What the run says about itself — never about a test — on the platform's output.</summary>
/// <param name="producer">
/// The registered test framework. The platform takes output from the extensions it knows, so every
/// line is written in the framework's name and not in this class's.
/// </param>
/// <param name="device">The platform's output; null for a hosted run, which has none.</param>
/// <param name="settings">The run's settings.</param>
/// <param name="variables">What <c>--precept-variables</c> applied, if it was given.</param>
internal sealed class PreceptRunOutput(
    IOutputDeviceDataProducer producer,
    IOutputDevice? device,
    PreceptSettings settings,
    RunVariables? variables)
{
    /// <summary>Writes a line about the run itself — not about a test — to the platform's output.</summary>
    public async Task ReportAsync(string message, PreceptReportSeverity severity, CancellationToken cancellationToken)
    {
        if (device is null)
        {
            // No output device means a hosted run — the framework's own tests, chiefly. Losing the
            // line entirely would make a misconfigured reporter invisible there.
            (severity is PreceptReportSeverity.Error ? Console.Error : Console.Out).WriteLine(message);
            return;
        }

        // A reporter deliberately sitting out is plain text: colouring it as a warning would make a
        // suite that reports only from CI look faulty on every developer's run.
        IOutputDeviceData data = severity switch
        {
            PreceptReportSeverity.Error => new ErrorMessageOutputDeviceData(message),
            PreceptReportSeverity.Warning => new WarningMessageOutputDeviceData(message),
            _ => new FormattedTextOutputDeviceData(message),
        };

        await device.DisplayAsync(producer, data, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes a line that only a console has a use for: with no output device it is not written at
    /// all, where <see cref="ReportAsync"/> would still find it a way out.
    /// </summary>
    public async Task InformAsync(string message, CancellationToken cancellationToken)
    {
        if (device is not null)
        {
            await device.DisplayAsync(producer, new FormattedTextOutputDeviceData(message), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Says which environment the run is against, how wide it will actually run, and how many tests
    /// the filter took out.
    /// </summary>
    /// <remarks>
    /// Every part exists to stop a silent surprise: a suite run against the wrong environment
    /// because a variable was set months ago, a test missing from the explorer with nothing anywhere
    /// to say why, and a <see cref="PreceptSettings.MaxParallelism"/> that looks ignored because the
    /// run has fewer classes than slots.
    /// </remarks>
    public async Task ReportConfigurationAsync(IReadOnlyList<PreceptTestClass> classes, int excluded, CancellationToken cancellationToken)
    {
        if (device is null)
        {
            return;
        }

        var unit = settings.ParallelScope is PreceptParallelScope.Test ? "tests" : "classes";
        var line = $"[Precept] Environment '{settings.Environment}'. Up to {settings.MaxParallelism} {unit} in parallel.";

        if (excluded > 0)
        {
            var kept = classes.Sum(c => c.Tests.Count);
            line += $" Filter excluded {excluded} of {kept + excluded} tests.";
        }

        await device.DisplayAsync(producer, new FormattedTextOutputDeviceData(line), cancellationToken).ConfigureAwait(false);

        foreach (var (text, isWarning) in variables?.Describe(settings.Environment) ?? [])
        {
            await device.DisplayAsync(
                producer,
                isWarning ? new WarningMessageOutputDeviceData(text) : new FormattedTextOutputDeviceData(text),
                cancellationToken).ConfigureAwait(false);
        }

        await ReportNarrowScopeAsync(classes, cancellationToken).ConfigureAwait(false);

        if (string.Equals(settings.Environment, PreceptSettings.DefaultEnvironment, StringComparison.OrdinalIgnoreCase) ||
            File.Exists(settings.EnvironmentFilePath))
        {
            return;
        }

        await device.DisplayAsync(
            producer,
            new WarningMessageOutputDeviceData(
                $"[Precept] There is no '{Path.GetFileName(settings.EnvironmentFilePath)}' beside the test binary, " +
                $"so the run is using 'precept.json' alone. Check the environment name if that is not what you meant."),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Points out the one case where <see cref="PreceptSettings.MaxParallelism"/> looks broken: a
    /// class-scoped run with fewer classes than slots, where raising the number changes nothing and
    /// the scope is what needs changing.
    /// </summary>
    private async Task ReportNarrowScopeAsync(IReadOnlyList<PreceptTestClass> discovered, CancellationToken cancellationToken)
    {
        var classes = discovered.Count(c => c.Tests.Count > 0);

        // Half the slots is the line between "the last core is idle", which nobody needs telling,
        // and a limit that cannot be approached at all.
        if (device is null ||
            settings.ParallelScope is not PreceptParallelScope.Class ||
            classes * 2 > settings.MaxParallelism ||
            discovered.Sum(c => c.Tests.Count) <= classes)
        {
            return;
        }

        await device.DisplayAsync(
            producer,
            new FormattedTextOutputDeviceData(
                $"[Precept] Only {classes} test {(classes == 1 ? "class has" : "classes have")} tests to run, so at most " +
                $"{classes} of the {settings.MaxParallelism} slots can be used. Set \"ParallelScope\": \"Test\" in " +
                $"precept.json to schedule scenarios individually."),
            cancellationToken).ConfigureAwait(false);
    }
}
