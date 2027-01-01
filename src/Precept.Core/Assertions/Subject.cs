namespace Precept.Assertions;

/// <summary>
/// A value under assertion, together with the modifiers the caller applied to it. Assertions are
/// extension methods on this type, so a module — or a test project — adds its own without Precept
/// knowing anything about them.
/// </summary>
/// <typeparam name="T">The type of the value.</typeparam>
/// <remarks>
/// Instances are immutable: <see cref="Not"/>, <see cref="Within"/> and <see cref="Because"/> each
/// return a new subject, so a subject can be built up and passed around safely.
/// </remarks>
public sealed class Subject<T>
{
    private readonly Func<CancellationToken, ValueTask<T>> _provider;

    private Subject(
        Func<CancellationToken, ValueTask<T>> provider,
        string description,
        bool polls,
        bool isNegated,
        TimeSpan? timeout,
        string? reason)
    {
        _provider = provider;
        Description = description;
        Polls = polls;
        IsNegated = isNegated;
        Timeout = timeout;
        Reason = reason;
    }

    /// <summary>How the value is named in failure messages — usually the expression it came from.</summary>
    public string Description { get; }

    /// <summary>True when <see cref="Not"/> was applied and the expectation must hold in reverse.</summary>
    public bool IsNegated { get; }

    /// <summary>
    /// True when the value is re-read until the expectation holds, as it is for a subject created
    /// by <c>Assert.Eventually</c>.
    /// </summary>
    public bool Polls { get; }

    /// <summary>The timeout asked for with <see cref="Within"/>, or <see langword="null"/>.</summary>
    public TimeSpan? Timeout { get; }

    /// <summary>The reason given with <see cref="Because"/>, appended to a failure message.</summary>
    public string? Reason { get; }

    /// <summary>Expects the opposite: <c>await Assert.That(button).Not.ToBeVisibleAsync();</c></summary>
    public Subject<T> Not => With(isNegated: !IsNegated);

    /// <summary>
    /// Bounds how long the assertion may take. For a polling subject this is the deadline the
    /// runner retries until; for an expectation that waits on its own, such as a Playwright
    /// web-first assertion, it is the wait it is given.
    /// </summary>
    public Subject<T> Within(TimeSpan timeout) => With(timeout: timeout);

    /// <summary>
    /// Explains what the assertion is protecting, added to the failure message as
    /// <c>Because {reason}.</c>
    /// </summary>
    public Subject<T> Because(string reason) => With(reason: reason);

    /// <summary>
    /// Narrows the subject to a part of it, keeping every modifier and, for a polling subject, the
    /// re-reading. This is how a module offers <c>Assert.That(response).Status()</c> without
    /// writing a new assertion for every property.
    /// </summary>
    /// <param name="selector">Reads the part out of the value.</param>
    /// <param name="description">What the part is called, appended to <see cref="Description"/>.</param>
    public Subject<TResult> Map<TResult>(Func<T, TResult> selector, string description)
    {
        ArgumentNullException.ThrowIfNull(selector);

        var provider = _provider;
        return new Subject<TResult>(
            async cancellationToken => selector(await provider(cancellationToken).ConfigureAwait(false)),
            string.IsNullOrWhiteSpace(description) ? Description : $"{Description} {description}",
            Polls,
            IsNegated,
            Timeout,
            Reason);
    }

    /// <summary>
    /// Runs <paramref name="expectation"/> against this subject: the assertion primitive every
    /// <c>ToBe…</c>/<c>ToHave…</c> method is written in terms of.
    /// </summary>
    /// <exception cref="PreceptAssertionException">
    /// The expectation did not hold, and no <see cref="Assert.MultipleAsync"/> block is collecting
    /// failures.
    /// </exception>
    public Task ExpectAsync(Expectation<T> expectation) => AssertionRunner.RunAsync(this, expectation);

    /// <summary>The same subject under another name, for an assertion whose subject reads badly as code.</summary>
    internal Subject<T> Named(string description) => new(_provider, description, Polls, IsNegated, Timeout, Reason);

    internal ValueTask<T> GetValueAsync(CancellationToken cancellationToken) => _provider(cancellationToken);

    internal static Subject<T> ForValue(T value, string? description) =>
        new(_ => new ValueTask<T>(value), Name(description), polls: false, isNegated: false, timeout: null, reason: null);

    internal static Subject<T> ForProvider(Func<CancellationToken, ValueTask<T>> provider, string? description) =>
        new(provider, Name(description), polls: true, isNegated: false, timeout: null, reason: null);

    /// <summary>
    /// Names the subject. <c>[CallerArgumentExpression]</c> gives the expression the caller wrote,
    /// which is what makes "Expected order.Total to be…" read like the test does.
    /// </summary>
    private static string Name(string? description) =>
        string.IsNullOrWhiteSpace(description) ? "the value" : description.Trim();

    private Subject<T> With(bool? isNegated = null, TimeSpan? timeout = null, string? reason = null) =>
        new(_provider, Description, Polls, isNegated ?? IsNegated, timeout ?? Timeout, reason ?? Reason);
}
