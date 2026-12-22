using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Testing.Extensions.TrxReport.Abstractions;
using Microsoft.Testing.Platform.Capabilities.TestFramework;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.OutputDevice;
using Microsoft.Testing.Platform.Extensions.TestFramework;
using Microsoft.Testing.Platform.OutputDevice;
using Microsoft.Testing.Platform.Requests;
using Microsoft.Testing.Platform.TestHost;
using Precept.TestPlatform.Dashboard;
using Precept.TestPlatform.Discovery;
using Precept.TestPlatform.Execution;
using Precept.TestPlatform.Reporting;

namespace Precept.TestPlatform;

/// <summary>
/// Precept's test framework: the Microsoft.Testing.Platform extension that owns discovery and
/// execution. Registering it is what makes a test project run Precept tests.
/// </summary>
public sealed class PreceptTestFramework : ITestFramework, IDataProducer, IOutputDeviceDataProducer
{
    private readonly Assembly _testAssembly;
    private readonly PreceptSettings _settings;
    private readonly IServiceProvider _services;
    private readonly PreceptRunHooks _hooks;
    private readonly TestFilterExpression? _commandLineFilter;
    private readonly string? _listJsonPath;
    private readonly IReadOnlySet<string>? _selectedIds;
    private readonly PreceptTrxReportCapability? _trxReport;
    private readonly IOutputDevice? _output;
    private readonly RunVariables? _variables;

    private IReadOnlyList<PreceptTestClass>? _discovered;
    private int _excludedByConfiguration;
    private PreceptReportDispatcher? _reports;
    private DashboardFeed? _dashboard;
    private RunRecordWriter? _record;

    public PreceptTestFramework(
        Assembly testAssembly,
        PreceptSettings settings,
        IServiceProvider services,
        IPreceptStartup? startup = null,
        TestFilterExpression? commandLineFilter = null)
        : this(testAssembly, settings, services, startup, commandLineFilter, listJsonPath: null, selectedIds: null, trxReport: null, output: null)
    {
    }

    internal PreceptTestFramework(
        Assembly testAssembly,
        PreceptSettings settings,
        IServiceProvider services,
        IPreceptStartup? startup,
        TestFilterExpression? commandLineFilter,
        string? listJsonPath,
        IReadOnlySet<string>? selectedIds,
        PreceptTrxReportCapability? trxReport,
        IOutputDevice? output,
        RunVariables? variables = null)
    {
        _testAssembly = testAssembly ?? throw new ArgumentNullException(nameof(testAssembly));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _hooks = new PreceptRunHooks(startup, _services);
        _commandLineFilter = commandLineFilter;
        _listJsonPath = listJsonPath;
        _selectedIds = selectedIds;
        _trxReport = trxReport;
        _output = output;
        _variables = variables;
    }

    /// <summary>Whether this run is writing a TRX report and nodes should carry its properties.</summary>
    private bool WritesTrx => _trxReport?.IsEnabled is true;

    /// <inheritdoc />
    public string Uid => "Precept";

    /// <inheritdoc />
    public string Version => typeof(PreceptTestFramework).Assembly.GetName().Version?.ToString() ?? "0.1.0";

    /// <inheritdoc />
    public string DisplayName => "Precept";

    /// <inheritdoc />
    public string Description => "Precept test automation framework";

    /// <inheritdoc />
    public Type[] DataTypesProduced => [typeof(TestNodeUpdateMessage)];

    /// <inheritdoc />
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    /// <inheritdoc />
    /// <remarks>
    /// The project's <see cref="IPreceptStartup.BeforeRunAsync"/> is deliberately not called here.
    /// The platform opens a session for a discovery request too — <c>--list-tests</c>, and a test
    /// explorer refreshing its tree after every build — and a hook that seeds data or signs a
    /// browser in must not run on those. It waits for the first request that runs tests, in
    /// <see cref="RunAsync"/>, the same place the reporting pipeline is brought up for the same reason.
    /// </remarks>
    public async Task<CreateTestSessionResult> CreateTestSessionAsync(CreateTestSessionContext context)
    {
        try
        {
            Discover();
            await ReportRunConfigurationAsync(context.CancellationToken).ConfigureAwait(false);

            return new CreateTestSessionResult { IsSuccess = true };
        }
        catch (Exception ex)
        {
            return new CreateTestSessionResult
            {
                IsSuccess = false,
                ErrorMessage = $"Precept failed to start the session for '{_testAssembly.GetName().Name}': {ex}",
            };
        }
    }

    /// <inheritdoc />
    public async Task ExecuteRequestAsync(ExecuteRequestContext context)
    {
        try
        {
            var classes = Discover();

            switch (context.Request)
            {
                case DiscoverTestExecutionRequest discover:
                    await DiscoverAsync(context, classes, discover).ConfigureAwait(false);
                    break;

                case RunTestExecutionRequest run:
                    await RunAsync(context, classes, run).ConfigureAwait(false);
                    break;
            }
        }
        finally
        {
            context.Complete();
        }
    }

    /// <inheritdoc />
    public async Task<CloseTestSessionResult> CloseTestSessionAsync(CloseTestSessionContext context)
    {
        try
        {
            // Only when BeforeRunAsync ran: a session that only discovered tests owes no teardown.
            await _hooks.FinishAsync().ConfigureAwait(false);

            return new CloseTestSessionResult { IsSuccess = true };
        }
        catch (Exception ex)
        {
            return new CloseTestSessionResult
            {
                IsSuccess = false,
                ErrorMessage = $"Precept's IPreceptStartup.AfterRunAsync failed: {ex}",
            };
        }
        finally
        {
            // Before the container goes: the reporters live in it, and a batching one still has a
            // summary to send.
            await CompleteReportingAsync(context.CancellationToken).ConfigureAwait(false);
            await DisposeServicesAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Lets the reporters finish, and makes sure that whatever they do while finishing cannot lose
    /// the run its results — the tests are over and their verdicts are already published.
    /// </summary>
    private async Task CompleteReportingAsync(CancellationToken cancellationToken)
    {
        if (_reports is null)
        {
            return;
        }

        try
        {
            await _reports.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await ReportAsync($"[Precept] Shutting the reporting pipeline down failed: {ex.Message}", PreceptReportSeverity.Error, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _reports = null;
        }
    }

    /// <summary>Writes a line about the run itself — not about a test — to the platform's output.</summary>
    private async Task ReportAsync(string message, PreceptReportSeverity severity, CancellationToken cancellationToken)
    {
        if (_output is null)
        {
            // No output device means a hosted run — the framework's own tests, chiefly. Losing the
            // line entirely would make a misconfigured reporter invisible there.
            (severity is PreceptReportSeverity.Error ? Console.Error : Console.Out).WriteLine(message);
            return;
        }

        // A reporter deliberately sitting out is plain text: colouring it as a warning would make a
        // suite that reports only from CI look faulty on every developer's run.
        IOutputDeviceData data = severity switch
        {
            PreceptReportSeverity.Error => new ErrorMessageOutputDeviceData(message),
            PreceptReportSeverity.Warning => new WarningMessageOutputDeviceData(message),
            _ => new FormattedTextOutputDeviceData(message),
        };

        await _output.DisplayAsync(this, data, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Tears down the run's container, after the project's own <c>AfterRunAsync</c> has had its
    /// turn at it.
    /// </summary>
    /// <remarks>
    /// Nothing else owns the root provider, so this is the only point at which a singleton holding
    /// run-scoped state — a container host, test data created for the whole run — can release it.
    /// A teardown failure is reported rather than thrown: the run is over, and losing the results
    /// over cleanup that could not reach the environment would help nobody.
    /// </remarks>
    private async Task DisposeServicesAsync()
    {
        try
        {
            switch (_services)
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Precept] Disposing the run's services failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Builds the test model once per run, with the <c>Filter</c> section of <c>precept.json</c>
    /// already applied.
    /// </summary>
    /// <remarks>
    /// Filtering here rather than on the way out is what makes those tests genuinely absent: they
    /// are never published as discovered nodes, so no test explorer lists them, and a later run
    /// request naming one by uid — which is what a stale explorer tree sends — finds nothing to run.
    /// </remarks>
    private IReadOnlyList<PreceptTestClass> Discover()
    {
        if (_discovered is not null)
        {
            return _discovered;
        }

        var (kept, excluded) = PreceptTestSelection.Apply(
            PreceptTestDiscoverer.Discover(_testAssembly, _settings),
            _settings.Filter);

        _excludedByConfiguration = excluded;
        _discovered = kept;

        return kept;
    }

    /// <summary>
    /// Says which environment the run is against, how wide it will actually run, and how many tests
    /// the filter took out.
    /// </summary>
    /// <remarks>
    /// Every part exists to stop a silent surprise: a suite run against the wrong environment
    /// because a variable was set months ago, a test missing from the explorer with nothing anywhere
    /// to say why, and a <see cref="PreceptSettings.MaxParallelism"/> that looks ignored because the
    /// run has fewer classes than slots.
    /// </remarks>
    private async Task ReportRunConfigurationAsync(CancellationToken cancellationToken)
    {
        if (_output is null)
        {
            return;
        }

        var unit = _settings.ParallelScope is PreceptParallelScope.Test ? "tests" : "classes";
        var line = $"[Precept] Environment '{_settings.Environment}'. Up to {_settings.MaxParallelism} {unit} in parallel.";

        if (_excludedByConfiguration > 0)
        {
            var kept = _discovered?.Sum(c => c.Tests.Count) ?? 0;
            line += $" Filter excluded {_excludedByConfiguration} of {kept + _excludedByConfiguration} tests.";
        }

        await _output.DisplayAsync(this, new FormattedTextOutputDeviceData(line), cancellationToken).ConfigureAwait(false);

        foreach (var (text, isWarning) in _variables?.Describe(_settings.Environment) ?? [])
        {
            await _output.DisplayAsync(
                this,
                isWarning ? new WarningMessageOutputDeviceData(text) : new FormattedTextOutputDeviceData(text),
                cancellationToken).ConfigureAwait(false);
        }

        await ReportNarrowScopeAsync(cancellationToken).ConfigureAwait(false);

        if (string.Equals(_settings.Environment, PreceptSettings.DefaultEnvironment, StringComparison.OrdinalIgnoreCase) ||
            File.Exists(_settings.EnvironmentFilePath))
        {
            return;
        }

        await _output.DisplayAsync(
            this,
            new WarningMessageOutputDeviceData(
                $"[Precept] There is no '{Path.GetFileName(_settings.EnvironmentFilePath)}' beside the test binary, " +
                $"so the run is using 'precept.json' alone. Check the environment name if that is not what you meant."),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Points out the one case where <see cref="PreceptSettings.MaxParallelism"/> looks broken: a
    /// class-scoped run with fewer classes than slots, where raising the number changes nothing and
    /// the scope is what needs changing.
    /// </summary>
    private async Task ReportNarrowScopeAsync(CancellationToken cancellationToken)
    {
        var classes = _discovered?.Count(c => c.Tests.Count > 0) ?? 0;

        // Half the slots is the line between "the last core is idle", which nobody needs telling,
        // and a limit that cannot be approached at all.
        if (_output is null ||
            _settings.ParallelScope is not PreceptParallelScope.Class ||
            classes * 2 > _settings.MaxParallelism ||
            (_discovered?.Sum(c => c.Tests.Count) ?? 0) <= classes)
        {
            return;
        }

        await _output.DisplayAsync(
            this,
            new FormattedTextOutputDeviceData(
                $"[Precept] Only {classes} test {(classes == 1 ? "class has" : "classes have")} tests to run, so at most " +
                $"{classes} of the {_settings.MaxParallelism} slots can be used. Set \"ParallelScope\": \"Test\" in " +
                $"precept.json to schedule scenarios individually."),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task DiscoverAsync(
        ExecuteRequestContext context,
        IReadOnlyList<PreceptTestClass> classes,
        DiscoverTestExecutionRequest request)
    {
        var sessionUid = request.Session.SessionUid;
        var published = Filter(classes, request.Filter).ToArray();

        foreach (var test in published)
        {
            var node = CreateNode(test);
            node.Properties.Add(DiscoveredTestNodeStateProperty.CachedInstance);

            await context.MessageBus
                .PublishAsync(this, new TestNodeUpdateMessage(sessionUid, node))
                .ConfigureAwait(false);
        }

        if (_listJsonPath is not null)
        {
            // Written from exactly the tests published above, so a tool reading the file and a tool
            // reading the platform's discovery see the same suite.
            PreceptTestListing.Write(_listJsonPath, published);
        }
    }

    private async Task RunAsync(
        ExecuteRequestContext context,
        IReadOnlyList<PreceptTestClass> classes,
        RunTestExecutionRequest request)
    {
        var sessionUid = request.Session.SessionUid;

        // The run's one clock. Every test runs under its token, so a run that is out of time cuts
        // off what is in flight and reports the rest as not run instead of holding the agent.
        using var deadline = new PreceptRunDeadline(_settings, context.CancellationToken, Debugger.IsAttached);

        // Materialised because the reporters are told up front how many tests are coming, and a
        // filter chain enumerated twice would discover them twice.
        var selected = Filter(classes, request.Filter).ToArray();

        // One id for the run, wherever it is written down: the record on disk and the live feed
        // describe the same run, and whatever reads both matches them by it.
        var runId = Guid.NewGuid().ToString("N");

        // The pipe before the record, because the record is where a tool learns the pipe's name.
        var pipe = await OpenPipeAsync().ConfigureAwait(false);
        _record = await StartRecordAsync(runId, selected.Length, pipe?.Name).ConfigureAwait(false);
        _dashboard = await StartDashboardAsync(runId, selected.Length, pipe).ConfigureAwait(false);
        var executor = new PreceptTestExecutor(_services, deadline, observer: _dashboard);

        try
        {
            // The project's run-level setup, here and not at session creation: this is the first point
            // that knows tests are about to run rather than be listed.
            var startupFailure = await StartRunAsync(context.CancellationToken).ConfigureAwait(false);

            await StartReportingAsync(selected.Length, context.CancellationToken).ConfigureAwait(false);

            // A setup that failed is reported the way a broken [BeforeSuite] is, only for every test:
            // each one fails with the hook's exception and nothing runs, not even a class's own hooks,
            // against an environment the project could not prepare. Thrown instead, it takes the
            // process down (exit 134) before the session closes — no TRX, nothing to the reporters,
            // and no AfterRunAsync for whatever the hook managed to start.
            if (startupFailure is not null)
            {
                foreach (var test in selected)
                {
                    var starting = Starting(test);
                    _reports?.TestStarting(starting);
                    _dashboard?.TestStarting(starting, test.MaxAttempts);
                    await PublishResultAsync(context, sessionUid, test, NotRunOutcome(startupFailure)).ConfigureAwait(false);
                }

                return;
            }

            await new PreceptTestSchedule(_settings).RunAsync(
                selected,
                async (testClass, test, setupFailure) =>
                {
                    var node = CreateNode(test);

                    node.Properties.Add(InProgressTestNodeStateProperty.CachedInstance);
                    await context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(sessionUid, node)).ConfigureAwait(false);

                    var starting = Starting(test);
                    _reports?.TestStarting(starting);
                    _dashboard?.TestStarting(starting, test.MaxAttempts);

                    // A broken [BeforeSuite] hook fails every test in the class rather than
                    // silently letting them run against half-built state. A hook that abandons the feature
                    // on purpose — an @ignore tag, a pending binding, an environment it cannot test — is
                    // not a failure, and skips the class instead.
                    var result = setupFailure is not null
                        ? SetupOutcome(setupFailure, testClass)
                        : await executor.RunAsync(test, deadline.Token).ConfigureAwait(false);

                    await PublishResultAsync(context, sessionUid, test, result).ConfigureAwait(false);
                },
                deadline.Token).ConfigureAwait(false);

            if (deadline.HasExpired)
            {
                await ReportAsync(
                    $"[Precept] The run exceeded its {_settings.RunTimeoutMinutes} minute limit (RunTimeoutMinutes). " +
                    "Tests still running were cut off and the rest were not run; each is reported as failed with that reason.",
                    PreceptReportSeverity.Error,
                    context.CancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            // Here and not at session close: the platform may send several run requests in one
            // session, and each is a run of its own on the dashboard.
            await CompleteDashboardAsync().ConfigureAwait(false);
            await CompleteRecordAsync().ConfigureAwait(false);
        }
    }

    private async Task PublishResultAsync(
        ExecuteRequestContext context,
        SessionUid sessionUid,
        PreceptTestCase test,
        PreceptTestResult result)
    {
        var node = CreateNode(test);

        node.Properties.Add(new TimingProperty(new TimingInfo(result.StartTime, result.EndTime, result.Duration)));

        if (result.Attempts > 1)
        {
            node.Properties.Add(new TestMetadataProperty("precept.attempts", result.Attempts.ToString()));
        }

        AddArtifacts(node, result);

        // What the test logged, as the platform's own notion of a test's output. Without this the
        // lines only ever surfaced through the failure explanation, so a passing test's log — which
        // for a Gherkin scenario is the list of steps it ran — was reported nowhere at all. The
        // platform's --show-stdout decides whether it is printed; an IDE shows it per test either way.
        if (result.Messages.Count > 0)
        {
            node.Properties.Add(new StandardOutputProperty(
                string.Join(System.Environment.NewLine, result.Messages)));
        }

        if (WritesTrx)
        {
            AddTrxResultProperties(node, result);
        }

        node.Properties.Add(result.Outcome switch
        {
            PreceptOutcome.Passed => PassedTestNodeStateProperty.CachedInstance,
            PreceptOutcome.Skipped => new SkippedTestNodeStateProperty(result.SkipReason ?? "Skipped."),
            PreceptOutcome.Inconclusive => new SkippedTestNodeStateProperty(
                result.Failure?.Message ?? "Inconclusive."),
            _ => new FailedTestNodeStateProperty(
                result.Failure ?? new PreceptAssertionException("Test failed without an exception."),
                BuildFailureExplanation(result)),
        });

        await context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(sessionUid, node)).ConfigureAwait(false);

        // After the platform has the verdict, and never awaited: handing a result to the reporters
        // is a record and a non-blocking write per reporter, whatever the destination costs.
        if (_reports is not null || _dashboard is not null || _record is not null)
        {
            var report = BuildReport(test, result);
            _reports?.TestFinished(report);
            _dashboard?.TestFinished(report, test.MaxAttempts);
            _record?.TestFinished(report, test.MaxAttempts);
        }
    }

    /// <summary>
    /// Runs the project's <see cref="IPreceptStartup.BeforeRunAsync"/> and returns what it threw,
    /// if anything, after saying so on the platform's output. The caller decides what a run without
    /// its setup looks like; this only makes sure the cause is on the console before it does.
    /// </summary>
    private async Task<Exception?> StartRunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _hooks.StartAsync().ConfigureAwait(false);
            return null;
        }
        catch (Exception ex)
        {
            await ReportAsync($"[Precept] {ex.Message} — no test will run.", PreceptReportSeverity.Error, cancellationToken)
                .ConfigureAwait(false);
            return ex;
        }
    }

    private static PreceptTestStarting Starting(PreceptTestCase test) => new()
    {
        TestId = test.Uid,
        DisplayName = test.DisplayName,
        ClassName = test.DeclaringClass.Type.FullName ?? test.DeclaringClass.Type.Name,
        SuiteName = test.DeclaringClass.SuiteName,
        SuiteDescription = test.DeclaringClass.SuiteDescription,
        StartTime = DateTimeOffset.UtcNow,
        Categories = test.Categories,
    };

    /// <summary>The verdict of a test the run could not get as far as running.</summary>
    internal static PreceptTestResult NotRunOutcome(Exception failure)
    {
        var now = DateTimeOffset.UtcNow;

        return new PreceptTestResult
        {
            Outcome = PreceptOutcome.Failed,
            Failure = failure,
            StartTime = now,
            EndTime = now,
            Duration = TimeSpan.Zero,
        };
    }

    /// <summary>
    /// Brings the reporting pipeline up for a run, and only for a run — a discovery request, or
    /// <c>--list-tests</c>, must not open a ReportPortal launch or post to a Teams channel.
    /// </summary>
    private async Task StartReportingAsync(int testCount, CancellationToken cancellationToken)
    {
        _reports = await PreceptReportDispatcher.CreateAsync(
            _services,
            _settings,
            _testAssembly.GetName().Name ?? "tests",
            ReportAsync,
            cancellationToken).ConfigureAwait(false);

        if (_reports is null)
        {
            return;
        }

        _reports.RunStarting(testCount);

        if (_output is not null)
        {
            await _output.DisplayAsync(
                this,
                new FormattedTextOutputDeviceData(
                    $"[Precept] Reporting to {string.Join(", ", _reports.ReporterNames)} (run {_reports.RunId})."),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Opens what a tool on this machine connects to in order to follow the run. None when the
    /// <c>Dashboard</c> setting says so — by default on a build agent — and none when the system
    /// refuses: a run that cannot be followed is still a run.
    /// </summary>
    private async Task<RunPipe?> OpenPipeAsync()
    {
        if (!_settings.DashboardEnabled)
        {
            return null;
        }

        var pipe = RunPipe.TryOpen(out var error);
        if (pipe is null)
        {
            await ReportAsync($"[Precept] This run cannot be followed live: {error}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }

        return pipe;
    }

    /// <summary>
    /// Starts serving whoever connects to the run's pipe, for a run and never for a discovery
    /// request. Nothing here waits for anyone: the run does not know, and does not ask, whether a
    /// dashboard exists.
    /// </summary>
    private async Task<DashboardFeed?> StartDashboardAsync(string runId, int testCount, RunPipe? pipe)
    {
        try
        {
            var feed = DashboardFeed.Create(
                _settings,
                runId,
                _testAssembly.GetName().Name ?? "tests",
                testCount,
                ReportAsync,
                _services.GetService<LiveViewRegistry>(),
                pipe);

            feed?.Start();
            return feed;
        }
        catch (Exception ex)
        {
            // The one feed entry point outside the feed's own guards. An exception here would leave
            // ExecuteRequestAsync, which the platform treats as a crash, for a run nobody was following.
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            await ReportAsync($"[Precept] The run's live feed could not start: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
            return null;
        }
    }

    private async Task CompleteDashboardAsync()
    {
        if (_dashboard is not { } feed)
        {
            return;
        }

        _dashboard = null;

        try
        {
            await feed.CompleteAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await ReportAsync($"[Precept] Closing the dashboard feed failed: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts the run's record, for a run and never for a discovery request: this is called from
    /// <see cref="RunAsync"/> only, and only where the <c>Dashboard</c> setting allows it. The
    /// record is the dashboard's, so a build agent writes none unless that says <c>Always</c>: it
    /// holds every test's log a second time, beside the TRX, where nothing on the agent reads it.
    /// </summary>
    private async Task<RunRecordWriter?> StartRecordAsync(string runId, int testCount, string? pipeName)
    {
        if (!_settings.DashboardEnabled)
        {
            return null;
        }

        try
        {
            var header = RunRecordWriter.HeaderFor(_settings, runId, _testAssembly.GetName().Name ?? "tests", testCount, DateTimeOffset.UtcNow) with { Pipe = pipeName };
            return await RunRecordWriter.StartAsync(header, AppContext.BaseDirectory, ReportAsync).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The writer handles the disk itself. Anything else here would leave ExecuteRequestAsync,
            // which the platform treats as a crash, for a run that only failed to write a note.
            await ReportAsync($"[Precept] The run record could not be started: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
            return null;
        }
    }

    private async Task CompleteRecordAsync()
    {
        if (_record is not { } record)
        {
            return;
        }

        _record = null;

        try
        {
            await record.CompleteAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await ReportAsync($"[Precept] Closing the run record failed: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    /// <summary>Turns a finished test into the shape a reporter sees.</summary>
    internal static PreceptTestReport BuildReport(PreceptTestCase test, PreceptTestResult result) => new()
    {
        TestId = test.Uid,
        DisplayName = test.DisplayName,
        ClassName = test.DeclaringClass.Type.FullName ?? test.DeclaringClass.Type.Name,
        SuiteName = test.DeclaringClass.SuiteName,
        SuiteDescription = test.DeclaringClass.SuiteDescription,
        MethodName = test.Method.Name,
        Categories = test.Categories,
        Outcome = result.Outcome,
        SkipReason = result.SkipReason,
        Failure = result.Failure,
        StartTime = result.StartTime,
        EndTime = result.EndTime,
        Duration = result.Duration,
        Attempts = result.Attempts,
        Messages = [.. result.Messages],
        Artifacts = [.. result.Artifacts],
        SourceFile = test.SourceFile,
        SourceLine = test.SourceLine,
    };

    /// <summary>
    /// Adds what a TRX report wants from a finished test: the exception behind a failure, split into
    /// the message and stack trace the report keeps in separate elements, and the lines the test
    /// logged along the way.
    /// </summary>
    /// <remarks>
    /// Without these the report has only the generic node state to work from, which flattens an
    /// exception into one string and drops the Precept log entirely.
    /// </remarks>
    internal static void AddTrxResultProperties(TestNode node, PreceptTestResult result)
    {
        if (result.Failure is { } failure)
        {
            node.Properties.Add(new TrxExceptionProperty(failure.Message, failure.StackTrace));
        }

        if (result.Messages.Count > 0)
        {
            // Standard output rather than the failure message: a passing test's log is worth keeping
            // too, and the report shows it under the result either way.
            node.Properties.Add(new TrxMessagesProperty(
                [new StandardOutputTrxMessage(string.Join(System.Environment.NewLine, result.Messages))]));
        }
    }

    /// <summary>
    /// Records the files a test produced — screenshots, traces, request logs — on its result node.
    /// </summary>
    /// <remarks>
    /// <see cref="FileArtifactProperty"/> is what report writers pick up: the TRX report copies each
    /// file next to the .trx and lists it as a <c>&lt;ResultFile&gt;</c> of this test, which is what
    /// Azure DevOps' <c>PublishTestResults</c> task uploads as an attachment of the test result.
    /// The metadata entry is kept as well, so anything reading the property bag directly — a custom
    /// reporter, the server mode protocol — still sees the paths.
    /// </remarks>
    internal static void AddArtifacts(TestNode node, PreceptTestResult result)
    {
        foreach (var artifact in result.Artifacts)
        {
            node.Properties.Add(new TestMetadataProperty("precept.artifact", artifact.Path));

            // A recorded file that no longer exists (a module wrote it to a directory that its own
            // cleanup then removed) would make the TRX writer log a copy failure into the report;
            // dropping it here keeps the report about the test rather than about the plumbing.
            if (!File.Exists(artifact.Path))
            {
                continue;
            }

            node.Properties.Add(new FileArtifactProperty(
                new FileInfo(artifact.Path),
                artifact.Description,
                $"Captured by '{node.DisplayName}'."));
        }
    }

    private static string BuildFailureExplanation(PreceptTestResult result)
    {
        var message = result.Failure?.Message ?? "Test failed.";
        if (result.Messages.Count == 0)
        {
            return message;
        }

        return message + System.Environment.NewLine + System.Environment.NewLine +
               "Precept log:" + System.Environment.NewLine +
               string.Join(System.Environment.NewLine, result.Messages);
    }

    /// <summary>
    /// Turns whatever a <c>[BeforeSuite]</c> hook threw into the verdict every test in the
    /// class gets. The outcome exceptions keep their own meaning here, so a feature that ignores
    /// itself reads as skipped rather than as a class-wide regression.
    /// </summary>
    internal static PreceptTestResult SetupOutcome(Exception failure, PreceptTestClass testClass)
    {
        var now = DateTimeOffset.UtcNow;

        var (outcome, reported, skipReason) = failure switch
        {
            PreceptIgnoreException ignore => (PreceptOutcome.Skipped, (Exception?)null, ignore.Message),
            PreceptPendingException or PreceptInconclusiveException => (PreceptOutcome.Inconclusive, failure, null),
            _ => (PreceptOutcome.Failed,
                  new InvalidOperationException(
                      $"[BeforeSuite] hook of '{testClass.Type.FullName}' failed.", failure),
                  null),
        };

        return new PreceptTestResult
        {
            Outcome = outcome,
            Failure = reported,
            SkipReason = skipReason,
            StartTime = now,
            EndTime = now,
            Duration = TimeSpan.Zero,
        };
    }

    private TestNode CreateNode(PreceptTestCase test)
    {
        var node = new TestNode
        {
            Uid = new TestNodeUid(test.Uid),
            DisplayName = test.DisplayName,
        };

        // The TRX report expects these on every node it sees, discovered ones included: the class
        // name becomes the <UnitTest className> the result is filed under, and the categories become
        // its <TestCategory> entries.
        if (WritesTrx)
        {
            node.Properties.Add(new TrxFullyQualifiedTypeNameProperty(
                test.DeclaringClass.Type.FullName ?? test.DeclaringClass.Type.Name));

            if (test.Categories.Count > 0)
            {
                node.Properties.Add(new TrxCategoriesProperty([.. test.Categories]));
            }
        }

        node.Properties.Add(new TestMethodIdentifierProperty(
            assemblyFullName: test.DeclaringClass.Type.Assembly.FullName ?? string.Empty,
            @namespace: test.DeclaringClass.Type.Namespace ?? string.Empty,
            typeName: test.DeclaringClass.Type.Name,
            methodName: test.Method.Name,
            methodArity: test.Method.IsGenericMethod ? test.Method.GetGenericArguments().Length : 0,
            parameterTypeFullNames: [.. test.Method.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name)],
            returnTypeFullName: test.Method.ReturnType.FullName ?? test.Method.ReturnType.Name));

        if (!string.IsNullOrEmpty(test.SourceFile))
        {
            var position = new LinePosition(test.SourceLine, 0);
            node.Properties.Add(new TestFileLocationProperty(test.SourceFile, new LinePositionSpan(position, position)));
        }

        foreach (var category in test.Categories)
        {
            node.Properties.Add(new TestMetadataProperty("Category", category));
        }

        return node;
    }

    /// <summary>
    /// Applies Precept's <c>--precept-filter</c> expression and then the platform's own execution
    /// filter — a UID list, a tree query, or nothing.
    /// </summary>
    /// <remarks>
    /// This selects among the tests the run has; the configured filter has already decided which
    /// those are, in <see cref="Discover"/>. A command line cannot bring back what the environment
    /// filtered out.
    /// </remarks>
    private IEnumerable<PreceptTestCase> Filter(IReadOnlyList<PreceptTestClass> classes, ITestExecutionFilter? filter)
    {
        IEnumerable<PreceptTestCase> all = classes.SelectMany(c => c.Tests);

        if (_commandLineFilter is not null)
        {
            all = all.Where(t => _commandLineFilter.Matches(PreceptTestSelection.SubjectFor(t)));
        }

        all = all.Where(t => PreceptTestListing.Selected(t, _selectedIds));

        switch (filter)
        {
            case TestNodeUidListFilter uidFilter:
                var wanted = uidFilter.TestNodeUids.Select(u => u.Value).ToHashSet(StringComparer.Ordinal);
                return all.Where(t => wanted.Contains(t.Uid));

            case TreeNodeFilter treeFilter:
                return all.Where(t => treeFilter.MatchesFilter(BuildPath(t), BuildFilterableProperties(t)));

            default:
                return all;
        }
    }

    /// <summary>
    /// Builds the <c>/assembly/namespace/class/test</c> path that <c>--filter</c> expressions match against.
    /// </summary>
    private static string BuildPath(PreceptTestCase test)
    {
        var type = test.DeclaringClass.Type;
        var assembly = type.Assembly.GetName().Name ?? "assembly";
        var ns = string.IsNullOrEmpty(type.Namespace) ? "-" : type.Namespace;
        return $"/{assembly}/{ns}/{type.Name}/{test.Method.Name}";
    }

    private static PropertyBag BuildFilterableProperties(PreceptTestCase test)
    {
        var bag = new PropertyBag();
        foreach (var category in test.Categories)
        {
            bag.Add(new TestMetadataProperty("Category", category));
        }

        return bag;
    }
}
