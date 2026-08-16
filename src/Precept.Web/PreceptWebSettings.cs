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
}
