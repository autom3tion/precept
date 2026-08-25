using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Screenplay.Web;

/// <summary>The text of an element.</summary>
/// <remarks>
/// <para>
/// The questions here are for a value the test wants to <em>carry</em> — compare against something
/// it read earlier, pass to another actor, put in a message. Asserting on what is on the page needs
/// none of them: a target resolves to an <see cref="ILocator"/>, and
/// <see cref="ScreenplayWebExtensions.Sees(Actor, Target)"/> hands that straight to the web
/// assertions the module already ships, so <c>ToBeVisibleAsync</c>, <c>ToHaveTextAsync</c> and the
/// rest keep Playwright's own waiting rather than being polled on top of it.
/// </para>
/// <para>
/// Like an interaction, a question is immutable and holds no page, so one is safe to declare
/// alongside the target it reads. Anything not named here is an <see cref="Ask"/> away.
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

/// <summary>The text of every element a target matches, in the order the page has them.</summary>
/// <remarks>
/// A target that matches many elements is what this is for — the rows of a table, the items of a
/// menu. The list is read in one call, so it is a snapshot: assert on it, or ask again.
/// </remarks>
/// <example>
/// <code>
/// await Assert.That(await alice.AsksForAsync(Texts.Of(Basket.LineItems)))
///             .ToContainAsync("2 x Widget");
/// </code>
/// </example>
public sealed class Texts : IQuestion<IReadOnlyList<string>>
{
    private readonly Target _target;

    private Texts(Target target) => _target = target;

    /// <summary>What is being asked.</summary>
    public string Description => $"the texts of {_target.Name}";

    /// <summary>The text of each matching element, trimmed.</summary>
    /// <param name="target">What to read.</param>
    public static Texts Of(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Texts(target);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> AnsweredByAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        var texts = await element.AllInnerTextsAsync().ConfigureAwait(false);

        return [.. texts.Select(text => text.Trim())];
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

/// <summary>An attribute of an element — <c>href</c>, <c>data-state</c>, <c>aria-label</c>.</summary>
/// <remarks>
/// Named <c>HtmlAttribute</c> rather than <c>Attribute</c> so that a step definition file, which has
/// <c>using System;</c> and attributes of its own, is not made ambiguous by importing this
/// namespace.
/// </remarks>
public sealed class HtmlAttribute : IQuestion<string?>
{
    private readonly string _name;
    private readonly Target _target;

    private HtmlAttribute(string name, Target target)
    {
        _name = name;
        _target = target;
    }

    /// <summary>What is being asked.</summary>
    public string Description => $"the {_name} of {_target.Name}";

    /// <summary>The attribute to read. Finish the sentence with <see cref="Named.Of"/>.</summary>
    /// <param name="name">Its name, as the markup spells it.</param>
    public static Named Called(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new Named(name);
    }

    /// <inheritdoc />
    /// <returns>Its value, or <see langword="null"/> where the element has no such attribute.</returns>
    public async Task<string?> AnsweredByAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        return await element.GetAttributeAsync(_name).ConfigureAwait(false);
    }

    /// <summary>An attribute with no element to read it from yet.</summary>
    /// <param name="Name">Which attribute.</param>
    public readonly record struct Named(string Name)
    {
        /// <summary>Reads it from <paramref name="target"/>.</summary>
        /// <param name="target">What to read it from.</param>
        public HtmlAttribute Of(Target target)
        {
            ArgumentNullException.ThrowIfNull(target);
            return new HtmlAttribute(Name, target);
        }
    }
}

/// <summary>How many elements a target matches.</summary>
/// <remarks>
/// Reads the page as it stands and does not wait, so a count that the application is still settling
/// belongs in <c>Assert.Eventually</c> — or, better, in
/// <c>Assert.That(actor.Sees(target)).ToHaveCountAsync(n)</c>, which is Playwright's own waiting.
/// </remarks>
public sealed class Count : IQuestion<int>
{
    private readonly Target _target;

    private Count(Target target) => _target = target;

    /// <summary>What is being asked.</summary>
    public string Description => $"how many {_target.Name} there are";

    /// <summary>The number of matching elements.</summary>
    /// <param name="target">What to count.</param>
    public static Count Of(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Count(target);
    }

    /// <inheritdoc />
    public async Task<int> AnsweredByAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        return await element.CountAsync().ConfigureAwait(false);
    }
}

/// <summary>Whether an element is visible, right now.</summary>
/// <remarks>
/// For a branch, not for an assertion: <c>Assert.That(actor.Sees(target)).ToBeVisibleAsync()</c>
/// waits, and this does not. A test that reads this to decide what to do next is deciding on the
/// page as it is at that instant.
/// </remarks>
public sealed class Visibility : IQuestion<bool>
{
    private readonly Target _target;

    private Visibility(Target target) => _target = target;

    /// <summary>What is being asked.</summary>
    public string Description => $"whether {_target.Name} is visible";

    /// <summary>Whether <paramref name="target"/> is visible.</summary>
    /// <param name="target">What to look for.</param>
    public static Visibility Of(Target target)
    {
        ArgumentNullException.ThrowIfNull(target);
        return new Visibility(target);
    }

    /// <inheritdoc />
    public async Task<bool> AnsweredByAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var element = await _target.ForAsync(actor).ConfigureAwait(false);
        return await element.IsVisibleAsync().ConfigureAwait(false);
    }
}

/// <summary>The address the actor is at.</summary>
public sealed class Url : IQuestion<string>
{
    private Url()
    {
    }

    /// <summary>The question. There is only ever this one.</summary>
    public static Url OfThePage { get; } = new();

    /// <summary>What is being asked.</summary>
    public string Description => "the page's URL";

    /// <inheritdoc />
    public async Task<string> AnsweredByAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
        return page.Url;
    }
}

/// <summary>The title of the page the actor is on.</summary>
public sealed class Title : IQuestion<string>
{
    private Title()
    {
    }

    /// <summary>The question. There is only ever this one.</summary>
    public static Title OfThePage { get; } = new();

    /// <summary>What is being asked.</summary>
    public string Description => "the page's title";

    /// <inheritdoc />
    public async Task<string> AnsweredByAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);

        var page = await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false);
        return await page.TitleAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// Anything about the page this module has not named. The questions' escape hatch, and the
/// counterpart of <see cref="Do"/>.
/// </summary>
/// <remarks>
/// The description is a noun phrase — "the order total" — because it is what an
/// <c>Assert.Eventually</c> failure says it was waiting for.
/// </remarks>
/// <example>
/// <code>
/// var colour = Ask.About(Basket.Total, "the total's colour",
///     total => total.EvaluateAsync&lt;string&gt;("el => getComputedStyle(el).color"));
///
/// await Assert.Eventually(() => alice.AsksForAsync(colour), "the total's colour")
///             .ToBeEqualAsync("rgb(0, 128, 0)");
/// </code>
/// </example>
public static class Ask
{
    /// <summary>Something read from the actor's page.</summary>
    /// <typeparam name="T">What the answer is.</typeparam>
    /// <param name="description">What is being asked, as a noun phrase.</param>
    /// <param name="answer">How to read it.</param>
    public static IQuestion<T> OnThePage<T>(string description, Func<IPage, Task<T>> answer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(answer);

        return new Answer<T>(description, async actor =>
            await answer(await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false)).ConfigureAwait(false));
    }

    /// <summary>Something read from one element, resolved against the actor's page as any target is.</summary>
    /// <typeparam name="T">What the answer is.</typeparam>
    /// <param name="target">What to read it from.</param>
    /// <param name="description">What is being asked, as a noun phrase.</param>
    /// <param name="answer">How to read it.</param>
    public static IQuestion<T> About<T>(Target target, string description, Func<ILocator, Task<T>> answer)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(answer);

        return new Answer<T>(description, async actor =>
            await answer(await target.ForAsync(actor).ConfigureAwait(false)).ConfigureAwait(false));
    }

    /// <remarks>
    /// Private, so that the type an <c>Ask</c> hands back is <see cref="IQuestion{T}"/> and nothing
    /// grows a second way to build one.
    /// </remarks>
    private sealed class Answer<T>(string description, Func<Actor, Task<T>> answer) : IQuestion<T>
    {
        public string Description { get; } = description;

        public Task<T> AnsweredByAsync(Actor actor)
        {
            ArgumentNullException.ThrowIfNull(actor);
            return answer(actor);
        }
    }
}
