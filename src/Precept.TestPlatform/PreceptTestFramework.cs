namespace Precept.TestPlatform;

/// <summary>
/// Precept's test framework: the Microsoft.Testing.Platform extension that owns discovery and
/// execution. Registering it is what makes a test project run Precept tests.
/// </summary>
public sealed class PreceptTestFramework : ITestFramework, IDataProducer, IOutputDeviceDataProducer
{
    // For the console: a quote inside an id stays readable.
    private static readonly JsonSerializerOptions PlainJson = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Assembly _testAssembly;
    private readonly PreceptSettings _settings;
    private readonly IServiceProvider _services;
    private readonly PreceptRunHooks _hooks;
    private readonly TestFilterExpression? _commandLineFilter;
    private readonly string? _listJsonPath;
    private readonly IReadOnlySet<string>? _selectedIds;
    private readonly PreceptTestNodeFactory _nodes;
    private readonly PreceptRunOutput _output;
    private readonly PreceptRunObservers _observers;

    // What failed the run without failing a test. Reported when the session closes, which is what
    // gives the process its exit code and leaves every verdict, and the TRX, as they are.
    private readonly List<string> _runFailures = [];

    private IReadOnlyList<PreceptTestClass>? _discovered;
    private bool _sessionFailed;
    private int _excludedByConfiguration;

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
        RunVariables? variables = null,
        string? recordDirectory = null)
    {
        _testAssembly = testAssembly ?? throw new ArgumentNullException(nameof(testAssembly));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _hooks = new PreceptRunHooks(startup, _services);
        _commandLineFilter = commandLineFilter;
        _listJsonPath = listJsonPath;
        _selectedIds = selectedIds;
        _nodes = new PreceptTestNodeFactory(trxReport);
        _output = new PreceptRunOutput(this, output, _settings, variables);
        _observers = new PreceptRunObservers(
            _settings,
            _services,
            _testAssembly.GetName().Name ?? "tests",
            recordDirectory ?? AppContext.BaseDirectory,
            _output);
    }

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
            var classes = Discover();
            await _output.ReportConfigurationAsync(classes, _excludedByConfiguration, context.CancellationToken).ConfigureAwait(false);

            _sessionFailed = false;
            return new CreateTestSessionResult { IsSuccess = true };
        }
        catch (Exception ex)
        {
            _sessionFailed = true;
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
            // MTP can still send a request after session creation failed. Rediscovery would
            // throw the same error outside the session's error handler and crash the host.
            if (_sessionFailed)
            {
                return;
            }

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
        }
        catch (Exception ex)
        {
            FailRun($"Precept's IPreceptStartup.AfterRunAsync failed: {ex}");
        }
        finally
        {
            // Not when the run request ends: AfterRunAsync can still fail the run, and a record that
            // was finished before it would call that run passed.
            await _observers.CompleteRunAsync(RunFailure).ConfigureAwait(false);

            // Before the container goes: the reporters live in it, and a batching one still has a
            // summary to send.
            await _observers.CompleteReportingAsync(context.CancellationToken).ConfigureAwait(false);
            await DisposeServicesAsync().ConfigureAwait(false);
        }

        return RunFailure is not { } failure
            ? new CloseTestSessionResult { IsSuccess = true }
            : new CloseTestSessionResult
            {
                IsSuccess = false,
                ErrorMessage = $"[Precept] The run failed outside its tests. {failure}",
            };
    }

    private string? RunFailure => _runFailures.Count == 0 ? null : string.Join(Environment.NewLine, _runFailures);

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

    private async Task DiscoverAsync(
        ExecuteRequestContext context,
        IReadOnlyList<PreceptTestClass> classes,
        DiscoverTestExecutionRequest request)
    {
        var sessionUid = request.Session.SessionUid;
        var published = Filter(classes, request.Filter).ToArray();

        foreach (var test in published)
        {
            var node = _nodes.Discovered(test);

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
        using var deadline = new PreceptRunDeadline(_settings, Debugger.IsAttached, context.CancellationToken);

        // Materialised because the reporters are told up front how many tests are coming, and a
        // filter chain enumerated twice would discover them twice.
        var selected = Filter(classes, request.Filter).ToArray();

        // The platform builds a framework for every request, so today there is no earlier run here. Its
        // contract would allow one, and that run ends before this one can add to what failed it.
        await _observers.CompleteRunAsync(RunFailure).ConfigureAwait(false);

        NoteUnknownIds(classes);

        await _observers.StartRunAsync(selected.Length).ConfigureAwait(false);
        var executor = new PreceptTestExecutor(_services, deadline, observer: _observers.AttemptObserver);

        try
        {
            // A mistyped filter must not seed a database or open a launch for tests that do not exist.
            // The platform fails a run of no tests by itself, with exit code 8.
            if (selected.Length == 0)
            {
                return;
            }

            // The project's run-level setup, here and not at session creation: this is the first point
            // that knows tests are about to run rather than be listed.
            var startupFailure = await StartRunAsync(context.CancellationToken).ConfigureAwait(false);

            await _observers.StartReportingAsync(selected.Length, context.CancellationToken).ConfigureAwait(false);

            // A setup that failed is reported the way a broken [BeforeSuite] is, only for every test:
            // each one fails with the hook's exception and nothing runs, not even a class's own hooks,
            // against an environment the project could not prepare. Thrown instead, it takes the
            // process down (exit 134) before the session closes — no TRX, nothing to the reporters,
            // and no AfterRunAsync for whatever the hook managed to start.
            if (startupFailure is not null)
            {
                foreach (var test in selected)
                {
                    _observers.TestStarting(test);

                    // An ignored test did not need the setup, so it stays skipped rather than failing with it.
                    var result = test.SkipReason is null
                        ? NotRunOutcome(startupFailure)
                        : await executor.RunAsync(test, deadline.Token).ConfigureAwait(false);

                    await PublishResultAsync(context, sessionUid, test, result).ConfigureAwait(false);
                }

                return;
            }

            var schedule = new PreceptTestSchedule(_settings, deadline, executor.WaitForAbandonedBodiesAsync);
            await schedule.RunAsync(
                selected,
                async (testClass, test, setupFailure) =>
                {
                    var node = _nodes.InProgress(test);
                    await context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(sessionUid, node)).ConfigureAwait(false);

                    _observers.TestStarting(test);

                    // A broken [BeforeSuite] hook fails every test in the class rather than
                    // silently letting them run against half-built state. A hook that abandons the feature
                    // on purpose — an @ignore tag, a pending binding, an environment it cannot test — is
                    // not a failure, and skips the class instead. A test ignored on its own account never
                    // needed the hook, so the executor skips it for its own reason.
                    var result = setupFailure is not null && test.SkipReason is null
                        ? SetupOutcome(setupFailure, testClass)
                        : await executor.RunAsync(test, deadline.Token).ConfigureAwait(false);

                    await PublishResultAsync(context, sessionUid, test, result).ConfigureAwait(false);
                },
                deadline.Token).ConfigureAwait(false);

            foreach (var failure in schedule.TeardownFailures)
            {
                FailRun(failure);
            }

            if (deadline.HasExpired)
            {
                await _output.ReportAsync(
                    $"[Precept] The run exceeded its {_settings.RunTimeoutMinutes} minute limit (RunTimeoutMinutes). " +
                    "What was still running was cut off and the rest was not run. Every test that did not finish is reported as failed with that reason.",
                    PreceptReportSeverity.Error,
                    context.CancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // This takes the process down before the session closes, so the record is ended here.
            await _observers.CompleteRunAsync($"The run crashed: {ex}").ConfigureAwait(false);
            throw;
        }
        finally
        {
            // After Ctrl+C the platform ends the process without closing the session, and a record left
            // open would call that run a crash.
            if (context.CancellationToken.IsCancellationRequested)
            {
                await _observers.CompleteRunAsync(RunFailure).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Fails the run without failing a test. Said on the error stream as well, because `dotnet test`
    /// shows that and leaves out the message a session is closed with.
    /// </summary>
    private void FailRun(string why)
    {
        _runFailures.Add(why);
        Console.Error.WriteLine($"[Precept] {why}");
    }

    /// <summary>
    /// Notes the ids of <c>--precept-tests-file</c> that no test has. Somebody asked for those tests by
    /// name, and a run that left them out in silence would be green without them. An id that a filter on
    /// the command line leaves out does have a test, and is not one of these.
    /// </summary>
    private void NoteUnknownIds(IReadOnlyList<PreceptTestClass> classes)
    {
        const int Named = 10;

        if (_selectedIds is null)
        {
            return;
        }

        var known = classes.SelectMany(c => c.Tests).Select(t => t.Uid).ToHashSet(StringComparer.Ordinal);
        var unknown = _selectedIds.Where(id => !known.Contains(id)).Order(StringComparer.Ordinal).ToArray();
        if (unknown.Length == 0)
        {
            return;
        }

        var rest = unknown.Length > Named ? $" and {unknown.Length - Named} more" : "";
        FailRun(
            $"--{PreceptCommandLineProvider.TestsFileOption} asks for {unknown.Length} of {_selectedIds.Count} tests that do not exist here: " +
            $"{string.Join(", ", unknown.Take(Named).Select(id => JsonSerializer.Serialize(id, PlainJson)))}{rest}. They were renamed or removed, " +
            "the Filter section of precept.json leaves them out, or an id with a line break was not written as a JSON string.");
    }

    private async Task PublishResultAsync(
        ExecuteRequestContext context,
        SessionUid sessionUid,
        PreceptTestCase test,
        PreceptTestResult result)
    {
        var node = _nodes.Finished(test, result);
        await context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(sessionUid, node)).ConfigureAwait(false);

        // After the platform has the verdict, and never awaited: handing a result to the reporters
        // is a record and a non-blocking write per reporter, whatever the destination costs.
        _observers.TestFinished(test, result);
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
            await _output.ReportAsync($"[Precept] {ex.Message} — no test will run.", PreceptReportSeverity.Error, cancellationToken)
                .ConfigureAwait(false);
            return ex;
        }
    }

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
