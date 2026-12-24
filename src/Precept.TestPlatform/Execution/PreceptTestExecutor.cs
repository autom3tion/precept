namespace Precept.TestPlatform.Execution;

/// <summary>The observable result of running one test case.</summary>
internal sealed record PreceptTestResult
{
    public required PreceptOutcome Outcome { get; init; }

    public Exception? Failure { get; init; }

    public string? SkipReason { get; init; }

    public required DateTimeOffset StartTime { get; init; }

    public required DateTimeOffset EndTime { get; init; }

    public required TimeSpan Duration { get; init; }

    public int Attempts { get; init; } = 1;

    public IReadOnlyCollection<string> Messages { get; init; } = [];

    public IReadOnlyCollection<PreceptArtifact> Artifacts { get; init; } = [];

    /// <summary>The attempt's body, when a limit abandoned it. It may still be running.</summary>
    public Task? AbandonedBody { get; init; }
}

/// <summary>How a setup hook ended, for a caller that has to know whether there is something to tear down.</summary>
internal enum PreceptHookOutcome
{
    /// <summary>The run ended first, and the hook will not start.</summary>
    NotStarted,

    /// <summary>The hook ran to its end.</summary>
    Finished,

    /// <summary>The hook was still running when the run ended, and goes on in the background.</summary>
    Abandoned,
}

/// <summary>
/// Runs test cases: creates the instance, drives the scenario hooks, applies timeout and retry
/// policy, and turns whatever the test threw into a <see cref="PreceptOutcome"/>.
/// </summary>
/// <param name="services">The run's root container; every attempt gets a scope of it.</param>
/// <param name="deadline">
/// The run's clock, when the caller has one, so a test the run cut off can say so rather than
/// report a bare cancellation, and an <c>[AfterTest]</c> hook has a limit once the run has ended.
/// </param>
/// <param name="debuggerAttached">
/// Whether a debugger is attached, asked once per attempt. A parameter rather than a read of
/// <see cref="Debugger.IsAttached"/> so the rule can be tested from a process that has none.
/// </param>
/// <param name="observer">Told about each attempt as it starts and ends — the dashboard feed, when there is one.</param>
/// <param name="abandonedGrace">How long to wait for an abandoned body before a rerun or an exclusive test; 5 seconds when not given.</param>
internal sealed class PreceptTestExecutor(
    IServiceProvider services,
    PreceptRunDeadline? deadline = null,
    Func<bool>? debuggerAttached = null,
    ITestAttemptObserver? observer = null,
    TimeSpan? abandonedGrace = null)
{
    private readonly AbandonedBodies _abandoned = new(abandonedGrace ?? TimeSpan.FromSeconds(5));

    private readonly Func<bool> _debuggerAttached = debuggerAttached ?? (static () => Debugger.IsAttached);

    /// <summary>Runs the class-level <c>[BeforeSuite]</c> hook, if present.</summary>
    public static Task RunBeforeFeatureAsync(PreceptTestClass testClass) =>
        testClass.BeforeFeature is null ? Task.CompletedTask : InvokeAsync(testClass.BeforeFeature, instance: null, arguments: null);

    /// <summary>Runs the class-level <c>[AfterSuite]</c> hook, if present.</summary>
    public static Task RunAfterFeatureAsync(PreceptTestClass testClass) =>
        testClass.AfterFeature is null ? Task.CompletedTask : InvokeAsync(testClass.AfterFeature, instance: null, arguments: null);

    /// <summary>
    /// Runs a setup hook until the run ends, and never starts one after that. What the hook throws is
    /// thrown here.
    /// </summary>
    /// <remarks>
    /// The hook waits for a thread, and the run can end during that wait. A setup that started then
    /// could run after its own teardown, and leave behind what it created.
    /// </remarks>
    /// <param name="hook">The hook.</param>
    /// <param name="abandonedFailure">Told what an abandoned hook threw later, if it did.</param>
    /// <param name="runToken">The run's token.</param>
    internal static async Task<PreceptHookOutcome> RunSetupHookAsync(
        Func<Task> hook,
        Action<Exception> abandonedFailure,
        CancellationToken runToken)
    {
        // Claimed once, by the hook as it starts or by this method as it gives up. The token alone
        // would leave a gap between the hook's look at it and its first line.
        var claimed = 0;

        var work = Task.Run(
            () => runToken.IsCancellationRequested || Interlocked.CompareExchange(ref claimed, 1, 0) != 0
                ? Task.CompletedTask
                : hook(),
            CancellationToken.None);

        var finished = await FinishedAsync(work, abandonedFailure, runToken).ConfigureAwait(false);

        if (Interlocked.CompareExchange(ref claimed, 1, 0) == 0)
        {
            return PreceptHookOutcome.NotStarted;
        }

        return finished ? PreceptHookOutcome.Finished : PreceptHookOutcome.Abandoned;
    }

    /// <summary>
    /// Runs a teardown hook until <paramref name="teardownToken"/> is cancelled. Returns false when the
    /// hook was still going then and was abandoned; what the hook throws is thrown here.
    /// </summary>
    /// <remarks>
    /// A hook reached after the time is up is started all the same and not waited for: some of the
    /// cleanup is better than none, and the run is no longer held open for it.
    /// </remarks>
    /// <param name="hook">The hook.</param>
    /// <param name="abandonedFailure">Told what an abandoned hook threw later, if it did.</param>
    /// <param name="teardownToken">See <see cref="PreceptRunDeadline.TeardownToken"/>.</param>
    internal static Task<bool> RunTeardownHookAsync(
        Func<Task> hook,
        Action<Exception> abandonedFailure,
        CancellationToken teardownToken) =>
        FinishedAsync(Task.Run(hook, CancellationToken.None), abandonedFailure, teardownToken);

    /// <summary>
    /// Waits for a hook until the token is cancelled, and says whether it finished. The hook is on the
    /// thread pool, so that one that blocks its thread can be abandoned too.
    /// </summary>
    /// <remarks>
    /// Raced for the reason a test body is, see <see cref="WithinTimeoutAsync"/>: no hook is handed the
    /// token, so a limit that only cancelled it would leave one that never returns holding the run open.
    /// </remarks>
    private static async Task<bool> FinishedAsync(Task work, Action<Exception> abandonedFailure, CancellationToken token)
    {
        await work.WaitAsync(token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        if (work.IsCompleted)
        {
            await work.ConfigureAwait(false);
            return true;
        }

        _ = work.ContinueWith(
            abandoned => abandonedFailure(Unwrap(abandoned.Exception!.GetBaseException())),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return false;
    }

    /// <summary>Waits, for a moment, until no body that a limit abandoned still runs. For what has to run alone.</summary>
    public Task WaitForAbandonedBodiesAsync(CancellationToken runToken) => _abandoned.WaitForAllAsync(runToken);

    public async Task<PreceptTestResult> RunAsync(PreceptTestCase test, CancellationToken cancellationToken)
    {
        var start = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();

        if (test.SkipReason is not null)
        {
            stopwatch.Stop();
            return new PreceptTestResult
            {
                Outcome = PreceptOutcome.Skipped,
                SkipReason = test.SkipReason,
                StartTime = start,
                EndTime = DateTimeOffset.UtcNow,
                Duration = stopwatch.Elapsed,
            };
        }

        // A run that is already over — out of time, or stopped from the console — starts no more
        // tests. Reporting the test as not run, with the reason, is what leaves the TRX and the
        // reporters with a complete picture rather than a run that trails off.
        if (cancellationToken.IsCancellationRequested)
        {
            return NotRun(start, stopwatch);
        }

        var attempts = new List<PreceptTestResult>();

        for (var attempt = 1; attempt <= Math.Max(1, test.MaxAttempts); attempt++)
        {
            if (attempt > 1 && test.RetryDelayMilliseconds > 0)
            {
                try
                {
                    await Task.Delay(test.RetryDelayMilliseconds, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The run ended while this test waited for its rerun. It already has a verdict, the
                    // attempt that failed, and letting this out would take the whole run request down.
                    break;
                }
            }

            attempts.Add(await RunAttemptAsync(test, attempt, start, stopwatch, cancellationToken).ConfigureAwait(false));

            // Only a hard failure is worth retrying; a skip or an inconclusive verdict will not
            // change by running the same code again.
            if (attempts[^1].Outcome != PreceptOutcome.Failed || cancellationToken.IsCancellationRequested)
            {
                break;
            }

            // Two attempts at once would create the same order twice, or have one delete the other's data.
            // Asked after the cleanup, which is what ends most abandoned bodies.
            if (attempt < test.MaxAttempts &&
                attempts[^1].AbandonedBody is { } body &&
                !await _abandoned.EndedAsync(body, cancellationToken).ConfigureAwait(false))
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    attempts[^1] = attempts[^1] with
                    {
                        Messages =
                        [
                            .. attempts[^1].Messages,
                            $"[Precept] The test was not rerun: its body still ran {_abandoned.Grace} after it was abandoned, and a rerun would have run beside it.",
                        ],
                    };
                }

                break;
            }
        }

        var last = attempts[^1];

        // Each attempt has its own context, so without this the earlier ones vanish: a scenario that
        // failed twice and passed on the third reported one clean green run, and a scenario that
        // failed throughout reported only the last failure's log. The banner is added only when a
        // retry actually happened, so a test that passes first time reads exactly as it always did.
        return attempts.Count == 1
            ? last
            : last with
            {
                Messages = MergeAttemptLogs(test, attempts),
                Artifacts = MergeAttemptArtifacts(test, attempts),
            };
    }

    /// <summary>
    /// Every attempt's files, each labelled with the attempt it came from. The earlier ones are the
    /// failures the rerun was for: a result that carried only the last attempt's showed a passing
    /// test with nothing attached, and the screenshot of what it retried past was on disk with no
    /// report pointing at it.
    /// </summary>
    private static List<PreceptArtifact> MergeAttemptArtifacts(PreceptTestCase test, List<PreceptTestResult> attempts)
    {
        var max = Math.Max(1, test.MaxAttempts);

        return
        [
            .. attempts.SelectMany((result, i) =>
                result.Artifacts.Select(artifact => artifact with
                {
                    Description = $"[Attempt {i + 1} of {max}] {artifact.Description}",
                })),
        ];
    }

    /// <summary>
    /// Flattens the attempts into one log, each block opened by which attempt it was and closed by
    /// how that attempt ended. The label counts against <see cref="PreceptTestCase.MaxAttempts"/>
    /// rather than the attempts actually made, because "attempt 2 of 5" says a retry budget was left
    /// and "attempt 2 of 2" says it was not.
    /// </summary>
    /// <remarks>
    /// The verdict closes the block rather than heading it. Read top to bottom, a verdict at the top
    /// put an attempt's failure before the steps that caused it — and straight after the previous
    /// attempt's last step, where it read as a second error of that attempt.
    /// </remarks>
    private static List<string> MergeAttemptLogs(PreceptTestCase test, List<PreceptTestResult> attempts)
    {
        var merged = new List<string>();

        for (var i = 0; i < attempts.Count; i++)
        {
            var result = attempts[i];
            var label = $"[Attempt {i + 1} of {Math.Max(1, test.MaxAttempts)}]";
            var verdict = result.Outcome is PreceptOutcome.Failed
                ? $"Failed: {result.Failure?.Message ?? "the test failed without an exception"}"
                : result.Outcome.ToString();

            merged.Add(label);
            merged.AddRange(result.Messages);
            merged.Add($"{label} {verdict}");
        }

        return merged;
    }

    private async Task<PreceptTestResult> RunAttemptAsync(
        PreceptTestCase test,
        int attempt,
        DateTimeOffset start,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        // Under a debugger no per-test limit applies: the clock keeps running at a breakpoint, and
        // a limit that fires there fails the test being looked at and disposes its browser under
        // the person looking. The run's own limit is suspended for the same reason, by the deadline.
        var timeoutMilliseconds = _debuggerAttached() ? 0 : test.TimeoutMilliseconds;

        using var timeoutSource = timeoutMilliseconds > 0
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : null;

        timeoutSource?.CancelAfter(timeoutMilliseconds);
        var token = timeoutSource?.Token ?? cancellationToken;

        // Every attempt gets its own DI scope, so an AddScoped registration means "one per
        // scenario" — the lifetime a page object or a session-bound client actually wants. The
        // scope outlives the body, the after-scenario hook and resource disposal, because all of
        // them may still resolve services. It is disposed by hand rather than by `await using`,
        // whose disposal runs past every handler here: a service that threw from it left the run
        // request and took the process down.
        var serviceScope = services.CreateAsyncScope();

        var context = new PreceptTestContext(
            test.Uid,
            test.DisplayName,
            test.DeclaringClass.Type.FullName ?? test.DeclaringClass.Type.Name,
            test.Method.Name,
            test.Categories,
            serviceScope.ServiceProvider,
            token)
        {
            Attempt = attempt,
        };

        using var scope = PreceptTestContext.Enter(context);

        observer?.AttemptStarted(context);

        object? instance = null;
        string? skipReason = null;
        Task? abandonedBody = null;

        // The context holds the verdict and there is no local copy of it: whatever runs after the body
        // reads it there, down to a browser deciding at disposal whether to keep its screenshot.
        try
        {
            var target = instance = CreateInstance(test.DeclaringClass.Type);

            await WithinTimeoutAsync(
                async () =>
                {
                    if (test.DeclaringClass.BeforeScenario is not null)
                    {
                        await InvokeAsync(test.DeclaringClass.BeforeScenario, target, arguments: null).ConfigureAwait(false);
                    }

                    // A hook that ignored the token was abandoned, and can finish long after the verdict
                    // and the cleanup. The body must not follow it into a system nobody watches any more.
                    token.ThrowIfCancellationRequested();

                    await InvokeAsync(test.Method, test.Method.IsStatic ? null : target, test.Arguments).ConfigureAwait(false);
                },
                timeoutMilliseconds,
                context,
                body => abandonedBody = body,
                token,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The linked source is cancelled by either parent, so the run's own token is checked
            // first: a test interrupted by Ctrl+C did not time out, whatever its timeout was.
            var timedOut = timeoutSource is { IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested;
            (context.Outcome, context.Failure, skipReason) = Classify(ex, timeoutMilliseconds, timedOut, cancellationToken);
        }

        // The after-scenario hook runs whatever happened above, because that is where modules
        // capture their failure diagnostics. Its own failure is only allowed to worsen the verdict.
        if (test.DeclaringClass.AfterScenario is not null && instance is not null)
        {
            try
            {
                await WithinTeardownAsync(
                    "[AfterTest] hook",
                    () => InvokeAsync(test.DeclaringClass.AfterScenario, instance, arguments: null)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (context.Outcome is PreceptOutcome.Passed)
                {
                    context.Outcome = PreceptOutcome.Failed;
                    context.Failure = Unwrap(ex);
                }
                else
                {
                    context.Log($"[AfterTest] hook also failed: {Unwrap(ex)}");
                }
            }
        }

        // Verdicts a module reaches on the test's behalf — a console error the page logged, a
        // request that failed after the last assertion — settle here, after the hook and before
        // anything is disposed: the check still has the resource it is checking, and the outcome is
        // in place before disposal, so a failure decided here still gets the module's failure
        // diagnostics captured on the way out.
        if (await context.VerifyAsync(check => WithinTeardownAsync("verification", check)).ConfigureAwait(false) is { } verification)
        {
            if (context.Outcome is PreceptOutcome.Passed)
            {
                context.Outcome = PreceptOutcome.Failed;
                context.Failure = verification;
            }
            else
            {
                context.Log($"A verification also failed: {verification.Message}");
            }
        }

        // Module resources (browser pages, connections, clients) go after the hook, so the hook can
        // still use them to capture failure diagnostics.
        await context.DisposeResourcesAsync(
            (resource, dispose) => WithinTeardownAsync($"disposal of '{resource.GetType().Name}'", dispose)).ConfigureAwait(false);

        if (instance is IAsyncDisposable or IDisposable)
        {
            await CleanUpAsync($"disposal of the test class '{instance.GetType().Name}'", () => DisposeInstanceAsync(instance)).ConfigureAwait(false);
        }

        // Once every module has written what it is going to write: a directory that was asked for
        // and never used is removed, so a passing test leaves no empty folder behind.
        context.DiscardEmptyArtifactDirectory();

        // After the directory, whose path is resolved from this scope, and before the result is
        // built, so what a service threw is in the log the result carries.
        await CleanUpAsync("disposal of the scoped services", () => serviceScope.DisposeAsync().AsTask()).ConfigureAwait(false);

        observer?.AttemptEnded(context);

        return new PreceptTestResult
        {
            Outcome = context.Outcome,
            Failure = context.Failure,
            SkipReason = skipReason,
            StartTime = start,
            EndTime = DateTimeOffset.UtcNow,
            Duration = stopwatch.Elapsed,
            Attempts = attempt,
            Messages = context.Messages,
            Artifacts = context.Artifacts,
            AbandonedBody = abandonedBody,
        };

        // Runs one piece of what follows the body, for as long as teardown may go on once the run has
        // ended. Each piece on its own, so that one that hangs does not cost the others their turn.
        async Task WithinTeardownAsync(string what, Func<Task> work)
        {
            var finished = await RunTeardownHookAsync(
                work,
                late => context.Log($"The abandoned {what} later failed: {late.Message}"),
                deadline?.TeardownToken ?? CancellationToken.None).ConfigureAwait(false);

            if (finished)
            {
                return;
            }

            var cutOff = RunEnded($"The {what} was cut off");

            if (context.Outcome is PreceptOutcome.Failed)
            {
                context.Log(cutOff.Message);
                return;
            }

            // Unlike cleanup that throws, this fails a skipped or inconclusive test too: the cleanup
            // is still going, and what it holds may be left behind.
            if (context.Outcome is not PreceptOutcome.Passed)
            {
                context.Log($"The test was {context.Outcome} before its {what} was cut off: {skipReason ?? context.Failure?.Message}");
            }

            (context.Outcome, context.Failure, skipReason) = (PreceptOutcome.Failed, cutOff, null);
        }

        // Cleanup that throws is logged and leaves the test's verdict alone.
        async Task CleanUpAsync(string what, Func<Task> work)
        {
            try
            {
                await WithinTeardownAsync(what, work).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                context.Log($"The {what} failed: {ex}");
            }
        }
    }

    /// <summary>
    /// Runs the test body under its token — the test's own timeout, when it has one, and the run's
    /// deadline and cancellation always. A body that stops on the token fails as it always did; a
    /// body that ignores it is abandoned instead, so the verdict arrives when the time is up
    /// whatever the test is doing.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Cancelling the token was the whole enforcement once, and a limit was then only as good as
    /// the test's co-operation: a Reqnroll step never sees the token, and a step waiting on a
    /// socket that will not answer held the run open until the build agent killed it. Racing the
    /// body against the token is what makes a limit mean what the documentation says — and it is
    /// done for the run's token as much as for a <c>[Timeout]</c>, because the run's limit is the
    /// one every suite has.
    /// </para>
    /// <para>
    /// The abandoned body goes on running in the background — there is no stopping a thread in .NET
    /// — until what it holds is disposed under it, which the caller does next; whatever it throws
    /// then is observed and logged rather than left to the finalizer as an unobserved exception. It
    /// runs on the thread pool for the same reason: a synchronous body that blocks has no task to
    /// race until it is put on a thread of its own.
    /// </para>
    /// </remarks>
    private async Task WithinTimeoutAsync(
        Func<Task> body,
        int timeoutMilliseconds,
        PreceptTestContext context,
        Action<Task> abandoning,
        CancellationToken token,
        CancellationToken runToken)
    {
        if (!token.CanBeCanceled)
        {
            await body().ConfigureAwait(false);
            return;
        }

        var work = Task.Run(body, CancellationToken.None);

        try
        {
            await work.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!work.IsCompleted)
        {
            abandoning(work);
            _abandoned.Add(work, context.TestId);

            var why = timeoutMilliseconds > 0 && !runToken.IsCancellationRequested
                ? $"its {timeoutMilliseconds} ms timeout"
                : "the run ended";

            _ = work.ContinueWith(
                abandoned => context.Log(
                    $"The test body was abandoned after {why} and later failed: " +
                    $"{abandoned.Exception!.GetBaseException().Message}"),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

            throw;
        }
    }

    /// <summary>
    /// Maps an exception onto a verdict. Reflection wraps whatever the test threw in a
    /// <see cref="TargetInvocationException"/>, so unwrap before deciding.
    /// </summary>
    private (PreceptOutcome Outcome, Exception? Failure, string? SkipReason) Classify(
        Exception exception,
        int timeoutMilliseconds,
        bool timedOut,
        CancellationToken runToken)
    {
        var actual = Unwrap(exception);

        return actual switch
        {
            PreceptIgnoreException ignore => (PreceptOutcome.Skipped, null, ignore.Message),
            PreceptPendingException pending => (PreceptOutcome.Inconclusive, pending, null),
            PreceptInconclusiveException inconclusive => (PreceptOutcome.Inconclusive, inconclusive, null),
            OperationCanceledException when timedOut =>
                (PreceptOutcome.Failed, new TimeoutException($"Test exceeded its {timeoutMilliseconds} ms timeout."), null),
            OperationCanceledException when runToken.IsCancellationRequested => (PreceptOutcome.Failed, RunEnded("Test was cut off"), null),
            _ => (PreceptOutcome.Failed, actual, null),
        };
    }

    /// <summary>
    /// Why a test the run ended did not finish: the run's limit when it fired, otherwise the run
    /// was stopped — Ctrl+C, the IDE's stop button — which is a cancellation and not a timeout.
    /// </summary>
    private Exception RunEnded(string what) =>
        deadline is { HasExpired: true }
            ? deadline.Failure(what)
            : new OperationCanceledException($"{what}: the run was cancelled.");

    private PreceptTestResult NotRun(DateTimeOffset start, Stopwatch stopwatch) =>
        new()
        {
            Outcome = PreceptOutcome.Failed,
            Failure = RunEnded("Test did not run"),
            StartTime = start,
            EndTime = DateTimeOffset.UtcNow,
            Duration = stopwatch.Elapsed,
        };

    private static Exception Unwrap(Exception exception) =>
        exception is TargetInvocationException { InnerException: { } inner } ? Unwrap(inner) : exception;

    private static object? CreateInstance(Type type)
    {
        if (type.GetConstructor(Type.EmptyTypes) is null)
        {
            throw new InvalidOperationException(
                $"Test class '{type.FullName}' must have a public parameterless constructor.");
        }

        return Activator.CreateInstance(type);
    }

    private static async Task DisposeInstanceAsync(object instance)
    {
        switch (instance)
        {
            case IAsyncDisposable asyncDisposable:
                await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                break;
            case IDisposable disposable:
                disposable.Dispose();
                break;
        }
    }

    /// <summary>Invokes a method and awaits it if it returned an awaitable.</summary>
    private static async Task InvokeAsync(MethodInfo method, object? instance, object?[]? arguments)
    {
        var returned = method.Invoke(instance, arguments);

        switch (returned)
        {
            // Task<T> is a Task, so this arm covers it too.
            case Task task:
                await task.ConfigureAwait(false);
                break;
            case ValueTask valueTask:
                await valueTask.ConfigureAwait(false);
                break;
            // Taken for a finished one, a missing task passed a test that awaited nothing.
            case null when method.ReturnType != typeof(void):
                throw new InvalidOperationException(
                    $"'{method.DeclaringType?.FullName}.{method.Name}' returned null instead of a task, so there was nothing to await.");
            case null:
                break;
            default:
                // ValueTask<T> is a distinct struct type per T; convert it through AsTask().
                var returnedType = returned.GetType();
                if (returnedType.IsGenericType && returnedType.GetGenericTypeDefinition() == typeof(ValueTask<>))
                {
                    var asTask = (Task)returnedType.GetMethod(nameof(ValueTask<int>.AsTask))!.Invoke(returned, null)!;
                    await asTask.ConfigureAwait(false);
                }

                break;
        }
    }
}
