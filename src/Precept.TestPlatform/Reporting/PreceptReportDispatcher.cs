using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;

namespace Precept.TestPlatform.Reporting;

/// <summary>How loudly the pipeline is saying something.</summary>
internal enum PreceptReportSeverity
{
    /// <summary>Worth knowing and not worth colouring — a reporter that is deliberately sitting out.</summary>
    Information,

    /// <summary>Something went wrong once and the run's report is still expected to arrive.</summary>
    Warning,

    /// <summary>The run has lost a report, or part of one.</summary>
    Error,
}

/// <summary>Somewhere for the pipeline to say what has happened to a reporter.</summary>
/// <param name="message">The line to show.</param>
/// <param name="severity">How it should be shown.</param>
/// <param name="cancellationToken">The run's token.</param>
internal delegate Task PreceptReportDiagnostic(string message, PreceptReportSeverity severity, CancellationToken cancellationToken);

/// <summary>
/// Fans a run's events out to the registered <see cref="IPreceptReporter"/>s without letting any of
/// them touch the execution path.
/// </summary>
/// <remarks>
/// <para>
/// Each reporter gets a bounded channel and a pump task of its own. Publishing is a single
/// non-blocking <c>TryWrite</c> per reporter, so the cost to a finishing test is a small record and
/// a few interlocked increments however slow the destination is — and a reporter that hangs on an
/// HTTP call delays only its own backlog, never a test and never another reporter.
/// </para>
/// <para>
/// A queue that fills drops events rather than applying backpressure, because backpressure here
/// means a test thread waiting on somebody's web service. Drops are counted and reported at the end
/// of the run: a report that is short says so, rather than looking complete.
/// </para>
/// </remarks>
internal sealed class PreceptReportDispatcher
{
    private readonly ReporterQueue[] _queues;
    private readonly PreceptReportingSettings _settings;
    private readonly PreceptReportDiagnostic _diagnostic;
    private readonly ConcurrentQueue<PreceptTestReport> _failures = new();
    private readonly string _assemblyName;
    private readonly string _environment;

    private DateTimeOffset _startTime;
    private int _total;
    private int _passed;
    private int _failed;
    private int _skipped;
    private int _inconclusive;
    private int _flaky;

    private PreceptReportDispatcher(
        IReadOnlyList<IPreceptReporter> reporters,
        PreceptSettings settings,
        string assemblyName,
        PreceptReportDiagnostic diagnostic)
    {
        _settings = settings.Reporting;
        _diagnostic = diagnostic;
        _assemblyName = assemblyName;
        _environment = settings.Environment;
        RunId = Guid.NewGuid().ToString("N");

        _queues = [.. reporters.Select(r => new ReporterQueue(r, _settings, diagnostic))];
    }

    /// <summary>Identifier this run is known by to every reporter.</summary>
    public string RunId { get; }

    /// <summary>Names of the reporters taking part, for the run's opening line.</summary>
    public IReadOnlyList<string> ReporterNames => [.. _queues.Select(q => q.Name)];

    /// <summary>
    /// Builds the pipeline for a run, or returns <see langword="null"/> when there is nothing to
    /// report to — reporting switched off, no reporter registered, every one of them disabled, or
    /// every one of them CI-only on a run that is not on a build agent.
    /// </summary>
    /// <remarks>
    /// Resolving the reporters is the one place a bad registration can be caught, and it must not
    /// take the run down with it: a container that cannot build a reporter costs the run its
    /// reporting and says so, rather than failing tests that were about to pass.
    /// </remarks>
    public static async Task<PreceptReportDispatcher?> CreateAsync(
        IServiceProvider services,
        PreceptSettings settings,
        string assemblyName,
        PreceptReportDiagnostic diagnostic,
        CancellationToken cancellationToken)
    {
        if (!settings.Reporting.Enabled)
        {
            return null;
        }

        IPreceptReporter[] enabled;
        IPreceptReporter[] reporters;
        try
        {
            enabled = [.. services.GetServices<IPreceptReporter>().Where(r => r.IsEnabled)];

            // The CI gate is applied here, before a reporter is ever started, because that is what
            // keeps a laptop quiet: a reporter left out never reaches OnRunStartingAsync and so is
            // never in a position to throw over the credentials this machine was never given.
            reporters = settings.IsContinuousIntegration
                ? enabled
                : [.. enabled.Where(r => !(settings.Reporting.CiOnly ?? r.CiOnly))];
        }
        catch (Exception ex)
        {
            await diagnostic(
                $"[Precept] Reporting is off for this run: the registered reporters could not be created. {ex}",
                PreceptReportSeverity.Error,
                cancellationToken).ConfigureAwait(false);

            return null;
        }

        if (reporters.Length < enabled.Length)
        {
            var names = enabled.Except(reporters).Select(SafeNameOf);

            await diagnostic(
                $"[Precept] {string.Join(", ", names)} reporting is CI-only and this run is not on a build agent, " +
                $"so nothing is sent. Add \"Reporting\": {{ \"CiOnly\": false }} to precept.local.json to report " +
                $"from here.",
                PreceptReportSeverity.Information,
                cancellationToken).ConfigureAwait(false);
        }

        return reporters.Length == 0 ? null : new PreceptReportDispatcher(reporters, settings, assemblyName, diagnostic);
    }

    /// <summary>Starts the pumps and tells every reporter the run is beginning.</summary>
    public void RunStarting(int testCount)
    {
        _startTime = DateTimeOffset.UtcNow;

        var starting = new PreceptRunStarting
        {
            RunId = RunId,
            Environment = _environment,
            AssemblyName = _assemblyName,
            StartTime = _startTime,
            TestCount = testCount,
        };

        foreach (var queue in _queues)
        {
            queue.Start();
            queue.Post(new ReportEvent(ReportEventKind.RunStarting, starting));
        }
    }

    /// <summary>Announces a test that is about to run. Called on the test's own thread.</summary>
    public void TestStarting(PreceptTestStarting test) => Post(new ReportEvent(ReportEventKind.TestStarting, test));

    /// <summary>Records a verdict and hands it to every reporter. Called on the test's own thread.</summary>
    public void TestFinished(PreceptTestReport test)
    {
        Interlocked.Increment(ref _total);

        switch (test.Outcome)
        {
            case PreceptOutcome.Passed:
                Interlocked.Increment(ref _passed);
                break;

            case PreceptOutcome.Skipped:
                Interlocked.Increment(ref _skipped);
                break;

            case PreceptOutcome.Inconclusive:
                Interlocked.Increment(ref _inconclusive);
                break;

            default:
                // The increment doubles as the position in the failure list, so the cap is applied
                // without a second counter and without ConcurrentQueue.Count, which walks the queue.
                if (Interlocked.Increment(ref _failed) <= _settings.MaxTrackedFailures)
                {
                    _failures.Enqueue(test);
                }

                break;
        }

        if (test.IsFlaky)
        {
            Interlocked.Increment(ref _flaky);
        }

        Post(new ReportEvent(ReportEventKind.TestFinished, test));
    }

    /// <summary>
    /// Delivers the summary and waits for the queues to drain, bounded by
    /// <see cref="PreceptReportingSettings.ShutdownTimeoutSeconds"/>.
    /// </summary>
    public async Task CompleteAsync(CancellationToken cancellationToken)
    {
        var summary = new PreceptRunSummary
        {
            RunId = RunId,
            Environment = _environment,
            AssemblyName = _assemblyName,
            StartTime = _startTime,
            EndTime = DateTimeOffset.UtcNow,
            Total = _total,
            Passed = _passed,
            Failed = _failed,
            Skipped = _skipped,
            Inconclusive = _inconclusive,
            Flaky = _flaky,
            Failures = [.. _failures],
        };

        // One deadline shared by every queue, so a run with four reporters waits the configured time
        // rather than four times it.
        var deadline = Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _settings.ShutdownTimeoutSeconds)), CancellationToken.None);

        await Task.WhenAll(_queues.Select(q => q.CompleteAsync(summary, deadline, cancellationToken))).ConfigureAwait(false);
    }

    private void Post(in ReportEvent evt)
    {
        foreach (var queue in _queues)
        {
            queue.Post(evt);
        }
    }

    /// <summary>
    /// The reporter's name, without letting a broken <c>Name</c> property become the reason a
    /// failure cannot be reported.
    /// </summary>
    private static string SafeNameOf(IPreceptReporter reporter)
    {
        try
        {
            return reporter.Name;
        }
        catch
        {
            return reporter.GetType().Name;
        }
    }

    private enum ReportEventKind
    {
        RunStarting,
        TestStarting,
        TestFinished,
        RunFinished,
    }

    /// <summary>
    /// One event on its way to the reporters. A struct carrying the payload as <see cref="object"/>
    /// rather than four channels or a closure per reporter: publishing happens once per test per
    /// reporter and should allocate nothing beyond the report itself.
    /// </summary>
    private readonly record struct ReportEvent(ReportEventKind Kind, object Payload);

    /// <summary>One reporter, its backlog, and the pump that empties it.</summary>
    private sealed class ReporterQueue
    {
        /// <summary>How long a reporter gets to notice cancellation before the run stops waiting.</summary>
        private static readonly TimeSpan AbortGrace = TimeSpan.FromSeconds(2);

        private readonly IPreceptReporter _reporter;
        private readonly Channel<ReportEvent> _channel;
        private readonly PreceptReportDiagnostic _diagnostic;
        private readonly CancellationTokenSource _abort = new();
        private readonly int _maxFailures;

        private Task? _pump;
        private int _dropped;
        private int _failures;
        private volatile bool _stopped;

        public ReporterQueue(IPreceptReporter reporter, PreceptReportingSettings settings, PreceptReportDiagnostic diagnostic)
        {
            _reporter = reporter;
            _diagnostic = diagnostic;
            _maxFailures = Math.Max(1, settings.MaxFailures);

            // FullMode.Wait with TryWrite rather than DropWrite: both refuse to block the writer, but
            // this pair says which it did, and a report missing results has to be able to admit it.
            _channel = Channel.CreateBounded<ReportEvent>(new BoundedChannelOptions(Math.Max(1, settings.QueueCapacity))
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
        }

        public string Name => SafeNameOf(_reporter);

        public void Start() => _pump = Task.Run(PumpAsync);

        public void Post(in ReportEvent evt)
        {
            if (_stopped)
            {
                return;
            }

            if (!_channel.Writer.TryWrite(evt))
            {
                Interlocked.Increment(ref _dropped);
            }
        }

        public async Task CompleteAsync(PreceptRunSummary summary, Task deadline, CancellationToken cancellationToken)
        {
            if (_pump is not { } pump)
            {
                return;
            }

            // The summary is the one event worth waiting on a full queue for, so it goes in with an
            // awaiting write rather than a TryWrite that a backlog could drop.
            if (!_stopped)
            {
                var write = _channel.Writer.WriteAsync(new ReportEvent(ReportEventKind.RunFinished, summary)).AsTask();
                await Task.WhenAny(write, deadline).ConfigureAwait(false);
            }

            _channel.Writer.TryComplete();

            if (await Task.WhenAny(pump, deadline).ConfigureAwait(false) != pump)
            {
                await _diagnostic(
                    $"[Precept] Reporter '{Name}' did not finish sending before the reporting shutdown timeout; " +
                    $"whatever it had left is abandoned. Raise Reporting:ShutdownTimeoutSeconds if this run is " +
                    $"simply larger than the destination is quick.",
                    PreceptReportSeverity.Error,
                    cancellationToken).ConfigureAwait(false);

                await _abort.CancelAsync().ConfigureAwait(false);
                await Task.WhenAny(pump, Task.Delay(AbortGrace, CancellationToken.None)).ConfigureAwait(false);
            }

            if (_dropped > 0)
            {
                await _diagnostic(
                    $"[Precept] Reporter '{Name}' fell behind and {_dropped} " +
                    $"{(_dropped == 1 ? "event was" : "events were")} dropped, so its report is incomplete. " +
                    $"Raise Reporting:QueueCapacity, or batch the sends inside the reporter.",
                    PreceptReportSeverity.Error,
                    cancellationToken).ConfigureAwait(false);
            }

            _abort.Dispose();
        }

        /// <summary>
        /// Drains the channel one event at a time, which is what lets a reporter be written without
        /// any thread safety of its own.
        /// </summary>
        /// <remarks>
        /// The loop keeps reading after the reporter is stopped rather than breaking out. A reader
        /// that walks away leaves the channel to fill, and every later <c>TryWrite</c> would then be
        /// counted as a dropped event and reported as data loss that never happened.
        /// </remarks>
        private async Task PumpAsync()
        {
            await foreach (var evt in _channel.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            {
                if (_stopped)
                {
                    continue;
                }

                try
                {
                    await DispatchAsync(evt).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    await RecordFailureAsync(evt, ex).ConfigureAwait(false);
                }
            }
        }

        private Task DispatchAsync(in ReportEvent evt) => evt.Kind switch
        {
            ReportEventKind.RunStarting => _reporter.OnRunStartingAsync((PreceptRunStarting)evt.Payload, _abort.Token),
            ReportEventKind.TestStarting => _reporter.OnTestStartingAsync((PreceptTestStarting)evt.Payload, _abort.Token),
            ReportEventKind.TestFinished => _reporter.OnTestFinishedAsync((PreceptTestReport)evt.Payload, _abort.Token),
            _ => _reporter.OnRunFinishedAsync((PreceptRunSummary)evt.Payload, _abort.Token),
        };

        /// <summary>
        /// Contains a reporter's throw. Counted on the pump, which is single-threaded, so no
        /// interlocking is needed here.
        /// </summary>
        private async Task RecordFailureAsync(ReportEvent evt, Exception exception)
        {
            // Abandoning the reporter is what cancellation means; it is not something it did wrong.
            if (_abort.IsCancellationRequested)
            {
                _stopped = true;
                return;
            }

            _failures++;

            // A reporter that cannot start has nothing to say about the rest of the run either, and
            // this is where a missing endpoint or an unreadable credential surfaces — so it is worth
            // the whole exception rather than just its message.
            if (evt.Kind is ReportEventKind.RunStarting)
            {
                _stopped = true;
                await _diagnostic($"[Precept] Reporter '{Name}' could not start and is off for this run. {exception}", PreceptReportSeverity.Error, CancellationToken.None)
                    .ConfigureAwait(false);
                return;
            }

            if (_failures >= _maxFailures)
            {
                _stopped = true;
                await _diagnostic(
                    $"[Precept] Reporter '{Name}' failed {_failures} times and is off for the rest of the run. " +
                    $"Last failure: {exception.Message}",
                    PreceptReportSeverity.Error,
                    CancellationToken.None).ConfigureAwait(false);
                return;
            }

            if (_failures == 1)
            {
                await _diagnostic(
                    $"[Precept] Reporter '{Name}' failed: {exception.Message}",
                    PreceptReportSeverity.Warning,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
    }
}
