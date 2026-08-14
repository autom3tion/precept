using Microsoft.Extensions.DependencyInjection;

namespace Precept;

/// <summary>
/// How the reporting pipeline itself behaves, bound from the <c>Reporting</c> section of
/// <c>precept.json</c>. What each reporter does with the events it gets is configured in its own
/// subsection of the same block.
/// </summary>
/// <example>
/// <code>
/// {
///   "Reporting": {
///     "Enabled": true,
///     "Teams": { "WebhookUrl": "https://…", "NotifyOn": "Failure" },
///     "ReportPortal": { "Endpoint": "https://rp.example.com", "Project": "acme", "ApiKey": "…" }
///   }
/// }
/// </code>
/// </example>
public sealed class PreceptReportingSettings
{
    /// <summary>The configuration section these settings, and every reporter's own, live under.</summary>
    public const string SectionName = "Reporting";

    /// <summary>
    /// Turns the whole pipeline off. Nothing is constructed and no queue is started, which is what
    /// an overlay wants when a developer's local run should not reach a shared dashboard.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Overrides where every reporter runs, whatever each one says for itself:
    /// <see langword="true"/> confines the lot to a build agent, <see langword="false"/> lets the lot
    /// run anywhere. Unset — the default — each reporter decides, and the three shipped ones are
    /// CI-only.
    /// </summary>
    /// <remarks>
    /// This is the one line a developer adds to <c>precept.local.json</c> for an evening of sending
    /// real reports from their own machine, and the one line a suite of purely local reporters adds
    /// to <c>precept.json</c> to say so once. Whether a run counts as CI is
    /// <see cref="PreceptSettings.IsContinuousIntegration"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// { "Reporting": { "CiOnly": false } }
    /// </code>
    /// </example>
    public bool? CiOnly { get; set; }

    /// <summary>
    /// How many events may be waiting for one reporter before further ones are dropped.
    /// </summary>
    /// <remarks>
    /// The queue is bounded so that a reporter which cannot keep up costs memory rather than
    /// unbounded memory, and dropped rather than blocked: publishing an event is a non-blocking
    /// write, always, because the alternative is a test thread waiting on somebody's HTTP call.
    /// Drops are counted and reported at the end of the run, so a reporter that fell behind says so
    /// instead of quietly producing a short report.
    /// </remarks>
    public int QueueCapacity { get; set; } = 4096;

    /// <summary>
    /// How long the run waits, after the last test, for reporters to finish sending. Whatever is
    /// still queued when it expires is abandoned and reported as abandoned.
    /// </summary>
    public int ShutdownTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// How many times one reporter may throw before it is dropped for the rest of the run. A
    /// destination that is down should cost one message, not one per test.
    /// </summary>
    public int MaxFailures { get; set; } = 10;

    /// <summary>
    /// How many failed tests <see cref="PreceptRunSummary.Failures"/> carries. Zero keeps none;
    /// <see cref="PreceptRunSummary.Failed"/> is the real count either way.
    /// </summary>
    public int MaxTrackedFailures { get; set; } = 100;
}

/// <summary>Registers reporters in the run's container.</summary>
public static class PreceptReporterServiceCollectionExtensions
{
    /// <summary>
    /// Adds a reporter to the run. Call this from your <see cref="IPreceptStartup"/>; every
    /// registered reporter that says it <see cref="IPreceptReporter.IsEnabled"/> receives the run.
    /// </summary>
    /// <typeparam name="TReporter">The reporter. Resolved from the container, so it may take dependencies.</typeparam>
    public static IServiceCollection AddPreceptReporter<TReporter>(this IServiceCollection services)
        where TReporter : class, IPreceptReporter
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IPreceptReporter, TReporter>();
        return services;
    }

    /// <summary>
    /// Adds a reporter and binds its settings from <c>Reporting:&lt;section&gt;</c>, where the
    /// section defaults to the settings type's name without a <c>Precept</c> prefix or a
    /// <c>Settings</c> suffix — <c>PreceptTeamsSettings</c> reads <c>Reporting:Teams</c>.
    /// </summary>
    /// <typeparam name="TReporter">The reporter.</typeparam>
    /// <typeparam name="TSettings">Its settings class, registered as a singleton of its own.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <param name="section">Section under <c>Reporting</c>, when the convention does not give the right name.</param>
    /// <param name="configure">Overrides applied after the section is bound. Useful for a secret read from a vault.</param>
    public static IServiceCollection AddPreceptReporter<TReporter, TSettings>(
        this IServiceCollection services,
        string? section = null,
        Action<TSettings>? configure = null)
        where TReporter : class, IPreceptReporter
        where TSettings : class, new()
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddPreceptSettings(ReporterSection<TSettings>(section), configure);
        services.AddSingleton<IPreceptReporter, TReporter>();
        return services;
    }

    /// <summary>
    /// The configuration path a reporter's settings bind from. Shipped reporters use it so that
    /// their <c>AddPrecept…</c> extension and a hand-written registration agree on where to look.
    /// </summary>
    public static string ReporterSection<TSettings>(string? section = null) =>
        $"{PreceptReportingSettings.SectionName}:{section ?? PreceptSettings.SectionNameFor(typeof(TSettings))}";
}
