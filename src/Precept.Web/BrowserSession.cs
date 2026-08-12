using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// One test's browser session: its own context, cookies, storage and page. Disposing it captures
/// whatever diagnostics the settings ask for, then tears the context down.
/// </summary>
/// <remarks>
/// Obtain one with <see cref="Browser.StartAsync"/> rather than constructing it; that keeps a
/// single session per test and registers it for automatic cleanup.
/// </remarks>
public sealed class BrowserSession : IAsyncDisposable
{
    private const string ContextKey = "precept.web.session";

    private readonly PreceptSettings _settings;
    private readonly PreceptTestContext _test;
    private readonly IBrowserContext _context;
    private readonly string? _tracePath;

    private bool _disposed;

    private BrowserSession(PreceptSettings settings, PreceptTestContext test, IBrowserContext context, IPage page, string? tracePath)
    {
        _settings = settings;
        _test = test;
        _context = context;
        _tracePath = tracePath;
        Page = page;
    }

    /// <summary>The page this test drives.</summary>
    public IPage Page { get; }

    /// <summary>The isolated browser context backing <see cref="Page"/>.</summary>
    public IBrowserContext Context => _context;

    internal static async Task<BrowserSession> CreateAsync(BrowserFactory factory, PreceptSettings settings, PreceptTestContext test)
    {
        var browser = await factory.GetBrowserAsync().ConfigureAwait(false);

        var options = new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize
            {
                Width = settings.Web.ViewportWidth,
                Height = settings.Web.ViewportHeight,
            },
            BaseURL = string.IsNullOrWhiteSpace(settings.Web.BaseUrl) ? null : settings.Web.BaseUrl,
        };

        if (settings.Web.VideoOnFailure)
        {
            options.RecordVideoDir = Path.Combine(test.ArtifactDirectory, "video");
        }

        var context = await browser.NewContextAsync(options).ConfigureAwait(false);
        
        context.SetDefaultTimeout(settings.Web.TimeoutMilliseconds);
        context.SetDefaultNavigationTimeout(settings.Web.TimeoutMilliseconds);

        string? tracePath = null;
        if (settings.Web.TraceOnFailure)
        {
            tracePath = test.ArtifactPath("trace.zip");
            await context.Tracing.StartAsync(new TracingStartOptions
            {
                Screenshots = true,
                Snapshots = true,
                Sources = false,
                Title = test.DisplayName,
            }).ConfigureAwait(false);
        }

        var page = await context.NewPageAsync().ConfigureAwait(false);

        return new BrowserSession(settings, test, context, page, tracePath);
    }

    /// <summary>
    /// The session this test has already started, or <see langword="null"/> if it has not started
    /// one. Reading it never launches a browser, which is what lets a page object resolve the page
    /// synchronously — see <see cref="PageContext"/>.
    /// </summary>
    internal static BrowserSession? Current => PreceptTestContext.Current?.Get<BrowserSession>(ContextKey);

    /// <summary>
    /// Returns the session for the current test, creating it on first use. Every call within one
    /// test hands back the same session.
    /// </summary>
    internal static async Task<BrowserSession> CurrentAsync()
    {
        var test = PreceptTestContext.Current
            ?? throw new InvalidOperationException(
                "No test is running. Precept.Web can only be used from inside a test, step or scenario hook.");

        if (test.Get<BrowserSession>(ContextKey) is { } existing)
        {
            return existing;
        }

        var factory = test.Services.GetService(typeof(BrowserFactory)) as BrowserFactory
            ?? throw new InvalidOperationException(
                "Precept.Web is not registered. Call services.AddPreceptWeb(settings) from your IPreceptStartup.");

        var settings = test.Services.GetService(typeof(PreceptSettings)) as PreceptSettings
            ?? throw new InvalidOperationException("PreceptSettings is not registered.");

        var session = await CreateAsync(factory, settings, test).ConfigureAwait(false);

        test.Set(ContextKey, session);
        test.RegisterForDisposal(session);
        return session;
    }

    /// <summary>Takes a screenshot and attaches it to the current test.</summary>
    public async Task<string> CaptureScreenshotAsync(string fileName = "screenshot.png")
    {
        // Callers name screenshots after the step or the scenario that took them, which is how a
        // colon or a quote ends up in a file name. AttachAsync already sanitizes; this went
        // straight to Playwright, which wrote the file under whatever name the platform made of it.
        var path = _test.ArtifactPath(fileName);
        await Page.ScreenshotAsync(new PageScreenshotOptions { Path = path, FullPage = true }).ConfigureAwait(false);
        _test.AddArtifact(path, "Screenshot");
        return path;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var failed = _test.Outcome is PreceptOutcome.Failed;

        try
        {
            if (failed && _settings.Web.ScreenshotOnFailure)
            {
                await CaptureScreenshotAsync("failure.png").ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _test.Log($"Capturing the failure screenshot failed: {ex.Message}");
        }

        try
        {
            if (_tracePath is not null)
            {
                // Stopping with a path writes the trace; without one it is discarded. Only keep
                // traces for failures, otherwise a large suite fills the disk with noise.
                await _context.Tracing.StopAsync(new TracingStopOptions
                {
                    Path = failed ? _tracePath : null,
                }).ConfigureAwait(false);

                if (failed)
                {
                    _test.AddArtifact(_tracePath, "Playwright trace");
                }
            }
        }
        catch (Exception ex)
        {
            _test.Log($"Stopping the Playwright trace failed: {ex.Message}");
        }

        var video = failed && _settings.Web.VideoOnFailure ? Page.Video : null;

        await _context.CloseAsync().ConfigureAwait(false);

        try
        {
            if (video is not null)
            {
                // The video file only exists once the context has closed.
                _test.AddArtifact(await video.PathAsync().ConfigureAwait(false), "Video");
            }
        }
        catch (Exception ex)
        {
            _test.Log($"Attaching the video failed: {ex.Message}");
        }
    }
}
