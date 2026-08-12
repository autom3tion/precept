using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// The page a page object drives. Injected into page objects instead of an <see cref="IPage"/>, so
/// that a test which moves to another tab can point them all at it by assigning <see cref="Page"/>.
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
    /// The page in play. Defaults to the one the test's session opened; assign to it to move every
    /// page object holding this context onto another tab.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// No browser session has been started for this test, and none was assigned.
    /// </exception>
    /// <example>
    /// <code>
    /// var popup = await context.Page.RunAndWaitForPopupAsync(() => context.Page.ClickAsync("#invoice"));
    /// context.Page = popup;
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
        get => _page ??= (Browser.Current ?? throw new InvalidOperationException(
                "No browser session has been started for this test. Call Browser.StartAsync() from a " +
                "[BeforeTest] hook, a Reqnroll [BeforeScenario] hook, or the step that opens the page — " +
                "or assign PageContext.Page yourself."))
            .Page;

        set => _page = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <inheritdoc />
    public IBrowserContext Context => Page.Context;

    /// <inheritdoc />
    public async Task<IPage> NewPageAsync() => Page = await Context.NewPageAsync().ConfigureAwait(false);
}
