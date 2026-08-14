using Microsoft.Extensions.DependencyInjection;
using Precept.TestPlatform;
using Precept.TestPlatform.Discovery;
using Precept.TestPlatform.Execution;
using Precept.Tests.Fixtures;

namespace Precept.Tests;

/// <summary>
/// Drives the executor directly against the fixture assembly, so outcomes, retry and lifecycle are
/// observed rather than inferred from a whole test run.
/// </summary>
[TestSuite("Execution")]
[TestCategory("unit")]
[NonParallelizable]
public class ExecutionTests
{
    private static readonly PreceptSettings Settings = new()
    {
        MaxParallelism = 1,
        DefaultRetries = 0,
        ArtifactDirectory = Path.Combine(Path.GetTempPath(), "precept-tests"),
    };

    private static readonly IServiceProvider Services = BuildServices();

    private static IServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton(Settings);
        services.AddSingleton(new PreceptRunPaths(Settings.ArtifactDirectory));
        services.AddScoped<ScopedThing>();
        return services.BuildServiceProvider();
    }

    private static PreceptTestClass ClassOf<T>() =>
        PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, Settings)
            .Single(c => c.Type == typeof(T));

    private static PreceptTestCase Case<T>(string method) =>
        ClassOf<T>().Tests.First(t => t.Method.Name == method);

    private static Task<PreceptTestResult> RunAsync(PreceptTestCase test) =>
        new PreceptTestExecutor(Services).RunAsync(test, CancellationToken.None);

    [Test("A passing test reports Passed")]
    public async Task Passing() =>
        Check.Equal(PreceptOutcome.Passed, (await RunAsync(Case<BasicFixture>(nameof(BasicFixture.Passes)))).Outcome, "a clean run passes");

    [Test("An async passing test reports Passed")]
    public async Task AsyncPassing() =>
        Check.Equal(PreceptOutcome.Passed, (await RunAsync(Case<BasicFixture>(nameof(BasicFixture.AsyncPasses)))).Outcome, "awaited work is honoured");

    [Test("A ValueTask test reports Passed")]
    public async Task ValueTaskPassing() =>
        Check.Equal(PreceptOutcome.Passed, (await RunAsync(Case<BasicFixture>(nameof(BasicFixture.ValueTaskPasses)))).Outcome, "ValueTask is awaited");

    [Test("A throwing test reports Failed and keeps the exception")]
    public async Task Failing()
    {
        var result = await RunAsync(Case<BasicFixture>(nameof(BasicFixture.Fails)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "a thrown assertion fails the test");
        Check.True(result.Failure is PreceptAssertionException, "the original exception type survives reflection");
        Check.Equal("deliberate failure", result.Failure!.Message, "the original message survives");
    }

    [Test("An async failure is unwrapped, not left as an AggregateException")]
    public async Task AsyncFailing()
    {
        var result = await RunAsync(Case<BasicFixture>(nameof(BasicFixture.AsyncFails)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "async failures fail the test");
        Check.True(result.Failure is PreceptAssertionException, "the awaited exception is surfaced directly");
    }

    [Test("PreceptIgnoreException reports Skipped with its message")]
    public async Task SkipsItself()
    {
        var result = await RunAsync(Case<BasicFixture>(nameof(BasicFixture.SkipsItself)));

        Check.Equal(PreceptOutcome.Skipped, result.Outcome, "an ignore exception skips");
        Check.Equal("not applicable here", result.SkipReason, "the reason is carried through");
    }

    [Test("PreceptPendingException reports Inconclusive")]
    public async Task Pending() =>
        Check.Equal(
            PreceptOutcome.Inconclusive,
            (await RunAsync(Case<BasicFixture>(nameof(BasicFixture.IsPending)))).Outcome,
            "unimplemented work is not a regression");

    [Test("An ignored test is skipped without executing its body")]
    public async Task IgnoredIsNotExecuted()
    {
        var result = await RunAsync(Case<BasicFixture>(nameof(BasicFixture.MarkedIgnore)));

        // The body throws InvalidOperationException, so reaching it would show up as Failed.
        Check.Equal(PreceptOutcome.Skipped, result.Outcome, "the body is never entered");
        Check.Equal("because the fixture says so", result.SkipReason, "the declared reason is reported");
    }

    [Test("A [BeforeSuite] hook that ignores the feature skips its tests")]
    public void SetupIgnoreSkipsTheClass()
    {
        var result = PreceptTestFramework.SetupOutcome(
            new PreceptIgnoreException("no browser on this agent"), ClassOf<BasicFixture>());

        Check.Equal(PreceptOutcome.Skipped, result.Outcome, "an ignored feature is skipped, not failed");
        Check.Equal("no browser on this agent", result.SkipReason, "the reason is carried through");
    }

    [Test("A [BeforeSuite] hook that reports pending is inconclusive")]
    public void SetupPendingIsInconclusive() =>
        Check.Equal(
            PreceptOutcome.Inconclusive,
            PreceptTestFramework.SetupOutcome(new PreceptPendingException(), ClassOf<BasicFixture>()).Outcome,
            "unimplemented setup is not a regression");

    [Test("A [BeforeSuite] hook that throws fails its tests")]
    public void SetupFailureFailsTheClass()
    {
        var result = PreceptTestFramework.SetupOutcome(
            new InvalidOperationException("boom"), ClassOf<BasicFixture>());

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "a broken hook is still a failure");
        Check.True(
            result.Failure?.InnerException is InvalidOperationException,
            "the original exception is kept as the inner exception");
    }

    [Test("A flaky test is retried until it passes")]
    public async Task RetriesUntilPass()
    {
        RetryFixture.Attempts = 0;
        var result = await RunAsync(Case<RetryFixture>(nameof(RetryFixture.EventuallyPasses)));

        Check.Equal(PreceptOutcome.Passed, result.Outcome, "the third attempt succeeds");
        Check.Equal(3, result.Attempts, "the result reports how many attempts it took");
    }

    [Test("A retried test keeps every attempt's log, headed by which attempt it was")]
    public async Task RetryKeepsEveryAttemptsLog()
    {
        RetryFixture.Attempts = 0;
        var result = await RunAsync(Case<RetryFixture>(nameof(RetryFixture.EventuallyPasses)));
        var log = string.Join(System.Environment.NewLine, result.Messages);

        Check.Contains("[Attempt 1 of 3] Failed: attempt 1", log, "a failed attempt says why it failed");
        Check.Contains("ran body 1", log, "what the first attempt logged survives its rerun");
        Check.Contains("[Attempt 3 of 3] Passed", log, "the attempt that finally passed is marked too");
    }

    [Test("A test that passes first time gets no attempt banner")]
    public async Task NoBannerWithoutARetry()
    {
        // Two attempts already spent, so the body passes on its first run here.
        RetryFixture.Attempts = 2;
        var result = await RunAsync(Case<RetryFixture>(nameof(RetryFixture.EventuallyPasses)));

        Check.Equal(1, result.Attempts, "the fixture passed without being rerun");
        Check.Contains("ran body 3", string.Join(System.Environment.NewLine, result.Messages), "its own log is still there");
        Check.False(
            result.Messages.Any(m => m.StartsWith("[Attempt", StringComparison.Ordinal)),
            "an un-retried test reads exactly as it did before");
    }

    [Test("Retry gives up after the configured number of attempts")]
    public async Task RetryGivesUp()
    {
        var result = await RunAsync(Case<RetryFixture>(nameof(RetryFixture.NeverPasses)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "it still fails");
        Check.Equal(2, result.Attempts, "it stops at the configured limit");
    }

    [Test("A skipped test is not retried")]
    public async Task SkipIsNotRetried()
    {
        Journal.Clear();
        var result = await RunAsync(Case<RetryFixture>(nameof(RetryFixture.SkipIsNotRetried)));

        Check.Equal(PreceptOutcome.Skipped, result.Outcome, "a skip is a verdict, not a failure");
        Check.Equal(1, Journal.Read().Count(e => e == "skip-attempt"), "the body ran exactly once");
    }

    [Test("A test that overruns its timeout fails with a TimeoutException")]
    public async Task TimesOut()
    {
        var result = await RunAsync(Case<TimeoutFixture>(nameof(TimeoutFixture.Overruns)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "overrunning is a failure");
        Check.True(result.Failure is TimeoutException, $"expected TimeoutException, got {result.Failure?.GetType().Name}");
    }

    [Test("Hooks run around the body in order")]
    public async Task LifecycleOrder()
    {
        Journal.Clear();
        await RunAsync(Case<LifecycleFixture>(nameof(LifecycleFixture.Body)));

        var entries = Journal.Read();
        Check.Equal("before-scenario", entries[0], "the before hook runs first");
        Check.Equal("body", entries[1], "then the body");
        Check.Equal("after-scenario:Passed", entries[2], "then the after hook, which can see the outcome");
    }

    [Test("The after hook still runs when the body failed, and sees the failure")]
    public async Task AfterHookOnFailure()
    {
        Journal.Clear();
        var result = await RunAsync(Case<AfterScenarioOnFailureFixture>(nameof(AfterScenarioOnFailureFixture.Fails)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "the verdict is still the body's failure");
        Check.True(Journal.Read().Contains("cleanup saw Failed"), "cleanup ran and observed the failure");
    }

    [Test("Registered resources are disposed in reverse order after the test")]
    public async Task DisposesResources()
    {
        Journal.Clear();
        await RunAsync(Case<DisposalFixture>(nameof(DisposalFixture.RegistersResources)));

        var disposals = Journal.Read().Where(e => e.StartsWith("disposed", StringComparison.Ordinal)).ToArray();
        Check.Equal(2, disposals.Length, "both resources were disposed");
        Check.Equal("disposed second", disposals[0], "last registered is disposed first");
        Check.Equal("disposed first", disposals[1], "first registered is disposed last");
    }

    [Test("Row values reach the test body")]
    public async Task RowValuesArrive()
    {
        Journal.Clear();
        var nullableCases = PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, Settings)
            .Single(c => c.Type == typeof(RowFixture))
            .Tests.Where(t => t.Method.Name == nameof(RowFixture.Nullable))
            .ToArray();

        foreach (var test in nullableCases)
        {
            Check.Equal(PreceptOutcome.Passed, (await RunAsync(test)).Outcome, "nullable rows run");
        }

        var entries = Journal.Read();
        Check.True(entries.Contains("nullable null null"), "a null row passes nulls through");
        Check.True(entries.Contains("nullable 7 seven"), "a populated row passes values through");
    }

    [Test("Complex row types are converted before the body runs")]
    public async Task ComplexCoercion()
    {
        Journal.Clear();
        var result = await RunAsync(Case<RowFixture>(nameof(RowFixture.Coerces)));

        Check.Equal(PreceptOutcome.Passed, result.Outcome, "dates, spans, enums and guids all convert");
        Check.True(
            Journal.Read().Any(e => e.StartsWith("coerced 2024-01-15 00:05:00 Tuesday", StringComparison.Ordinal)),
            "the converted values are what the body received");
    }

    [Test("A scoped service is one instance per test, disposed with it")]
    public async Task ScopedServicesArePerTest()
    {
        Journal.Clear();
        var test = Case<ScopeFixture>(nameof(ScopeFixture.ResolvesScopedService));

        Check.Equal(PreceptOutcome.Passed, (await RunAsync(test)).Outcome, "the fixture resolves its service");
        Check.Equal(PreceptOutcome.Passed, (await RunAsync(test)).Outcome, "and again on a second run");

        var entries = Journal.Read();
        var resolved = entries.Where(e => e.StartsWith("scoped ", StringComparison.Ordinal)).ToArray();

        Check.Equal(2, resolved.Length, "both runs resolved the service");
        Check.True(resolved.All(e => e.EndsWith("same", StringComparison.Ordinal)), "one instance per test, however often it is asked for");
        Check.False(resolved[0] == resolved[1], "a different instance for the second test");

        // Disposal proves the scope closed rather than leaking into the run-wide provider.
        var disposed = entries.Where(e => e.StartsWith("scoped-disposed ", StringComparison.Ordinal)).ToArray();
        Check.Equal(2, disposed.Length, "each test's scope was disposed");
    }

    [Test("The ambient context describes the running test")]
    public async Task ContextIsPopulated()
    {
        var test = Case<BasicFixture>(nameof(BasicFixture.ExtraCategory));
        var result = await RunAsync(test);

        Check.Equal(PreceptOutcome.Passed, result.Outcome, "the fixture passes");
        Check.True(test.Categories.Contains("extra"), "categories reached the case");
    }
}
