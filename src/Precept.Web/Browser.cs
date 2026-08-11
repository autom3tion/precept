using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// The entry point step definitions use to reach the browser. Everything is scoped to the running
/// test, so parallel scenarios never share a page.
/// </summary>
/// <example>
/// <code>
/// [When("I sign in as {string}")]
/// public async Task WhenISignIn(string user)
/// {
///     var page = await Browser.PageAsync();
///     await page.FillAsync("#user", user);
///     await page.ClickAsync("#submit");
/// }
/// </code>
/// </example>
public static class Browser
{
    /// <summary>The current test's browser session, created on first use.</summary>
    public static Task<BrowserSession> CurrentAsync() => BrowserSession.CurrentAsync();

    /// <summary>The current test's page, created on first use.</summary>
    public static async Task<IPage> PageAsync() => (await BrowserSession.CurrentAsync().ConfigureAwait(false)).Page;

    /// <summary>
    /// Navigates to <paramref name="url"/>. A relative path is resolved against
    /// <see cref="PreceptWebSettings.BaseUrl"/>.
    /// </summary>
    public static async Task<IPage> GoToAsync(string url)
    {
        var page = await PageAsync().ConfigureAwait(false);
        await page.GotoAsync(url).ConfigureAwait(false);
        PreceptTestContext.Current?.Log($"Navigated to {page.Url}");
        return page;
    }

    /// <summary>Takes a screenshot and attaches it to the current test.</summary>
    public static async Task<string> ScreenshotAsync(string fileName = "screenshot.png") =>
        await (await CurrentAsync().ConfigureAwait(false)).CaptureScreenshotAsync(fileName).ConfigureAwait(false);
}

/// <summary>Registers the web module.</summary>
public static class PreceptWebServiceCollectionExtensions
{
    /// <summary>
    /// Adds Playwright-backed browser automation. Call this from your <see cref="IPreceptStartup"/>.
    /// </summary>
    /// <example>
    /// <code>
    /// public void ConfigureServices(IServiceCollection services, PreceptSettings settings) =>
    ///     services.AddPreceptWeb();
    /// </code>
    /// </example>
    public static IServiceCollection AddPreceptWeb(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<BrowserFactory>();
        return services;
    }
}
