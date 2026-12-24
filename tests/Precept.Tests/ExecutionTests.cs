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
        services.AddScoped<ThrowsOnScopeDisposal>();
        services.AddScoped<HangingCleanup>();
        return services.BuildServiceProvider();
    }

    private static PreceptTestClass ClassOf<T>() =>
        PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, Settings)
            .Single(c => c.Type == typeof(T));

    private static PreceptTestCase Case<T>(string method) =>
        ClassOf<T>().Tests.First(t => t.Method.Name == method);

    private static Task<PreceptTestResult> RunAsync(PreceptTestCase test) =>
        new PreceptTestExecutor(Services).RunAsync(test, CancellationToken.None);

    [Test("A directory asked for and left empty is removed after the test")]
    public async Task EmptyArtifactDirectoryIsRemoved()
    {
        // The Web module asks for the paths of its video, network log and trace before the test
        // runs, and a passing test then writes none of them — without this, every passing browser
        // test left an empty folder for the pipeline to publish.
        var test = Case<ArtifactFixture>(nameof(ArtifactFixture.AsksForTheDirectory));
        var directory = DirectoryOf(test);
        Directory.CreateDirectory(Path.Combine(directory, "video"));

        var result = await RunAsync(test);

        Check.Equal(PreceptOutcome.Passed, result.Outcome, "the test passed");
        Check.False(Directory.Exists(directory), $"the empty directory is gone: '{directory}' is still there");
    }

    [Test("A directory holding an artifact is kept")]
    public async Task ArtifactDirectoryWithAFileIsKept()
    {
        var test = Case<ArtifactFixture>(nameof(ArtifactFixture.WritesAFile));
        var directory = DirectoryOf(test);

        var result = await RunAsync(test);

        Check.Equal(1, result.Artifacts.Count, "the file is an artifact of the test");
        Check.True(File.Exists(Path.Combine(directory, "note.txt")), "and it is still on disk");
    }

    [Test("A directory that was never asked for is not created by the cleanup")]
    public async Task UntouchedArtifactDirectoryStaysAbsent()
    {
        var test = Case<ArtifactFixture>(nameof(ArtifactFixture.NeverAsks));
        var directory = DirectoryOf(test);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        await RunAsync(test);

        Check.False(Directory.Exists(directory), "asking whether it is empty must not bring it into being");
    }

    /// <summary>Where the test's artifacts land, read off a context built the way the executor builds one.</summary>
    private static string DirectoryOf(PreceptTestCase test) =>
        new PreceptTestContext(test.Uid, test.DisplayName, test.DeclaringClass.Type.FullName!, test.Method.Name, [], Services, CancellationToken.None)
            .ArtifactDirectory;

    [Test("A scoped service that fails to dispose is logged and leaves a passing test passed")]
    public async Task ScopeDisposalFailureIsLogged()
    {
        // Thrown out of the executor instead, it leaves ExecuteRequestAsync and takes the whole
        // process down with exit 134: no verdict for this test or for any that had not run yet.
        var result = await RunAsync(Case<BrokenScopeFixture>(nameof(BrokenScopeFixture.Passes)));

        Check.Equal(PreceptOutcome.Passed, result.Outcome, "a cleanup failure is not the test's verdict");
        Check.True(
            result.Messages.Any(message => message.Contains("the scoped cleanup failed", StringComparison.Ordinal)),
            "and it is in the test's log rather than lost");
    }

    [Test("A scoped service that fails to dispose does not replace the test's own failure")]
    public async Task ScopeDisposalKeepsTheTestsFailure()
    {
        var result = await RunAsync(Case<BrokenScopeFixture>(nameof(BrokenScopeFixture.Fails)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "the body failed");
        Check.Equal("what actually went wrong", result.Failure!.Message, "the body's failure survives");
    }

    [Test("A verification fails a test whose body passed")]
    public async Task VerificationFailsAPassingTest()
    {
        // The verdict a module reaches on the test's behalf: nothing in the body went wrong, and the
        // test still has to fail — a console error the page logged, a request that failed after the
        // last assertion.
        var result = await RunAsync(Case<VerificationFixture>(nameof(VerificationFixture.FailsAPassingTest)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "the check decides the verdict");
        Check.Equal("the page logged an error", result.Failure!.Message, "and its exception is the test's failure");
    }

    [Test("A verification does not overwrite the failure the test already had")]
    public async Task VerificationKeepsTheFirstFailure()
    {
        // A console error is usually a symptom of whatever the test was already failing on, so the
        // first thing to go wrong stays the reported one.
        var result = await RunAsync(Case<VerificationFixture>(nameof(VerificationFixture.KeepsTheFirstFailure)));

        Check.Equal("what actually went wrong", result.Failure!.Message, "the body's failure survives");
        Check.True(
            result.Messages.Any(message => message.Contains("the console was noisy too", StringComparison.Ordinal)),
            "and the check's is logged rather than lost");
    }

    [Test("Verifications run after the after-test hook and before disposal")]
    public async Task VerificationOrder()
    {
        Journal.Clear();

        await RunAsync(Case<VerificationFixture>(nameof(VerificationFixture.RunsAfterTheHook)));
        await RunAsync(Case<VerificationFixture>(nameof(VerificationFixture.RunsBeforeDisposal)));

        var entries = Journal.Read().ToList();

        Check.True(
            entries.IndexOf("hook") < entries.IndexOf("verified"),
            "the hook runs first, so a check sees whatever cleanup the suite did");
        Check.True(
            entries.IndexOf("verification") < entries.IndexOf("disposal"),
            "and the check runs before the page it is checking is closed");
    }

    [Test("Every verification runs, even after one has failed")]
    public async Task VerificationsAllRun()
    {
        // They belong to different modules, and one module's verdict is no reason to leave another's
        // page unexamined.
        Journal.Clear();

        await RunAsync(Case<VerificationFixture>(nameof(VerificationFixture.RunsAllOfThem)));

        Check.True(Journal.Read().Contains("second ran"), "the check after the failed one still ran");
    }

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

        // The verdict closes its block rather than opening it: read top to bottom, a verdict at the
        // top puts the failure before the steps that caused it and right after the previous
        // attempt's last line, where it reads as that attempt's second error.
        var messages = result.Messages.ToList();
        Check.Equal("[Attempt 1 of 3]", messages[0], "an attempt opens with which attempt it is");
        Check.True(
            messages.IndexOf("ran body 1") < messages.IndexOf("[Attempt 1 of 3] Failed: attempt 1"),
            "and its verdict comes after what it logged");
        Check.True(
            messages.IndexOf("[Attempt 1 of 3] Failed: attempt 1") < messages.IndexOf("[Attempt 2 of 3]"),
            "before the next attempt opens");
    }

    [Test("A retried test keeps every attempt's artifacts, each in a directory of its own")]
    public async Task RetryKeepsEveryAttemptsArtifacts()
    {
        RetryFixture.ArtifactAttempts = 0;
        var test = Case<RetryFixture>(nameof(RetryFixture.WritesOnEveryAttempt));
        var directory = DirectoryOf(test);
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        var result = await RunAsync(test);
        var artifacts = result.Artifacts.ToArray();

        Check.Equal(PreceptOutcome.Passed, result.Outcome, "the second attempt succeeds");
        Check.Equal(2, artifacts.Length, "both attempts' files are reported, not only the last one's");
        Check.True(artifacts.All(a => File.Exists(a.Path)), "and both are on disk: the rerun did not overwrite the failure's");
        Check.Equal("attempt 1", File.ReadAllText(artifacts[0].Path), "the failed attempt's file holds what that attempt wrote");
        Check.Equal(Path.Combine(directory, "attempt-2", "note.txt"), artifacts[1].Path, "the rerun wrote one level down, beside the first attempt");
        Check.Contains("[Attempt 1 of 2]", artifacts[0].Description, "each artifact says which attempt it came from");
        Check.Contains("[Attempt 2 of 2]", artifacts[1].Description, "each artifact says which attempt it came from");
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

    [Test("An observer is told about every attempt, in order")]
    public async Task ObserverSeesEveryAttempt()
    {
        RetryFixture.Attempts = 0;
        var observer = new RecordingAttemptObserver();

        await new PreceptTestExecutor(Services, observer: observer)
            .RunAsync(Case<RetryFixture>(nameof(RetryFixture.EventuallyPasses)), CancellationToken.None);

        Check.Equal("start 1,end 1,start 2,end 2,start 3,end 3", string.Join(",", observer.Events), "each attempt is bracketed, with its own number");
        Check.True(observer.MessageCounts.All(count => count >= 1), "each attempt's own log is readable while it is live");
    }

    private sealed class RecordingAttemptObserver : ITestAttemptObserver
    {
        public List<string> Events { get; } = [];

        public List<int> MessageCounts { get; } = [];

        public void AttemptStarted(PreceptTestContext context) => Events.Add($"start {context.Attempt}");

        public void AttemptEnded(PreceptTestContext context)
        {
            Events.Add($"end {context.Attempt}");
            MessageCounts.Add(context.MessageCount);
        }
    }

    [Test("A run that ends during a retry delay keeps the failure it already has")]
    public async Task CancelledDuringTheRetryDelay()
    {
        using var run = new CancellationTokenSource();
        var executor = new PreceptTestExecutor(Services, observer: new CancelsAfterAnAttempt(run));

        var result = await executor.RunAsync(Case<RetryFixture>(nameof(RetryFixture.FailsThenWaits)), run.Token);

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "the test has a verdict");
        Check.Equal("the real failure", result.Failure?.Message, "which is the attempt's own failure");
        Check.Equal(1, result.Attempts, "and the rerun never started");
    }

    private sealed class CancelsAfterAnAttempt(CancellationTokenSource run) : ITestAttemptObserver
    {
        public void AttemptStarted(PreceptTestContext context)
        {
        }

        // Late enough to land in the delay, which is far longer.
        public void AttemptEnded(PreceptTestContext context) => run.CancelAfter(TimeSpan.FromMilliseconds(200));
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

    [Test("A test that ignores its cancellation token is abandoned at the timeout")]
    public async Task TimesOutWithoutCooperation()
    {
        var started = DateTimeOffset.UtcNow;
        var result = await RunAsync(Case<TimeoutFixture>(nameof(TimeoutFixture.IgnoresTheToken)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "overrunning is a failure whether or not the body noticed");
        Check.True(result.Failure is TimeoutException, $"expected TimeoutException, got {result.Failure?.GetType().Name}");
        Check.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(3), "the verdict arrived at the timeout, not when the body finished");
    }

    [Test("A test that blocks its thread is abandoned at the timeout")]
    public async Task TimesOutWhenBlocking()
    {
        var started = DateTimeOffset.UtcNow;
        var result = await RunAsync(Case<TimeoutFixture>(nameof(TimeoutFixture.BlocksTheThread)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "a blocked thread is an overrun too");
        Check.True(result.Failure is TimeoutException, $"expected TimeoutException, got {result.Failure?.GetType().Name}");
        Check.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(3), "the verdict arrived at the timeout, not when the thread woke");
    }

    [Test("A test whose setup outlasts the timeout never starts its body")]
    public async Task BodyDoesNotStartAfterTheTimeout()
    {
        Journal.Clear();
        SlowSetupFixture.Release = new TaskCompletionSource();

        var result = await RunAsync(Case<SlowSetupFixture>(nameof(SlowSetupFixture.Body)));
        Check.True(result.Failure is TimeoutException, $"expected TimeoutException, got {result.Failure?.GetType().Name}");

        await CheckTheBodyStaysUnrun();
    }

    [Test("A test whose setup outlasts the run never starts its body")]
    public async Task BodyDoesNotStartAfterTheRun()
    {
        Journal.Clear();
        SlowSetupFixture.Release = new TaskCompletionSource();
        using var run = new CancellationTokenSource(50);

        var result = await new PreceptTestExecutor(Services)
            .RunAsync(Case<SlowSetupFixture>(nameof(SlowSetupFixture.UnlimitedBody)), run.Token);
        Check.Equal(PreceptOutcome.Failed, result.Outcome, "the run cut it off");

        await CheckTheBodyStaysUnrun();
    }

    /// <summary>Lets the abandoned setup finish, and gives a body that would follow it time to start.</summary>
    private static async Task CheckTheBodyStaysUnrun()
    {
        SlowSetupFixture.Release.SetResult();
        for (var i = 0; i < 100 && !Journal.Read().Contains("slow-setup-finished"); i++)
        {
            await Task.Delay(20);
        }

        await Task.Delay(100);

        Check.True(Journal.Read().Contains("slow-setup-finished"), "the abandoned setup ran to its end");
        Check.False(Journal.Read().Contains("slow-setup-body"), "and the body did not follow a verdict already given");
    }

    [Test("A run cancelled during a test is not reported as a timeout")]
    public async Task CancellationIsNotATimeout()
    {
        using var run = new CancellationTokenSource();
        run.CancelAfter(50);

        // A 9 s timeout, so the only thing that can end this attempt early is the run's own token.
        var result = await new PreceptTestExecutor(Services).RunAsync(
            Case<TimeoutFixture>(nameof(TimeoutFixture.WaitsOnTheToken)), run.Token);

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "an interrupted test did not pass");
        Check.False(result.Failure is TimeoutException, "and it did not time out: the run was cancelled");
    }

    [Test("A debugger attached suspends the test's timeout")]
    public async Task DebuggerSuspendsTheTimeout()
    {
        // The regression this guards: a 30 s default shipped in the templates, and the moment the
        // body was raced against it, every scenario paused at a breakpoint was failed and had its
        // browser disposed under the person debugging it.
        var result = await new PreceptTestExecutor(Services, debuggerAttached: () => true)
            .RunAsync(Case<TimeoutFixture>(nameof(TimeoutFixture.OverrunsBriefly)), CancellationToken.None);

        Check.Equal(PreceptOutcome.Passed, result.Outcome, $"a test that overruns under a debugger still passes: {result.Failure}");
    }

    [Test("The run's limit cuts off a test that waits on the token")]
    public async Task RunLimitCutsOffACooperativeTest()
    {
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(50), debuggerAttached: false, CancellationToken.None);

        // A 9 s timeout of its own, so only the run's limit can end this attempt early.
        var result = await new PreceptTestExecutor(Services, deadline)
            .RunAsync(Case<TimeoutFixture>(nameof(TimeoutFixture.WaitsOnTheToken)), deadline.Token);

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "a test the run cut off did not pass");
        Check.True(result.Failure is TimeoutException, $"expected TimeoutException, got {result.Failure?.GetType().Name}");
        Check.Contains("RunTimeoutMinutes", result.Failure!.Message, "and the message names the setting to raise");
    }

    [Test("The run's limit abandons a test that has no timeout and ignores the token")]
    public async Task RunLimitAbandonsAnUnlimitedTest()
    {
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(50), debuggerAttached: false, CancellationToken.None);
        var started = DateTimeOffset.UtcNow;

        var result = await new PreceptTestExecutor(Services, deadline)
            .RunAsync(Case<TimeoutFixture>(nameof(TimeoutFixture.UnlimitedIgnoresTheToken)), deadline.Token);

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "the run's limit is enforced whether or not the body noticed");
        Check.True(result.Failure is TimeoutException, $"expected TimeoutException, got {result.Failure?.GetType().Name}");
        Check.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(3), "the verdict arrived at the limit, not when the body finished");
    }

    [Test("A test reached after the run's limit is reported as not run, and does not run")]
    public async Task TestAfterTheLimitDoesNotRun()
    {
        Journal.Clear();
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(1), debuggerAttached: false, CancellationToken.None);
        await Task.Delay(50);

        var result = await new PreceptTestExecutor(Services, deadline)
            .RunAsync(Case<TimeoutFixture>(nameof(TimeoutFixture.RecordsThatItRan)), deadline.Token);

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "a test the run never reached is a failure the report can see");
        Check.Contains("did not run", result.Failure!.Message, "and says it was not run");
        Check.False(Journal.Read().Contains("timeout-fixture-ran"), "the body was never started");
    }

    [Test("A debugger attached suspends the run's limit too")]
    public async Task DebuggerSuspendsTheRunLimit()
    {
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(1), debuggerAttached: true, CancellationToken.None);
        await Task.Delay(50);

        var result = await new PreceptTestExecutor(Services, deadline, debuggerAttached: () => true)
            .RunAsync(Case<TimeoutFixture>(nameof(TimeoutFixture.RecordsThatItRan)), deadline.Token);

        Check.Equal(PreceptOutcome.Passed, result.Outcome, $"nothing is limited under a debugger: {result.Failure}");
    }

    [Test("A run the platform stopped is a cancellation, not an expired limit")]
    public async Task PlatformCancellationIsNotAnExpiredLimit()
    {
        using var platform = new CancellationTokenSource();
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMinutes(10), debuggerAttached: false, platform.Token);
        platform.CancelAfter(50);

        var result = await new PreceptTestExecutor(Services, deadline)
            .RunAsync(Case<TimeoutFixture>(nameof(TimeoutFixture.WaitsOnTheToken)), deadline.Token);

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "an interrupted test did not pass");
        Check.False(deadline.HasExpired, "the limit did not fire");
        Check.False(result.Failure is TimeoutException, $"and the failure is not a timeout: {result.Failure?.GetType().Name}");
    }

    [Test("An [AfterTest] that hangs is abandoned a moment after the run ends, and fails its test")]
    public async Task RunLimitAbandonsAHangingAfterHook()
    {
        // Found before the clock starts, which has to run out in the hook and not before the test.
        var test = Case<HangingTestTeardownFixture>(nameof(HangingTestTeardownFixture.Passes));
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(500), debuggerAttached: false, CancellationToken.None, TimeSpan.FromMilliseconds(50));
        var elapsed = Stopwatch.StartNew();

        var result = await new PreceptTestExecutor(Services, deadline)
            .RunAsync(test, deadline.Token);

        Check.True(elapsed.Elapsed < TimeSpan.FromSeconds(3), $"the hook was not waited for: {elapsed.Elapsed}");
        Check.Equal(PreceptOutcome.Failed, result.Outcome, "a test whose teardown never finished did not pass");
        Check.Contains("[AfterTest]", result.Failure!.Message, "the message says what was cut off");
        Check.Contains("RunTimeoutMinutes", result.Failure!.Message, "and names the setting");
    }

    [Test("An abandoned [AfterTest] fails a test that skipped itself or reached no verdict")]
    [TestCase(nameof(HangingTestTeardownFixture.Skips), "not on this environment")]
    [TestCase(nameof(HangingTestTeardownFixture.IsInconclusive), "no data to check")]
    public async Task AbandonedAfterHookFailsATestWithoutAVerdict(string method, string reason)
    {
        var test = Case<HangingTestTeardownFixture>(method);
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(500), debuggerAttached: false, CancellationToken.None, TimeSpan.FromMilliseconds(50));

        var result = await new PreceptTestExecutor(Services, deadline).RunAsync(test, deadline.Token);

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "a teardown that never finished is a failure");
        Check.Contains("[AfterTest]", result.Failure!.Message, "the failure is the teardown's");
        Check.True(result.SkipReason is null, "a failed test has no skip reason");
        Check.Contains(reason, string.Join('\n', result.Messages), "the log still says what the test reported");
    }

    [Test("An abandoned [AfterTest] leaves the test's own failure in place")]
    public async Task AbandonedAfterHookKeepsTheFirstFailure()
    {
        var test = Case<HangingTestTeardownFixture>(nameof(HangingTestTeardownFixture.Fails));
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(500), debuggerAttached: false, CancellationToken.None, TimeSpan.FromMilliseconds(50));

        var result = await new PreceptTestExecutor(Services, deadline).RunAsync(test, deadline.Token);

        Check.Equal("what actually went wrong", result.Failure!.Message, "the first failure is the one reported");
        Check.Contains("[AfterTest]", string.Join('\n', result.Messages), "and the teardown is in the log");
    }

    [Test("Everything after the body is abandoned a moment after the run ends, and fails its test")]
    [TestCase(nameof(HangingCleanupFixture.Verification), "verification")]
    [TestCase(nameof(HangingCleanupFixture.Resource), nameof(HangingCleanup))]
    [TestCase(nameof(HangingCleanupFixture.BlockingResource), nameof(BlockingCleanup))]
    [TestCase(nameof(HangingCleanupFixture.ScopedService), "scoped services")]
    public Task RunLimitAbandonsHangingCleanup(string method, string what) =>
        CheckTheCleanupIsAbandonedAsync(Case<HangingCleanupFixture>(method), what);

    [Test("A test class that hangs in its disposal is abandoned a moment after the run ends")]
    public Task RunLimitAbandonsAHangingInstance() =>
        CheckTheCleanupIsAbandonedAsync(Case<HangingInstanceFixture>(nameof(HangingInstanceFixture.Passes)), nameof(HangingInstanceFixture));

    private static async Task CheckTheCleanupIsAbandonedAsync(PreceptTestCase test, string what)
    {
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(500), debuggerAttached: false, CancellationToken.None, TimeSpan.FromMilliseconds(50));
        var elapsed = Stopwatch.StartNew();

        var result = await new PreceptTestExecutor(Services, deadline).RunAsync(test, deadline.Token);

        Check.True(elapsed.Elapsed < TimeSpan.FromSeconds(3), $"it was not waited for: {elapsed.Elapsed}");
        Check.Equal(PreceptOutcome.Failed, result.Outcome, "what the cleanup holds may be left behind");
        Check.Contains(what, result.Failure!.Message, "the message says what was cut off");
        Check.Contains("RunTimeoutMinutes", result.Failure!.Message, "and names the setting");
    }

    [Test("A resource that hangs does not keep the others from being disposed")]
    public async Task HangingResourceLeavesTheOthersTheirTurn()
    {
        Journal.Clear();
        var test = Case<HangingCleanupFixture>(nameof(HangingCleanupFixture.Resource));
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(500), debuggerAttached: false, CancellationToken.None, TimeSpan.FromMilliseconds(50));

        await new PreceptTestExecutor(Services, deadline).RunAsync(test, deadline.Token);

        for (var i = 0; i < 100 && Journal.Read().Count == 0; i++)
        {
            await Task.Delay(10);
        }

        Check.Contains("under-the-hanging-one", string.Join(',', Journal.Read()), "the resource below it was still disposed");
    }

    [Test("A rerun waits for the attempt its timeout abandoned")]
    public async Task RerunWaitsForTheAbandonedAttempt()
    {
        Journal.Clear();
        OverlappingAttemptsFixture.Reset(TimeSpan.FromMilliseconds(400));

        var result = await RunAsync(Case<OverlappingAttemptsFixture>(nameof(OverlappingAttemptsFixture.OutlivesItsTimeoutOnce)));

        Check.Equal("attempt-1-start,attempt-1-end,attempt-2-start,attempt-2-end", string.Join(',', Journal.Read()), "the attempts did not overlap");
        Check.Equal(PreceptOutcome.Passed, result.Outcome, $"and the rerun counts: {result.Failure}");
    }

    [Test("A test whose abandoned attempt goes on is not rerun beside it")]
    public async Task NoRerunBesideARunningAttempt()
    {
        Journal.Clear();
        OverlappingAttemptsFixture.Reset(TimeSpan.FromSeconds(2));

        var result = await new PreceptTestExecutor(Services, abandonedGrace: TimeSpan.FromMilliseconds(50))
            .RunAsync(Case<OverlappingAttemptsFixture>(nameof(OverlappingAttemptsFixture.OutlivesItsTimeoutOnce)), CancellationToken.None);

        Check.Equal("attempt-1-start", string.Join(',', Journal.Read()), "there was no second attempt");
        Check.True(result.Failure is TimeoutException, $"the test keeps its failure: {result.Failure}");
        Check.Contains("not rerun", string.Join('\n', result.Messages), "and its log says why it was not rerun");
    }

    [Test("A test or hook that returns null for its task fails")]
    public async Task NullTaskFails()
    {
        PreceptTestCase[] tests =
        [
            Case<NullTaskFixture>(nameof(NullTaskFixture.NullTask)),
            Case<NullTaskFixture>(nameof(NullTaskFixture.NullTaskOfValue)),
            Case<NullHookFixture>(nameof(NullHookFixture.Body)),
        ];

        foreach (var test in tests)
        {
            var result = await RunAsync(test);

            Check.Equal(PreceptOutcome.Failed, result.Outcome, $"nothing was awaited in {test.Uid}");
            Check.Contains("returned null", result.Failure!.Message, "and the failure says so");
        }
    }

    [Test("Tests a file system would confuse have directories of their own")]
    public void ConfusableTestsDoNotShareADirectory()
    {
        // Short, as a suite with a short namespace has them: a long id was always told apart.
        string[] ids = ["Acme.Row(\"a/b\")", "Acme.Row(\"a_b\")", "Acme.Row(\"case\")", "Acme.Row(\"CASE\")"];

        var names = ids
            .Select(id => new PreceptTestContext(id, "Row", "Acme", "Row", [], Services, CancellationToken.None).ArtifactDirectory)
            .Select(directory => Path.GetFileName(directory)!)
            .ToArray();

        // Ignoring case, as macOS and Windows do.
        Check.Equal(ids.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count(), string.Join(" | ", names));
        Check.True(names.All(name => name.Length <= 48), "and the names are still short");
        Check.True(names.All(name => name.StartsWith("Acme.Row(", StringComparison.Ordinal)), "and still say which test they belong to");
    }

    [Test("A setup hook the run ended before it could start never starts")]
    public async Task SetupDoesNotStartAfterTheRunEnded()
    {
        using var run = new CancellationTokenSource();
        await run.CancelAsync();
        var started = false;

        var outcome = await PreceptTestExecutor.RunSetupHookAsync(
            () =>
            {
                started = true;
                return Task.CompletedTask;
            },
            _ => { },
            run.Token);

        await Task.Delay(100);
        Check.Equal(PreceptHookOutcome.NotStarted, outcome, "the caller is told there is nothing to tear down");
        Check.False(started, "and the hook does not start later either");
    }

    [Test("The time for teardown is counted from the first end of the run")]
    public async Task TeardownGraceIsNotRestarted()
    {
        using var platform = new CancellationTokenSource();
        using var deadline = new PreceptRunDeadline(TimeSpan.FromMilliseconds(50), debuggerAttached: false, platform.Token, TimeSpan.FromSeconds(2));
        var elapsed = Stopwatch.StartNew();

        await Task.Delay(1500);
        await platform.CancelAsync();
        await Task.Delay(TimeSpan.FromSeconds(5), deadline.TeardownToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        Check.True(elapsed.Elapsed < TimeSpan.FromSeconds(3), $"Ctrl+C during teardown did not extend it: {elapsed.Elapsed}");
    }

    [Test("An [AfterTest] still running when the run ends is given time to finish")]
    public async Task RunEndLetsAnAfterHookFinish()
    {
        Journal.Clear();
        using var run = new CancellationTokenSource();
        using var deadline = new PreceptRunDeadline(TimeSpan.Zero, debuggerAttached: false, run.Token);
        SlowTestTeardownFixture.OnTeardown = run.Cancel;

        var result = await new PreceptTestExecutor(Services, deadline)
            .RunAsync(Case<SlowTestTeardownFixture>(nameof(SlowTestTeardownFixture.Passes)), deadline.Token);

        Check.True(run.IsCancellationRequested, "the run ended while the hook was running");
        Check.True(Journal.Read().Contains("slow-teardown-finished"), "the cleanup was not cut short");
        Check.Equal(PreceptOutcome.Passed, result.Outcome, $"and the test keeps its verdict: {result.Failure}");
    }

    [Test("The run's before hook runs once however many times it is asked for")]
    public async Task RunHooksStartOnce()
    {
        Journal.Clear();
        var hooks = new PreceptRunHooks(new RecordingStartup(), Services);

        await hooks.StartAsync();
        await hooks.StartAsync();

        Check.Equal(1, Journal.Read().Count(e => e == "before-run"), "BeforeRunAsync ran exactly once");
        Check.True(hooks.HasStarted, "and the hooks know it");
    }

    [Test("The run's after hook does not run when the before hook never did")]
    public async Task RunHooksFinishOnlyIfStarted()
    {
        // A session that only discovered tests — a --list-tests, a test explorer refresh — ends
        // without ever having asked for the before hook, and owes no teardown.
        Journal.Clear();
        var hooks = new PreceptRunHooks(new RecordingStartup(), Services);

        await hooks.FinishAsync();

        Check.Equal(0, Journal.Read().Count, "neither hook ran");
    }

    [Test("The run's hooks run as a pair")]
    public async Task RunHooksPair()
    {
        Journal.Clear();
        var hooks = new PreceptRunHooks(new RecordingStartup(), Services);

        await hooks.StartAsync();
        await hooks.FinishAsync();

        Check.Equal("before-run", Journal.Read()[0], "setup first");
        Check.Equal("after-run", Journal.Read()[1], "teardown after");
    }

    [Test("A before hook that fails is reported as such, and still gets its teardown")]
    public async Task RunHooksFailureStillFinishes()
    {
        Journal.Clear();
        var hooks = new PreceptRunHooks(new RecordingStartup { FailBeforeRun = true }, Services);

        var failure = await Check.ThrowsAsync<InvalidOperationException>(() => hooks.StartAsync(), "the hook's failure is the caller's to report");
        await hooks.FinishAsync();

        Check.Contains("BeforeRunAsync", failure.Message, "the message names the hook");
        Check.Contains("seeding failed", failure.Message, "and carries what it said");
        Check.True(Journal.Read().Contains("after-run"), "a setup that failed halfway is the one most in need of its teardown");
    }

    [Test("A before hook that failed fails every later request too, without running again")]
    public async Task RunHooksFailureIsRemembered()
    {
        Journal.Clear();
        var hooks = new PreceptRunHooks(new RecordingStartup { FailBeforeRun = true }, Services);

        var first = await Check.ThrowsAsync<InvalidOperationException>(() => hooks.StartAsync(), "the first request sees the failure");
        var second = await Check.ThrowsAsync<InvalidOperationException>(() => hooks.StartAsync(), "and so does the next one");
        await hooks.FinishAsync();

        Check.Equal(first.Message, second.Message, "with the same cause");
        Check.Equal(1, Journal.Read().Count(e => e == "before-run"), "the hook itself ran once");
        Check.Equal(1, Journal.Read().Count(e => e == "after-run"), "and its teardown is still owed");
    }

    [Test("A project without a startup has no hooks to run")]
    public async Task RunHooksWithoutStartup()
    {
        var hooks = new PreceptRunHooks(startup: null, Services);

        await hooks.StartAsync();
        await hooks.FinishAsync();

        Check.False(hooks.HasStarted, "nothing started because there was nothing to start");
    }

    [Test("A private hook in a base class runs")]
    public async Task PrivateBaseHookRuns()
    {
        Journal.Clear();
        await RunAsync(Case<PrivateBaseMembersFixture>(nameof(PrivateBaseMembersFixture.Body)));

        Check.Equal("private-before-test,body", string.Join(',', Journal.Read()), "before the body, like any other");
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

    [Test("A failing after hook is the outcome the resources see")]
    public async Task AfterHookFailureReachesDisposal()
    {
        // The Web module decides from the context, at disposal, whether to keep the screenshot and trace.
        Journal.Clear();
        var result = await RunAsync(Case<AfterScenarioFailsFixture>(nameof(AfterScenarioFailsFixture.Passes)));

        Check.Equal(PreceptOutcome.Failed, result.Outcome, "a broken after hook fails a passing test");
        Check.Equal("disposal saw Failed: cleanup broke", Journal.Read().Single(), "disposal saw the hook's failure");
    }

    [Test("A failing after hook is reported as what it threw, not as reflection's wrapper")]
    public async Task AfterHookFailureIsUnwrapped()
    {
        var result = await RunAsync(Case<AfterScenarioFailsFixture>(nameof(AfterScenarioFailsFixture.Passes)));

        Check.Equal(typeof(InvalidOperationException), result.Failure?.GetType(), "the hook's own exception");
        Check.Equal("cleanup broke", result.Failure?.Message, "with its own message");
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
