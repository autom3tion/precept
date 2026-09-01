using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// The page a page object drives. Injected into page objects instead of an <see cref="IPage"/>, so
/// that a test which moves to another tab — or to another signed-in user — can point them all at it
/// by assigning <see cref="Page"/>.
/// </summary>
/// <remarks>
/// <para>
/// Registered by <c>AddPreceptWeb()</c> with a scoped lifetime — one per test, and one per retry
/// attempt — under both this interface and <see cref="PageContext"/>, which resolve to the same
/// instance. Take whichever suits: the interface where a page object is to be unit tested against a
/// substitute, the class where the indirection buys nothing.
/// </para>
/// <para>
/// Read <see cref="Page"/> where you use it rather than copying it into a field at construction. A
/// locator built from a stored page still points at the tab that page was, which is exactly the
/// staleness this type exists to avoid.
/// </para>
/// <para>
/// One per test, deliberately: the page objects of a test move together, which is what makes
/// switching tabs — and switching between two <see cref="BrowserSession"/>s — an assignment rather
/// than a second set of objects to keep track of. What it cannot express is two users acting at the
/// same moment, since one property points at one page.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// public sealed class SignInPage(IPageContext context)
/// {
///     public ILocator Heading => context.Page.Locator("#heading");
///
///     public Task OpenAsync() => context.Page.GotoAsync("/");
/// }
/// </code>
/// </example>
public interface IPageContext
{
    /// <summary>
    /// The page in play. Defaults to the one the test's default session opened; assign to it to move
    /// every page object holding this context onto another tab, or onto another session's page.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No browser session has been started for this test, and none was assigned.
    /// </exception>
    /// <example>
    /// <code>
    /// var popup = await context.Page.RunAndWaitForPopupAsync(() => context.Page.ClickAsync("#invoice"));
    /// context.Page = popup;
    ///
    /// // Or onto another signed-in user, for as long as the scenario is acting as them.
    /// context.Page = (await Browser.StartAsync("bob")).Page;
    /// </code>
    /// </example>
    IPage Page { get; set; }

    /// <summary>
    /// The browser context behind <see cref="Page"/>: cookies, storage, and where a further tab is
    /// opened from.
    /// </summary>
    IBrowserContext Context { get; }

    /// <summary>Opens another tab in the same browser context and makes it the current page.</summary>
    Task<IPage> NewPageAsync();
}

/// <inheritdoc cref="IPageContext"/>
public sealed class PageContext : IPageContext
{
    private IPage? _page;

    /// <inheritdoc />
    public IPage Page
    {
        get => _page ??= (Browser.Current ?? throw new InvalidOperationException(Unstarted())).Page;

        set => _page = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <inheritdoc />
    public IBrowserContext Context => Page.Context;

    /// <inheritdoc />
    public async Task<IPage> NewPageAsync() => Page = await Context.NewPageAsync().ConfigureAwait(false);

    /// <remarks>
    /// The named sessions are listed when there are any. Reaching this with two users already signed
    /// in is not a test that forgot to open a browser — it is one that never said which of them its
    /// page objects are for, and the two want different sentences.
    /// </remarks>
    private static string Unstarted()
    {
        var open = BrowserSession.Names();

        var message =
            "No browser session has been started for this test. Call Browser.StartAsync() from a " +
            "[BeforeTest] hook, a Reqnroll [BeforeScenario] hook, or the step that opens the page — " +
            "or assign PageContext.Page yourself.";

        return open.Count == 0
            ? message
            : $"{message} This test has started {string.Join(" and ", open.Select(name => $"'{name}'"))}, " +
              "which the injected context does not follow until it is pointed at one: " +
              "context.Page = (await Browser.StartAsync(\"bob\")).Page.";
    }
}
