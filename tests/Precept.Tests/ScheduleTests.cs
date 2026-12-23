namespace Precept.Tests;

/// <summary>
/// Drives the schedule with a stand-in for the executor, so what is observed is the shape of the
/// run — how many things are in flight and which of them may overlap — rather than the fixtures.
/// </summary>
[TestSuite("Schedule")]
[TestCategory("unit")]
[NonParallelizable]
public class ScheduleTests
{
    /// <summary>
    /// Two classes with several tests each: enough that test-scoped scheduling can visibly outrun
    /// class-scoped scheduling, which is the whole point of the setting.
    /// </summary>
    private static readonly Type[] TwoClasses = [typeof(BasicFixture), typeof(RowFixture)];

    private static PreceptSettings SettingsFor(PreceptParallelScope scope, int maxParallelism) =>
        new() { MaxParallelism = maxParallelism, ParallelScope = scope, DefaultRetries = 0 };

    private static IReadOnlyList<PreceptTestCase> TestsIn(PreceptSettings settings, params Type[] types) =>
        PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, settings)
            .Where(c => types.Contains(c.Type))
            .SelectMany(c => c.Tests)
            .ToList();

    [Test("Class scope keeps a run as wide as it has classes, however high the limit")]
    public async Task ClassScopeIsBoundedByClassCount()
    {
        var settings = SettingsFor(PreceptParallelScope.Class, maxParallelism: 8);
        var probe = new Probe(target: 2);

        await new PreceptTestSchedule(settings).RunAsync(
            TestsIn(settings, TwoClasses),
            probe.RunAsync,
            CancellationToken.None);

        Check.Equal(2, probe.Peak, "two classes can only fill two of the eight slots");
        Check.Equal(1, probe.PeakWithinAnyClass, "tests of one class do not overlap under class scope");
    }

    [Test("Test scope schedules scenarios individually and fills the limit")]
    public async Task TestScopeFillsTheLimit()
    {
        var settings = SettingsFor(PreceptParallelScope.Test, maxParallelism: 8);
        var probe = new Probe(target: 8);

        await new PreceptTestSchedule(settings).RunAsync(
            TestsIn(settings, TwoClasses),
            probe.RunAsync,
            CancellationToken.None);

        Check.Equal(8, probe.Peak, "the same two classes now reach all eight slots");
        Check.True(probe.PeakWithinAnyClass > 1, "scenarios of one class run at the same time");
    }

    [Test("Test scope still honours MaxParallelism")]
    public async Task TestScopeRespectsTheLimit()
    {
        var settings = SettingsFor(PreceptParallelScope.Test, maxParallelism: 3);
        var probe = new Probe(target: 3);

        await new PreceptTestSchedule(settings).RunAsync(
            TestsIn(settings, TwoClasses),
            probe.RunAsync,
            CancellationToken.None);

        Check.Equal(3, probe.Peak, "the limit is a real cap, not a hint");
    }

    [Test("Test scope runs every selected test exactly once")]
    public async Task TestScopeLosesNothing()
    {
        var settings = SettingsFor(PreceptParallelScope.Test, maxParallelism: 8);
        var expected = TestsIn(settings, TwoClasses);
        var probe = new Probe(target: 8);

        await new PreceptTestSchedule(settings).RunAsync(expected, probe.RunAsync, CancellationToken.None);

        Check.Equal(expected.Count, probe.Ran.Count, "fanning out does not drop or duplicate tests");
        Check.Equal(expected.Count, probe.Ran.Distinct().Count(), "every uid was seen once");
    }

    [Test("A non-parallelizable class runs alone even under test scope")]
    public async Task NonParallelizableStaysExclusive()
    {
        var settings = SettingsFor(PreceptParallelScope.Test, maxParallelism: 8);
        var probe = new Probe(target: 8);

        await new PreceptTestSchedule(settings).RunAsync(
            TestsIn(settings, [.. TwoClasses, typeof(NonParallelFixture)]),
            probe.RunAsync,
            CancellationToken.None);

        Check.Equal(1, probe.PeakWhileRunning(typeof(NonParallelFixture)), "nothing else is in flight beside it");
    }

    [Test("[BeforeSuite] finishes before any test of its class and [AfterSuite] runs after the last")]
    public async Task HooksStillBracketTheClass()
    {
        Journal.Clear();

        var settings = SettingsFor(PreceptParallelScope.Test, maxParallelism: 8);

        await new PreceptTestSchedule(settings).RunAsync(
            TestsIn(settings, typeof(LifecycleFixture)),
            (_, _, _) =>
            {
                Journal.Add("test");
                return Task.CompletedTask;
            },
            CancellationToken.None);

        Check.Equal("before-feature,test,after-feature", string.Join(',', Journal.Read()), "the hooks still bracket the tests");
    }

    [Test("A run that has ended starts no class hook but still hands every test to the executor")]
    public async Task EndedRunReportsEveryTestWithoutHooks()
    {
        Journal.Clear();
        using var ended = new CancellationTokenSource();
        await ended.CancelAsync();

        var settings = SettingsFor(PreceptParallelScope.Test, maxParallelism: 8);
        var expected = TestsIn(settings, [.. TwoClasses, typeof(LifecycleFixture)]);
        var seen = new ConcurrentBag<string>();

        // No throw: the request has to complete so that the platform writes the TRX, and every
        // test has to reach the executor so that it is published as not run rather than vanishing.
        await new PreceptTestSchedule(settings).RunAsync(
            expected,
            (_, test, _) =>
            {
                seen.Add(test.Uid);
                return Task.CompletedTask;
            },
            ended.Token);

        Check.Equal(expected.Count, seen.Distinct().Count(), "every selected test was handed over exactly once");
        Check.Equal(0, Journal.Read().Count, "no [BeforeSuite] or [AfterSuite] ran for a class the run never reached");
    }

    [Test("A class still waiting for a slot when the run ends runs neither of its hooks")]
    public async Task RunEndedWhileQueuedStartsNoHook()
    {
        Journal.Clear();
        using var run = new CancellationTokenSource();

        // One slot, held by a test of the first class, so the second class's [BeforeSuite] is
        // queued behind it when the run ends.
        var settings = SettingsFor(PreceptParallelScope.Test, maxParallelism: 1);
        var expected = TestsIn(settings, typeof(BasicFixture))
            .Concat(TestsIn(settings, typeof(LifecycleFixture)))
            .ToList();
        var seen = new ConcurrentBag<string>();
        var slotTaken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSlot = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var schedule = new PreceptTestSchedule(settings).RunAsync(
            expected,
            async (_, test, _) =>
            {
                seen.Add(test.Uid);
                slotTaken.TrySetResult();
                await releaseSlot.Task.ConfigureAwait(false);
            },
            run.Token);

        await slotTaken.Task;
        Check.Equal(0, Journal.Read().Count, "the hook is still queued when the run ends");

        await run.CancelAsync();
        releaseSlot.SetResult();
        await schedule;

        Check.Equal(expected.Count, seen.Distinct().Count(), "every selected test was still handed over");
        Check.Equal(string.Empty, string.Join(',', Journal.Read()), "neither hook ran once the run had ended");
    }

    [Test("A class whose setup ran before the run ended still gets its teardown")]
    public async Task RunEndedAfterSetupStillTearsDown()
    {
        Journal.Clear();
        using var run = new CancellationTokenSource();

        var settings = SettingsFor(PreceptParallelScope.Test, maxParallelism: 1);

        await new PreceptTestSchedule(settings).RunAsync(
            TestsIn(settings, typeof(LifecycleFixture)),
            (_, _, _) => run.CancelAsync(),
            run.Token);

        Check.Equal("before-feature,after-feature", string.Join(',', Journal.Read()), "what was set up is torn down");
    }

    [Test("A [BeforeSuite] still running when the run ends is abandoned, and its tests are handed over")]
    public async Task RunEndAbandonsAHangingSetup()
    {
        Journal.Clear();
        using var run = new CancellationTokenSource();
        var settings = SettingsFor(PreceptParallelScope.Class, maxParallelism: 1);
        var setupFailures = new List<Exception?>();
        var elapsed = Stopwatch.StartNew();

        HangingSuiteSetupFixture.SetupStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        var schedule = new PreceptTestSchedule(settings).RunAsync(
            TestsIn(settings, typeof(HangingSuiteSetupFixture)),
            (_, _, setupFailure) =>
            {
                setupFailures.Add(setupFailure);
                return Task.CompletedTask;
            },
            run.Token);

        // A hook that has not started by the time the run ends never does, and gets no teardown.
        await HangingSuiteSetupFixture.SetupStarted.Task;
        await run.CancelAsync();
        await schedule;

        Check.True(elapsed.Elapsed < TimeSpan.FromSeconds(3), $"the hook was not waited for: {elapsed.Elapsed}");
        Check.Equal(1, setupFailures.Count, "the test was still handed over");
        Check.True(setupFailures[0] is null, "with no setup failure, so the executor gives the run's end as the reason");
        Check.Equal("after-hanging-setup", string.Join(',', Journal.Read()), "what the setup may have started is still torn down");
    }

    [Test("An [AfterSuite] that hangs is abandoned a moment after the run ends")]
    public async Task RunEndAbandonsAHangingTeardown()
    {
        using var run = new CancellationTokenSource();
        using var deadline = new PreceptRunDeadline(TimeSpan.Zero, debuggerAttached: false, run.Token, TimeSpan.FromMilliseconds(50));
        var settings = SettingsFor(PreceptParallelScope.Class, maxParallelism: 1);
        var elapsed = Stopwatch.StartNew();

        await new PreceptTestSchedule(settings, deadline).RunAsync(
            TestsIn(settings, typeof(HangingSuiteTeardownFixture)),
            (_, _, _) => run.CancelAsync(),
            deadline.Token);

        Check.True(elapsed.Elapsed < TimeSpan.FromSeconds(3), $"the hook was not waited for: {elapsed.Elapsed}");
    }

    [Test("Every teardown hook shares the time left after the run ends")]
    public async Task TeardownHooksShareOneGrace()
    {
        HangingTeardownsFixture.SuiteTeardownStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var run = new CancellationTokenSource();
        using var deadline = new PreceptRunDeadline(TimeSpan.Zero, debuggerAttached: false, run.Token, TimeSpan.FromSeconds(2));
        var settings = SettingsFor(PreceptParallelScope.Class, maxParallelism: 1);
        await using var services = new ServiceCollection()
            .AddSingleton(settings)
            .AddSingleton(new PreceptRunPaths(Path.Combine(Path.GetTempPath(), "precept-tests")))
            .BuildServiceProvider();
        var executor = new PreceptTestExecutor(services, deadline);
        var tests = TestsIn(settings, typeof(HangingTeardownsFixture));
        var elapsed = new Stopwatch();

        await new PreceptTestSchedule(settings, deadline).RunAsync(
            tests,
            async (_, test, _) =>
            {
                var running = executor.RunAsync(test, deadline.Token);
                await Task.Delay(100);
                elapsed.Start();
                await run.CancelAsync();
                await running;
            },
            deadline.Token);

        Check.True(elapsed.Elapsed < TimeSpan.FromSeconds(3.5), $"two hanging hooks took one grace of 2 s, not two: {elapsed.Elapsed}");
        await HangingTeardownsFixture.SuiteTeardownStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Test("A class whose selected tests are all ignored runs neither of its hooks")]
    public async Task IgnoredClassStartsNoHook()
    {
        Journal.Clear();
        var settings = SettingsFor(PreceptParallelScope.Class, maxParallelism: 1);
        var probe = new Probe(target: 1);

        await new PreceptTestSchedule(settings).RunAsync(
            TestsIn(settings, typeof(WhollyIgnoredFixture)),
            probe.RunAsync,
            CancellationToken.None);

        Check.Equal(1, probe.Ran.Count, "the test is still handed over, to be reported as skipped");
        Check.Equal(string.Empty, string.Join(',', Journal.Read()), "there is nothing to set up for");
    }

    /// <summary>
    /// Stands in for the executor and records how wide the run got. Each call parks until the run is
    /// as wide as it can get, so the peak reflects what the schedule permitted rather than how
    /// quickly the callbacks happened to return; the timeout is what makes an unreachable target
    /// fail the assertion instead of hanging.
    /// </summary>
    private sealed class Probe(int target)
    {
        private readonly TaskCompletionSource _reachedTarget = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentDictionary<Type, int> _peakWithinClass = new();
        private readonly ConcurrentDictionary<Type, int> _inFlightPerClass = new();
        private readonly ConcurrentDictionary<Type, int> _peakBeside = new();

        private int _inFlight;
        private int _peak;

        /// <summary>The most tests that were in flight at once, across the whole run.</summary>
        public int Peak => Volatile.Read(ref _peak);

        /// <summary>The most tests of any single class that were in flight at once.</summary>
        public int PeakWithinAnyClass => _peakWithinClass.IsEmpty ? 0 : _peakWithinClass.Values.Max();

        public ConcurrentBag<string> Ran { get; } = [];

        /// <summary>The most tests in flight anywhere while a test of <paramref name="type"/> was running.</summary>
        public int PeakWhileRunning(Type type) => _peakBeside.TryGetValue(type, out var peak) ? peak : 0;

        public async Task RunAsync(PreceptTestClass testClass, PreceptTestCase test, Exception? setupFailure)
        {
            Ran.Add(test.Uid);

            var total = Interlocked.Increment(ref _inFlight);
            var withinClass = _inFlightPerClass.AddOrUpdate(testClass.Type, 1, (_, current) => current + 1);

            Raise(ref _peak, total);
            RaiseIn(_peakWithinClass, testClass.Type, withinClass);
            RaiseIn(_peakBeside, testClass.Type, total);

            if (total >= target)
            {
                _reachedTarget.TrySetResult();
            }

            await Task.WhenAny(_reachedTarget.Task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);

            _inFlightPerClass.AddOrUpdate(testClass.Type, 0, (_, current) => current - 1);
            Interlocked.Decrement(ref _inFlight);
        }

        private static void Raise(ref int slot, int observed)
        {
            int seen;
            while ((seen = Volatile.Read(ref slot)) < observed && Interlocked.CompareExchange(ref slot, observed, seen) != seen)
            {
                // Another test raised the peak first; re-read and try again.
            }
        }

        private static void RaiseIn(ConcurrentDictionary<Type, int> peaks, Type type, int observed) =>
            peaks.AddOrUpdate(type, observed, (_, current) => Math.Max(current, observed));
    }
}
