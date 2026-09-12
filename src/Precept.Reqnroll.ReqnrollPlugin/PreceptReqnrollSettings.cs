using System.Globalization;
using global::Reqnroll.BindingSkeletons;
using global::Reqnroll.Configuration;

namespace Precept.Reqnroll;

/// <summary>
/// How Reqnroll behaves, bound from the <c>Reqnroll</c> section of <c>precept.json</c> — the same
/// knobs <c>reqnroll.json</c> offers, in the one settings file the suite already has.
/// </summary>
/// <remarks>
/// <para>
/// Nothing registers this: the Reqnroll runtime plugin reads the section itself when Reqnroll builds
/// its global container, which happens as the first scenario starts, so the overlay for the run's
/// environment and any <c>PRECEPT_REQNROLL__*</c> variable have already been applied by then. The
/// generator plugin reads the same section out of the project's <c>precept.json</c> while the
/// feature files are compiled — the keys that shape the generated code are fixed at build time and
/// cannot come from an overlay or the environment.
/// </para>
/// <para>
/// Every key Reqnroll has defaults to what Reqnroll itself defaults to, so a project with no section
/// behaves exactly as one with no <c>reqnroll.json</c> did. Where a project still carries a
/// <c>reqnroll.json</c>, this section wins for the keys it models; only what it does not model —
/// <c>dependencies</c> and the Cucumber Messages <c>formatters</c> — is still read from there.
/// <see cref="ExpandTestDataTokens"/> is the one key that is Precept's own rather than Reqnroll's.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// {
///   "Reqnroll": { "MissingOrPendingStepsOutcome": "Error", "TraceTimings": true }
/// }
/// </code>
/// </example>
public sealed class PreceptReqnrollSettings
{
    /// <summary>
    /// The language feature files are written in when they carry no <c>#language:</c> line, as a
    /// culture name such as <c>de-DE</c>. Read at build time, when the feature files are compiled.
    /// </summary>
    public string FeatureLanguage { get; set; } = ConfigDefaults.FeatureLanguage;

    /// <summary>
    /// The culture step arguments are converted with — how <c>1,5</c> or <c>03/04/2026</c> in a step
    /// is read into a number or a date. Empty means the feature language.
    /// </summary>
    public string BindingCulture { get; set; } = string.Empty;

    /// <summary>Skip the remaining steps of a scenario once one has failed.</summary>
    public bool StopAtFirstError { get; set; } = ConfigDefaults.StopAtFirstError;

    /// <summary>
    /// The outcome of a scenario that reaches a step with no definition, or one whose definition
    /// throws <c>PendingStepException</c>: reported as pending, inconclusive or skipped, or failed as
    /// an error.
    /// </summary>
    public MissingOrPendingStepsOutcome MissingOrPendingStepsOutcome { get; set; } = ConfigDefaults.MissingOrPendingStepsOutcome;

    /// <summary>What a step bound to an <c>[Obsolete]</c> definition does: nothing, warn, pend or fail.</summary>
    public ObsoleteBehavior ObsoleteBehavior { get; set; } = ConfigDefaults.ObsoleteBehavior;

    /// <summary>
    /// Write every passing step to the test's log, not only the failing one. Off, a green scenario
    /// logs nothing and a red one shows only the step that broke.
    /// </summary>
    public bool TraceSuccessfulSteps { get; set; } = ConfigDefaults.TraceSuccessfulSteps;

    /// <summary>Log how long each step took, for steps slower than <see cref="MinTracedDurationMilliseconds"/>.</summary>
    public bool TraceTimings { get; set; } = ConfigDefaults.TraceTimings;

    /// <summary>The shortest step duration worth a timing line, in milliseconds.</summary>
    public int MinTracedDurationMilliseconds { get; set; } = (int)ConfigDefaults.MinTracedDurationAsTimeSpan.TotalMilliseconds;

    /// <summary>
    /// The shape of the step definition skeleton written to the log for a step that has none.
    /// </summary>
    public StepDefinitionSkeletonStyle StepDefinitionSkeletonStyle { get; set; } = ConfigDefaults.StepDefinitionSkeletonStyle;

    /// <summary>
    /// Assemblies searched for step definitions and hooks in addition to the test assembly, by
    /// assembly name — a shared step library, say.
    /// </summary>
    public string[] BindingAssemblies { get; set; } = [];

    /// <summary>
    /// Compile each row of a scenario outline's <c>Examples</c> table into a test of its own, so
    /// rows run, filter and report separately. Off, an outline is one test that runs every row.
    /// Read at build time.
    /// </summary>
    public bool AllowRowTests { get; set; } = ConfigDefaults.AllowRowTests;

    /// <summary>
    /// Tags whose features and scenarios are generated with <c>[NonParallelizable]</c>, so they run
    /// alone after everything else. Read at build time.
    /// </summary>
    public string[] AddNonParallelizableMarkerForTags { get; set; } = [];

    /// <summary>
    /// Generate code-behind without the <c>#line</c> directives that map it back onto the feature
    /// file, so the generated code itself can be stepped through. Read at build time.
    /// </summary>
    public bool AllowDebugGeneratedFiles { get; set; } = ConfigDefaults.AllowDebugGeneratedFiles;

    /// <summary>
    /// Name generated test methods after the scenario title with the spaces removed, rather than
    /// after the title as written. Read at build time.
    /// </summary>
    public bool DisableFriendlyTestNames { get; set; } = ConfigDefaults.DisableFriendlyTestNames;

    /// <summary>
    /// Expand test data <c>{{tokens}}</c> in step arguments, doc strings and data table cells before
    /// a step definition sees them, so a scenario can say <c>"Autotest_{{unique}}"</c> and the step
    /// receives the generated name. Needs <c>Precept.TestData</c> registered. Off, which is the
    /// default, <c>{{</c> in a step is just text and a step that wants a dynamic value calls
    /// <c>TestData.Resolve</c> on the argument itself.
    /// </summary>
    public bool ExpandTestDataTokens { get; set; }

    /// <summary>
    /// Writes these settings onto the configuration Reqnroll has loaded — from <c>reqnroll.json</c>
    /// or its defaults — so that what this section says is what Reqnroll runs with.
    /// </summary>
    /// <remarks>
    /// The generator plugin keeps a reader of its own for the build-time keys, because it targets
    /// .NET Standard 2.0 and is loaded by MSBuild, where none of Precept's configuration exists. The
    /// two agree on the key names by test rather than by sharing code.
    /// </remarks>
    internal void ApplyTo(ReqnrollConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        configuration.FeatureLanguage = CultureInfo.GetCultureInfo(FeatureLanguage);
        configuration.BindingCulture = string.IsNullOrWhiteSpace(BindingCulture)
            ? null
            : CultureInfo.GetCultureInfo(BindingCulture);

        configuration.StopAtFirstError = StopAtFirstError;
        configuration.MissingOrPendingStepsOutcome = MissingOrPendingStepsOutcome;
        configuration.ObsoleteBehavior = ObsoleteBehavior;

        configuration.TraceSuccessfulSteps = TraceSuccessfulSteps;
        configuration.TraceTimings = TraceTimings;
        configuration.MinTracedDuration = TimeSpan.FromMilliseconds(MinTracedDurationMilliseconds);
        configuration.StepDefinitionSkeletonStyle = StepDefinitionSkeletonStyle;

        // Added to, not replaced: an assembly is searched for bindings or it is not, and a list
        // that reqnroll.json contributed to is not made shorter by naming more assemblies here.
        foreach (var assembly in BindingAssemblies)
        {
            if (!string.IsNullOrWhiteSpace(assembly) &&
                !configuration.AdditionalStepAssemblies.Contains(assembly, StringComparer.OrdinalIgnoreCase))
            {
                configuration.AdditionalStepAssemblies.Add(assembly);
            }
        }

        configuration.AllowRowTests = AllowRowTests;
        configuration.AddNonParallelizableMarkerForTags = AddNonParallelizableMarkerForTags;
        configuration.AllowDebugGeneratedFiles = AllowDebugGeneratedFiles;
        configuration.DisableFriendlyTestNames = DisableFriendlyTestNames;
    }
}
