namespace Precept.TestPlatform.Execution;

/// <summary>
/// Decides what runs next and how much of it runs at once. Kept apart from
/// <c>PreceptTestFramework</c> because the scheduling rules are worth testing on their own, and the
/// framework's half of a run needs platform types that a test cannot construct.
/// </summary>
/// <param name="settings">The run's settings.</param>
/// <param name="deadline">
/// The run's clock, which limits <c>[AfterSuite]</c> hooks once the run has ended. Without one they are
/// waited for.
/// </param>
/// <param name="beforeExclusive">
/// Called before each <c>[NonParallelizable]</c> class and each of its tests: waits for the bodies a
/// timeout abandoned, which are in flight although their tests are over.
/// </param>
internal sealed class PreceptTestSchedule(
    PreceptSettings settings,
    PreceptRunDeadline? deadline = null,
    Func<CancellationToken, Task>? beforeExclusive = null)
{
    private readonly ConcurrentQueue<string> _teardownFailures = new();

    private readonly int _maxParallelism = Math.Max(1, settings.MaxParallelism);
    private readonly PreceptParallelScope _scope = settings.ParallelScope;

    /// <summary>
    /// What went wrong in <c>[AfterSuite]</c> hooks. No test is to blame for one, so the run is.
    /// </summary>
    public IReadOnlyCollection<string> TeardownFailures => _teardownFailures;

    /// <summary>
    /// Runs <paramref name="tests"/>, grouped back under their declaring class so feature-level
    /// hooks run once per class whatever the scope.
    /// </summary>
    /// <param name="tests">The tests this run selected, in any order.</param>
    /// <param name="runTest">
    /// Runs and reports one test. Its third argument is the class's <c>[BeforeSuite]</c> failure
    /// when there was one, which the caller turns into a verdict rather than running the body.
    /// </param>
    /// <param name="cancellationToken">
    /// The run's token. Once it is cancelled no class hook starts, but every remaining test still
    /// passes through <paramref name="runTest"/> — the executor reports it as not run — so a run
    /// that was cut off ends with a verdict for everything it selected rather than by throwing
    /// out of the request with half its results unpublished.
    /// </param>
    public async Task RunAsync(
        IEnumerable<PreceptTestCase> tests,
        Func<PreceptTestClass, PreceptTestCase, Exception?, Task> runTest,
        CancellationToken cancellationToken)
    {
        var selected = tests
            .GroupBy(t => t.DeclaringClass)
            .Select(g => (Class: g.Key, Tests: (IReadOnlyList<PreceptTestCase>)g.ToList()))
            .ToList();

        var parallel = selected.Where(g => !IsExclusive(g.Class, g.Tests)).ToList();
        var exclusive = selected.Where(g => IsExclusive(g.Class, g.Tests)).ToList();

        using var gate = new SemaphoreSlim(_maxParallelism);

        if (_scope is PreceptParallelScope.Test)
        {
            // Every class starts at once and each test waits for a slot of its own. Nothing ever
            // holds a slot while waiting for one, so the fan-out cannot deadlock against itself.
            await Task.WhenAll(parallel.Select(g =>
                RunClassAsync(g.Class, g.Tests, runTest, gate, cancellationToken))).ConfigureAwait(false);
        }
        else
        {
            await Task.WhenAll(parallel.Select(async g =>
            {
                // The wait does not observe the token: a slot frees as soon as the test holding it
                // is cut off, and the class then drains through runTest in a moment.
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    await RunClassAsync(g.Class, g.Tests, runTest, gate: null, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            })).ConfigureAwait(false);
        }

        // Anything marked non-parallelizable runs afterwards, one class at a time, with nothing else
        // in flight — including, under Test scope, its own tests.
        foreach (var group in exclusive)
        {
            await AloneAsync().ConfigureAwait(false);
            await RunClassAsync(
                group.Class,
                group.Tests,
                async (testClass, test, setupFailure) =>
                {
                    await AloneAsync().ConfigureAwait(false);
                    await runTest(testClass, test, setupFailure).ConfigureAwait(false);
                },
                gate: null,
                cancellationToken).ConfigureAwait(false);
        }

        Task AloneAsync() => beforeExclusive?.Invoke(cancellationToken) ?? Task.CompletedTask;
    }

    /// <summary>
    /// A single non-parallelizable test takes its whole class out of the parallel phase. Splitting
    /// the class instead would mean running its <c>[BeforeSuite]</c>/<c>[AfterSuite]</c> pair either
    /// twice or across the two phases, and neither is a lifecycle worth explaining.
    /// </summary>
    private static bool IsExclusive(PreceptTestClass testClass, IReadOnlyList<PreceptTestCase> tests) =>
        testClass.NonParallelizable || tests.Any(t => t.NonParallelizable);

    /// <summary>
    /// Runs one class: its setup hook, its tests, its teardown hook. A non-null <paramref name="gate"/>
    /// means the caller holds no slot and every piece of work here takes one for itself; a null gate
    /// means the caller already holds the class's slot and the tests run in order.
    /// </summary>
    private async Task RunClassAsync(
        PreceptTestClass testClass,
        IReadOnlyList<PreceptTestCase> tests,
        Func<PreceptTestClass, PreceptTestCase, Exception?, Task> runTest,
        SemaphoreSlim? gate,
        CancellationToken cancellationToken)
    {
        Exception? setupFailure = null;

        // Set before the hook is called, so one that throws halfway still gets its teardown. A class
        // reached after the run ended runs neither hook, and nor does one whose selected tests are all
        // ignored: there is nothing to set up for tests that will not run.
        var setupStarted = false;
        var allIgnored = tests.All(test => test.SkipReason is not null);

        try
        {
            await GatedAsync(gate, async () =>
            {
                // Read with the slot in hand: under Test scope the run can end while this class
                // is still queued for one.
                if (allIgnored || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                setupStarted = true;

                // Without a hook the class goes on at once. A trip through the thread pool here would
                // give its place in the queue to the next class's setup.
                if (testClass.BeforeFeature is null)
                {
                    return;
                }

                // Not waited for past the run's end: the tests it is setting up for will not run.
                // Abandoning it is not a setup failure either, so the executor reports each test as not
                // run, with the run's reason.
                var outcome = await PreceptTestExecutor.RunSetupHookAsync(
                    () => PreceptTestExecutor.RunBeforeFeatureAsync(testClass),
                    late => ReportHook(testClass, "[BeforeSuite]", $"was abandoned and later failed: {late.Message}"),
                    cancellationToken).ConfigureAwait(false);

                // One that never got to start leaves nothing to tear down.
                setupStarted = outcome is not PreceptHookOutcome.NotStarted;

                if (outcome is PreceptHookOutcome.Abandoned)
                {
                    ReportHook(testClass, "[BeforeSuite]", "was still running when the run ended, and was abandoned.");
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            setupFailure = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
        }

        if (gate is null)
        {
            foreach (var test in tests)
            {
                await runTest(testClass, test, setupFailure).ConfigureAwait(false);
            }
        }
        else
        {
            await Task.WhenAll(tests.Select(test =>
                GatedAsync(gate, () => runTest(testClass, test, setupFailure)))).ConfigureAwait(false);
        }

        if (!setupStarted || testClass.AfterFeature is null)
        {
            return;
        }

        try
        {
            await GatedAsync(gate, async () =>
            {
                var finished = await PreceptTestExecutor.RunTeardownHookAsync(
                    () => PreceptTestExecutor.RunAfterFeatureAsync(testClass),
                    late => ReportHook(testClass, "[AfterSuite]", $"was abandoned and later failed: {late.Message}"),
                    deadline?.TeardownToken ?? CancellationToken.None).ConfigureAwait(false);

                if (!finished)
                {
                    TeardownFailed(
                        testClass,
                        string.Create(CultureInfo.InvariantCulture, $"had not finished {deadline?.TeardownGrace.TotalSeconds:0.###} s after the run ended, and was abandoned."));
                }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            TeardownFailed(testClass, $"failed: {(ex is TargetInvocationException { InnerException: { } inner } ? inner : ex)}");
        }
    }

    private void TeardownFailed(PreceptTestClass testClass, string what) =>
        _teardownFailures.Enqueue($"[AfterSuite] hook of '{testClass.Type.FullName}' {what}");

    private static void ReportHook(PreceptTestClass testClass, string hook, string what) =>
        Console.Error.WriteLine($"[Precept] {hook} hook of '{testClass.Type.FullName}' {what}");

    private static async Task GatedAsync(SemaphoreSlim? gate, Func<Task> body)
    {
        if (gate is null)
        {
            await body().ConfigureAwait(false);
            return;
        }

        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await body().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
}
