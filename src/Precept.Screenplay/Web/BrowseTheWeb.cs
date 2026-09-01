using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Screenplay.Web;

/// <summary>
/// The ability to drive a browser. Backed by a <see cref="BrowserSession"/>, which is what gives
/// each actor their own cookies and their own storage.
/// </summary>
/// <remarks>
/// <para>
/// An actor's session is named after them, so <c>alice</c> and <c>bob</c> are two isolated
/// identities in one browser without the scenario arranging anything — the same named-session
/// mechanism <see cref="Browser.StartAsync"/> already has, reached by a different door. It also
/// means an actor starts from whatever <see cref="Browser.SaveStorageStateAsync"/> last saved under
/// their name, so a suite that signs its users in once gets that for free.
/// </para>
/// <para>
/// The session is opened on first use rather than when the ability is granted, so equipping a cast
/// in a hook costs nothing for the actors a scenario turns out not to need.
/// </para>
/// </remarks>
public sealed class BrowseTheWeb : IAbility
{
    private readonly string? _session;

    private BrowseTheWeb(string? session) => _session = session;

    /// <summary>
    /// A session of the actor's own, named after them. This is what makes two actors two users.
    /// </summary>
    public static BrowseTheWeb InTheirOwnSession() => new(null);

    /// <summary>
    /// A named session, for an actor whose identity is not their name — or, with an empty name, the
    /// test's default session, which is what a one-user suite wants so that its actor and its page
    /// objects are looking at the same page.
    /// </summary>
    /// <param name="session">The session's name.</param>
    public static BrowseTheWeb In(string session) => new(session ?? string.Empty);

    /// <summary>The session this actor drives — their own name, unless one was named for them.</summary>
    /// <param name="actor">The actor whose session it is.</param>
    public string SessionName(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return _session ?? actor.Name;
    }

    /// <summary>
    /// The page the actor already has open, or <see langword="null"/> if they have not used their
    /// session yet. Never launches a browser, which is what lets a synchronous assertion be built
    /// over it.
    /// </summary>
    /// <param name="actor">The actor.</param>
    public IPage? OpenPage(Actor actor) => Browser.Session(SessionName(actor))?.Page;

    /// <summary>The actor's session, started on first use.</summary>
    /// <param name="actor">The actor whose session it is.</param>
    public Task<BrowserSession> SessionAsync(Actor actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return Browser.StartAsync(SessionName(actor));
    }

    /// <summary>The page the actor is on, opening their session if they have not used it yet.</summary>
    /// <param name="actor">The actor whose page it is.</param>
    public async Task<IPage> PageAsync(Actor actor) =>
        (await SessionAsync(actor).ConfigureAwait(false)).Page;
}
