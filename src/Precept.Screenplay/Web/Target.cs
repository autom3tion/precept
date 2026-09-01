using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Screenplay.Web;

/// <summary>
/// A named element, described once and resolved against whichever actor is looking. The screenplay
/// counterpart of a page object's property, and the reason an interaction can say
/// <c>Click.On(SignInPage.Submit)</c> in a log line rather than a selector.
/// </summary>
/// <remarks>
/// A target holds a recipe, not a locator: it is resolved against the actor's current page every
/// time it is used, so one declared <see langword="static" /> <see langword="readonly" /> is safe
/// to share across tests, actors and retries. That is the same staleness rule
/// <see cref="IPageContext"/> states — read the page where you use it — expressed as a type.
/// </remarks>
/// <example>
/// <code>
/// public static class SignInPage
/// {
///     public static readonly Target Email = Target.The("the email box", page => page.GetByLabel("Email"));
///     public static readonly Target Password = Target.The("the password box", page => page.GetByLabel("Password"));
///     public static readonly Target Submit = Target.The(
///         "the sign-in button",
///         page => page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }));
/// }
/// </code>
/// </example>
public sealed class Target
{
    private readonly Func<IPage, ILocator> _locate;

    private Target(string name, Func<IPage, ILocator> locate)
    {
        Name = name;
        _locate = locate;
    }

    /// <summary>How the element is named in a log line and in a failure message.</summary>
    public string Name { get; }

    /// <summary>Describes an element by the locator it is found with.</summary>
    /// <param name="name">What to call it — a noun phrase, "the sign-in button".</param>
    /// <param name="locate">How to find it on a page.</param>
    public static Target The(string name, Func<IPage, ILocator> locate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(locate);

        return new Target(name, locate);
    }

    /// <summary>Describes an element by a Playwright selector.</summary>
    /// <param name="name">What to call it.</param>
    /// <param name="selector">Any selector <see cref="IPage.Locator"/> accepts.</param>
    public static Target The(string name, string selector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selector);
        return The(name, page => page.Locator(selector));
    }

    /// <summary>Resolves the element on <paramref name="page"/>.</summary>
    /// <param name="page">The page to look on.</param>
    public ILocator On(IPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return _locate(page);
    }

    /// <summary>Resolves the element on the page <paramref name="actor"/> is looking at.</summary>
    /// <param name="actor">Whoever is looking.</param>
    public async Task<ILocator> ForAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return On(await actor.Using<BrowseTheWeb>().PageAsync(actor).ConfigureAwait(false));
    }
}
