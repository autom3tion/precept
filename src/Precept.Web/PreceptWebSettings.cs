namespace Precept.Web;

/// <summary>
/// Browser automation settings, bound from the <c>Web</c> section of <c>precept.json</c>.
/// </summary>
/// <remarks>
/// Registered by <see cref="PreceptWebServiceCollectionExtensions.AddPreceptWeb"/>, so a project
/// that has not taken up the module has no browser settings to configure and none to get wrong.
/// Take it by constructor injection to read the same values the module does.
/// </remarks>
/// <example>
/// <code>
/// {
///   "Web": { "BaseUrl": "https://staging.example.com", "Browser": "firefox", "Headless": false }
/// }
/// </code>
/// </example>
public sealed class PreceptWebSettings
{
    /// <summary>Base address that relative navigations are resolved against.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Browser engine: <c>chromium</c>, <c>firefox</c> or <c>webkit</c>.</summary>
    public string Browser { get; set; } = "chromium";

    /// <summary>Run without a visible browser window.</summary>
    public bool Headless { get; set; } = true;

    /// <summary>
    /// How long a web-first assertion — <c>Assert.That(locator).ToBeVisibleAsync()</c> — retries
    /// before failing, in milliseconds. Separate from <see cref="TimeoutMilliseconds"/> on purpose:
    /// an action waiting half a minute for an element is patience, an assertion doing the same is a
    /// suite that takes half a minute to tell you what is broken.
    /// </summary>
    public int AssertionTimeoutMilliseconds { get; set; } = 5_000;

    /// <summary>Slow each Playwright operation down by this many milliseconds, for debugging.</summary>
    public int SlowMoMilliseconds { get; set; }

    /// <summary>Default timeout for element and navigation waits, in milliseconds.</summary>
    public int TimeoutMilliseconds { get; set; } = 30_000;

    /// <summary>Viewport width in pixels.</summary>
    public int ViewportWidth { get; set; } = 1280;

    /// <summary>Viewport height in pixels.</summary>
    public int ViewportHeight { get; set; } = 800;

    /// <summary>Capture a screenshot when a test fails.</summary>
    public bool ScreenshotOnFailure { get; set; } = true;

    /// <summary>Record a Playwright trace; attached to the test when it fails.</summary>
    public bool TraceOnFailure { get; set; } = true;

    /// <summary>Record a video of each test; attached when it fails.</summary>
    public bool VideoOnFailure { get; set; }
}
