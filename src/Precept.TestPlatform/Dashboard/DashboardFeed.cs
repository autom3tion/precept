using System.Collections.Concurrent;
using System.Reflection;
using Precept.Dashboard;
using Precept.TestPlatform.Execution;
using Precept.TestPlatform.Reporting;

namespace Precept.TestPlatform.Dashboard;

internal delegate Task<IDashboardTransport> DashboardConnector(DashboardAddress address, CancellationToken cancellationToken);

/// <summary>
/// Streams one run to a local dashboard, if one is running. The framework and the executor call it
/// on test threads; every such call is a dictionary update and a non-blocking write. One background
/// loop does the rest: looking for the dashboard, and sending new log lines twice a second.
/// </summary>
/// <remarks>
/// Deliberately not an <see cref="IPreceptReporter"/>. The reporting pipeline does not exist when
/// <c>Reporting:Enabled</c> is false, which would switch this off with it; a reporter's events do not
/// carry the <see cref="PreceptTestContext"/> the live log is read from; and every event would be
/// queued twice.
/// </remarks>
internal sealed class DashboardFeed : ITestAttemptObserver
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan LogInterval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(2);

    // A run the dashboard launched is one it is waiting for: the page follows the launch only once a
    // hello names it, and shows a failure's message only if testFinished reaches it. A run of a few
    // fast tests finishes before a background connect completes, so its start waits this long, at
    // most, to connect before the first test, and its end as long again if that failed. A run nobody
    // launched does not wait at all.
    public static readonly TimeSpan LaunchedConnectTimeout = TimeSpan.FromSeconds(3);

    // The limits keep every message far below DashboardProtocol.MaxMessageBytes, which the dashboard
    // treats as a broken peer. A test that logs faster than the live view can carry falls behind in
    // it, and its verdict still arrives with the log's end.
    public const int MaxLogLines = 5_000;
    public const int MaxLineLength = 4_000;
    public const int MaxLinesPerTick = 1_000;
    public const int MaxLogChars = 256_000;

    // Chars are the wrong unit for MaxMessageBytes, which is a byte budget on the serialized message,
    // but a per-message character budget shared across every attempt's lines keeps a LogMessage (or a
    // snapshot's log section) an order of magnitude under the byte limit even with non-ASCII text and
    // the relaxed JSON encoder's occasional multi-byte escape.
    public const int MaxBatchChars = 256_000;

    // A failure's message or stack trace can be arbitrarily large (a diffed payload, a huge stack of
    // async frames) and is not covered by MaxLogChars, which only bounds the test's logged lines.
    public const int MaxFailureFieldChars = 16_000;

    private const int MaxSnapshotRowsPerMessage = 1_000;

    // A dashboard that answers neither the connect nor the handshake is usually starting or stopping,
    // so the same file is tried again on later polls. Three tries bound what a wedged one costs.
    internal const int MaxFailedConnects = 3;

    private readonly Lock _gate = new();
    private readonly HelloMessage _hello;
    private readonly DashboardLocator _locator;
    private readonly DashboardConnector _connect;
    private readonly PreceptReportDiagnostic _diagnostic;
    private readonly LiveViewRegistry? _registry;
    private readonly Dictionary<string, DashboardTestRow> _tests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RunningAttempt> _running = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    // Separate from _stop so that a run's end can stop the loop's clock without abandoning a
    // connect already in flight: abandoning it would leave the dashboard holding a hello with no run
    // behind it, and a second attempt would present the same run id twice.
    private readonly CancellationTokenSource _connectAbort = new();

    private DashboardConnection? _connection;
    private Task? _loop;
    private bool _refused;
    private volatile bool _broken;
    private volatile string? _brokenReason;
    private bool _brokenHandled;
    private int _failedConnects;
    private int _passed;
    private int _failed;
    private int _skipped;
    private int _inconclusive;

    internal DashboardFeed(
        HelloMessage hello,
        DashboardLocator locator,
        DashboardConnector connect,
        PreceptReportDiagnostic diagnostic,
        LiveViewRegistry? registry = null)
    {
        _hello = hello;
        _locator = locator;
        _connect = connect;
        _diagnostic = diagnostic;
        _registry = registry;
    }

    /// <summary>A feed for this run, or <see langword="null"/> on a build agent or when switched off.</summary>
    /// <param name="settings">The run's settings: whether this is a build agent, and whether the feed is switched off.</param>
    /// <param name="runId">The run's one id, the same the run record is written under.</param>
    /// <param name="assemblyName">The test assembly, as the page names the run.</param>
    /// <param name="testCount">How many tests the run selected.</param>
    /// <param name="diagnostic">Where the feed's own lines go.</param>
    /// <param name="registry">The live view sources, or none.</param>
    public static DashboardFeed? Create(
        PreceptSettings settings,
        string runId,
        string assemblyName,
        int testCount,
        PreceptReportDiagnostic diagnostic,
        LiveViewRegistry? registry)
    {
        if (settings.IsContinuousIntegration || !settings.Dashboard.Enabled)
        {
            return null;
        }

        var hello = new HelloMessage
        {
            Protocol = DashboardProtocol.Version,
            PreceptVersion = typeof(DashboardFeed).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "",
            RunId = runId,
            Assembly = assemblyName,
            Environment = settings.Environment,
            Pid = System.Environment.ProcessId,
            TestCount = testCount,
            MaxParallelism = settings.MaxParallelism > 0 ? settings.MaxParallelism : System.Environment.ProcessorCount,
            StartTime = DateTimeOffset.UtcNow,
            ProjectPath = RunOrigin.ProjectPath(),
            LaunchId = RunOrigin.LaunchId(),
        };

        return new DashboardFeed(
            hello,
            new DashboardLocator(DashboardAddressFile.ResolvePath()),
            WebSocketTransport.ConnectAsync,
            diagnostic,
            registry);
    }

    public bool IsConnected => Volatile.Read(ref _connection) is not null;

    /// <summary>The connection this feed currently considers live, for tests that need the actual instance.</summary>
    internal DashboardConnection? Connection => Volatile.Read(ref _connection);

    /// <summary>Starts looking for the dashboard in the background, without waiting for it.</summary>
    internal void Start() => _loop = Task.Run(LoopAsync);

    /// <summary>
    /// Starts the feed. A run the dashboard launched first tries to connect, for at most
    /// <see cref="LaunchedConnectTimeout"/>, so its first test streams in full; any other run returns
    /// at once. Never throws: a dashboard that does not answer leaves the run to carry on without it.
    /// </summary>
    /// <param name="cancellationToken">
    /// The run's own: a run stopped with Ctrl+C while it waits here stops waiting at once, not after
    /// the connect's limit.
    /// </param>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(_hello.LaunchId))
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(_connectAbort.Token, cancellationToken);
            budget.CancelAfter(LaunchedConnectTimeout);
            await TickAsync(budget.Token).ConfigureAwait(false);
        }

        Start();
    }

    public void TestStarting(PreceptTestStarting test, int maxAttempts)
    {
        if (_broken)
        {
            return;
        }

        try
        {
            var row = new DashboardTestRow
            {
                TestId = test.TestId,
                DisplayName = test.DisplayName,
                ClassName = test.ClassName,
                State = DashboardTestState.Running,
                MaxAttempts = maxAttempts,
            };

            Publish(row, new TestStartingMessage
            {
                TestId = test.TestId,
                DisplayName = test.DisplayName,
                ClassName = test.ClassName,
                SuiteName = test.SuiteName,
                StartTime = test.StartTime,
                Categories = test.Categories,
                MaxAttempts = maxAttempts,
            });
        }
        catch (Exception ex)
        {
            MarkBroken(ex);
        }
    }

    public void AttemptStarted(PreceptTestContext context)
    {
        if (_broken)
        {
            return;
        }

        try
        {
            _running[context.TestId] = new RunningAttempt(context);

            if (context.Attempt == 1)
            {
                return;
            }

            lock (_gate)
            {
                if (_tests.TryGetValue(context.TestId, out var row))
                {
                    _tests[context.TestId] = row with { Attempt = context.Attempt };
                }

                _connection?.Post(new AttemptStartingMessage { TestId = context.TestId, Attempt = context.Attempt });
            }
        }
        catch (Exception ex)
        {
            MarkBroken(ex);
        }
    }

    // The attempt's last lines reach the page in testFinished, which carries the whole merged log;
    // reading them here would race the loop over the same attempt.
    public void AttemptEnded(PreceptTestContext context)
    {
        try
        {
            _registry?.EndTest(context.TestId);
        }
        catch (Exception)
        {
            // The registry never throws by design; this keeps a bug in it away from the executor.
        }

        if (_broken)
        {
            return;
        }

        try
        {
            _running.TryRemove(context.TestId, out _);
        }
        catch (Exception ex)
        {
            MarkBroken(ex);
        }
    }

    /// <summary>The registry's view of the current connection: events through the feed's gate, frames straight to the socket's slots.</summary>
    private sealed class LiveViewSink(DashboardFeed feed, DashboardConnection connection) : ILiveViewSink
    {
        public void Post(DashboardMessage message) => feed.PostFromRegistry(connection, message);

        public Task OfferFrame(uint streamId, byte[] frame) => connection.OfferFrame(streamId, frame);

        public void DropFrames(uint streamId) => connection.DropFrames(streamId);

        public void Warn(string message) => _ = feed.WarnAsync(message);
    }

    /// <summary>
    /// Delivers only while <paramref name="connection"/> is still the current one. A registry call that
    /// captured this sink before a reconnect can still run its <c>Post</c> after the swap — Attach reads
    /// the sink under its own lock but posts outside it, and a stream's Watch/End can race the same way
    /// — and without this check the message would go out <see cref="Post(DashboardMessage)"/>'s way,
    /// which always targets whatever connection is current: a stale sink's message would land on the
    /// *new* dashboard instead of being dropped with the connection it belonged to.
    /// </summary>
    internal void PostFromRegistry(DashboardConnection connection, DashboardMessage message)
    {
        lock (_gate)
        {
            if (_connection == connection)
            {
                connection.Post(message);
            }
        }
    }

    /// <summary>
    /// Acts on a command only while <paramref name="connection"/> is still the current one. A reader
    /// of a connection that was just replaced can still deliver a late <c>watch</c>, and the registry
    /// would start that stream on the new connection, for a page that never asked for it.
    /// </summary>
    /// <remarks>
    /// The check is made under the gate but the command runs outside it: <c>Watch</c> takes a
    /// stream's lock and then posts through this gate, so calling it with the gate held would invert
    /// that order. That leaves a window between the check and the call, which a stale command can only
    /// slip through if the old connection's loss and a whole new handshake both fit inside it.
    /// </remarks>
    internal void HandleFromDashboard(DashboardConnection connection, DashboardMessage command)
    {
        lock (_gate)
        {
            if (_connection != connection)
            {
                return;
            }
        }

        _registry?.Handle(command);
    }

    private async Task WarnAsync(string message)
    {
        try
        {
            await _diagnostic(message, PreceptReportSeverity.Warning, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A broken diagnostic sink must not take a frame source down with it.
        }
    }

    public void TestFinished(PreceptTestReport report, int maxAttempts)
    {
        if (_broken)
        {
            return;
        }

        try
        {
            _running.TryRemove(report.TestId, out _);

            switch (report.Outcome)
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
                    Interlocked.Increment(ref _failed);
                    break;
            }

            var durationMs = (long)report.Duration.TotalMilliseconds;
            var row = new DashboardTestRow
            {
                TestId = report.TestId,
                DisplayName = report.DisplayName,
                ClassName = report.ClassName,
                State = DashboardTestState.Finished,
                Outcome = report.Outcome,
                DurationMs = durationMs,
                Attempt = report.Attempts,
                MaxAttempts = maxAttempts,
            };

            // The row is kept whether or not a dashboard is connected — a run with none pays only for
            // this dictionary update. Trimming the log, cutting the failure and resolving artifact
            // paths are real work, so they happen only when there is somewhere to send the result of
            // doing it: the connection is read here, under the same gate as the dictionary write, and
            // the message is built and posted outside the lock once it is known to be worth building.
            DashboardConnection? connection;
            lock (_gate)
            {
                _tests[row.TestId] = row;
                connection = _connection;
            }

            if (connection is null)
            {
                return;
            }

            var message = new TestFinishedMessage
            {
                TestId = report.TestId,
                DisplayName = report.DisplayName,
                ClassName = report.ClassName,
                Outcome = report.Outcome,
                StartTime = report.StartTime,
                EndTime = report.EndTime,
                DurationMs = durationMs,
                Attempts = report.Attempts,
                MaxAttempts = maxAttempts,
                SkipReason = report.SkipReason,
                Failure = report.Failure is { } failure
                    ? new DashboardFailure
                    {
                        Type = failure.GetType().FullName ?? failure.GetType().Name,
                        Message = Cut(failure.Message, MaxFailureFieldChars),
                        StackTrace = failure.StackTrace is { } trace ? Cut(trace, MaxFailureFieldChars) : null,
                    }
                    : null,
                Messages = Trim(report.Messages),
                Artifacts = [.. report.Artifacts.Select(a => new DashboardArtifact { Path = Path.GetFullPath(a.Path), Description = a.Description })],
            };

            connection.Post(message);
        }
        catch (Exception ex)
        {
            MarkBroken(ex);
        }
    }

    public async Task CompleteAsync()
    {
        try
        {
            await CompleteCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            // Nothing reads either token once the loop has ended and the end has been sent.
            _connectAbort.Dispose();
            _stop.Dispose();
        }
    }

    private async Task CompleteCoreAsync()
    {
        // A connect already in flight is let finish rather than abandoned: the dashboard may already
        // hold its hello, and abandoning it there shows the run as disconnected, with no last run
        // recorded - which is how every fast run from a terminal ended. A handshake's limit bounds
        // the wait, and a run with no connect in flight does not wait at all, since the loop is then
        // only sleeping. A launched run is waited for longer; see LaunchedConnectTimeout.
        var launched = !string.IsNullOrEmpty(_hello.LaunchId);
        _connectAbort.CancelAfter(launched ? LaunchedConnectTimeout : HandshakeTimeout);

        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        if (launched)
        {
            await ReachLaunchingDashboardAsync().ConfigureAwait(false);
        }

        // A test thread can break the feed after the loop's last tick. The loop is gone, so the break
        // is handled here: the connection is ended with its one line, and no summary follows it.
        if (_broken && !_brokenHandled)
        {
            _brokenHandled = true;
            await EndConnectionAsync(_brokenReason ?? "unknown error").ConfigureAwait(false);
            return;
        }

        DashboardConnection? connection;
        lock (_gate)
        {
            connection = _connection;
            _connection = null;
        }

        _registry?.Connect(null);

        if (connection is null)
        {
            return;
        }

        FlushLogs(connection);
        connection.Post(new RunFinishedMessage
        {
            EndTime = DateTimeOffset.UtcNow,
            Passed = _passed,
            Failed = _failed,
            Skipped = _skipped,
            Inconclusive = _inconclusive,
        });

        await connection.CompleteAsync(ShutdownGrace).ConfigureAwait(false);
    }

    /// <summary>
    /// The last chance for a launched run that never connected. The snapshot a connection opens with
    /// carries every row, so the dashboard ends up where it would be had it joined at the last test,
    /// and the summary follows it the usual way.
    /// </summary>
    private async Task ReachLaunchingDashboardAsync()
    {
        if (_broken || _refused || _connectAbort.IsCancellationRequested || Volatile.Read(ref _connection) is not null)
        {
            return;
        }

        try
        {
            // Forgotten first: the loop may have read the file already, or failed on it its three times.
            _locator.Forget();
            if (_locator.Poll() is { } address)
            {
                await ConnectAsync(address, _connectAbort.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _refused = true;
            await EndConnectionAsync(ex.Message).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One pass of the loop: notice a broken feed or a lost connection, look for a dashboard, or send
    /// new log lines. Internal so the tests can drive it without waiting on the clock.
    /// </summary>
    internal Task TickAsync() => TickAsync(_connectAbort.Token);

    private async Task TickAsync(CancellationToken connectToken)
    {
        if (_broken)
        {
            if (!_brokenHandled)
            {
                _brokenHandled = true;
                await EndConnectionAsync(_brokenReason ?? "unknown error").ConfigureAwait(false);
            }

            return;
        }

        try
        {
            var connection = Volatile.Read(ref _connection);

            if (connection is { Closed.IsCompleted: true })
            {
                lock (_gate)
                {
                    _connection = null;
                }

                _registry?.Connect(null);
                _locator.Forget();
                await connection.DisposeAsync().ConfigureAwait(false);
                connection = null;
            }

            if (connection is not null)
            {
                FlushLogs(connection);
                return;
            }

            if (!_refused && _locator.Poll() is { } address)
            {
                await ConnectAsync(address, connectToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Nothing the dashboard does may reach a test. Say so once, close whatever connection is
            // open, and stop looking.
            _refused = true;
            await EndConnectionAsync(ex.Message).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Closes the connection, if any, tells the registry nobody is listening any more, and reports
    /// why — used both when a test thread breaks the feed and when the loop itself fails. Never lets
    /// the diagnostic sink's own failure escape, because this already runs from a catch block.
    /// </summary>
    private async Task EndConnectionAsync(string reason)
    {
        DashboardConnection? connection;
        lock (_gate)
        {
            connection = _connection;
            _connection = null;
        }

        _registry?.Connect(null);

        if (connection is not null)
        {
            _locator.Forget();
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        try
        {
            await _diagnostic($"[Precept] Stopped streaming to the dashboard: {reason}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A broken diagnostic sink must not take the loop down with it.
        }
    }

    private void MarkBroken(Exception ex)
    {
        // Written before the volatile flag, which is a release fence: a thread that observes _broken
        // true is guaranteed to observe this reason too.
        _brokenReason = ex.Message;
        _broken = true;
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            await TickAsync().ConfigureAwait(false);

            try
            {
                await Task.Delay(IsConnected ? LogInterval : PollInterval, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ConnectAsync(DashboardAddress address, CancellationToken cancellationToken)
    {
        IDashboardTransport transport;
        try
        {
            transport = await _connect(address, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Announced but not answering: a dashboard starting up or shutting down.
            ConnectFailed();
            return;
        }

        var handshake = await DashboardConnection
            .OpenAsync(transport, _hello with { Token = address.Token }, HandshakeTimeout, cancellationToken)
            .ConfigureAwait(false);

        if (handshake.Rejection is { } rejection)
        {
            _refused = true;
            await _diagnostic(Refusal(address, rejection), PreceptReportSeverity.Warning, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        if (handshake.Connection is not { } connection)
        {
            ConnectFailed();
            return;
        }

        // Under the gate so no test event lands between the snapshot and the connection going live: the
        // page must never see a test finish before it has seen it start. The registry is connected first,
        // inside the same gate: an Attach that runs concurrently either saw no sink yet — and is in the
        // snapshot built below — or saw this one and posts through the gate, after the snapshot.
        lock (_gate)
        {
            _connection = connection;
            _registry?.Connect(new LiveViewSink(this, connection));
            foreach (var chunk in BuildSnapshot())
            {
                connection.Post(chunk);
            }
        }

        // Only now: the dashboard sends the current watches right after welcome, and the registry must be
        // connected to act on them.
        connection.StartReceiving(message => HandleFromDashboard(connection, message));

        await _diagnostic($"[Precept] Streaming this run to the dashboard at {address.PageUrl}", PreceptReportSeverity.Information, CancellationToken.None)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Offers the same file again on the next poll, up to <see cref="MaxFailedConnects"/> failures
    /// in the run. After that only a changed file is tried. A rejection never comes here: it is final.
    /// </summary>
    private void ConnectFailed()
    {
        if (++_failedConnects < MaxFailedConnects)
        {
            _locator.Forget();
        }
    }

    private string Refusal(DashboardAddress address, RejectedMessage rejection)
    {
        if (rejection.Reason != "protocol")
        {
            return $"[Precept] The dashboard at {address.PageUrl} refused this run ({rejection.Reason}). The run carries on without it.";
        }

        var fix = rejection.Protocol < _hello.Protocol
            ? "Update the tool: dotnet tool update --global Precept.Dashboard."
            : "Update this project's Precept packages.";

        return $"[Precept] The dashboard at {address.PageUrl} speaks protocol {rejection.Protocol} and this run speaks {_hello.Protocol}. " +
               $"{fix} The run carries on without it.";
    }

    private void Post(DashboardMessage message)
    {
        lock (_gate)
        {
            _connection?.Post(message);
        }
    }

    private void Publish(DashboardTestRow row, DashboardMessage message)
    {
        lock (_gate)
        {
            _tests[row.TestId] = row;
            _connection?.Post(message);
        }
    }

    /// <summary>
    /// A late joiner's catch-up, as one or more messages: the page applies each as an upsert, so
    /// splitting the test rows into chunks costs nothing on the page and keeps any one message well
    /// under the dashboard's size limit even for a run with tens of thousands of tests. The running
    /// logs and the live sessions are not test rows — they go with the first chunk only. Called with
    /// the gate held, from the loop.
    /// </summary>
    private IEnumerable<SnapshotMessage> BuildSnapshot()
    {
        var logs = new List<DashboardLogEntry>();
        var budget = MaxBatchChars;
        foreach (var attempt in _running.Values)
        {
            // A new dashboard has seen none of it.
            attempt.Sent = 0;

            if (budget > 0 && attempt.Take(ref budget) is { } entry)
            {
                logs.Add(entry);
            }
        }

        var sessions = _registry?.Attached ?? [];
        var rows = _tests.Values.ToArray();

        if (rows.Length == 0)
        {
            yield return new SnapshotMessage { Tests = [], Logs = logs, Sessions = sessions };
            yield break;
        }

        for (var offset = 0; offset < rows.Length; offset += MaxSnapshotRowsPerMessage)
        {
            var count = Math.Min(MaxSnapshotRowsPerMessage, rows.Length - offset);
            yield return new SnapshotMessage
            {
                Tests = new ArraySegment<DashboardTestRow>(rows, offset, count),
                Logs = offset == 0 ? logs : [],
                Sessions = offset == 0 ? sessions : [],
            };
        }
    }

    private void FlushLogs(DashboardConnection connection)
    {
        List<DashboardLogEntry>? entries = null;
        var budget = MaxBatchChars;

        foreach (var attempt in _running.Values)
        {
            if (budget <= 0)
            {
                break;
            }

            if (attempt.Take(ref budget) is { } entry)
            {
                (entries ??= []).Add(entry);
            }
        }

        if (entries is not null)
        {
            connection.Post(new LogMessage { Entries = entries });
        }
    }

    internal static string Cut(string line, int maxLength = MaxLineLength) =>
        line.Length <= maxLength ? line : string.Concat(line.AsSpan(0, maxLength), "…");

    /// <summary>The end of a log, within the limits, with a first line saying what was left out.</summary>
    internal static IReadOnlyList<string> Trim(IReadOnlyList<string> messages)
    {
        var kept = new List<string>();
        var chars = 0;

        for (var i = messages.Count - 1; i >= 0 && kept.Count < MaxLogLines; i--)
        {
            var line = Cut(messages[i]);
            if (chars + line.Length > MaxLogChars)
            {
                break;
            }

            chars += line.Length;
            kept.Add(line);
        }

        kept.Reverse();

        if (kept.Count < messages.Count)
        {
            kept.Insert(0, $"[Precept] The first {messages.Count - kept.Count} lines were trimmed for the dashboard. The TRX has the whole log.");
        }

        return kept;
    }

    private sealed class RunningAttempt(PreceptTestContext context)
    {
        /// <summary>Only ever touched from the loop.</summary>
        public int Sent;

        /// <summary>
        /// Takes up to <see cref="MaxLinesPerTick"/> lines, but stops early once <paramref name="charBudget"/>
        /// — shared with whatever else is going into the same message — runs out. What is left unsent
        /// stays unsent: <see cref="Sent"/> only advances past what was actually taken, so the rest goes
        /// out on a later tick with a fresh budget. The first line of a batch always goes out even if it
        /// alone exceeds the budget, so one very long line cannot stall an attempt forever.
        /// </summary>
        public DashboardLogEntry? Take(ref int charBudget)
        {
            if (charBudget <= 0 || context.MessageCount <= Sent)
            {
                return null;
            }

            var lines = new List<string>();

            foreach (var raw in context.Messages.Skip(Sent).Take(MaxLinesPerTick))
            {
                var line = Cut(raw);

                if (lines.Count > 0 && line.Length > charBudget)
                {
                    break;
                }

                lines.Add(line);
                charBudget -= line.Length;

                if (charBudget <= 0)
                {
                    break;
                }
            }

            if (lines.Count == 0)
            {
                return null;
            }

            Sent += lines.Count;
            return new DashboardLogEntry { TestId = context.TestId, Attempt = context.Attempt, Lines = lines };
        }
    }
}
