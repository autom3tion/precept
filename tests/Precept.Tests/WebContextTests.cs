using Microsoft.Extensions.Configuration;
using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Tests;

/// <summary>
/// Covers what a browser context and a browser launch are built from: which engine and channel
/// <see cref="PreceptWebSettings.ResolveEngine"/> makes of a browser name, and what
/// <see cref="PreceptWebSettings.ApplyTo"/> puts on the options a context is opened with.
/// </summary>
/// <remarks>
/// None of this launches anything. The options object is Playwright's own type but is inert until a
/// context is opened from it, which is what lets the precedence rules — a device against a
/// resolution against two numbers — be asserted without a browser on the machine. The rules are
/// worth asserting precisely because their effect is otherwise only visible in a screenshot taken
/// after the run.
/// </remarks>
[TestSuite("Web context")]
[TestCategory("unit")]
public class WebContextTests
{
    [Test("An engine name is the engine, with no channel")]
    public void EnginesResolveToThemselves()
    {
        Check.Equal(("chromium", (string?)null), Engine("chromium"), "chromium");
        Check.Equal(("firefox", (string?)null), Engine("firefox"), "firefox");
        Check.Equal(("webkit", (string?)null), Engine("webkit"), "webkit");
        Check.Equal(("webkit", (string?)null), Engine("safari"), "safari, which is what people call WebKit");
        Check.Equal(("chromium", (string?)null), Engine(null), "unset, which a project that never set it has");
        Check.Equal(("chromium", (string?)null), Engine(" Chromium "), "however it was typed");
    }

    [Test("A browser named as a channel launches Chromium against that installation")]
    public void ChannelsResolveToChromium()
    {
        // The case this exists for: 'edge' used to fold onto Playwright's own Chromium silently, so
        // a suite that asked for Edge was tested in something else and had no way to find out.
        Check.Equal(("chromium", (string?)"msedge"), Engine("edge"), "Edge, spelled the way a consumer says it");
        Check.Equal(("chromium", (string?)"msedge"), Engine("msedge"), "and the way Playwright does");
        Check.Equal(("chromium", (string?)"chrome"), Engine("chrome"), "Chrome");
        Check.Equal(("chromium", (string?)"chrome-beta"), Engine("chrome-beta"), "and a pre-release channel");
        Check.Equal(("chromium", (string?)"msedge-dev"), Engine("edge-dev"), "including Edge's, translated");
    }

    [Test("An explicit channel wins over the one the browser name implied")]
    public void ExplicitChannelWins()
    {
        // How a pipeline moves an otherwise unchanged suite onto the agent's own browser.
        Check.Equal(("chromium", (string?)"msedge"), Engine("chromium", "msedge"), "over no channel at all");
        Check.Equal(("chromium", (string?)"chrome"), Engine("edge", "chrome"), "and over an implied one");
    }

    [Test("A browser that is neither an engine nor a channel is reported against the settings key")]
    public void UnknownBrowserThrows()
    {
        var error = Check.Throws<InvalidOperationException>(
            () => Engine("internet-explorer"),
            "Playwright's own failure would name a browser the consumer will not find in their settings file");

        Check.Contains("Web:Browser", error.Message, "the key names where the fix goes");
        Check.Contains("precept.json", error.Message, "and the file it is in");
        Check.Contains("chromium", error.Message, "and what it could have said");
    }

    [Test("The install target follows whichever browser is actually launched")]
    public void InstallTargetFollowsTheChannel()
    {
        // The two install different things: an engine is Playwright's own build downloaded into its
        // cache, a channel is the vendor's browser installed on the machine.
        Check.Equal("chromium", Settings("chromium").InstallTarget(), "the engine when no channel is in play");
        Check.Equal("firefox", Settings("firefox").InstallTarget(), "whichever engine that is");
        Check.Equal("msedge", Settings("edge").InstallTarget(), "and the channel when one is");
    }

    [Test("Installing is automatic unless a project says otherwise")]
    public void InstallDefaultsToAuto() =>
        Check.Equal(
            PreceptBrowserInstall.Auto,
            new PreceptWebSettings().InstallBrowsers,
            "a new machine and a fresh agent image should not need a separate step to run a web test");

    [Test("With no device the viewport is the settings' own")]
    public void ViewportFromSettings()
    {
        var options = Apply(new PreceptWebSettings { Resolution = "1080p" });

        Check.Equal(1920, options.ViewportSize!.Width, "the named resolution");
        Check.Equal(1080, options.ViewportSize.Height, "in both directions");
    }

    [Test("A device's viewport survives the settings' defaults")]
    public void DeviceViewportSurvivesTheDefaults()
    {
        // The numbers have defaults, and a default cannot be told apart from a deliberate 1280x800 —
        // so a device, which is the more specific description of the two, keeps its own size.
        var options = Apply(new PreceptWebSettings(), Device(393, 852));

        Check.Equal(393, options.ViewportSize!.Width, "the phone's width, not 1280");
        Check.Equal(852, options.ViewportSize.Height, "nor 800");
    }

    [Test("A named resolution outranks a device's viewport")]
    public void ResolutionOutranksTheDevice()
    {
        // Same precedence the resolution has over the numbers, and for the same reason: an overlay
        // or a pipeline variable naming one cannot clear a device it cannot see.
        var options = Apply(new PreceptWebSettings { Resolution = "1366x768" }, Device(393, 852));

        Check.Equal(1366, options.ViewportSize!.Width, "the resolution wins");
        Check.Equal(768, options.ViewportSize.Height, "outright");
    }

    [Test("A device's own emulation is left alone by settings that say nothing")]
    public void DeviceEmulationSurvives()
    {
        var device = Device(393, 852);
        device.UserAgent = "Mozilla/5.0 (iPhone)";
        device.HasTouch = true;

        var options = Apply(new PreceptWebSettings(), device);

        Check.Equal("Mozilla/5.0 (iPhone)", options.UserAgent!, "the device's user agent, which is half of what makes the emulation convincing");
        Check.True(options.HasTouch!.Value, "and its touch support");
    }

    [Test("A configured user agent overrides the device's")]
    public void UserAgentOverridesTheDevice()
    {
        var device = Device(393, 852);
        device.UserAgent = "Mozilla/5.0 (iPhone)";

        Check.Equal("suite/1.0", Apply(new PreceptWebSettings { UserAgent = "suite/1.0" }, device).UserAgent!, "the setting is the more deliberate of the two");
    }

    [Test("The environment's own settings reach the context")]
    public void EnvironmentSettingsAreApplied()
    {
        var options = Apply(new PreceptWebSettings
        {
            BaseUrl = "https://staging.example.com",
            Locale = "de-DE",
            TimezoneId = "Europe/Berlin",
            IgnoreHttpsErrors = true,
        });

        Check.Equal("https://staging.example.com", options.BaseURL!, "the base address relative navigation resolves against");
        Check.Equal("de-DE", options.Locale!, "the locale, which decides how the page formats a date");
        Check.Equal("Europe/Berlin", options.TimezoneId!, "and the time zone, which decides which date it is");
        Check.True(options.IgnoreHTTPSErrors!.Value, "and whether a self-signed certificate stops the suite at the door");
    }

    [Test("Nothing configured leaves the option unset rather than blank")]
    public void UnsetStaysUnset()
    {
        var options = Apply(new PreceptWebSettings { BaseUrl = "  " });

        Check.True(options.BaseURL is null, "a blank base URL is nothing set, not an empty address to resolve against");
        Check.True(options.Locale is null, "the locale is the machine's");
        Check.True(options.HttpCredentials is null, "and no credentials are offered to anyone");
        Check.True(options.Permissions is null, "nor permissions granted in advance");
    }

    [Test("A colour scheme is understood in both spellings it is written in")]
    public void ColorSchemeIsParsed()
    {
        Check.Equal(ColorScheme.Dark, Apply(new PreceptWebSettings { ColorScheme = "dark" }).ColorScheme!.Value, "dark");
        Check.Equal(ColorScheme.Light, Apply(new PreceptWebSettings { ColorScheme = " Light " }).ColorScheme!.Value, "however it was typed");
        Check.Equal(ColorScheme.NoPreference, Apply(new PreceptWebSettings { ColorScheme = "no-preference" }).ColorScheme!.Value, "the CSS spelling");
        Check.Equal(ColorScheme.NoPreference, Apply(new PreceptWebSettings { ColorScheme = "NoPreference" }).ColorScheme!.Value, "and the enum's");
    }

    [Test("A colour scheme that is neither is reported against the settings key")]
    public void UnknownColorSchemeThrows()
    {
        var error = Check.Throws<InvalidOperationException>(
            () => Apply(new PreceptWebSettings { ColorScheme = "sepia" }),
            "a scheme quietly ignored shows up as the suite asserting one theme's colours against the other");

        Check.Contains("Web:ColorScheme", error.Message, "the key names where the fix goes");
        Check.Contains("no-preference", error.Message, "and the values it could have been");
    }

    [Test("Basic authentication is offered only where a user name was given")]
    public void HttpCredentials()
    {
        var options = Apply(new PreceptWebSettings
        {
            HttpCredentials = new PreceptWebHttpCredentials
            {
                Username = "qa",
                Password = "secret",
                Origin = "https://staging.example.com",
            },
        });

        Check.Equal("qa", options.HttpCredentials!.Username, "the user name");
        Check.Equal("secret", options.HttpCredentials.Password, "the password");
        Check.Equal("https://staging.example.com", options.HttpCredentials.Origin!, "and the origin that keeps them from a third-party host the page loads from");

        var empty = Apply(new PreceptWebSettings { HttpCredentials = new PreceptWebHttpCredentials { Password = "secret" } });

        Check.True(empty.HttpCredentials is null, "a password with no user name is not a credential");
    }

    [Test("Several credentials reach Playwright in order, the single one last")]
    public void HttpCredentialsList()
    {
        var settings = new PreceptWebSettings
        {
            HttpCredentials = new PreceptWebHttpCredentials { Username = "fallback", Password = "f" },
        };
        settings.HttpCredentialsList.Add(new PreceptWebHttpCredentials { Username = "qa", Password = "secret", Origin = " https://staging.example.com " });
        settings.HttpCredentialsList.Add(new PreceptWebHttpCredentials { Password = "orphan" });
        settings.HttpCredentialsList.Add(new PreceptWebHttpCredentials { Username = "reports", Origin = "https://reports.example.com" });

        var options = Apply(settings);
        var list = options.HttpCredentialsList!.ToList();

        Check.True(options.HttpCredentials is null, "one property or the other is set, never both");
        Check.Equal(3, list.Count, "an entry with no user name is dropped");
        Check.Equal("qa", list[0].Username, "the list keeps the order it was written in, because the first match wins");
        Check.Equal("https://staging.example.com", list[0].Origin!, "with the origin trimmed");
        Check.Equal("reports", list[1].Username, "the next");
        Check.Equal(string.Empty, list[1].Password, "a missing password is an empty one");
        Check.Equal("fallback", list[2].Username, "and the single credential last: it has no origin, so first it would answer for every host");

        var single = Apply(new PreceptWebSettings { HttpCredentials = new PreceptWebHttpCredentials { Username = "qa" } });

        Check.True(single.HttpCredentialsList is null, "a suite with one credential hands Playwright what it always did");

        var unusable = new PreceptWebSettings();
        unusable.HttpCredentialsList.Add(new PreceptWebHttpCredentials { Password = "orphan" });
        var none = Apply(unusable);

        Check.True(none.HttpCredentials is null && none.HttpCredentialsList is null, "a list of nothing usable offers nothing");
    }

    [Test("Headers are added to the context's requests")]
    public void Headers()
    {
        var settings = new PreceptWebSettings();
        settings.Headers["X-Test-Run"] = "nightly";

        var headers = Apply(settings).ExtraHTTPHeaders!.ToDictionary(header => header.Key, header => header.Value);

        Check.Equal("nightly", headers["X-Test-Run"], "the header reaches the context");
        Check.True(Apply(new PreceptWebSettings()).ExtraHTTPHeaders is null, "and none configured adds nothing");
    }

    [Test("Permissions are split however they were separated")]
    public void PermissionsAreSplit()
    {
        var permissions = Apply(new PreceptWebSettings { Permissions = "clipboard-read, notifications  camera" }).Permissions!.ToList();

        Check.Equal(3, permissions.Count, "commas and spaces both separate, and a run of them is one separator");
        Check.Equal("clipboard-read", permissions[0], "the first");
        Check.Equal("camera", permissions[2], "and the last");
    }

    [Test("A position is granted the permission it needs to be read")]
    public void GeolocationGrantsItsPermission()
    {
        // Without the permission the page is refused the position rather than given it, and the
        // setting looks ignored — which is a worse afternoon than a setting that plainly did nothing.
        var options = Apply(new PreceptWebSettings { Geolocation = "51.5074,-0.1278" });

        Check.Equal(51.5074f, options.Geolocation!.Latitude, "the latitude");
        Check.Equal(-0.1278f, options.Geolocation.Longitude, "and the longitude, negative and west");
        Check.True(options.Permissions!.Contains("geolocation"), "and the permission it cannot be read without");
    }

    [Test("The geolocation permission is not granted twice")]
    public void GeolocationPermissionIsNotDuplicated()
    {
        var options = Apply(new PreceptWebSettings { Geolocation = "51.5,-0.1", Permissions = "geolocation camera" });

        Check.Equal(2, options.Permissions!.Count(), "the one already asked for is the one that was granted");
    }

    [Test("A position that is not a coordinate pair is reported against the settings key")]
    public void UnknownGeolocationThrows()
    {
        var error = Check.Throws<InvalidOperationException>(
            () => Apply(new PreceptWebSettings { Geolocation = "51,5074,-0,1278" }),
            "a decimal comma is how this is most often written and splits into four numbers, not two");

        Check.Contains("Web:Geolocation", error.Message, "the key names where the fix goes");
        Check.Contains("51.5074", error.Message, "and shows the separator it wanted");

        Check.Throws<InvalidOperationException>(() => Apply(new PreceptWebSettings { Geolocation = "91,0" }), "off the planet");
        Check.Throws<InvalidOperationException>(() => Apply(new PreceptWebSettings { Geolocation = "London" }), "a place, not a position");
    }

    [Test("A proxy is only a proxy once it has a server")]
    public void Proxy()
    {
        var proxy = new PreceptWebSettings
        {
            Proxy = new PreceptWebProxySettings { Server = " http://proxy.internal:8080 ", Bypass = "localhost,*.internal" },
        }.ResolveProxy();

        Check.Equal("http://proxy.internal:8080", proxy!.Server, "trimmed, as a hand-edited file leaves it");
        Check.Equal("localhost,*.internal", proxy.Bypass!, "with the hosts that are reached directly");
        Check.True(proxy.Username is null, "and no credentials where none were given");

        Check.True(
            new PreceptWebSettings { Proxy = new PreceptWebProxySettings { Bypass = "localhost" } }.ResolveProxy() is null,
            "a section carrying only a bypass list is nothing to launch behind");

        Check.True(new PreceptWebSettings().ResolveProxy() is null, "and no section at all is no proxy");
    }

    [Test("A navigation waits as long as an action unless it is told otherwise")]
    public void NavigationTimeout()
    {
        Check.Equal(30_000, new PreceptWebSettings().ResolveNavigationTimeout(), "unset, it is the action timeout's default");
        Check.Equal(
            12_000,
            new PreceptWebSettings { TimeoutMilliseconds = 12_000 }.ResolveNavigationTimeout(),
            "and follows that timeout when only it is changed");
        Check.Equal(
            90_000,
            new PreceptWebSettings { TimeoutMilliseconds = 10_000, NavigationTimeoutMilliseconds = 90_000 }.ResolveNavigationTimeout(),
            "a navigation timeout of its own wins");
        Check.Equal(
            0,
            new PreceptWebSettings { NavigationTimeoutMilliseconds = 0 }.ResolveNavigationTimeout(),
            "and 0 is no limit, as Playwright reads it, not 'unset'");
    }

    [Test("The shapes a settings file writes bind onto the settings class")]
    public void SectionBinds()
    {
        // The dictionary and the two nested sections are the shapes this module added, and each one
        // binds differently — a property with no setter, an object created on demand, an enum parsed
        // from a name. A settings file that carried them and bound none of them would look exactly
        // like a settings file that had never been read.
        var settings = Bind(
            ("Web:Browser", "edge"),
            ("Web:InstallBrowsers", "Never"),
            ("Web:Headers:X-Test-Run", "nightly"),
            ("Web:HttpCredentials:Username", "qa"),
            ("Web:HttpCredentials:Password", "secret"),
            ("Web:Proxy:Server", "http://proxy.internal:8080"),
            ("Web:HttpCredentialsList:0:Username", "qa"),
            ("Web:HttpCredentialsList:1:Username", "reports"),
            ("Web:HttpCredentialsList:1:Origin", "https://reports.example.com"),
            ("Web:VideoFps", "10"),
            ("Web:TraceAriaSnapshots", "true"),
            ("Web:IgnoreHttpsErrors", "true"));

        Check.Equal("edge", settings.Browser, "a plain string");
        Check.Equal(PreceptBrowserInstall.Never, settings.InstallBrowsers, "an enum, by name");
        Check.Equal("nightly", settings.Headers["X-Test-Run"], "a dictionary, which has no setter to bind through");
        Check.Equal("qa", settings.HttpCredentials!.Username!, "a nested section, created because the file had one");
        Check.Equal("http://proxy.internal:8080", settings.Proxy!.Server!, "and the other");
        Check.True(settings.IgnoreHttpsErrors, "a flag");
        Check.Equal(2, settings.HttpCredentialsList.Count, "an array, each element added to the list");
        Check.Equal("https://reports.example.com", settings.HttpCredentialsList[1].Origin!, "each element a section of its own");
        Check.Equal(10, settings.VideoFps!.Value, "a number that is absent unless written");
        Check.True(settings.TraceAriaSnapshots, "and a trace option");
    }

    [Test("A section the file never mentioned stays absent rather than empty")]
    public void UnmentionedSectionsStayNull()
    {
        var settings = Bind(("Web:Browser", "firefox"));

        Check.True(settings.HttpCredentials is null, "no credentials are offered where none were configured");
        Check.True(settings.Proxy is null, "and nothing is launched behind a proxy");
        Check.Equal(0, settings.Headers.Count, "nor are headers added");
        Check.Equal(0, settings.HttpCredentialsList.Count, "nor a list of credentials");
        Check.True(settings.VideoFps is null, "and the video keeps the frame rate Playwright chose");
    }

    private static PreceptWebSettings Bind(params (string Key, string Value)[] values) =>
        PreceptSettings.FromConfiguration(new ConfigurationBuilder()
                .AddInMemoryCollection(values.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)))
                .Build())
            .GetSection<PreceptWebSettings>();

    private static (string Engine, string? Channel) Engine(string? browser, string? channel = null) =>
        Settings(browser, channel).ResolveEngine();

    private static PreceptWebSettings Settings(string? browser, string? channel = null) =>
        new() { Browser = browser!, Channel = channel };

    private static BrowserNewContextOptions Apply(PreceptWebSettings settings, BrowserNewContextOptions? device = null)
    {
        var options = device ?? new BrowserNewContextOptions();
        settings.ApplyTo(options);
        return options;
    }

    /// <summary>Stands in for an entry of Playwright's device registry, which is one of these.</summary>
    private static BrowserNewContextOptions Device(int width, int height) =>
        new() { ViewportSize = new ViewportSize { Width = width, Height = height } };
}
