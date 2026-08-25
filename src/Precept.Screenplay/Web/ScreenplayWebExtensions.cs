using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Screenplay.Web;

/// <summary>Reaching a browser from an actor, and an actor's view of an element.</summary>
public static class ScreenplayWebExtensions
{
    /// <summary>Grants <see cref="BrowseTheWeb"/> in a session named after the actor.</summary>
    /// <param name="actor">Who is being equipped.</param>
    /// <remarks>
    /// The session is not opened until something needs it, so equipping a cast a scenario only half
    /// uses costs nothing. Use <see cref="WhoCanBrowseTheWebAsync"/> where the actor is asserted
    /// about before they act.
    /// </remarks>
    public static Actor WhoCanBrowseTheWeb(this Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return actor.WhoCan(BrowseTheWeb.InTheirOwnSession());
    }

    /// <summary>Grants <see cref="BrowseTheWeb"/> and opens the actor's session now.</summary>
    /// <param name="actor">Who is being equipped.</param>
    public static async Task<Actor> WhoCanBrowseTheWebAsync(this Actor actor)
    {
        var equipped = actor.WhoCanBrowseTheWeb();
        await equipped.Using<BrowseTheWeb>().SessionAsync(equipped).ConfigureAwait(false);
        return equipped;
    }

    /// <summary>The page this actor is on, opening their session if they have not used it yet.</summary>
    /// <param name="actor">The actor.</param>
    /// <remarks>
    /// The escape hatch: a step that needs Playwright directly takes the page from here rather than
    /// from <see cref="Browser.PageAsync"/>, which would not know which actor it is asking about.
    /// </remarks>
    public static Task<IPage> PageAsync(this Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return actor.Using<BrowseTheWeb>().PageAsync(actor);
    }

    /// <summary>
    /// The element as this actor sees it, ready to assert against with the module's web
    /// assertions — which is where the waiting comes from.
    /// </summary>
    /// <param name="actor">Who is looking.</param>
    /// <param name="target">What they are looking at.</param>
    /// <exception cref="InvalidOperationException">The actor has not opened their session.</exception>
    /// <example>
    /// <code>
    /// await Assert.That(alice.Sees(Dashboard.Greeting)).ToHaveTextAsync("Hello, Ada");
    /// await Assert.That(bob.Sees(Dashboard.AdminMenu)).Not.ToBeVisibleAsync();
    /// </code>
    /// </example>
    /// <remarks>
    /// <para>
    /// This hands back the locator itself and not a <see cref="Precept.Assertions.Subject{T}"/>, so that an assertion
    /// still begins at <c>Assert.That</c> like every other one in the framework. Returning a subject
    /// would read as <c>await alice.Sees(…).ToBeVisibleAsync()</c> — an assertion hanging off the
    /// value, which is the shape this framework does not have.
    /// </para>
    /// <para>
    /// The waiting is Playwright's, exactly as it is for <c>Assert.That(page.GetByRole(…))</c>.
    /// Nothing here polls: a Precept poll wrapped around a web-first assertion would multiply the
    /// two timeouts together. That is also why this is synchronous, and why it reads a page the
    /// actor already has rather than opening one.
    /// </para>
    /// </remarks>
    public static ILocator Sees(this Actor actor, Target target)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(target);

        var page = actor.Using<BrowseTheWeb>().OpenPage(actor)
            ?? throw new InvalidOperationException(
                $"'{actor.Name}' has not opened a page yet, so there is nothing for them to see. " +
                "Have them attempt Navigate.To(…) first, or equip them with " +
                $"await Actor.Named(\"{actor.Name}\").WhoCanBrowseTheWebAsync().");

        return target.On(page);
    }
}
