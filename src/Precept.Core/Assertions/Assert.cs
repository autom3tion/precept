using System.Runtime.CompilerServices;
using Precept.Assertions;

namespace Precept;

/// <summary>
/// The way a Precept test states what it expects.
/// </summary>
/// <remarks>
/// <para>
/// Every assertion is awaited and reads as a sentence: <c>Assert.That(subject).ToBeSomethingAsync(…)</c>.
/// The <c>await</c> is not decoration — it is what lets an assertion wait, whether that waiting is
/// Precept polling a value or Playwright retrying a web-first assertion, without the calling test
/// having to know which.
/// </para>
/// <para>
/// The assertions themselves are extension methods on <see cref="Subject{T}"/>. Precept ships the
/// general-purpose ones here and module-specific ones in <c>Precept.Web</c> and <c>Precept.Api</c>;
/// a suite adds its own the same way, with no registration step.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// await Assert.That(order.Total).ToBeEqualAsync(42.00m);
/// await Assert.That(page.GetByRole(AriaRole.Alert)).Not.ToBeVisibleAsync();
/// await Assert.Eventually(() =&gt; Rest.Get($"/jobs/{id}").SendAsync())
///             .Within(TimeSpan.FromSeconds(30))
///             .ToHaveJsonValueAsync("status", "Completed");
/// </code>
/// </example>
public static class Assert
{
    /// <summary>Asserts against a value.</summary>
    /// <param name="value">The value under assertion.</param>
    /// <param name="subject">
    /// How the value is named in a failure message. Defaults to the expression the caller wrote.
    /// </param>
    public static Subject<T> That<T>(T value, [CallerArgumentExpression(nameof(value))] string? subject = null) =>
        Subject<T>.ForValue(value, subject);

    /// <summary>Asserts against a string.</summary>
    /// <remarks>
    /// Present so that a <c>string</c> and a <c>string?</c> both become a <c>Subject&lt;string?&gt;</c>.
    /// Without it the string assertions would be reached through a nullability conversion, which
    /// warns — and this repo builds warnings as errors, as do many of the suites using it.
    /// </remarks>
    public static Subject<string?> That(string? value, [CallerArgumentExpression(nameof(value))] string? subject = null) =>
        Subject<string?>.ForValue(value, subject);

    /// <summary>Asserts about what running <paramref name="action"/> does.</summary>
    /// <example>
    /// <code>
    /// var error = await Assert.That(() =&gt; Rest.Get("/missing").SendAsync()).ToThrowAsync&lt;HttpRequestException&gt;();
    /// </code>
    /// </example>
    public static Subject<Func<Task>> That(
        Func<Task> action,
        [CallerArgumentExpression(nameof(action))] string? subject = null) =>
        Subject<Func<Task>>.ForValue(action, subject);

    /// <summary>Asserts about what running <paramref name="action"/> does.</summary>
    public static Subject<Func<Task>> That(
        Action action,
        [CallerArgumentExpression(nameof(action))] string? subject = null)
    {
        ArgumentNullException.ThrowIfNull(action);

        return Subject<Func<Task>>.ForValue(
            () =>
            {
                action();
                return Task.CompletedTask;
            },
            subject);
    }

    /// <summary>
    /// Asserts against a value that is read again until the expectation holds — a job that finishes,
    /// a row that appears, a queue that drains.
    /// </summary>
    /// <param name="provider">Reads the current value. Called repeatedly, so keep it side-effect free.</param>
    /// <param name="subject">How the value is named in a failure message.</param>
    /// <remarks>
    /// Polling stops at <see cref="PreceptAssertionSettings.TimeoutMilliseconds"/> unless
    /// <see cref="Subject{T}.Within"/> says otherwise. A provider that throws is treated as "not
    /// there yet" and retried; if the deadline passes it becomes the failure's cause.
    /// </remarks>
    public static Subject<T> Eventually<T>(
        Func<CancellationToken, Task<T>> provider,
        [CallerArgumentExpression(nameof(provider))] string? subject = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        return Subject<T>.ForProvider(
            async cancellationToken => await provider(cancellationToken).ConfigureAwait(false),
            subject);
    }

    /// <inheritdoc cref="Eventually{T}(Func{CancellationToken,Task{T}},string)"/>
    public static Subject<T> Eventually<T>(
        Func<Task<T>> provider,
        [CallerArgumentExpression(nameof(provider))] string? subject = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        return Subject<T>.ForProvider(async _ => await provider().ConfigureAwait(false), subject);
    }

    /// <inheritdoc cref="Eventually{T}(Func{CancellationToken,Task{T}},string)"/>
    public static Subject<T> Eventually<T>(
        Func<T> provider,
        [CallerArgumentExpression(nameof(provider))] string? subject = null)
    {
        ArgumentNullException.ThrowIfNull(provider);

        return Subject<T>.ForProvider(_ => new ValueTask<T>(provider()), subject);
    }

    /// <summary>
    /// Runs a block in which a failing assertion is collected rather than thrown, so one run reports
    /// every field that is wrong instead of only the first.
    /// </summary>
    /// <param name="assertions">The assertions to run.</param>
    /// <exception cref="PreceptAssertionException">One or more assertions in the block failed.</exception>
    /// <remarks>
    /// An assertion that hands something back has nothing to hand back when it fails:
    /// <c>ToThrowAsync</c> collects its failure like any other and then returns
    /// <see langword="null"/>, so a block should not go on to read what it returned. Assert on the
    /// exception outside the block, or after it.
    /// </remarks>
    /// <example>
    /// <code>
    /// await Assert.MultipleAsync(async () =&gt;
    /// {
    ///     await Assert.That(summary.Name).ToBeEqualAsync("Ada Lovelace");
    ///     await Assert.That(summary.Email).ToBeEqualAsync("ada@example.com");
    ///     await Assert.That(summary.Orders).ToHaveCountAsync(3);
    /// });
    /// </code>
    /// </example>
    public static async Task MultipleAsync(Func<Task> assertions)
    {
        ArgumentNullException.ThrowIfNull(assertions);

        using (var scope = AssertionScope.Begin())
        {
            try
            {
                await assertions().ConfigureAwait(false);
            }
            catch (PreceptAssertionException failure)
            {
                scope.Record(failure);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException
                or PreceptIgnoreException
                or PreceptPendingException
                or PreceptInconclusiveException))
            {
                // Whatever else went wrong ended the block early, so the assertions after it never
                // ran. Reporting it alongside what was already collected beats losing either one.
                scope.Record(new PreceptAssertionException(
                    $"The block threw {ex.GetType().Name}: {ex.Message}", ex));
            }

            if (scope.Failures.Count > 0)
            {
                throw scope.ToException();
            }
        }
    }
}
