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

    /// <summary>The organization, for example <c>https://dev.azure.com/acme</c>.</summary>
    public string? OrganizationUrl { get; set; }

    /// <summary>The team project the test run belongs to.</summary>
    public string? Project { get; set; }

    /// <summary>
    /// A personal access token with <c>Test Management (read &amp; write)</c>.
    /// </summary>
    /// <remarks>
    /// From a pipeline this is normally the build's own token, passed in as
    /// <c>PRECEPT_REPORTING__AZUREDEVOPS__PERSONALACCESSTOKEN: $(System.AccessToken)</c> — which
    /// needs the job's <c>Allow scripts to access the OAuth token</c> option, and the build service
    /// identity granted test management rights on the project.
    /// </remarks>
    public string? PersonalAccessToken { get; set; }

    /// <summary>Name of the test run. Defaults to the assembly name and the environment.</summary>
    public string? RunName { get; set; }

    /// <summary>Test plan the run is filed under, when the results belong to one.</summary>
    public int? TestPlanId { get; set; }

    /// <summary>Build the run is associated with, so it appears on that build's Tests tab.</summary>
    public int? BuildId { get; set; }

    /// <summary>
    /// Tag prefix that names the Test Case work item a scenario covers: <c>@tc:41207</c> files this
    /// test's result against work item 41207.
    /// </summary>
    /// <remarks>
    /// Matched case-insensitively, and the leading <c>@</c> of a Gherkin tag is already stripped by
    /// the time a category reaches a reporter. A test carrying several is reported once per work
    /// item, which is what a scenario covering two test cases means.
    /// </remarks>
    public string TestCaseTagPrefix { get; set; } = "tc:";

    /// <summary>
    /// Report only tests carrying a <see cref="TestCaseTagPrefix"/> tag. Off by default: an
    /// untagged test still belongs in the run, it just is not linked to a work item.
    /// </summary>
    public bool OnlyMappedTests { get; set; }

    /// <summary>
    /// How many results are sent per call. Results are batched so that a thousand-scenario suite
    /// costs about ten requests rather than a thousand.
    /// </summary>
    public int BatchSize { get; set; } = 100;

    /// <summary>Upload each failed test's captured files as attachments of its result.</summary>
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
            new AzureDevOpsReporter(provider.GetRequiredService<PreceptAzureDevOpsSettings>()));

        return services;
    }
}
