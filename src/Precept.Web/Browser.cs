using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// The entry point step definitions use to reach the browser. Everything is scoped to the running
/// test, so parallel scenarios never share a page.
/// </summary>
/// <remarks>
/// <para>
/// A session is never started for you. The suite decides which tests pay for a browser, normally
/// with a tagged hook that calls <see cref="StartAsync"/>; any of the members here that need a page
/// start one on first use, so a test that only navigates need not say so twice.
/// </para>
/// <para>
/// Every member takes an optional session name. Unnamed is the test's own session and is what a
/// suite with one user ever needs; a name opens a second, isolated session in the same browser —
/// its own cookies and its own storage — which is how one scenario drives two signed-in users.
/// </para>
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
    /// <param name="session">
    /// The session's name, and the identity it starts as — a session named <c>admin</c> begins from
    /// whatever <see cref="BrowserSession.SaveStorageStateAsync(string?)"/> last saved under that name.
    /// Omitted, it is the test's default session.
    /// </param>
    /// <example>
    /// <code>
    /// var alice = await Browser.StartAsync("alice");
    /// var bob = await Browser.StartAsync("bob");
    ///
    /// await alice.Page.GetByRole(AriaRole.Button, new() { Name = "Share" }).ClickAsync();
    /// await Assert.That(bob.Page.GetByText("Alice shared a document")).ToBeVisibleAsync();
    /// </code>
    /// </example>
    public static Task<BrowserSession> StartAsync(string? session = null) =>
        BrowserSession.CurrentAsync(Name(session));

    /// <summary>
    /// The session this test started, or <see langword="null"/> if it has not started one. Unlike
    /// <see cref="StartAsync"/> this never launches a browser.
    /// </summary>
    public static BrowserSession? Current => BrowserSession.Current();

    /// <inheritdoc cref="Current"/>
    /// <param name="session">The session's name.</param>
    public static BrowserSession? Session(string session) => BrowserSession.Current(Name(session));

    /// <summary>
    /// The page this test's session opened, created on first use. This is the session's own page and
    /// not <see cref="PageContext.Page"/>, which a test may have pointed at another tab.
    /// </summary>
    /// <param name="session">The session's name. Omitted, the test's default session.</param>
    public static async Task<IPage> PageAsync(string? session = null) =>
        (await BrowserSession.CurrentAsync(Name(session)).ConfigureAwait(false)).Page;

    /// <summary>
    /// Navigates to <paramref name="url"/>. A relative path is resolved against
    /// <see cref="PreceptWebSettings.BaseUrl"/>.
    /// </summary>
    /// <param name="url">Where to go.</param>
    /// <param name="session">The session's name. Omitted, the test's default session.</param>
    public static async Task<IPage> GoToAsync(string url, string? session = null)
    {
        var page = await PageAsync(session).ConfigureAwait(false);
        await page.GotoAsync(url).ConfigureAwait(false);
        PreceptTestContext.Current?.Log($"Navigated to {page.Url}");
        return page;
    }

    /// <summary>
    /// Saves the session's cookies and local storage as the identity it is named after, so later
    /// sessions of that name begin signed in.
    /// </summary>
    /// <param name="session">The session's name. Omitted, the test's default session.</param>
    /// <remarks>
    /// Signing in once for the whole run belongs in <see cref="IPreceptStartup.BeforeRunAsync"/>,
    /// which has no test and so cannot use this — see
    /// <see cref="BrowserFactory.NewSessionAsync"/>. This is for a suite that establishes an identity
    /// from inside a test and wants the rest of the run to have it.
    /// </remarks>
    public static async Task<string> SaveStorageStateAsync(string? session = null) =>
        await (await BrowserSession.CurrentAsync(Name(session)).ConfigureAwait(false))
            .SaveStorageStateAsync().ConfigureAwait(false);

    /// <summary>
    /// A session name, trimmed, with unset and blank both meaning the default session — so that a
    /// name read out of a Gherkin table cannot open a second session by carrying a space.
    /// </summary>
    private static string Name(string? session) => session?.Trim() ?? string.Empty;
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
        // Built here rather than by its public constructor so it knows whether the run is on a build
        // agent, which decides whether KeepStorageStates' Auto writes anything to disk.
        services.AddSingleton(provider => new BrowserFactory(
            provider.GetRequiredService<PreceptWebSettings>(),
            provider.GetService<PreceptSettings>()?.IsContinuousIntegration,
            AppContext.BaseDirectory));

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
