namespace Precept.Tests;

/// <summary>
/// Covers the pipeline that carries a run's results out to <see cref="IPreceptReporter"/>s — above
/// all that it stays out of the way of the tests it is reporting on.
/// </summary>
[TestSuite("Report pipeline")]
[TestCategory("unit")]
public class ReportPipelineTests
{
    [Test("A reporter sees the run's events, in order")]
    public async Task EventsArriveInOrder()
    {
        var reporter = new RecordingReporter();
        var pipeline = await BuildAsync(reporter);

        pipeline.Dispatcher!.RunStarting(testCount: 2);
        pipeline.Dispatcher.TestStarting(Starting("a"));
        pipeline.Dispatcher.TestFinished(Report("a", PreceptOutcome.Passed));
        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.Equal("run-starting,test-starting,test-finished,run-finished", string.Join(",", reporter.Events), "every event arrives, in the order it happened");
    }

    [Test("The run tells reporters how many tests are coming")]
    public async Task RunStartingCarriesTheTestCount()
    {
        var reporter = new RecordingReporter();
        var pipeline = await BuildAsync(reporter);

        pipeline.Dispatcher!.RunStarting(testCount: 17);
        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.Equal(17, reporter.Starting!.TestCount, "the count survives to the reporter");
        Check.Equal(reporter.Starting.RunId, reporter.Summary!.RunId, "the summary is recognisably the same run");
    }

    [Test("Handing a result to a slow reporter does not make a test wait for it")]
    public async Task PublishingNeverBlocksTheTest()
    {
        // Blocks on its first event and never comes back, which is what a reporter posting to an
        // endpoint that has stopped answering looks like.
        var reporter = new BlockingReporter();
        var pipeline = await BuildAsync(reporter, settings => settings.ShutdownTimeoutSeconds = 1);

        pipeline.Dispatcher!.RunStarting(testCount: 200);

        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++)
        {
            pipeline.Dispatcher.TestFinished(Report($"test-{i}", PreceptOutcome.Passed));
        }

        stopwatch.Stop();

        // Without the queue this would not be slow, it would never return at all.
        Check.True(
            stopwatch.ElapsedMilliseconds < 1_000,
            $"200 results were published in {stopwatch.ElapsedMilliseconds} ms while the reporter was stuck");

        reporter.Release();
        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);
    }

    [Test("One reporter throwing does not cost another its events")]
    public async Task ReportersAreIsolatedFromEachOther()
    {
        var broken = new ThrowingReporter();
        var working = new RecordingReporter();
        var pipeline = await BuildAsync([broken, working]);

        pipeline.Dispatcher!.RunStarting(testCount: 1);
        pipeline.Dispatcher.TestFinished(Report("a", PreceptOutcome.Failed));
        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.Equal(1, working.Finished.Count, "the working reporter still got the result");
        Check.True(pipeline.Diagnostics.Count > 0, "the failure was reported rather than swallowed");
    }

    [Test("A reporter that keeps throwing is dropped rather than reported on every test")]
    public async Task RepeatedFailuresQuarantineTheReporter()
    {
        var broken = new ThrowingReporter();
        var pipeline = await BuildAsync([broken], settings => settings.MaxFailures = 3);

        pipeline.Dispatcher!.RunStarting(testCount: 20);
        for (var i = 0; i < 20; i++)
        {
            pipeline.Dispatcher.TestFinished(Report($"test-{i}", PreceptOutcome.Failed));
        }

        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.Equal(3, broken.FinishedCalls, "it stops being called once it has failed its allowance");
        Check.True(
            pipeline.Diagnostics.Any(d => d.Contains("off for the rest of the run", StringComparison.Ordinal)),
            $"the run says the reporter was dropped: {string.Join(" | ", pipeline.Diagnostics)}");
    }

    [Test("A reporter that cannot start is out of the run immediately")]
    public async Task AFailedStartTakesTheReporterOutOfTheRun()
    {
        // What a reporter enabled without an endpoint or a credential does: it throws on the way in,
        // which is the only moment at which somebody is still watching the console.
        var broken = new ThrowingReporter(onStartOnly: true);
        var pipeline = await BuildAsync([broken], settings => settings.MaxFailures = 100);

        pipeline.Dispatcher!.RunStarting(testCount: 5);
        for (var i = 0; i < 5; i++)
        {
            pipeline.Dispatcher.TestFinished(Report($"test-{i}", PreceptOutcome.Passed));
        }

        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.Equal(1, broken.StartCalls, "it was asked to start, once");
        Check.Equal(0, broken.FinishedCalls, "and nothing is sent to a reporter that never started");
        Check.True(
            pipeline.Diagnostics.Any(d => d.Contains("could not start", StringComparison.Ordinal)),
            $"the run says why: {string.Join(" | ", pipeline.Diagnostics)}");
    }

    [Test("A queue that fills drops events and says so, rather than holding the run up")]
    public async Task AFullQueueIsReported()
    {
        var reporter = new BlockingReporter();
        var pipeline = await BuildAsync(
            [reporter],
            settings =>
            {
                settings.QueueCapacity = 2;
                settings.ShutdownTimeoutSeconds = 1;
            });

        pipeline.Dispatcher!.RunStarting(testCount: 50);
        for (var i = 0; i < 50; i++)
        {
            pipeline.Dispatcher.TestFinished(Report($"test-{i}", PreceptOutcome.Passed));
        }

        reporter.Release();
        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.True(
            pipeline.Diagnostics.Any(d => d.Contains("dropped", StringComparison.Ordinal)),
            $"a short report admits it is short: {string.Join(" | ", pipeline.Diagnostics)}");
    }

    [Test("The summary counts every kind of outcome")]
    public async Task SummaryCountsOutcomes()
    {
        var reporter = new RecordingReporter();
        var pipeline = await BuildAsync(reporter);

        pipeline.Dispatcher!.RunStarting(testCount: 6);
        pipeline.Dispatcher.TestFinished(Report("a", PreceptOutcome.Passed));
        pipeline.Dispatcher.TestFinished(Report("b", PreceptOutcome.Passed, attempts: 2));
        pipeline.Dispatcher.TestFinished(Report("c", PreceptOutcome.Failed));
        pipeline.Dispatcher.TestFinished(Report("d", PreceptOutcome.Failed));
        pipeline.Dispatcher.TestFinished(Report("e", PreceptOutcome.Skipped));
        pipeline.Dispatcher.TestFinished(Report("f", PreceptOutcome.Inconclusive));
        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        var summary = reporter.Summary!;
        Check.Equal(6, summary.Total, "every result is counted");
        Check.Equal(2, summary.Passed, "the passes");
        Check.Equal(2, summary.Failed, "the failures");
        Check.Equal(1, summary.Skipped, "the skips");
        Check.Equal(1, summary.Inconclusive, "the inconclusive verdicts");
        Check.Equal(1, summary.Flaky, "a pass that took two attempts is flaky");
        Check.False(summary.IsSuccess, "a run with failures is not a success");
        Check.Equal(2, summary.Failures.Count, "the failures come along, for a summary notification to list");
    }

    [Test("The summary keeps at most as many failures as it was told to")]
    public async Task TrackedFailuresAreCapped()
    {
        var reporter = new RecordingReporter();
        var pipeline = await BuildAsync([reporter], settings => settings.MaxTrackedFailures = 2);

        pipeline.Dispatcher!.RunStarting(testCount: 5);
        for (var i = 0; i < 5; i++)
        {
            pipeline.Dispatcher.TestFinished(Report($"test-{i}", PreceptOutcome.Failed));
        }

        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.Equal(2, reporter.Summary!.Failures.Count, "the list is capped");
        Check.Equal(5, reporter.Summary.Failed, "but the count is not, so a card can say what it is not showing");
    }

    [Test("Reporting switched off in configuration builds no pipeline at all")]
    public async Task DisabledReportingBuildsNothing()
    {
        var pipeline = await BuildAsync([new RecordingReporter()], settings => settings.Enabled = false);

        Check.True(pipeline.Dispatcher is null, "nothing is constructed and no queue is started");
    }

    [Test("A reporter that says it is disabled is never called")]
    public async Task DisabledReportersAreLeftOut()
    {
        var pipeline = await BuildAsync(new RecordingReporter { IsEnabledValue = false });

        Check.True(pipeline.Dispatcher is null, "a run with nothing to report to has no pipeline");
    }

    [Test("A CI-only reporter sits out a run that is not on a build agent")]
    public async Task CiOnlyReportersAreLeftOutLocally()
    {
        var pipeline = await BuildAsync(new RecordingReporter { CiOnlyValue = true });

        Check.True(pipeline.Dispatcher is null, "nothing is constructed for a reporter that has nowhere to report from");
        Check.True(
            pipeline.Diagnostics.Any(d => d.Contains("CI-only", StringComparison.Ordinal)),
            $"and the run says so, so silence is not mistaken for a broken reporter: {string.Join(" | ", pipeline.Diagnostics)}");
    }

    [Test("A disabled reporter stays disabled on a build agent, whatever it says about CI")]
    public async Task EnabledIsTheMasterSwitch()
    {
        var pipeline = await BuildAsync(
            new RecordingReporter { IsEnabledValue = false, CiOnlyValue = true },
            isCi: true);

        Check.True(pipeline.Dispatcher is null, "Enabled is answered first, so CiOnly never gets a say");
        Check.Equal(0, pipeline.Diagnostics.Count, "and a reporter switched off outright is not something to report");
    }

    [Test("Reporting:CiOnly cannot bring back a reporter that is switched off")]
    public async Task TheOverrideDoesNotResurrectADisabledReporter()
    {
        var pipeline = await BuildAsync(
            new RecordingReporter { IsEnabledValue = false },
            settings => settings.CiOnly = false);

        Check.True(pipeline.Dispatcher is null, "the override is over where a reporter runs, not over whether it runs");
    }

    [Test("A CI-only reporter takes part on a build agent")]
    public async Task CiOnlyReportersRunOnAnAgent()
    {
        var reporter = new RecordingReporter { CiOnlyValue = true };
        var pipeline = await BuildAsync(reporter, isCi: true);

        pipeline.Dispatcher!.RunStarting(testCount: 1);
        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.Equal("run-starting,run-finished", string.Join(",", reporter.Events), "the run reaches it");
    }

    [Test("A reporter left out for being CI-only is never started, so it cannot complain about its credentials")]
    public async Task ACiOnlyReporterIsNeverAskedToStartLocally()
    {
        // The whole point of the gate: a reporter configured for the pipeline throws on the way in
        // when the machine has no API key, and a developer's run should never get that far.
        var broken = new ThrowingReporter(onStartOnly: true) { CiOnlyValue = true };
        var pipeline = await BuildAsync([broken]);

        Check.Equal(0, broken.StartCalls, "it was never asked to start");
        Check.False(
            pipeline.Diagnostics.Any(d => d.Contains("could not start", StringComparison.Ordinal)),
            $"so nothing is reported as broken: {string.Join(" | ", pipeline.Diagnostics)}");
    }

    [Test("Reporting:CiOnly set to false brings the CI-only reporters into a local run")]
    public async Task CiOnlyCanBeTurnedOffForEveryReporterAtOnce()
    {
        var reporter = new RecordingReporter { CiOnlyValue = true };
        var pipeline = await BuildAsync(reporter, settings => settings.CiOnly = false);

        pipeline.Dispatcher!.RunStarting(testCount: 1);
        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.Equal("run-starting,run-finished", string.Join(",", reporter.Events), "one key reports from here");
    }

    [Test("Reporting:CiOnly set to true confines a reporter that would otherwise run anywhere")]
    public async Task CiOnlyCanBeImposedOnEveryReporterAtOnce()
    {
        var pipeline = await BuildAsync(new RecordingReporter(), settings => settings.CiOnly = true);

        Check.True(pipeline.Dispatcher is null, "the pipeline-wide setting overrides what a reporter says for itself");
    }

    [Test("A local reporter still runs beside one that is waiting for CI")]
    public async Task ALocalReporterIsUnaffectedByACiOnlyOne()
    {
        var local = new RecordingReporter();
        var remote = new RecordingReporter { CiOnlyValue = true };
        var pipeline = await BuildAsync([local, remote]);

        pipeline.Dispatcher!.RunStarting(testCount: 1);
        await pipeline.Dispatcher.CompleteAsync(CancellationToken.None);

        Check.Equal("run-starting,run-finished", string.Join(",", local.Events), "a reporter writing locally keeps working");
        Check.Equal(0, remote.Events.Count, "and the CI-only one still sends nothing");
    }

    [Test("A run with no reporters registered costs nothing")]
    public async Task NoReportersMeansNoPipeline()
    {
        var pipeline = await BuildAsync([]);

        Check.True(pipeline.Dispatcher is null, "the common case stays free");
    }

    [Test("A failure while selecting reporters disables reporting for the whole run")]
    [TestCase("construction")]
    [TestCase(nameof(IPreceptReporter.IsEnabled))]
    [TestCase(nameof(IPreceptReporter.CiOnly))]
    public async Task ReporterSelectionFailed(string stage)
    {
        var diagnostics = new List<(string Message, PreceptReportSeverity Severity)>();
        using var services = new ServiceCollection()
            .AddSingleton<IPreceptReporter>(new RecordingReporter())
            .AddSingleton<IPreceptReporter>(_ => stage == "construction"
                ? throw new InvalidOperationException("failed during construction")
                : new FaultySettingsReporter(stage))
            .BuildServiceProvider();

        var dispatcher = await PreceptReportDispatcher.CreateAsync(
            services,
            new PreceptSettings { IsContinuousIntegration = false },
            "Acme.Tests",
            (message, severity, _) =>
            {
                diagnostics.Add((message, severity));
                return Task.CompletedTask;
            },
            CancellationToken.None);

        Check.True(dispatcher is null, "even a healthy reporter has no queue when selection fails");
        Check.Equal(1, diagnostics.Count, "the run reports the failure once");
        Check.Equal(PreceptReportSeverity.Error, diagnostics[0].Severity, "selection failed");
        Check.Contains("Reporting is off for this run", diagnostics[0].Message, "the scope of the failure");
        Check.Contains($"failed during {stage}", diagnostics[0].Message, "the original cause");
    }

    private sealed class FaultySettingsReporter(string stage) : IPreceptReporter
    {
        public bool IsEnabled => stage == nameof(IsEnabled) ? throw new InvalidOperationException("failed during IsEnabled") : true;

        public bool CiOnly => throw new InvalidOperationException("failed during CiOnly");
    }

    [Test("A finished test reaches a reporter with everything it knows about itself")]
    public async Task TheReportCarriesTheWholeTest()
    {
        // Through the real executor rather than a hand-built result, because the point of this test
        // is the mapping between the two, and a hand-built result would agree with it by construction.
        var settings = new PreceptSettings { ArtifactDirectory = Path.Combine(Path.GetTempPath(), "precept-tests") };
        var services = new ServiceCollection()
            .AddSingleton(settings)
            .AddSingleton(new PreceptRunPaths(settings.ArtifactDirectory))
            .BuildServiceProvider();

        var test = PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, settings)
            .Single(c => c.Type == typeof(BasicFixture))
            .Tests.First(t => t.Method.Name == nameof(BasicFixture.ExtraCategory));

        var result = await new PreceptTestExecutor(services).RunAsync(test, CancellationToken.None);
        var report = PreceptRunObservers.BuildReport(test, result);

        Check.Equal(test.Uid, report.TestId, "the id a reporter correlates on");
        Check.Equal("Extra category", report.DisplayName, "the name a dashboard shows");
        Check.Equal("Precept.Tests.Fixtures.BasicFixture", report.ClassName, "the class it is filed under");
        Check.Equal("Basic", report.SuiteName, "the suite title a report groups by, which for a feature is its Gherkin title");
        Check.Equal(
            string.Join(Environment.NewLine, "In order to report a run", "As a dashboard", "I want the feature narrative"),
            report.SuiteDescription,
            "and the narrative under the heading, with the Gherkin indentation taken off so markdown does not read it as code");
        Check.Equal(nameof(BasicFixture.ExtraCategory), report.MethodName, "the method");
        Check.Equal(PreceptOutcome.Passed, report.Outcome, "the verdict");
        Check.True(report.Categories.Contains("extra"), "the method's own tag");
        Check.True(report.Categories.Contains("fixture"), "and the class's, which is how a suite-wide tag reaches a report");
    }

    private static Task<Pipeline> BuildAsync(
        IPreceptReporter reporter,
        Action<PreceptReportingSettings>? configure = null,
        bool isCi = false) =>
        BuildAsync([reporter], configure, isCi);

    private static async Task<Pipeline> BuildAsync(
        IPreceptReporter[] reporters,
        Action<PreceptReportingSettings>? configure = null,
        bool isCi = false)
    {
        // Stated rather than detected: these tests are themselves run both on a developer's machine
        // and on an agent, and the CI gate must not be one of the things that differs between them.
        var settings = new PreceptSettings { Environment = "test", IsContinuousIntegration = isCi };
        configure?.Invoke(settings.Reporting);

        var services = new ServiceCollection();
        foreach (var reporter in reporters)
        {
            services.AddSingleton(reporter);
        }

        var diagnostics = new List<string>();

        var dispatcher = await PreceptReportDispatcher.CreateAsync(
            services.BuildServiceProvider(),
            settings,
            "Acme.Tests",
            Collect(diagnostics),
            CancellationToken.None);

        return new Pipeline(dispatcher, diagnostics);
    }

    /// <summary>
    /// Diagnostics arrive from the pump threads, so the list they land in has to be locked even
    /// though the run itself is over by the time anything reads it.
    /// </summary>
    private static PreceptReportDiagnostic Collect(List<string> diagnostics) => (message, _, _) =>
    {
        lock (diagnostics)
        {
            diagnostics.Add(message);
        }

        return Task.CompletedTask;
    };

    private static PreceptTestStarting Starting(string id) => new()
    {
        TestId = id,
        DisplayName = id,
        ClassName = "Acme.Tests.Checkout",
        SuiteName = "Checkout",
        StartTime = DateTimeOffset.UtcNow,
    };

    private static PreceptTestReport Report(string id, PreceptOutcome outcome, int attempts = 1)
    {
        var now = DateTimeOffset.UtcNow;

        return new PreceptTestReport
        {
            TestId = id,
            DisplayName = id,
            ClassName = "Acme.Tests.Checkout",
            SuiteName = "Checkout",
            MethodName = id,
            Outcome = outcome,
            StartTime = now,
            EndTime = now,
            Duration = TimeSpan.Zero,
            Attempts = attempts,
            Failure = outcome is PreceptOutcome.Failed ? new PreceptAssertionException($"{id} failed.") : null,
        };
    }

    private sealed record Pipeline(PreceptReportDispatcher? Dispatcher, List<string> Diagnostics);

    /// <summary>
    /// Records what it is told. No locking: the pipeline calls a reporter one event at a time, and
    /// this is the assumption every reporter is written against.
    /// </summary>
    private sealed class RecordingReporter : IPreceptReporter
    {
        public bool IsEnabledValue { get; init; } = true;

        public bool CiOnlyValue { get; init; }

        public bool IsEnabled => IsEnabledValue;

        public bool CiOnly => CiOnlyValue;

        public List<string> Events { get; } = [];

        public List<PreceptTestReport> Finished { get; } = [];

        public PreceptRunStarting? Starting { get; private set; }

        public PreceptRunSummary? Summary { get; private set; }

        public Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken)
        {
            Starting = run;
            Events.Add("run-starting");
            return Task.CompletedTask;
        }

        public Task OnTestStartingAsync(PreceptTestStarting test, CancellationToken cancellationToken)
        {
            Events.Add("test-starting");
            return Task.CompletedTask;
        }

        public Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken)
        {
            Finished.Add(test);
            Events.Add("test-finished");
            return Task.CompletedTask;
        }

        public Task OnRunFinishedAsync(PreceptRunSummary run, CancellationToken cancellationToken)
        {
            Summary = run;
            Events.Add("run-finished");
            return Task.CompletedTask;
        }
    }

    private sealed class ThrowingReporter(bool onStartOnly = false) : IPreceptReporter
    {
        public bool CiOnlyValue { get; init; }

        public bool CiOnly => CiOnlyValue;

        public int StartCalls { get; private set; }

        public int FinishedCalls { get; private set; }

        public Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken)
        {
            StartCalls++;
            return onStartOnly ? throw new InvalidOperationException("no endpoint") : Task.CompletedTask;
        }

        public Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken)
        {
            FinishedCalls++;
            throw new HttpRequestException("the destination is down");
        }
    }

    /// <summary>Answers nothing until it is released, and gives up when the pipeline abandons it.</summary>
    private sealed class BlockingReporter : IPreceptReporter
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _gate.TrySetResult();

        public Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken) =>
            _gate.Task.WaitAsync(cancellationToken);

        public Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken) =>
            _gate.Task.WaitAsync(cancellationToken);
    }
}
