namespace Precept.Assertions;

/// <summary>
/// The engine: evaluates an expectation against a subject, retries while the subject polls, turns a
/// failure into a message, and reports it — by throwing, or into the surrounding
/// <see cref="AssertionScope"/> when one is collecting.
/// </summary>
internal static class AssertionRunner
{
    private static readonly PreceptAssertionSettings Fallback = new();

    internal static async Task RunAsync<T>(Subject<T> subject, Expectation<T> expectation)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(expectation);

        var settings = Settings;
        var cancellationToken = PreceptTestContext.Current?.CancellationToken ?? CancellationToken.None;
        var context = new AssertionContext(subject.Description, subject.IsNegated, subject.Timeout, cancellationToken);

        // A fixed value cannot become something else by being looked at again, so only a polling
        // subject gets a deadline. An expectation that waits on its own reads context.Timeout and
        // does its own waiting; the loop below then runs exactly once, which is what keeps a
        // Playwright web-first assertion from being retried on top of its own retries.
        var timeout = subject.Polls
            ? subject.Timeout ?? TimeSpan.FromMilliseconds(settings.TimeoutMilliseconds)
            : TimeSpan.Zero;
        var interval = TimeSpan.FromMilliseconds(Math.Max(1, settings.PollIntervalMilliseconds));

        var elapsed = Stopwatch.StartNew();
        AssertionOutcome outcome;
        Exception? cause;

        while (true)
        {
            cause = null;

            try
            {
                var value = await subject.GetValueAsync(cancellationToken).ConfigureAwait(false);
                outcome = await expectation.EvaluateAsync(value, context).ConfigureAwait(false);
            }
            // A cancellation that is not the test's own is retried: HttpClient reports a timeout as one.
            catch (Exception ex) when (subject.Polls &&
                (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
            {
                // While waiting for a state, a provider that throws is a state the system has not
                // reached yet — a service still starting, a row not written. It only becomes the
                // failure if the deadline passes with it still throwing.
                cause = ex;
                outcome = AssertionOutcome.Failed($"reading it threw {ex.GetType().Name}: {ex.Message}");
            }

            if (outcome.IsSatisfied)
            {
                return;
            }

            if (elapsed.Elapsed + interval >= timeout)
            {
                break;
            }

            await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
        }

        var message = BuildMessage(subject, expectation, outcome, subject.Polls ? elapsed.Elapsed : null);
        Report(cause is null ? new PreceptAssertionException(message) : new PreceptAssertionException(message, cause));
    }

    /// <summary>
    /// Settings for the running test, or built-in defaults outside a test — an assertion in an
    /// assembly-level hook, or in a unit test over an assertion of your own.
    /// </summary>
    internal static PreceptAssertionSettings Settings =>
        (PreceptTestContext.Current?.Services.GetService(typeof(PreceptSettings)) as PreceptSettings)?.Assertions
            ?? Fallback;

    private static void Report(PreceptAssertionException failure)
    {
        if (AssertionScope.Current is { } scope)
        {
            scope.Record(failure);
            return;
        }

        throw failure;
    }

    private static string BuildMessage<T>(
        Subject<T> subject,
        Expectation<T> expectation,
        AssertionOutcome outcome,
        TimeSpan? waited)
    {
        var message = new StringBuilder("Expected ")
            .Append(subject.Description)
            .Append(subject.IsNegated ? " not to " : " to ")
            .Append(expectation.Description);

        if (!string.IsNullOrWhiteSpace(outcome.Actual))
        {
            message.Append(", but found ").Append(outcome.Actual);
        }

        if (waited is { } duration)
        {
            message.Append(CultureInfo.InvariantCulture, $" after waiting {duration.TotalSeconds:0.#} s");
        }

        message.Append('.');

        if (!string.IsNullOrWhiteSpace(subject.Reason))
        {
            message.Append(Environment.NewLine).Append("Because ").Append(subject.Reason.Trim().TrimEnd('.')).Append('.');
        }

        if (!string.IsNullOrWhiteSpace(outcome.Detail))
        {
            message.Append(Environment.NewLine).Append(outcome.Detail.TrimEnd());
        }

        return message.ToString();
    }
}
