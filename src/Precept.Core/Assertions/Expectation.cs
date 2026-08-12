namespace Precept.Assertions;

/// <summary>
/// Decides whether one expectation holds for <paramref name="value"/>.
/// </summary>
/// <remarks>
/// An evaluator sees <see cref="AssertionContext.IsNegated"/> and is responsible for it, which is
/// what lets an expectation that wraps a library with its own negation — Playwright's
/// <c>Expect(locator).Not</c> — push the negation down instead of inverting a result after the
/// fact. Expectations built with <see cref="Expectation.For{T}"/> get that handling for free.
/// </remarks>
public delegate ValueTask<AssertionOutcome> AssertionEvaluator<in T>(T value, AssertionContext context);

/// <summary>The verdict of a single evaluation.</summary>
public readonly struct AssertionOutcome
{
    private AssertionOutcome(bool satisfied, string? actual, string? detail)
    {
        IsSatisfied = satisfied;
        Actual = actual;
        Detail = detail;
    }

    /// <summary>The expectation holds.</summary>
    public static AssertionOutcome Satisfied { get; } = new(true, null, null);

    /// <summary>
    /// The expectation does not hold.
    /// </summary>
    /// <param name="actual">
    /// What was found instead, as a noun phrase — it is reported as <c>, but found {actual}</c>.
    /// Leave it out when the expectation's own <paramref name="detail"/> already says.
    /// </param>
    /// <param name="detail">
    /// Extra lines appended after the message: a diff, a call log, a response body.
    /// </param>
    public static AssertionOutcome Failed(string? actual = null, string? detail = null) => new(false, actual, detail);

    /// <summary>True when the expectation holds and the assertion is over.</summary>
    public bool IsSatisfied { get; }

    /// <summary>What was found instead, when the expectation does not hold.</summary>
    public string? Actual { get; }

    /// <summary>Extra lines to append to the failure message.</summary>
    public string? Detail { get; }
}

/// <summary>
/// What the caller asked of an assertion, handed to every evaluator.
/// </summary>
public sealed class AssertionContext
{
    internal AssertionContext(string subject, bool isNegated, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        Subject = subject;
        IsNegated = isNegated;
        Timeout = timeout;
        CancellationToken = cancellationToken;
    }

    /// <summary>How the value under assertion is described in messages.</summary>
    public string Subject { get; }

    /// <summary>True when the caller wrote <c>.Not</c> and the expectation must hold in reverse.</summary>
    public bool IsNegated { get; }

    /// <summary>
    /// The timeout the caller asked for with <see cref="Subject{T}.Within"/>, or
    /// <see langword="null"/> when they did not. An expectation that waits on its own — a
    /// Playwright web-first assertion — reads this and falls back to its module's default;
    /// everything else leaves it to the runner.
    /// </summary>
    public TimeSpan? Timeout { get; }

    /// <summary>The running test's cancellation token.</summary>
    public CancellationToken CancellationToken { get; }
}

/// <summary>
/// One expectation about a value: a description that completes the sentence
/// "Expected {subject} to …", and the evaluation behind it.
/// </summary>
/// <typeparam name="T">The type the expectation applies to.</typeparam>
public sealed class Expectation<T>
{
    private readonly AssertionEvaluator<T> _evaluate;

    /// <summary>
    /// Creates an expectation that evaluates itself, negation included. Prefer
    /// <see cref="Expectation.For{T}"/> unless the underlying check has its own idea of negation
    /// or produces its own failure text.
    /// </summary>
    /// <param name="description">
    /// Completes "Expected {subject} to …" — <c>"be visible"</c>, <c>"have status 200"</c>.
    /// </param>
    /// <param name="evaluate">The evaluation.</param>
    public Expectation(string description, AssertionEvaluator<T> evaluate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(evaluate);

        Description = description;
        _evaluate = evaluate;
    }

    /// <summary>Completes the sentence "Expected {subject} to …".</summary>
    public string Description { get; }

    internal ValueTask<AssertionOutcome> EvaluateAsync(T value, AssertionContext context) => _evaluate(value, context);
}

/// <summary>
/// Builds expectations. This is the extension point: a module's assertions are extension methods on
/// <see cref="Subject{T}"/> that hand one of these to <see cref="Subject{T}.ExpectAsync"/>.
/// </summary>
/// <example>
/// <code>
/// public static Task ToBeOverdueAsync(this Subject&lt;Invoice&gt; subject) =>
///     subject.ExpectAsync(Expectation.For&lt;Invoice&gt;(
///         "be overdue",
///         invoice =&gt; invoice.DueDate &lt; DateTime.UtcNow &amp;&amp; !invoice.Paid,
///         invoice =&gt; $"an invoice due {invoice.DueDate:d} that was {(invoice.Paid ? "paid" : "unpaid")}"));
/// </code>
/// </example>
public static class Expectation
{
    /// <summary>Creates an expectation from a predicate. The runner applies <c>.Not</c> for you.</summary>
    /// <param name="description">Completes "Expected {subject} to …".</param>
    /// <param name="predicate">True when the expectation holds.</param>
    /// <param name="describeActual">
    /// How to describe the value in a failure message. Defaults to
    /// <see cref="AssertionValue.Describe"/>.
    /// </param>
    public static Expectation<T> For<T>(
        string description,
        Func<T, bool> predicate,
        Func<T, string>? describeActual = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        return new Expectation<T>(description, (value, context) =>
            new ValueTask<AssertionOutcome>(Outcome(predicate(value), value, context, describeActual)));
    }

    /// <summary>
    /// Creates an expectation from a predicate that has to await something — a request, a query.
    /// The runner applies <c>.Not</c> for you.
    /// </summary>
    public static Expectation<T> ForAsync<T>(
        string description,
        Func<T, AssertionContext, ValueTask<bool>> predicate,
        Func<T, string>? describeActual = null)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        return new Expectation<T>(description, async (value, context) =>
            Outcome(await predicate(value, context).ConfigureAwait(false), value, context, describeActual));
    }

    private static AssertionOutcome Outcome<T>(
        bool held,
        T value,
        AssertionContext context,
        Func<T, string>? describeActual) =>
        held != context.IsNegated
            ? AssertionOutcome.Satisfied
            : AssertionOutcome.Failed(describeActual is null ? AssertionValue.Describe(value) : describeActual(value));
}
