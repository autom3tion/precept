using Microsoft.Extensions.DependencyInjection;

namespace Precept.Reporting.ReportPortal;

/// <summary>
/// ReportPortal reporting, bound from <c>Reporting:ReportPortal</c> in <c>precept.json</c>.
/// </summary>
/// <example>
/// <code>
/// {
///   "Reporting": {
///     "ReportPortal": {
///       "Endpoint": "https://rp.example.com",
///       "Project": "acme_regression",
///       "LaunchName": "Checkout regression",
///       "Attributes": { "suite": "regression" }
///     }
///   }
/// }
/// </code>
/// </example>
public sealed class PreceptReportPortalSettings
{
    /// <summary>Whether to report to ReportPortal at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Report only from a build agent, which is the default: a launch belongs to a pipeline, and a
    /// developer's machine has neither the API key nor a reason to add runs to the project's
    /// statistics. Set it to <see langword="false"/> — or <c>Reporting:CiOnly</c>, for every
    /// reporter at once — to report from your own machine.
    /// </summary>
    /// <remarks>
    /// Left on, a local run does not merely send nothing: the reporter is never started, so a
    /// missing <see cref="ApiKey"/> is not an error either. It becomes one the moment you ask this
    /// machine to report, which is the moment you want to hear about it. What counts as a build
    /// agent is <see cref="PreceptSettings.IsContinuousIntegration"/>.
    /// </remarks>
    public bool CiOnly { get; set; } = true;

    /// <summary>Base address of the ReportPortal instance, without the <c>/api</c> path.</summary>
    public string? Endpoint { get; set; }

    /// <summary>The ReportPortal project the launch belongs to.</summary>
    public string? Project { get; set; }

    /// <summary>
    /// The API key of the account the launch is reported under.
    /// </summary>
    /// <remarks>
    /// Supply it from CI as <c>PRECEPT_REPORTING__REPORTPORTAL__APIKEY</c>. A key committed to
    /// <c>precept.json</c> is a key anyone with the repository can post launches with.
    /// </remarks>
    public string? ApiKey { get; set; }

    /// <summary>Name of the launch. Defaults to the test assembly's name.</summary>
    public string? LaunchName { get; set; }

    /// <summary>Description shown on the launch. Defaults to a line naming the environment.</summary>
    public string? Description { get; set; }

    /// <summary>
    /// <c>DEFAULT</c> for a launch everyone sees, <c>DEBUG</c> for one kept out of the project's
    /// statistics — which is what a run from a developer's machine usually wants.
    /// </summary>
    public string LaunchMode { get; set; } = "DEFAULT";

    /// <summary>Attributes put on the launch. The environment is added automatically.</summary>
    public Dictionary<string, string> Attributes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Report each test's category tags as attributes of its test item.</summary>
    public bool ReportCategoriesAsAttributes { get; set; } = true;

    /// <summary>Send the lines a test logged as log entries against its item.</summary>
    public bool LogMessages { get; set; } = true;

    /// <summary>Upload screenshots, traces and other captured files as attachments.</summary>
    public bool AttachArtifacts { get; set; } = true;

    /// <summary>
    /// Largest artifact uploaded, in bytes. A Playwright trace of a long scenario runs to tens of
    /// megabytes and is rarely what anyone opens from a dashboard.
    /// </summary>
    public long MaxAttachmentBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Attach artifacts of passing tests too, rather than only of failures.</summary>
    public bool AttachOnSuccess { get; set; }

    /// <summary>Report this launch as a rerun, so ReportPortal merges it into the previous one.</summary>
    public bool Rerun { get; set; }

    /// <summary>Name or UUID of the launch being rerun, when <see cref="Rerun"/> is set.</summary>
    public string? RerunOf { get; set; }

    /// <summary>How long any single call may take, in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>Registers the ReportPortal reporter.</summary>
public static class PreceptReportPortalServiceCollectionExtensions
{
    /// <summary>
    /// Reports the run to ReportPortal as it happens. Call this from your <see cref="IPreceptStartup"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Overrides applied after <c>Reporting:ReportPortal</c> is bound.</param>
    public static IServiceCollection AddPreceptReportPortalReporting(
        this IServiceCollection services,
        Action<PreceptReportPortalSettings>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddPreceptSettings(
            PreceptReporterServiceCollectionExtensions.ReporterSection<PreceptReportPortalSettings>(),
            configure);

        services.AddSingleton<IPreceptReporter>(provider =>
            new ReportPortalReporter(
                provider.GetRequiredService<PreceptReportPortalSettings>(),
                provider.GetService<PreceptRunLinks>()));

        return services;
    }
}
