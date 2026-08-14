namespace Precept;

/// <summary>
/// Receives a run's results as they happen, so they can be sent somewhere that is not a file on the
/// agent — ReportPortal, a Teams channel, Azure DevOps test cases, a team's own dashboard.
/// </summary>
/// <remarks>
/// <para>
/// Every method has a default implementation, so a reporter overrides only the events it cares
/// about: a summary notifier needs <see cref="OnRunFinishedAsync"/> alone.
/// </para>
/// <para>
/// <b>Reporters never run on a test's thread.</b> Precept hands each reporter its own queue and
/// pumps it on a background task, so a reporter is called one event at a time, in order, and needs
/// no locking of its own — while a slow HTTP call inside it delays nothing but that reporter's own
/// backlog. What a reporter must not do is block for longer than the run: the pump is drained at
/// the end of the session under <see cref="PreceptReportingSettings.ShutdownTimeoutSeconds"/>, and
/// whatever has not been sent by then is abandoned.
/// </para>
/// <para>
/// A throw is contained: it is reported against the reporter's <see cref="Name"/> and the run
/// carries on. A reporter that keeps throwing is dropped for the rest of the run rather than
/// filling the log — see <see cref="PreceptReportingSettings.MaxFailures"/>.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// public sealed class CsvReporter : IPreceptReporter
/// {
///     private readonly StreamWriter _writer = new("results.csv", append: false);
///
///     public string Name => "Csv";
///
///     public async Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken) =&gt;
///         await _writer.WriteLineAsync($"{test.TestId},{test.Outcome},{test.Duration.TotalMilliseconds}");
///
///     public async Task OnRunFinishedAsync(PreceptRunSummary run, CancellationToken cancellationToken) =&gt;
///         await _writer.DisposeAsync();
/// }
///
/// // In IPreceptStartup.ConfigureServices:
/// services.AddPreceptReporter&lt;CsvReporter&gt;();
/// </code>
/// </example>
public interface IPreceptReporter
{
    /// <summary>
    /// Short name used when Precept has something to say about this reporter. Defaults to the type
    /// name; give it a friendlier one when that would not identify it in a log line.
    /// </summary>
    string Name => GetType().Name;

    /// <summary>
    /// Whether this reporter takes part in the run. Checked once, before the first test, and a
    /// reporter that says no is never constructed a queue or called at all.
    /// </summary>
    /// <remarks>
    /// This is where a configured <c>Enabled</c> flag belongs, so that switching a reporter off in
    /// <c>precept.{environment}.json</c> costs the run nothing rather than pumping events into a
    /// reporter that discards them.
    /// </remarks>
    bool IsEnabled => true;

    /// <summary>
    /// Whether this reporter only takes part on a build agent. Defaults to <see langword="false"/>,
    /// so a reporter that writes a file or posts to something local keeps working wherever the run
    /// does; a reporter that needs a credential and files into a shared dashboard should return
    /// <see langword="true"/>, or a setting of its own defaulting to it, as the shipped three do.
    /// </summary>
    /// <remarks>
    /// A CI-only reporter is left out of a run that is not on an agent — not constructed a queue,
    /// never started, and so never in a position to complain about the endpoint or the API key that
    /// machine was never given. <c>Reporting:CiOnly</c> overrides this for every reporter at once,
    /// and <see cref="PreceptSettings.IsContinuousIntegration"/> is what decides whether a run
    /// counts as CI.
    /// </remarks>
    bool CiOnly => false;

    /// <summary>
    /// Called once, before the first test starts. Throwing here drops this reporter from the run,
    /// with the error reported — which is what a reporter should do when it is enabled but has no
    /// endpoint or credentials to talk to.
    /// </summary>
    Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Called once per test, when it begins. A retry does not raise it again — how many attempts a
    /// test took is on <see cref="PreceptTestReport.Attempts"/> when it finishes.
    /// </summary>
    Task OnTestStartingAsync(PreceptTestStarting test, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Called when a test reaches a verdict, after any retries. This is the event nearly every
    /// reporter is written for.
    /// </summary>
    Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Called once, after the last test. The run waits for this — bounded by
    /// <see cref="PreceptReportingSettings.ShutdownTimeoutSeconds"/> — so a reporter that batches
    /// can flush here.
    /// </summary>
    Task OnRunFinishedAsync(PreceptRunSummary run, CancellationToken cancellationToken) => Task.CompletedTask;
}
