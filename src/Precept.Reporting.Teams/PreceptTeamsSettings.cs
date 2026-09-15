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

/// <summary>How the card is laid out.</summary>
/// <remarks>
/// An enum rather than a card the suite hands over, because the choice then binds like every other
/// setting: a pipeline picks <see cref="Pipeline"/> in <c>precept.json</c>, a channel that wants the
/// detail sets <c>PRECEPT_REPORTING__TEAMS__VARIANT=Detailed</c> for one run, and neither needs a
/// code change or a rebuild.
/// </remarks>
public enum PreceptTeamsCardVariant
{
    /// <summary>
    /// The verdict, the counts as tiles, the pass rate and the environment — no failure messages.
    /// This is the default: a channel is where a run is noticed, and the button is where it is
    /// diagnosed.
    /// </summary>
    Summary,

    /// <summary>One line: the verdict, the pass rate, the duration, and the button.</summary>
    Compact,

    /// <summary>
    /// <see cref="Summary"/> followed by the failed tests and their messages, capped by
    /// <see cref="PreceptTeamsSettings.MaxFailuresListed"/> and
    /// <see cref="PreceptTeamsSettings.MaxFailureMessageLength"/>.
    /// </summary>
    Detailed,

    /// <summary>
    /// <see cref="Summary"/> followed by the build the run belongs to — pipeline, build number,
    /// branch, commit and who queued it — read from the agent's own variables. Off a build agent
    /// there is nothing to add and the card is the summary.
    /// </summary>
    Pipeline,
}

/// <summary>Where the card's image goes, when <see cref="PreceptTeamsSettings.ImageUrl"/> names one.</summary>
public enum PreceptTeamsImagePlacement
{
    /// <summary>Nowhere — the image is left off even when a URL is configured.</summary>
    None,

    /// <summary>Small, beside the heading. The default, and what a team logo or a status badge wants.</summary>
    Thumbnail,

    /// <summary>Full width, under the heading.</summary>
    Banner,
}

/// <summary>
/// Teams reporting, bound from <c>Reporting:Teams</c> in <c>precept.json</c>.
/// </summary>
/// <example>
/// <code>
/// {
///   "Reporting": {
///     "Teams": {
///       "Variant": "Pipeline",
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
    /// <summary>Whether to post at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Post only from a build agent, which is the default: a channel wants to hear about the
    /// pipeline's runs, not about every run a developer starts while working on a scenario. Set it
    /// to <see langword="false"/> — or <c>Reporting:CiOnly</c>, for every reporter at once — to post
    /// from your own machine.
    /// </summary>
    /// <remarks>
    /// Left on, a local run does not merely stay out of the channel: the reporter is never started,
    /// so a missing <see cref="WebhookUrl"/> is not an error either. It becomes one the moment you
    /// ask this machine to post. What counts as a build agent is
    /// <see cref="PreceptSettings.IsContinuousIntegration"/>.
    /// </remarks>
    public bool CiOnly { get; set; } = true;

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

    /// <summary>How the card is laid out. Defaults to <see cref="PreceptTeamsCardVariant.Summary"/>.</summary>
    public PreceptTeamsCardVariant Variant { get; set; } = PreceptTeamsCardVariant.Summary;

    /// <summary>Which runs are worth a message. Defaults to all of them.</summary>
    public PreceptTeamsNotifyOn NotifyOn { get; set; } = PreceptTeamsNotifyOn.Always;

    /// <summary>
    /// An image for the card — a pipeline's status badge, a team logo, a shield for the environment.
    /// </summary>
    /// <remarks>
    /// It must be an <c>https</c> address a Teams client can fetch without signing in: the card is
    /// rendered in each reader's client, not on the agent, so a link into a private artifact store
    /// renders as a broken image for everybody. An Azure DevOps status badge —
    /// <c>https://dev.azure.com/acme/web/_apis/build/status/nightly</c> — is the usual answer, and
    /// its own URL already says which build it is showing.
    /// </remarks>
    public string? ImageUrl { get; set; }

    /// <summary>
    /// Where <see cref="ImageUrl"/> goes. Set it to <see cref="PreceptTeamsImagePlacement.None"/> to
    /// drop the image for one environment without losing the URL from the shared file.
    /// </summary>
    public PreceptTeamsImagePlacement ImagePlacement { get; set; } = PreceptTeamsImagePlacement.Thumbnail;

    /// <summary>What a screen reader says in place of <see cref="ImageUrl"/>.</summary>
    public string? ImageAltText { get; set; }

    /// <summary>
    /// How many failed tests the card names before it just gives the remaining count. Read by
    /// <see cref="PreceptTeamsCardVariant.Detailed"/> only — no other variant lists failures.
    /// </summary>
    public int MaxFailuresListed { get; set; } = 10;

    /// <summary>Longest a failure message may be on the card, in characters.</summary>
    public int MaxFailureMessageLength { get; set; } = 300;

    /// <summary>
    /// Where the card's button goes. Left unset on an Azure DevOps or GitHub Actions agent, the card
    /// links to the build that ran the suite — the agent knows its own address, so a test project
    /// does not have to be told it.
    /// </summary>
    public string? RunUrl { get; set; }

    /// <summary>
    /// Label on that button. Defaults to naming the detected build — <c>Open build 20260814.3</c> —
    /// and to <c>Open the run</c> when the URL was configured or no build was found.
    /// </summary>
    public string? RunUrlTitle { get; set; }

    /// <summary>
    /// Add a button for every other destination this run reported to — the ReportPortal launch, the
    /// Azure DevOps test run — as those reporters posted them to <see cref="PreceptRunLinks"/>.
    /// </summary>
    /// <remarks>
    /// On by default: a channel message whose whole job is to be the way in should lead to the
    /// dashboard the run is on. Nothing to configure — the addresses are assigned while the run is
    /// running, so a reporter that opens one posts it and this reads whatever is there. A run where
    /// no other reporter is registered has nothing to add and the card is unchanged.
    /// </remarks>
    public bool LinkToOtherReports { get; set; } = true;

    /// <summary>
    /// Extra rows for the card's fact list — a build number, a branch, a release. Values usually
    /// come from CI through <c>PRECEPT_REPORTING__TEAMS__FACTS__BUILD</c>. A key with no lowercase
    /// letter is written as a label, so that one reads <c>Build</c>; a key typed in its own case is
    /// shown as typed.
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
            new TeamsReporter(
                provider.GetRequiredService<PreceptTeamsSettings>(),
                provider.GetService<PreceptRunLinks>()));

        return services;
    }
}
