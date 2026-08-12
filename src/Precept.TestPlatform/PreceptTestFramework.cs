using System.Reflection;
using Microsoft.Testing.Extensions.TrxReport.Abstractions;
using Microsoft.Testing.Platform.Capabilities.TestFramework;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.OutputDevice;
using Microsoft.Testing.Platform.Extensions.TestFramework;
using Microsoft.Testing.Platform.OutputDevice;
using Microsoft.Testing.Platform.Requests;
using Microsoft.Testing.Platform.TestHost;
using Precept.TestPlatform.Discovery;
using Precept.TestPlatform.Execution;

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
    private readonly IPreceptStartup? _startup;
    private readonly TestFilterExpression? _commandLineFilter;
    private readonly PreceptTrxReportCapability? _trxReport;
    private readonly IOutputDevice? _output;

    private IReadOnlyList<PreceptTestClass>? _discovered;
    private int _excludedByConfiguration;

    public PreceptTestFramework(
        Assembly testAssembly,
        PreceptSettings settings,
        IServiceProvider services,
        IPreceptStartup? startup = null,
        TestFilterExpression? commandLineFilter = null)
        : this(testAssembly, settings, services, startup, commandLineFilter, trxReport: null, output: null)
    {
    }

    internal PreceptTestFramework(
        Assembly testAssembly,
        PreceptSettings settings,
        IServiceProvider services,
        IPreceptStartup? startup,
        TestFilterExpression? commandLineFilter,
        PreceptTrxReportCapability? trxReport,
        IOutputDevice? output)
    {
        _testAssembly = testAssembly ?? throw new ArgumentNullException(nameof(testAssembly));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _startup = startup;
        _commandLineFilter = commandLineFilter;
        _trxReport = trxReport;
        _output = output;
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
    public async Task<CreateTestSessionResult> CreateTestSessionAsync(CreateTestSessionContext context)
    {
        try
        {
            Discover();
            await ReportRunConfigurationAsync(context.CancellationToken).ConfigureAwait(false);

            if (_startup is not null)
            {
                await _startup.BeforeRunAsync(_services).ConfigureAwait(false);
            }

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
            if (_startup is not null)
            {
                await _startup.AfterRunAsync(_services).ConfigureAwait(false);
            }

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
            await DisposeServicesAsync().ConfigureAwait(false);
        }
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
    /// Says which environment the run is against and how many tests the filter took out.
    /// </summary>
    /// <remarks>
    /// Both halves exist to stop a silent surprise: a suite run against the wrong environment
    /// because a variable was set months ago, and a test missing from the explorer with nothing
    /// anywhere to say why.
    /// </remarks>
    private async Task ReportRunConfigurationAsync(CancellationToken cancellationToken)
    {
        if (_output is null)
        {
            return;
        }

        var line = $"[Precept] Environment '{_settings.Environment}'.";

        if (_excludedByConfiguration > 0)
        {
            var kept = _discovered?.Sum(c => c.Tests.Count) ?? 0;
            line += $" Filter excluded {_excludedByConfiguration} of {kept + _excludedByConfiguration} tests.";
        }

        await _output.DisplayAsync(this, new FormattedTextOutputDeviceData(line), cancellationToken).ConfigureAwait(false);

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

    private async Task DiscoverAsync(
        ExecuteRequestContext context,
        IReadOnlyList<PreceptTestClass> classes,
        DiscoverTestExecutionRequest request)
    {
        var sessionUid = request.Session.SessionUid;

        foreach (var test in Filter(classes, request.Filter))
        {
            var node = CreateNode(test);
            node.Properties.Add(DiscoveredTestNodeStateProperty.CachedInstance);

            await context.MessageBus
                .PublishAsync(this, new TestNodeUpdateMessage(sessionUid, node))
                .ConfigureAwait(false);
        }
    }

    private async Task RunAsync(
        ExecuteRequestContext context,
        IReadOnlyList<PreceptTestClass> classes,
        RunTestExecutionRequest request)
    {
        var sessionUid = request.Session.SessionUid;
        var executor = new PreceptTestExecutor(_services);

        // Group the selected tests back under their class so feature-level hooks run once, and so
        // tests that share class state stay on one thread.
        var selected = Filter(classes, request.Filter)
            .GroupBy(t => t.DeclaringClass)
            .Select(g => (Class: g.Key, Tests: g.ToList()))
            .ToList();

        var parallel = selected.Where(g => !g.Class.NonParallelizable && !g.Tests.Any(t => t.NonParallelizable)).ToList();
        var exclusive = selected.Where(g => g.Class.NonParallelizable || g.Tests.Any(t => t.NonParallelizable)).ToList();

        using var throttle = new SemaphoreSlim(Math.Max(1, _settings.MaxParallelism));

        await Task.WhenAll(parallel.Select(async group =>
        {
            await throttle.WaitAsync(context.CancellationToken).ConfigureAwait(false);
            try
            {
                await RunClassAsync(context, executor, sessionUid, group.Class, group.Tests).ConfigureAwait(false);
            }
            finally
            {
                throttle.Release();
            }
        })).ConfigureAwait(false);

        // Anything marked non-parallelizable runs afterwards, one class at a time, with nothing else in flight.
        foreach (var group in exclusive)
        {
            await RunClassAsync(context, executor, sessionUid, group.Class, group.Tests).ConfigureAwait(false);
        }
    }

    private async Task RunClassAsync(
        ExecuteRequestContext context,
        PreceptTestExecutor executor,
        SessionUid sessionUid,
        PreceptTestClass testClass,
        IReadOnlyList<PreceptTestCase> tests)
    {
        Exception? setupFailure = null;

        try
        {
            await PreceptTestExecutor.RunBeforeFeatureAsync(testClass).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            setupFailure = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
        }

        foreach (var test in tests)
        {
            var node = CreateNode(test);

            node.Properties.Add(InProgressTestNodeStateProperty.CachedInstance);
            await context.MessageBus.PublishAsync(this, new TestNodeUpdateMessage(sessionUid, node)).ConfigureAwait(false);

            // A broken [BeforeSuite] hook fails every test in the class rather than
            // silently letting them run against half-built state. A hook that abandons the feature
            // on purpose — an @ignore tag, a pending binding, an environment it cannot test — is
            // not a failure, and skips the class instead.
            var result = setupFailure is not null
                ? SetupOutcome(setupFailure, testClass)
                : await executor.RunAsync(test, context.CancellationToken).ConfigureAwait(false);

            await PublishResultAsync(context, sessionUid, test, result).ConfigureAwait(false);
        }

        try
        {
            await PreceptTestExecutor.RunAfterFeatureAsync(testClass).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Nothing left to attribute this to; surface it rather than swallowing it.
            Console.Error.WriteLine($"[Precept] [AfterSuite] hook of '{testClass.Type.FullName}' failed: {ex}");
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
    }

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
