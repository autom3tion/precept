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

            var (engine, channel) = _settings.ResolveEngine();

            var options = new BrowserTypeLaunchOptions
            {
                Headless = _settings.Headless,
                Timeout = _settings.TimeoutMilliseconds > 0 ? _settings.TimeoutMilliseconds : 30_000,
                SlowMo = _settings.SlowMoMilliseconds > 0 ? _settings.SlowMoMilliseconds : null,
                Channel = channel,
                Proxy = _settings.ResolveProxy(),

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

            var browserType = SelectBrowserType(_playwright, engine);

            if (_settings.InstallBrowsers is PreceptBrowserInstall.Always)
            {
                await InstallAsync(_settings.InstallTarget()).ConfigureAwait(false);
            }

            _browser = await LaunchAsync(browserType, options).ConfigureAwait(false);

            return _browser;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Fresh context options carrying the configured <see cref="PreceptWebSettings.Device"/>'s
    /// emulation profile, or empty options when no device is named. Pair it with
    /// <see cref="PreceptWebSettings.ApplyTo"/> to open a context of your own the way the run's own
    /// contexts are opened.
    /// </summary>
    /// <remarks>
    /// A copy, never the registry's own instance: Playwright hands out one options object per device
    /// for the life of the process, and a context that filled in a base URL on it would be
    /// configuring every later context in the run.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The device is not one Playwright knows, or the browser has not been launched yet — the
    /// registry belongs to the driver, which <see cref="GetBrowserAsync"/> starts.
    /// </exception>
    public BrowserNewContextOptions NewContextOptions()
    {
        if (string.IsNullOrWhiteSpace(_settings.Device))
        {
            return new BrowserNewContextOptions();
        }

        var playwright = _playwright
            ?? throw new InvalidOperationException("The browser has not been launched, so Playwright's device registry is not available yet.");

        var name = _settings.Device.Trim();

        // Playwright's names are exact — "iPhone 15", "Desktop Safari" — and a settings file is
        // typed by hand, so a case that does not match is a typo worth surviving rather than a
        // different device.
        if (!playwright.Devices.TryGetValue(name, out var device))
        {
            device = playwright.Devices.FirstOrDefault(
                candidate => string.Equals(candidate.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
        }

        if (device is null)
        {
            throw new InvalidOperationException(
                $"'Web:Device' in {PreceptSettings.BaseFileName} is not a device Playwright knows: " +
                $"'{_settings.Device}'. The names are Playwright's own — 'iPhone 15', 'Pixel 7', " +
                "'iPad Mini landscape', 'Desktop Safari'.");
        }

        return new BrowserNewContextOptions(device);
    }

    /// <summary>
    /// Launches, and where the browser turns out not to be installed, installs it and launches
    /// again.
    /// </summary>
    /// <remarks>
    /// Off the failure rather than by checking first: there is no cheap way to ask Playwright
    /// whether a browser is present, and every run on a machine that has one would pay for the
    /// asking. The failure it recovers from happens once per run at most, under the same lock.
    /// </remarks>
    private async Task<IBrowser> LaunchAsync(IBrowserType browserType, BrowserTypeLaunchOptions options)
    {
        try
        {
            return await browserType.LaunchAsync(options).ConfigureAwait(false);
        }
        catch (PlaywrightException ex)
            when (_settings.InstallBrowsers is PreceptBrowserInstall.Auto && IsMissingBrowser(ex))
        {
            await InstallAsync(_settings.InstallTarget()).ConfigureAwait(false);
            return await browserType.LaunchAsync(options).ConfigureAwait(false);
        }
    }

    /// <remarks>
    /// <para>
    /// Playwright words a missing engine two ways — the executable it looked for, and the command it
    /// would like you to run — and a run only ever gets here off a launch that already failed, so
    /// matching loosely costs a wasted install at worst while matching tightly costs the feature.
    /// </para>
    /// <para>
    /// A missing <em>channel</em> — "Chromium distribution 'msedge' is not found at …" — is
    /// deliberately not matched. Installing an engine populates Playwright's own cache; installing a
    /// channel runs the vendor's installer against the machine, which is more than an unattended
    /// recovery from a failed launch should do on its own. Asking for it in so many words —
    /// <see cref="PreceptBrowserInstall.Always"/> — still installs the channel.
    /// </para>
    /// </remarks>
    private static bool IsMissingBrowser(PlaywrightException exception) =>
        exception.Message.Contains("Executable doesn't exist", StringComparison.OrdinalIgnoreCase)
        || exception.Message.Contains("run the following command to download", StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs <c>playwright install</c> for one browser, through the driver in the package.</summary>
    /// <remarks>
    /// <see cref="Program.RunWithResult"/> rather than <see cref="Program.Run"/>: the driver's output
    /// is captured instead of inherited, which is what lets a failed install be reported as an
    /// exception carrying what the driver said. Under <c>dotnet test</c> nobody is watching the
    /// console anyway. It blocks for as long as the download takes, so it goes on the thread pool
    /// rather than holding the caller's thread for a minute.
    /// </remarks>
    private static async Task InstallAsync(string target)
    {
        PreceptTestContext.Current?.Log(
            $"Playwright's {target} is not installed; downloading it. Set 'Web:InstallBrowsers' to 'Never' to fail instead.");

        // Instantiated rather than called statically: Playwright's only static entry point is
        // Main, which inherits this process's stdio and hands back nothing but an exit code.
        var result = await Task.Run(() => new Program().RunWithResult(["install", target])).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            var output = string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError;

            throw new InvalidOperationException(
                $"Installing Playwright's {target} failed with exit code {result.ExitCode}. " +
                $"Run it by hand to see why: 'pwsh <output>/playwright.ps1 install {target}'." +
                Environment.NewLine + output);
        }

        PreceptTestContext.Current?.Log($"Playwright's {target} is installed.");
    }

    private static IBrowserType SelectBrowserType(IPlaywright playwright, string engine) => engine switch
    {
        "firefox" => playwright.Firefox,
        "webkit" => playwright.Webkit,
        _ => playwright.Chromium,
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
