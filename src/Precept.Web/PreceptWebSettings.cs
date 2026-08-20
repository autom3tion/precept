using System.Globalization;
using System.Text;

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

    /// <summary>
    /// Extra command-line arguments for the browser executable, written as one command line — a
    /// Chromium flag such as <c>--disable-dev-shm-usage</c> on a container agent, or a proxy,
    /// language or feature switch an environment needs. Split by <see cref="ParseArgs"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// These reach the browser <em>process</em>, so they are run-wide: Precept launches one browser
    /// and gives each test its own context, and a process argument cannot be varied per context.
    /// Anything that should differ between tests belongs in the context options instead.
    /// </para>
    /// <para>
    /// The flags are the engine's own and are passed through untouched — Playwright neither
    /// validates them nor translates them between engines, and Chromium ignores a switch it does not
    /// recognise rather than failing. A typo therefore costs a run that quietly did not do what the
    /// flag asked, which is worth knowing before reaching for this over a real setting.
    /// </para>
    /// <para>
    /// One string rather than a JSON array, for the reason <see cref="PreceptFilterSettings"/> is:
    /// <see cref="Microsoft.Extensions.Configuration.IConfiguration"/> keys an array by index and
    /// merges it element by element, so an overlay listing one flag replaces the first and keeps the
    /// rest, an empty array clears nothing, and <c>PRECEPT_WEB__ARGS__0</c> from a pipeline silently
    /// overwrites whichever flag the file had first. A string replaces outright, <c>""</c> clears,
    /// and CI sets one variable without knowing what the file already says.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// {
    ///   "Web": { "Args": "--disable-dev-shm-usage --lang=de-DE" }
    /// }
    /// </code>
    /// </example>
    public string? Args { get; set; }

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

    /// <summary>
    /// The viewport as one value: a named resolution — <c>720p</c>, <c>900p</c>, <c>1080p</c>,
    /// <c>1440p</c>, <c>2160p</c>, or the aliases <c>hd</c>, <c>fhd</c>, <c>qhd</c>, <c>uhd</c> and
    /// <c>4k</c> — or an explicit <c>WIDTHxHEIGHT</c> such as <c>1366x768</c>. Case-insensitive.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Unset by default, and when it is set it decides the viewport outright: <see cref="ViewportWidth"/>
    /// and <see cref="ViewportHeight"/> are what a run uses when no resolution is named. That way an
    /// overlay or a pipeline variable naming a resolution need not also clear two numbers it cannot
    /// see, and no run ends up a width from one file tall by a height from another.
    /// </para>
    /// <para>
    /// This is the browser <em>context's</em> viewport, not an operating-system window — the size the
    /// page believes it has, which is what a media query and a screenshot go by. It therefore means
    /// the same headless as headed, where the window around it is larger.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// {
    ///   "Web": { "Resolution": "1080p" }
    /// }
    /// </code>
    /// </example>
    public string? Resolution { get; set; }

    /// <summary>Viewport width in pixels. Ignored when <see cref="Resolution"/> names one.</summary>
    public int ViewportWidth { get; set; } = 1280;

    /// <summary>Viewport height in pixels. Ignored when <see cref="Resolution"/> names one.</summary>
    public int ViewportHeight { get; set; } = 800;

    /// <summary>Capture a screenshot when a test fails.</summary>
    public bool ScreenshotOnFailure { get; set; } = true;

    /// <summary>Record a Playwright trace; attached to the test when it fails.</summary>
    public bool TraceOnFailure { get; set; } = true;

    /// <summary>Record a video of each test; attached when it fails.</summary>
    public bool VideoOnFailure { get; set; }

    /// <summary>
    /// Splits <see cref="Args"/> into the arguments handed to the browser, on whitespace outside
    /// quotes. Empty when nothing is configured.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Either quote character groups, and both are stripped from the argument they produce, so
    /// <c>--user-agent='Mozilla/5.0 (X11; Linux)'</c> arrives as one argument with its spaces intact.
    /// Single quotes are worth reaching for first: a double quote has to be escaped to survive JSON,
    /// and <c>\"</c> in a settings file is a good way to lose a flag to a typo.
    /// </para>
    /// <para>
    /// A backslash is <em>not</em> an escape character. It is a path separator on the platform most
    /// likely to need one — <c>--disk-cache-dir=C:\cache</c> means what it says — and a browser flag
    /// that needs a literal quote inside a quoted value is rarer than a Windows path.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// A quote is never closed. Reported against the configuration key, because the fix is in the
    /// settings file and a browser launched with a mangled flag list would otherwise fail somewhere
    /// far from the cause — or not fail at all, which is worse.
    /// </exception>
    public IReadOnlyList<string> ParseArgs()
    {
        if (string.IsNullOrWhiteSpace(Args))
        {
            return [];
        }

        var parsed = new List<string>();
        var argument = new StringBuilder();
        var quote = '\0';

        // Tracked separately from the builder's length so that a quoted empty string stays an
        // argument: "" is something a flag may legitimately be given, and length alone cannot tell
        // it apart from the whitespace between two flags.
        var started = false;

        foreach (var character in Args)
        {
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                }
                else
                {
                    argument.Append(character);
                }

                continue;
            }

            if (character is '"' or '\'')
            {
                quote = character;
                started = true;
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                if (started)
                {
                    parsed.Add(argument.ToString());
                    argument.Clear();
                    started = false;
                }

                continue;
            }

            argument.Append(character);
            started = true;
        }

        if (quote != '\0')
        {
            throw new InvalidOperationException(
                $"'Web:Args' in {PreceptSettings.BaseFileName} has an unterminated {quote} quote: {Args}");
        }

        if (started)
        {
            parsed.Add(argument.ToString());
        }

        return parsed;
    }

    /// <summary>
    /// The viewport a browser context is opened with: <see cref="Resolution"/> when one is named,
    /// otherwise <see cref="ViewportWidth"/> by <see cref="ViewportHeight"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// <see cref="Resolution"/> is neither a name nor a <c>WIDTHxHEIGHT</c> pair. Reported against
    /// the configuration key and listing the names, because the alternative to failing is a run that
    /// quietly used a size nobody asked for — and a viewport is the kind of setting whose effect is
    /// only visible in a screenshot taken after the run.
    /// </exception>
    public (int Width, int Height) ResolveViewport()
    {
        if (string.IsNullOrWhiteSpace(Resolution))
        {
            return (ViewportWidth, ViewportHeight);
        }

        var value = Resolution.Trim();

        if (Preset(value) is { } preset)
        {
            return preset;
        }

        // Both cases of the separator, and the multiplication sign a copied-from-a-spec-sheet value
        // arrives with. Not '*', which no one writes a screen size in.
        var separator = value.IndexOfAny(['x', 'X', '\u00d7']);
        if (separator > 0
            && int.TryParse(value[..separator].Trim(), CultureInfo.InvariantCulture, out var width)
            && int.TryParse(value[(separator + 1)..].Trim(), CultureInfo.InvariantCulture, out var height)
            && width > 0
            && height > 0)
        {
            return (width, height);
        }

        throw new InvalidOperationException(
            $"'Web:Resolution' in {PreceptSettings.BaseFileName} is not a resolution: '{Resolution}'. " +
            $"Use one of {ResolutionNames}, or a WIDTHxHEIGHT pair such as '1366x768'.");
    }

    private const string ResolutionNames =
        "720p (hd), 900p, 1080p (fhd), 1440p (qhd), 2160p (4k, uhd)";

    /// <remarks>
    /// No <c>2k</c>: it means 2048x1080 to a cinema and 2560x1440 to everyone else, and a viewport
    /// setting is not the place to pick a side. That resolution is <c>1440p</c> here.
    /// </remarks>
    private static (int Width, int Height)? Preset(string name) => name.ToLowerInvariant() switch
    {
        "720p" or "hd" => (1280, 720),
        "900p" => (1600, 900),
        "1080p" or "fhd" => (1920, 1080),
        "1440p" or "qhd" => (2560, 1440),
        "2160p" or "4k" or "uhd" => (3840, 2160),
        _ => null,
    };
}
