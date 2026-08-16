using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// The entry point step definitions use to reach the browser. Everything is scoped to the running
/// test, so parallel scenarios never share a page.
/// </summary>
/// <remarks>
/// A session is never started for you. The suite decides which tests pay for a browser, normally
/// with a tagged hook that calls <see cref="StartAsync"/>; any of the members here that need a page
/// start one on first use, so a test that only navigates need not say so twice.
/// </remarks>
/// <example>
/// <code>
/// [Binding]
/// public class BrowserHooks
/// {
///     [BeforeScenario("@web")]
///     public Task StartBrowser() => Browser.StartAsync();
/// }
/// </code>
/// </example>
public static class Browser
{
    /// <summary>
    /// Starts this test's browser session, or returns the one it already has. Calling it more than
    /// once in a test is harmless, which is what lets a hook start the session and a step keep
    /// working when no hook did.
    /// </summary>
    public static Task<BrowserSession> StartAsync() => BrowserSession.CurrentAsync();

    /// <summary>
    /// The session this test started, or <see langword="null"/> if it has not started one. Unlike
    /// <see cref="StartAsync"/> this never launches a browser.
    /// </summary>
    public static BrowserSession? Current => BrowserSession.Current;

    /// <summary>
    /// The page this test's session opened, created on first use. This is the session's own page and
    /// not <see cref="PageContext.Page"/>, which a test may have pointed at another tab.
    /// </summary>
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
        await (await StartAsync().ConfigureAwait(false)).CaptureScreenshotAsync(fileName).ConfigureAwait(false);
}

/// <summary>Registers the web module.</summary>
public static class PreceptWebServiceCollectionExtensions
{
    /// <summary>
    /// Adds Playwright-backed browser automation, binding <see cref="PreceptWebSettings"/> from the
    /// <c>Web</c> section. Call this from your <see cref="IPreceptStartup"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">
    /// Optional overrides applied after the section is bound — typically a base address the startup
    /// only learns at run time, such as the port a stub or a container came up on.
    /// </param>
    /// <example>
    /// <code>
    /// public void ConfigureServices(IServiceCollection services, PreceptSettings settings) =>
    ///     services.AddPreceptWeb();
    /// </code>
    /// </example>
    public static IServiceCollection AddPreceptWeb(
        this IServiceCollection services,
        Action<PreceptWebSettings>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddPreceptSettings<PreceptWebSettings>(configure: configure);
        services.AddSingleton<BrowserFactory>();

        // Scoped, so a page object injected with it follows the test it was built for and is
        // rebuilt for the next one — and for the next retry attempt. The interface forwards to the
        // same instance rather than registering its own: two page objects in one test that took
        // different sides of it would otherwise hold different pages, and switching tabs would move
        // only half of them.
        services.AddScoped<PageContext>();
        services.AddScoped<IPageContext>(services => services.GetRequiredService<PageContext>());
        return services;
    }
}
