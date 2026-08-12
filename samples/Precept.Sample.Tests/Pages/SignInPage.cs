using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Sample.Tests.Pages;

/// <summary>
/// The sign-in page, as a page object. It is registered in <c>SampleStartup</c> and reaches step
/// definitions by constructor injection, which works because Precept bridges its container into
/// Reqnroll's.
/// </summary>
/// <remarks>
/// The dependency is an <see cref="IPageContext"/> rather than an <see cref="IPage"/>: the page is
/// read from it per use, so a scenario that moves to another tab only has to assign
/// <see cref="IPageContext.Page"/> for this object to follow. Taking the concrete
/// <see cref="PageContext"/> works the same — both resolve to one instance per test.
/// </remarks>
public sealed class SignInPage(IPageContext context)
{
    /// <summary>
    /// Page objects expose locators rather than text. A locator is a query, not a snapshot, so the
    /// assertion that receives it can retry against the live page — which is why nothing here waits
    /// for the result the click handler writes.
    /// </summary>
    public ILocator Heading => context.Page.Locator("#heading");

    /// <inheritdoc cref="Heading"/>
    public ILocator Result => context.Page.Locator("#result");

    public Task OpenAsync() => context.Page.GotoAsync("/");

    public async Task SignInAsync(string username, string password)
    {
        await context.Page.FillAsync("#username", username);
        await context.Page.FillAsync("#password", password);
        await context.Page.ClickAsync("#submit");
    }
}
