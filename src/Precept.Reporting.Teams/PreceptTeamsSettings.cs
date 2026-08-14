using Microsoft.Extensions.DependencyInjection;

namespace Precept.Reporting.Teams;

/// <summary>When a run is worth a message.</summary>
public enum PreceptTeamsNotifyOn
{
    /// <summary>Post after every run.</summary>
    Always,

    /// <summary>Post only when something failed. A green suite says nothing.</summary>
    Failure,

    /// <summary>Post when something failed, or when a test only passed on a retry.</summary>
    FailureOrFlaky,
}

/// <summary>
/// Teams reporting, bound from <c>Reporting:Teams</c> in <c>precept.json</c>.
/// </summary>
/// <example>
/// <code>
/// {
///   "Reporting": {
///     "Teams": {
///       "NotifyOn": "Failure",
///       "Title": "Checkout regression",
///       "RunUrl": "https://dev.azure.com/acme/web/_build/results?buildId=4821"
///     }
///   }
/// }
/// </code>
/// </example>
public sealed class PreceptTeamsSettings
{
    /// <summary>Whether to post at all. Off in an overlay is how a local run stays out of the channel.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The incoming webhook to post to, from the channel's <c>Workflows</c> connector.
    /// </summary>
    /// <remarks>
    /// A webhook URL is a credential — anyone holding it can post to the channel — so it belongs in
    /// <c>PRECEPT_REPORTING__TEAMS__WEBHOOKURL</c> rather than in a committed <c>precept.json</c>.
    /// </remarks>
    public string? WebhookUrl { get; set; }

    /// <summary>Heading on the card. Defaults to the test assembly's name.</summary>
    public string? Title { get; set; }

    /// <summary>Which runs are worth a message. Defaults to all of them.</summary>
    public PreceptTeamsNotifyOn NotifyOn { get; set; } = PreceptTeamsNotifyOn.Always;

    /// <summary>How many failed tests the card names before it just gives the remaining count.</summary>
    public int MaxFailuresListed { get; set; } = 10;

    /// <summary>Longest a failure message may be on the card, in characters.</summary>
    public int MaxFailureMessageLength { get; set; } = 300;

    /// <summary>Where the card's button goes — the CI build that ran the suite, normally.</summary>
    public string? RunUrl { get; set; }

    /// <summary>Label on that button.</summary>
    public string RunUrlTitle { get; set; } = "Open the run";

    /// <summary>
    /// Extra rows for the card's fact list — a build number, a branch, a release. Values usually
    /// come from CI through <c>PRECEPT_REPORTING__TEAMS__FACTS__BUILD</c>.
    /// </summary>
    public Dictionary<string, string> Facts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long the post may take before it is given up on, in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>Registers the Teams reporter.</summary>
public static class PreceptTeamsServiceCollectionExtensions
{
    /// <summary>
    /// Posts a summary card to a Teams channel at the end of each run. Call this from your
    /// <see cref="IPreceptStartup"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Overrides applied after <c>Reporting:Teams</c> is bound.</param>
    public static IServiceCollection AddPreceptTeamsReporting(
        this IServiceCollection services,
        Action<PreceptTeamsSettings>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddPreceptSettings(
            PreceptReporterServiceCollectionExtensions.ReporterSection<PreceptTeamsSettings>(),
            configure);

        // Constructed here rather than by the container's own constructor selection, so that the
        // test seam for the HTTP handler cannot change which constructor is picked.
        services.AddSingleton<IPreceptReporter>(provider =>
            new TeamsReporter(provider.GetRequiredService<PreceptTeamsSettings>()));

        return services;
    }
}
