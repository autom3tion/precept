using Microsoft.Extensions.DependencyInjection;

namespace Precept.Reporting.AzureDevOps;

/// <summary>
/// Azure DevOps reporting, bound from <c>Reporting:AzureDevOps</c> in <c>precept.json</c>.
/// </summary>
/// <example>
/// <code>
/// {
///   "Reporting": {
///     "AzureDevOps": {
///       "OrganizationUrl": "https://dev.azure.com/acme",
///       "Project": "Web",
///       "TestPlanId": 412,
///       "RunName": "Checkout regression"
///     }
///   }
/// }
/// </code>
/// </example>
public sealed class PreceptAzureDevOpsSettings
{
    /// <summary>Whether to create a test run at all.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// File results only from a build agent, which is the default: a test run belongs to a pipeline,
    /// and results a developer produced while writing a scenario are not the ones a test plan should
    /// show as its latest. Set it to <see langword="false"/> — or <c>Reporting:CiOnly</c>, for every
    /// reporter at once — to file from your own machine.
    /// </summary>
    /// <remarks>
    /// Left on, a local run does not merely file nothing: the reporter is never started, so a
    /// missing <see cref="PersonalAccessToken"/> is not an error either. It becomes one the moment
    /// you ask this machine to file results. What counts as a build agent is
    /// <see cref="PreceptSettings.IsContinuousIntegration"/>.
    /// </remarks>
    public bool CiOnly { get; set; } = true;

    /// <summary>The organization, for example <c>https://dev.azure.com/acme</c>.</summary>
    public string? OrganizationUrl { get; set; }

    /// <summary>The team project the test run belongs to.</summary>
    public string? Project { get; set; }

    /// <summary>
    /// A personal access token with <c>Test Management (read &amp; write)</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// That scope is the whole requirement, <see cref="TestPlanId"/> included — reading the plan's
    /// test points is a test API. <c>Work Items (read)</c> is worth adding but never needed: it is
    /// what lets a planned result carry the test case's real revision instead of its first, and a
    /// token without it files results all the same.
    /// </para>
    /// <para>
    /// From a pipeline this is normally the build's own token, passed in as
    /// <c>PRECEPT_REPORTING__AZUREDEVOPS__PERSONALACCESSTOKEN: $(System.AccessToken)</c> — which
    /// needs the job's <c>Allow scripts to access the OAuth token</c> option, and the build service
    /// identity granted test management rights on the project.
    /// </para>
    /// </remarks>
    public string? PersonalAccessToken { get; set; }

    /// <summary>Name of the test run. Defaults to the assembly name and the environment.</summary>
    public string? RunName { get; set; }

    /// <summary>
    /// Who the run and its results are attributed to — Azure DevOps shows it as <em>Run by</em>.
    /// Defaults to whoever the token belongs to: your own account for a personal access token, and
    /// the build service identity from a pipeline.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Azure DevOps does not fill this in from the token that posted the run, which is why a run that
    /// says nothing about it is shown as <em>Unassigned</em>. Precept asks the organization who the
    /// token is, once per run — and if it is not allowed to, leaves the field alone rather than
    /// failing the run.
    /// </para>
    /// <para>
    /// Set it to attribute a run to somebody else: an identity GUID is used as it stands, and
    /// anything else is sent as a unique name — <c>qa@acme.com</c> — for Azure DevOps to resolve. A
    /// name it cannot resolve leaves the run unassigned, as it was.
    /// </para>
    /// </remarks>
    public string? RunBy { get; set; }

    /// <summary>Test plan the run is filed under, when the results belong to one.</summary>
    /// <remarks>
    /// <para>
    /// A run under a plan is a <em>planned</em> run, and Azure DevOps accepts a result into one only
    /// when it names the <b>test point</b> it fills — a test case in a suite, under a configuration —
    /// not merely the Test Case work item. Precept resolves those points itself, from the work items
    /// its scenarios name through <see cref="TestCaseTagPrefix"/> and
    /// <see cref="TestCaseTitlePattern"/>, so a plan needs no mapping file of its own.
    /// </para>
    /// <para>
    /// What it does need is scenarios that name their work items: a test mapped to none, or to one
    /// with no point in this plan, has no slot to be filed into and is left out of the run. How many
    /// were left out, and why, is written into the run's comment when it completes.
    /// </para>
    /// </remarks>
    public int? TestPlanId { get; set; }

    /// <summary>
    /// Suite within <see cref="TestPlanId"/> whose points the results are filed against, together
    /// with every suite below it. Optional: left unset, the whole plan is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is how one static plan serves several automated runs: each run names the suite it is
    /// for, and only that branch of the plan is filed. A point belongs to the suite its test case was
    /// added to, so a suite that groups its test cases into child suites is read with all of them.
    /// </para>
    /// <para>
    /// A test case held more than once in that branch — in two suites, or under two configurations —
    /// is a separate planned slot each time, and the scenario covering it is reported into each.
    /// </para>
    /// </remarks>
    public int? TestSuiteId { get; set; }

    /// <summary>Build the run is associated with, so it appears on that build's Tests tab.</summary>
    public int? BuildId { get; set; }

    /// <summary>
    /// Tag prefix that names the Test Case work item a scenario covers: <c>@tc:41207</c> files this
    /// test's result against work item 41207. Set it to null or empty to read ids from the title
    /// only.
    /// </summary>
    /// <remarks>
    /// Matched case-insensitively, and the leading <c>@</c> of a Gherkin tag is already stripped by
    /// the time a category reaches a reporter. A test carrying several is reported once per work
    /// item, which is what a scenario covering two test cases means.
    /// </remarks>
    public string? TestCaseTagPrefix { get; set; } = "tc:";

    /// <summary>
    /// Pattern that reads the Test Case work item out of the test's title, so a suite can carry its
    /// ids where they are already visible — <c>Scenario: [41207] A customer checks out</c> — rather
    /// than in a tag per scenario.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A regular expression with a group named <c>id</c>, matched case-insensitively. Every capture
    /// of that group is a work item, which is how the default reads
    /// <c>[41207][41208] A customer checks out</c> as two: a repeated group, one result each.
    /// </para>
    /// <para>
    /// The default is anchored at the start of the title deliberately. An unanchored pattern also
    /// matches ids nobody wrote — <c>Scenario: The cart shows [3] items</c> would be filed against
    /// work item 3 — and Azure DevOps rejects the whole batch when one result names a work item
    /// that is not a Test Case.
    /// </para>
    /// <para>
    /// Other conventions are a pattern away: <c>^\s*(?&lt;id&gt;\d+)\s*[:-]</c> for
    /// <c>41207: A customer checks out</c>, or <c>^\s*TC-(?&lt;id&gt;\d+)\s*[:-]?\s*</c> for
    /// <c>TC-41207 A customer checks out</c>. Set it to null or empty to read ids from tags only.
    /// </para>
    /// </remarks>
    public string? TestCaseTitlePattern { get; set; } = @"^\s*(?:\[(?<id>\d+)\]\s*)+";

    /// <summary>
    /// Report only tests that name a Test Case work item, in a <see cref="TestCaseTagPrefix"/> tag
    /// or through <see cref="TestCaseTitlePattern"/>. Off by default: an unmapped test still belongs
    /// in the run, it just is not linked to a work item.
    /// </summary>
    /// <remarks>
    /// A <see cref="TestPlanId"/> implies it — a planned run has no place to put a result that fills
    /// no test point — so this setting is about ordinary runs.
    /// </remarks>
    public bool OnlyMappedTests { get; set; }

    /// <summary>
    /// How many results are sent per call. Results are batched so that a thousand-scenario suite
    /// costs about ten requests rather than a thousand.
    /// </summary>
    public int BatchSize { get; set; } = 100;

    /// <summary>Upload a test's captured files as attachments of its result.</summary>
    public bool AttachArtifacts { get; set; } = true;

    /// <summary>Largest artifact uploaded, in bytes. Azure DevOps itself caps an attachment at 100 MB.</summary>
    public long MaxAttachmentBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>REST API version the calls ask for.</summary>
    public string ApiVersion { get; set; } = "7.1";

    /// <summary>How long any single call may take, in seconds.</summary>
    public int TimeoutSeconds { get; set; } = 60;
}

/// <summary>Registers the Azure DevOps reporter.</summary>
public static class PreceptAzureDevOpsServiceCollectionExtensions
{
    /// <summary>
    /// Creates an Azure DevOps test run for each Precept run and files the results against it. Call
    /// this from your <see cref="IPreceptStartup"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Overrides applied after <c>Reporting:AzureDevOps</c> is bound.</param>
    public static IServiceCollection AddPreceptAzureDevOpsReporting(
        this IServiceCollection services,
        Action<PreceptAzureDevOpsSettings>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddPreceptSettings(
            PreceptReporterServiceCollectionExtensions.ReporterSection<PreceptAzureDevOpsSettings>(),
            configure);

        services.AddSingleton<IPreceptReporter>(provider =>
            new AzureDevOpsReporter(
                provider.GetRequiredService<PreceptAzureDevOpsSettings>(),
                provider.GetService<PreceptRunLinks>()));

        return services;
    }
}
