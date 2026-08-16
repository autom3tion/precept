using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// Owns the expensive, run-wide Playwright objects. Launching a browser costs hundreds of
/// milliseconds, so one browser is shared by the whole run while each test still gets its own
/// isolated context.
/// </summary>
public sealed class BrowserFactory : IAsyncDisposable
{
    private readonly PreceptWebSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public BrowserFactory(PreceptWebSettings settings) => _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    /// <summary>The settings this factory was built with.</summary>
    public PreceptWebSettings Settings => _settings;

    /// <summary>Launches the browser on first use and reuses it afterwards.</summary>
    public async Task<IBrowser> GetBrowserAsync()
    {
        if (_browser is not null)
        {
            return _browser;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_browser is not null)
            {
                return _browser;
            }

            _playwright = await Playwright.CreateAsync().ConfigureAwait(false);

            var options = new BrowserTypeLaunchOptions
            {
                Headless = _settings.Headless,
                Timeout = _settings.TimeoutMilliseconds > 0 ? _settings.TimeoutMilliseconds : 30_000,
                SlowMo = _settings.SlowMoMilliseconds > 0 ? _settings.SlowMoMilliseconds : null,

                // Left null rather than empty when nothing was configured: Playwright only appends
                // to its own default switches when Args is set, and null is the shape that says
                // "nothing to add" without depending on how it treats an empty sequence.
                Args = _settings.ParseArgs() is { Count: > 0 } args ? args : null,
            };

            // Qualified: unqualified "Assertions" now resolves to Precept's own namespace. This
            // only matters for tests that call Playwright's Expect() directly — the assertions in
            // WebAssertions pass their timeout explicitly.
            Microsoft.Playwright.Assertions.SetDefaultExpectTimeout(_settings.AssertionTimeoutMilliseconds > 0
                ? _settings.AssertionTimeoutMilliseconds
                : 5_000);

            _browser = await SelectBrowserType(_playwright, _settings.Browser)
                .LaunchAsync(options)
                .ConfigureAwait(false);

            return _browser;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static IBrowserType SelectBrowserType(IPlaywright playwright, string name) => name?.ToLowerInvariant() switch
    {
        "chromium" or "chrome" or "edge" or null or "" => playwright.Chromium,
        "firefox" => playwright.Firefox,
        "webkit" or "safari" => playwright.Webkit,
        _ => throw new ArgumentException(
            $"Unknown browser '{name}'. Use 'chromium', 'firefox' or 'webkit'.", nameof(name)),
    };

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.CloseAsync().ConfigureAwait(false);
            _browser = null;
        }

        _playwright?.Dispose();
        _playwright = null;
        _gate.Dispose();
    }
}
