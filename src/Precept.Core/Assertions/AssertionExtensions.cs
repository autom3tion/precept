namespace Precept;

/// <summary>
/// The assertions every test project gets: equality, comparison, strings, collections and
/// exceptions. Modules add theirs the same way — extension methods on <see cref="Subject{T}"/>
/// calling <see cref="Subject{T}.ExpectAsync"/>.
/// </summary>
public static class AssertionExtensions
{
    /// <summary>Expects the value to equal <paramref name="expected"/>.</summary>
    /// <param name="subject">The value under assertion.</param>
    /// <param name="expected">The value it should equal.</param>
    /// <param name="comparer">
    /// How to compare. Defaults to <see cref="EqualityComparer{T}.Default"/>; pass
    /// <see cref="StringComparer.OrdinalIgnoreCase"/> to ignore case.
    /// </param>
    public static Task ToBeEqualAsync<T>(this Subject<T> subject, T expected, IEqualityComparer<T>? comparer = null)
    {
        ArgumentNullException.ThrowIfNull(subject);

        var equality = comparer ?? EqualityComparer<T>.Default;
        return subject.ExpectAsync(Expectation.For<T>(
            $"be equal to {AssertionValue.Describe(expected)}",
            value => equality.Equals(value, expected)));
    }

    /// <summary>Expects the value to be the very same instance as <paramref name="expected"/>.</summary>
    public static Task ToBeSameAsAsync<T>(this Subject<T> subject, T expected)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<T>(
            $"be the same instance as {AssertionValue.Describe(expected)}",
            value => ReferenceEquals(value, expected)));
    }

    /// <summary>Expects the value to be <see langword="null"/>.</summary>
    public static Task ToBeNullAsync<T>(this Subject<T> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<T>("be null", value => value is null));
    }

    /// <summary>Expects the value to be one of <paramref name="expected"/>.</summary>
    public static Task ToBeOneOfAsync<T>(this Subject<T> subject, params T[] expected)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(expected);

        return subject.ExpectAsync(Expectation.For<T>(
            $"be one of {AssertionValue.Describe(expected)}",
            value => Array.Exists(expected, candidate => EqualityComparer<T>.Default.Equals(value, candidate))));
    }

    /// <summary>
    /// Expects the value to satisfy <paramref name="predicate"/> — the way to assert something
    /// one-off without writing an assertion for it.
    /// </summary>
    /// <param name="subject">The value under assertion.</param>
    /// <param name="predicate">The condition.</param>
    /// <param name="description">
    /// Completes "Expected {subject} to …" in the failure message: <c>"be a weekday"</c>.
    /// </param>
    public static Task ToSatisfyAsync<T>(
        this Subject<T> subject,
        Func<T, bool> predicate,
        string description = "satisfy the condition")
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For(description, predicate));
    }

    /// <summary>Expects <see langword="true"/>.</summary>
    public static Task ToBeTrueAsync(this Subject<bool> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<bool>("be true", value => value));
    }

    /// <summary>Expects <see langword="false"/>.</summary>
    public static Task ToBeFalseAsync(this Subject<bool> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<bool>("be false", value => !value));
    }

    /// <summary>Expects the value to be greater than <paramref name="expected"/>.</summary>
    public static Task ToBeGreaterThanAsync<T>(this Subject<T> subject, T expected)
        where T : IComparable<T> =>
        Compare(subject, expected, "be greater than", comparison => comparison > 0);

    /// <summary>Expects the value to be greater than or equal to <paramref name="expected"/>.</summary>
    public static Task ToBeGreaterThanOrEqualAsync<T>(this Subject<T> subject, T expected)
        where T : IComparable<T> =>
        Compare(subject, expected, "be greater than or equal to", comparison => comparison >= 0);

    /// <summary>Expects the value to be less than <paramref name="expected"/>.</summary>
    public static Task ToBeLessThanAsync<T>(this Subject<T> subject, T expected)
        where T : IComparable<T> =>
        Compare(subject, expected, "be less than", comparison => comparison < 0);

    /// <summary>Expects the value to be less than or equal to <paramref name="expected"/>.</summary>
    public static Task ToBeLessThanOrEqualAsync<T>(this Subject<T> subject, T expected)
        where T : IComparable<T> =>
        Compare(subject, expected, "be less than or equal to", comparison => comparison <= 0);

    /// <summary>Expects the value to be between <paramref name="minimum"/> and <paramref name="maximum"/>, inclusive.</summary>
    public static Task ToBeInRangeAsync<T>(this Subject<T> subject, T minimum, T maximum)
        where T : IComparable<T>
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<T>(
            $"be between {AssertionValue.Describe(minimum)} and {AssertionValue.Describe(maximum)}",
            value => value is not null && value.CompareTo(minimum) >= 0 && value.CompareTo(maximum) <= 0));
    }

    /// <summary>Expects the string to contain <paramref name="expected"/>.</summary>
    public static Task ToContainAsync(
        this Subject<string?> subject,
        string expected,
        StringComparison comparison = StringComparison.Ordinal)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<string?>(
            $"contain {AssertionValue.Describe(expected)}",
            value => value is not null && value.Contains(expected, comparison)));
    }

    /// <summary>Expects the string to start with <paramref name="expected"/>.</summary>
    public static Task ToStartWithAsync(
        this Subject<string?> subject,
        string expected,
        StringComparison comparison = StringComparison.Ordinal)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<string?>(
            $"start with {AssertionValue.Describe(expected)}",
            value => value is not null && value.StartsWith(expected, comparison)));
    }

    /// <summary>Expects the string to end with <paramref name="expected"/>.</summary>
    public static Task ToEndWithAsync(
        this Subject<string?> subject,
        string expected,
        StringComparison comparison = StringComparison.Ordinal)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<string?>(
            $"end with {AssertionValue.Describe(expected)}",
            value => value is not null && value.EndsWith(expected, comparison)));
    }

    /// <summary>Expects the string to match the regular expression <paramref name="pattern"/>.</summary>
    public static Task ToMatchAsync(this Subject<string?> subject, string pattern)
    {
        ArgumentNullException.ThrowIfNull(subject);

        var expression = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(5));
        return subject.ExpectAsync(Expectation.For<string?>(
            $"match /{pattern}/",
            value => value is not null && expression.IsMatch(value)));
    }

    /// <summary>Expects the string to be empty.</summary>
    public static Task ToBeEmptyAsync(this Subject<string?> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<string?>("be empty", string.IsNullOrEmpty));
    }

    /// <summary>Expects the collection to contain <paramref name="expected"/>.</summary>
    public static Task ToContainAsync<TCollection, TItem>(this Subject<TCollection> subject, TItem expected)
        where TCollection : IEnumerable<TItem>
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<TCollection>(
            $"contain {AssertionValue.Describe(expected)}",
            value => value is not null && value.Contains(expected)));
    }

    /// <summary>Expects the collection to hold exactly <paramref name="expected"/> items.</summary>
    public static Task ToHaveCountAsync<TCollection>(this Subject<TCollection> subject, int expected)
        where TCollection : IEnumerable
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<TCollection>(
            $"have {expected} item{(expected == 1 ? string.Empty : "s")}",
            value => Count(value) == expected,
            value => $"{Count(value)}: {AssertionValue.Describe(value)}"));
    }

    /// <summary>Expects the collection to hold nothing.</summary>
    public static Task ToBeEmptyAsync<TCollection>(this Subject<TCollection> subject)
        where TCollection : IEnumerable
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<TCollection>("be empty", value => Count(value) == 0));
    }

    /// <summary>Expects every item in the collection to satisfy <paramref name="predicate"/>.</summary>
    /// <param name="subject">The collection under assertion.</param>
    /// <param name="predicate">The condition each item must meet.</param>
    /// <param name="description">
    /// What the items should be, completing "Expected {subject} to hold only items that …".
    /// </param>
    public static Task ToOnlyContainAsync<TCollection, TItem>(
        this Subject<TCollection> subject,
        Func<TItem, bool> predicate,
        string description = "satisfy the condition")
        where TCollection : IEnumerable<TItem>
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(predicate);

        return subject.ExpectAsync(Expectation.For<TCollection>(
            $"hold only items that {description}",
            value => value is not null && value.All(predicate),
            value => value is null
                ? "null"
                : AssertionValue.Describe(value.Where(item => !predicate(item)).ToList()) + " did not"));
    }

    /// <summary>
    /// Expects running the action to throw <typeparamref name="TException"/>, and hands the
    /// exception back so the test can assert on its contents.
    /// </summary>
    /// <remarks>
    /// Negated — <c>Not.ToThrowAsync&lt;T&gt;()</c> — any exception at all fails the assertion, and
    /// the message names the one that was thrown; nothing is swallowed. The return value is then
    /// <see langword="null"/>, so use <see cref="ToCompleteAsync"/> when you only mean "this works".
    /// The same is true of a failure collected by <see cref="Assert.MultipleAsync"/>: there is no
    /// exception to hand back, so do not read the result inside the block.
    /// </remarks>
    /// <example>
    /// <code>
    /// var error = await Assert.That(() =&gt; account.Withdraw(500)).ToThrowAsync&lt;InvalidOperationException&gt;();
    /// await Assert.That(error.Message).ToContainAsync("insufficient funds");
    /// </code>
    /// </example>
    public static async Task<TException> ToThrowAsync<TException>(this Subject<Func<Task>> subject)
        where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(subject);

        TException? thrown = null;

        await subject.ExpectAsync(new Expectation<Func<Task>>(
            $"throw {typeof(TException).Name}",
            async (action, context) =>
            {
                try
                {
                    await action().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    thrown = ex as TException;
                    return context.IsNegated || thrown is null
                        ? AssertionOutcome.Failed($"{ex.GetType().Name}: {ex.Message}", ex.ToString())
                        : AssertionOutcome.Satisfied;
                }

                return context.IsNegated
                    ? AssertionOutcome.Satisfied
                    : AssertionOutcome.Failed("nothing thrown");
            })).ConfigureAwait(false);

        return thrown!;
    }

    /// <summary>Expects running the action to throw nothing.</summary>
    public static Task ToCompleteAsync(this Subject<Func<Task>> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(new Expectation<Func<Task>>(
            "complete without throwing",
            async (action, context) =>
            {
                try
                {
                    await action().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    return context.IsNegated
                        ? AssertionOutcome.Satisfied
                        : AssertionOutcome.Failed($"{ex.GetType().Name}: {ex.Message}", ex.ToString());
                }

                return context.IsNegated ? AssertionOutcome.Failed("it completed") : AssertionOutcome.Satisfied;
            }));
    }

    /// <summary>
    /// Runs the block again until it completes without throwing: several checks that only hold
    /// together once the system has caught up. For a single value, use <c>Assert.Eventually</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The block runs more than once, so it should only read and check. Retrying stops at
    /// <see cref="PreceptAssertionSettings.TimeoutMilliseconds"/> unless
    /// <see cref="Subject{T}.Within"/> says otherwise. The deadline is looked at between attempts
    /// and never interrupts one, so an assertion in the block that waits for itself, as the web
    /// ones do, can use all of it in a single attempt.
    /// </para>
    /// <para>
    /// Inside <see cref="Assert.MultipleAsync"/> each attempt still stops at its first failure, and
    /// only the last attempt's is collected. A skip, a pending step and a cancelled test end the
    /// retrying at once.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// await Assert.That(async () =&gt;
    /// {
    ///     var order = await Rest.Get($"/orders/{id}").SendAsync();
    ///     await Assert.That(order).ToHaveJsonValueAsync("state", "Shipped");
    ///     await Assert.That(order).ToHaveJsonValueAsync("carrier", "DHL");
    /// })
    /// .Within(TimeSpan.FromSeconds(30))
    /// .ToPassAsync();
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">The subject was negated with <c>.Not</c>.</exception>
    public static Task ToPassAsync(this Subject<Func<Task>> subject)
    {
        ArgumentNullException.ThrowIfNull(subject);

        if (subject.IsNegated)
        {
            throw new InvalidOperationException(
                "Not.ToPassAsync() could mean that the block fails once or that it never passes. " +
                "Use Not.ToCompleteAsync() for a block that has to fail, or negate the assertion inside the block.");
        }

        // A subject is named after its source text, and a block of several lines is no name.
        var named = subject.Description.Contains('\n', StringComparison.Ordinal) ? subject.Named("the block") : subject;

        return named.ExpectAsync(new Expectation<Func<Task>>("pass", RetryAsync));
    }

    private static async ValueTask<AssertionOutcome> RetryAsync(Func<Task> block, AssertionContext context)
    {
        var settings = AssertionRunner.Settings;
        var timeout = context.Timeout ?? TimeSpan.FromMilliseconds(settings.TimeoutMilliseconds);
        var interval = TimeSpan.FromMilliseconds(Math.Max(1, settings.PollIntervalMilliseconds));
        var elapsed = Stopwatch.StartNew();

        for (var attempt = 1; ; attempt++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            try
            {
                await AttemptAsync(block).ConfigureAwait(false);
                return AssertionOutcome.Satisfied;
            }
            // A cancellation that is not the test's own is retried: HttpClient reports a timeout as one.
            catch (Exception ex) when (!context.CancellationToken.IsCancellationRequested && ex is not (PreceptIgnoreException
                or PreceptPendingException
                or PreceptInconclusiveException))
            {
                if (elapsed.Elapsed + interval >= timeout)
                {
                    return AssertionOutcome.Failed(
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"it still failing after {attempt} {(attempt == 1 ? "attempt" : "attempts")} in {elapsed.Elapsed.TotalSeconds:0.#} s"),
                        ex is PreceptAssertionException ? ex.Message : ex.ToString());
                }
            }

            await Task.Delay(interval, context.CancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>One attempt, in a method of its own because that is what ends the suspension.</summary>
    private static async Task AttemptAsync(Func<Task> block)
    {
        // Collected into a surrounding MultipleAsync, a failure would let the attempt pass.
        AssertionScope.Suspend();
        await block().ConfigureAwait(false);
    }

    private static Task Compare<T>(Subject<T> subject, T expected, string description, Func<int, bool> holds)
        where T : IComparable<T>
    {
        ArgumentNullException.ThrowIfNull(subject);

        return subject.ExpectAsync(Expectation.For<T>(
            $"{description} {AssertionValue.Describe(expected)}",
            value => value is not null && holds(value.CompareTo(expected))));
    }

    /// <summary>
    /// Counts a collection without enumerating one that already knows its size — a query result
    /// held in a list, and a lazy sequence, both end up here.
    /// </summary>
    private static int Count(IEnumerable? items) => items switch
    {
        null => -1,
        ICollection collection => collection.Count,
        _ => items.Cast<object?>().Count(),
    };
}
