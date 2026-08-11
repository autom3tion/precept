using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Sample.Tests.Pages;

/// <summary>
/// How page objects reach the browser. Nothing here takes a <see cref="BrowserSession"/> in its
/// constructor: the session is created per test, on first use, and creating it is asynchronous — so
/// it is asked for when a page object actually needs it rather than injected.
/// </summary>
public interface IPageContext
{
    /// <summary>The current test's page, created on first use.</summary>
    Task<IPage> PageAsync();
}

/// <summary>Holds no state of its own, which is what makes it safe to register as a singleton.</summary>
internal sealed class PageContext : IPageContext
{
    public Task<IPage> PageAsync() => Browser.PageAsync();
}

/// <summary>
/// The sign-in page, as a page object. It is registered in <c>SampleStartup</c> and reaches step
/// definitions by constructor injection, which works because Precept bridges its container into
/// Reqnroll's.
/// </summary>
public sealed class SignInPage(IPageContext context)
{
    public async Task OpenAsync()
    {
        var page = await context.PageAsync();
        await page.GotoAsync("/");
    }

    public async Task SignInAsync(string username, string password)
    {
        var page = await context.PageAsync();

        await page.FillAsync("#username", username);
        await page.FillAsync("#password", password);
        await page.ClickAsync("#submit");
    }

    public async Task<string> HeadingAsync() => await (await context.PageAsync()).InnerTextAsync("#heading");

    public async Task<string> ResultAsync()
    {
        var page = await context.PageAsync();

        // Wait rather than read immediately: the result is written by a click handler.
        await page.WaitForSelectorAsync("#result", new PageWaitForSelectorOptions { State = WaitForSelectorState.Attached });
        return await page.InnerTextAsync("#result");
    }
}
