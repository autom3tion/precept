namespace Precept.Web.Screenplay;

/// <summary>The text of an element.</summary>
/// <remarks>
/// <para>
/// The questions here are deliberately few. A target resolves to an <see cref="Microsoft.Playwright.ILocator"/>,
/// and <see cref="ScreenplayWebExtensions.Sees(Actor, Target)"/> hands that straight to the web
/// assertions the module already ships — so <c>ToBeVisibleAsync</c>, <c>ToHaveTextAsync</c> and the
/// rest need no screenplay counterpart, and keep Playwright's own waiting. What is left is the case
/// an assertion cannot cover: a value the test wants to carry somewhere else.
/// </para>
/// <para>
/// Like an interaction, a question is immutable and holds no page, so one is safe to declare
/// alongside the target it reads.
/// </para>
/// </remarks>
public sealed class Text : IQuestion<string>
{
    private readonly Target _target;

    private Text(Target target) => _target = target;

    /// <summary>What is being asked.</summary>
    public string Description => $"text of {_target.Name}";

    /// <summary>The element's text, trimmed.</summary>
    /// <param name="target">What to read.</param>
    public static Text Of(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Text(target);
    }

    /// <inheritdoc />
    public async Task<string> AnsweredByAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        return (await element.InnerTextAsync().ConfigureAwait(false)).Trim();
    }
}

/// <summary>The value of an input.</summary>
public sealed class Value : IQuestion<string>
{
    private readonly Target _target;

    private Value(Target target) => _target = target;

    /// <summary>What is being asked.</summary>
    public string Description => $"value of {_target.Name}";

    /// <summary>The input's current value.</summary>
    /// <param name="target">What to read.</param>
    public static Value Of(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Value(target);
    }

    /// <inheritdoc />
    public async Task<string> AnsweredByAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        return await element.InputValueAsync().ConfigureAwait(false);
    }
}
