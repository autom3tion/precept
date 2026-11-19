using System.Globalization;
using System.Text;
using Microsoft.Playwright;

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

    /// <summary>
    /// Browser engine — <c>chromium</c>, <c>firefox</c> or <c>webkit</c> — or a Chromium channel the
    /// machine has installed: <c>chrome</c> or <c>edge</c>, and their <c>-beta</c>, <c>-dev</c> and
    /// <c>-canary</c> variants.
    /// </summary>
    /// <remarks>
    /// A channel named here resolves to Chromium launched against that installation, which is what
    /// "does it work in real Edge" actually asks. It used to fold onto Playwright's own Chromium
    /// silently, so a suite that asked for Edge was tested in something else and had no way to know.
    /// </remarks>
    public string Browser { get; set; } = "chromium";

    /// <summary>
    /// The release channel to launch instead of Playwright's own build — <c>chrome</c>,
    /// <c>msedge</c>, or one of their <c>-beta</c>, <c>-dev</c> and <c>-canary</c> variants.
    /// </summary>
    /// <remarks>
    /// Naming a channel in <see cref="Browser"/> sets this for you; setting both wins here, which is
    /// how a pipeline switches an otherwise unchanged suite onto the machine's Edge. A channel is a
    /// browser that was installed by something other than Playwright, so it is the one part of the
    /// browser configuration <see cref="InstallBrowsers"/> cannot always supply — <c>msedge</c> it
    /// can install, a corporate-managed Chrome it cannot.
    /// </remarks>
    public string? Channel { get; set; }

    /// <summary>
    /// A device from Playwright's registry to emulate — <c>iPhone 15</c>, <c>Pixel 7</c>,
    /// <c>iPad Mini landscape</c>. Sets the viewport, user agent, device scale factor and the touch
    /// and mobile flags together, which is what makes a page serve its mobile layout.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Emulation is what the page is told about itself, not which engine renders it: a device
    /// Playwright associates with WebKit is still driven by <see cref="Browser"/>. One setting
    /// quietly deciding another is how a run ends up in an engine nobody chose, and the mobile
    /// layout — the reason to emulate a phone at all — does not depend on the engine.
    /// </para>
    /// <para>
    /// <see cref="Resolution"/> outranks the device's viewport when both are named, on the same
    /// grounds it outranks <see cref="ViewportWidth"/>: the more specific statement of a size wins,
    /// and an overlay naming one must not have to clear a device it cannot see.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// {
    ///   "Web": { "Device": "iPhone 15" }
    /// }
    /// </code>
    /// </example>
    public string? Device { get; set; }

    /// <summary>
    /// Whether a browser Playwright has not downloaded is installed rather than failing the run.
    /// <see cref="PreceptBrowserInstall.Auto"/> by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The package carries the driver, never the browsers, so the first run on a new machine or a
    /// fresh agent image has nothing to drive. <see cref="PreceptBrowserInstall.Auto"/> turns that
    /// into a download the first launch does for itself — once per run, under the same lock that
    /// launches the browser — instead of a failure whose fix is a <c>playwright.ps1</c> path under
    /// <c>bin</c>. Set it to <see cref="PreceptBrowserInstall.Never"/> where an unattended download
    /// is worse than a failure: an air-gapped agent, or an image that is supposed to have baked the
    /// browsers in and should say so when it did not.
    /// </para>
    /// <para>
    /// <see cref="PreceptBrowserInstall.Auto"/> covers the engines. A <see cref="Channel"/> is the
    /// machine's own Chrome or Edge, and installing one runs the vendor's installer rather than
    /// filling Playwright's cache — more than an unattended recovery from a failed launch should do
    /// by itself, so it takes <see cref="PreceptBrowserInstall.Always"/> to ask for it.
    /// </para>
    /// </remarks>
    public PreceptBrowserInstall InstallBrowsers { get; set; } = PreceptBrowserInstall.Auto;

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

    /// <summary>
    /// How long an action waits for its element, in milliseconds — and a navigation too, unless
    /// <see cref="NavigationTimeoutMilliseconds"/> says otherwise. <c>0</c> waits without a limit.
    /// </summary>
    public int TimeoutMilliseconds { get; set; } = 30_000;

    /// <summary>
    /// How long a navigation — <c>GotoAsync</c>, <c>ReloadAsync</c>, <c>WaitForURLAsync</c> — waits
    /// for the page, in milliseconds. Unset, it is <see cref="TimeoutMilliseconds"/>. <c>0</c> waits
    /// without a limit.
    /// </summary>
    /// <remarks>
    /// A setting of its own because the two waits are for different things: an element that has not
    /// appeared in thirty seconds is usually missing, while the first page load on a cold test
    /// environment can take longer than that and still arrive. Raising the one timeout to cover the
    /// page load made every missing element cost the same minute.
    /// </remarks>
    public int? NavigationTimeoutMilliseconds { get; set; }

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

    /// <summary>
    /// When a screenshot of the page is captured and attached to the test.
    /// <see cref="PreceptCapture.OnFailure"/> by default.
    /// </summary>
    /// <remarks>
    /// A failure's file is <c>failure.png</c> and a passing test's is <c>screenshot.png</c>, so a
    /// report is still read by the name of the file.
    /// </remarks>
    public PreceptCapture Screenshot { get; set; } = PreceptCapture.OnFailure;

    /// <summary>
    /// When a Playwright trace is recorded and attached to the test.
    /// <see cref="PreceptCapture.OnFailure"/> by default.
    /// </summary>
    /// <remarks>
    /// Recording costs the same whatever the outcome — the mode decides whether the trace is
    /// written at the end or thrown away, not whether tracing runs.
    /// </remarks>
    public PreceptCapture Trace { get; set; } = PreceptCapture.OnFailure;

    /// <summary>
    /// Whether the <see cref="Trace"/> also holds an aria snapshot of the page for every action —
    /// the accessibility tree, which the trace viewer shows beside the DOM snapshot. Off by default.
    /// </summary>
    /// <remarks>
    /// It is what a test written against roles and accessible names is looking at, so it answers
    /// "what did <c>GetByRole</c> see here" without reading the DOM.
    /// </remarks>
    public bool TraceAriaSnapshots { get; set; }

    /// <summary>
    /// Whether the <see cref="Trace"/> also holds a screenshot of the page for every action. Off by
    /// default.
    /// </summary>
    /// <remarks>
    /// The trace already carries a DOM snapshot per action and a film strip. This is the page as
    /// the browser painted it — for a canvas, a video or a WebGL scene, which a DOM snapshot cannot
    /// replay.
    /// </remarks>
    public bool TraceScreenSnapshots { get; set; }

    /// <summary>
    /// When a video of the test is recorded and attached to it.
    /// <see cref="PreceptCapture.Never"/> by default.
    /// </summary>
    /// <remarks>
    /// Off by default because a video is the largest and least searchable of the recordings, and
    /// the trace already shows each step with the page as it was.
    /// </remarks>
    public PreceptCapture Video { get; set; }

    /// <summary>
    /// How many frames a second a recorded <see cref="Video"/> holds. Unset by default, which leaves
    /// it to Playwright — 25.
    /// </summary>
    /// <example>
    /// <code>
    /// {
    ///   "Web": { "Video": "OnFailure", "VideoFps": 10 }
    /// }
    /// </code>
    /// </example>
    /// <remarks>
    /// Lower it to make the files smaller where the video is kept for every test. Firefox and
    /// WebKit capture at most 25 whatever is asked for.
    /// </remarks>
    public int? VideoFps { get; set; }

    /// <summary>
    /// When the session's network traffic is recorded as a HAR file and attached to the test.
    /// <see cref="PreceptCapture.Never"/> by default.
    /// </summary>
    /// <remarks>
    /// Off by default because the Playwright trace already carries the requests for a failure being
    /// investigated in the trace viewer. A HAR is for the traffic being read somewhere else — by an
    /// API team, in a browser's own network panel, or by a tool that reads HARs.
    /// </remarks>
    public PreceptCapture Har { get; set; }

    /// <summary>
    /// Connect to a browser already running somewhere else, over Playwright's own protocol —
    /// <c>ws://grid.internal:3000/</c>. A browser grid, or a vendor's cloud, addresses the suite
    /// this way.
    /// </summary>
    /// <remarks>
    /// The connection replaces the launch, so everything about launching a browser stops applying:
    /// <see cref="Headless"/>, <see cref="Args"/>, <see cref="Channel"/>, <see cref="Proxy"/> and
    /// <see cref="InstallBrowsers"/> all describe a process this machine is no longer starting. What
    /// a context is opened with still applies, because the context is still this suite's to
    /// describe.
    /// </remarks>
    public string? WsEndpoint { get; set; }

    /// <summary>
    /// Connect to a running Chromium over the DevTools protocol — <c>http://localhost:9222</c>. For
    /// driving a browser that is already open, which is what a debugging session or a desktop
    /// application embedding Chromium offers.
    /// </summary>
    /// <remarks>
    /// Chromium only, and second choice to <see cref="WsEndpoint"/> where both would work: the
    /// DevTools protocol is the browser's own rather than Playwright's, and supports less of it.
    /// <see cref="WsEndpoint"/> wins when both are set.
    /// </remarks>
    public string? CdpEndpoint { get; set; }

    /// <summary>
    /// A file of cookies and local storage — Playwright's <c>storageState</c> — that every context
    /// starts from, so a suite does not sign in once per test.
    /// </summary>
    /// <remarks>
    /// <para>
    /// For a state produced by an earlier run or by a tool outside the suite. A suite that signs in
    /// for itself does not need this: it signs in once from
    /// <see cref="IPreceptStartup.BeforeRunAsync"/> and calls
    /// <c>BrowserSession.SaveStorageStateAsync()</c>, which every later session is seeded from
    /// without a file in between.
    /// </para>
    /// <para>
    /// A path that does not exist fails the run. Seeding silently from nothing would leave every
    /// test signed out and every failure worded as though the application had rejected the
    /// credentials.
    /// </para>
    /// </remarks>
    public string? StorageState { get; set; }

    /// <summary>
    /// Keep each state <c>SaveStorageStateAsync()</c> saves in a file, so the next run's sessions
    /// start signed in too. Off by default: the file is a signed-in user's cookies and tokens.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The files go in <c>PreceptStorageStates</c> beside the test app, never in the artifact
    /// directory, which a pipeline publishes. A session starts from the file saved under its own
    /// name; <see cref="StorageState"/>, when set, still wins for the default session.
    /// </para>
    /// <para>
    /// A kept state can outlive the session on the server. The test then starts signed out, so this
    /// suits a suite that signs in again when the application asks it to.
    /// </para>
    /// </remarks>
    public PreceptStorageStateKeeping KeepStorageStates { get; set; } = PreceptStorageStateKeeping.Never;

    /// <summary>
    /// Save a file the page downloads into the test's artifacts. On by default, and free for a test
    /// that never downloads anything.
    /// </summary>
    /// <remarks>
    /// Playwright deletes a download when its context closes, which is the end of the test — so
    /// without this the export a test just triggered is gone by the time anyone reads the report.
    /// The copy is waited for at teardown, bounded by <see cref="TimeoutMilliseconds"/>: a download
    /// the server never finishes sending is reported as missing rather than holding the test open.
    /// </remarks>
    public bool SaveDownloads { get; set; } = true;

    /// <summary>
    /// How much of what the page writes to the browser console is copied into the test's log.
    /// <see cref="PreceptConsoleLogging.Errors"/> by default.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It goes into the test's log rather than the process console for the reason Reqnroll's step
    /// trace does: output that belongs to no test is invisible under <c>dotnet test</c>, interleaved
    /// between parallel scenarios, and absent from every report.
    /// </para>
    /// <para>
    /// This decides what is written down, not what is watched. Console errors are collected whatever
    /// it says, so <see cref="BrowserSession.ConsoleErrors"/> and the failure
    /// <see cref="FailOnConsoleErrors"/> raises are the same under
    /// <see cref="PreceptConsoleLogging.None"/> as under <see cref="PreceptConsoleLogging.All"/> —
    /// silencing the running commentary costs nothing a failure needs to say. Uncaught page
    /// exceptions are logged at every level: there is no steady state that throws them.
    /// </para>
    /// </remarks>
    public PreceptConsoleLogging ConsoleLogging { get; set; } = PreceptConsoleLogging.Errors;

    /// <summary>
    /// Fail a test whose page wrote an error to the browser console, however well the assertions
    /// went.
    /// </summary>
    /// <remarks>
    /// Off by default, because an application with a console error in its steady state would fail
    /// every test at once and teach the suite to be ignored. Worth turning on for an application
    /// that keeps its console clean, where an error is a regression nothing else in the suite would
    /// notice.
    /// </remarks>
    public bool FailOnConsoleErrors { get; set; }

    /// <summary>
    /// Fail a test whose page threw an exception nothing caught, however well the assertions went.
    /// </summary>
    /// <remarks>
    /// A narrower net than <see cref="FailOnConsoleErrors"/> and a stronger signal: an uncaught
    /// exception is a bug on the page rather than something the application chose to log.
    /// </remarks>
    public bool FailOnPageErrors { get; set; }

    /// <summary>
    /// Continue to a site whose certificate does not validate. Off by default, and worth leaving off
    /// where the certificate is real.
    /// </summary>
    /// <remarks>
    /// A test environment behind a self-signed or internally-issued certificate is otherwise
    /// unreachable — the browser refuses before the suite gets a page to assert on — and no amount
    /// of test code can talk its way past that, because the context is opened for the test rather
    /// than by it.
    /// </remarks>
    public bool IgnoreHttpsErrors { get; set; }

    /// <summary>
    /// Credentials for HTTP basic authentication, sent to every request the context makes.
    /// </summary>
    /// <example>
    /// <code>
    /// {
    ///   "Web": { "HttpCredentials": { "Username": "qa", "Password": "…", "Origin": "https://staging.example.com" } }
    /// }
    /// </code>
    /// </example>
    /// <remarks>
    /// The password belongs in an environment variable — <c>PRECEPT_WEB__HTTPCREDENTIALS__PASSWORD</c>
    /// — rather than in a file the repository carries. <see cref="PreceptWebHttpCredentials.Origin"/>
    /// is what keeps it from being offered to a third-party host the page happens to load from.
    /// </remarks>
    public PreceptWebHttpCredentials? HttpCredentials { get; set; }

    /// <summary>
    /// Credentials for HTTP basic authentication where more than one host asks for them, each with
    /// the origin it belongs to.
    /// </summary>
    /// <example>
    /// <code>
    /// {
    ///   "Web": {
    ///     "HttpCredentialsList": [
    ///       { "Username": "qa", "Origin": "https://staging.example.com" },
    ///       { "Username": "reports", "Origin": "https://reports.example.com" }
    ///     ]
    ///   }
    /// }
    /// </code>
    /// </example>
    /// <remarks>
    /// The first entry whose origin matches a request is used, and an entry with no origin matches
    /// every request. <see cref="HttpCredentials"/>, when it is set as well, is offered after these
    /// — so it is the answer for a host the list does not name. A password is an environment
    /// variable here too: <c>PRECEPT_WEB__HTTPCREDENTIALSLIST__0__PASSWORD</c> for the first entry.
    /// </remarks>
    public IList<PreceptWebHttpCredentials> HttpCredentialsList { get; set; } = [];

    /// <summary>
    /// Headers added to every request the context makes — an API gateway key, a feature-flag
    /// override, the header a test environment identifies its callers by.
    /// </summary>
    /// <remarks>
    /// A dictionary rather than the one-string treatment <see cref="Args"/> gets: configuration keys
    /// an object by name, so an overlay adding a header keeps the ones underneath and replaces only
    /// the header it names. That is the merge an array cannot give, and the reason the argument
    /// against arrays does not reach here.
    /// </remarks>
    /// <example>
    /// <code>
    /// {
    ///   "Web": { "Headers": { "X-Test-Run": "nightly" } }
    /// }
    /// </code>
    /// </example>
    public IDictionary<string, string> Headers { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The user agent every page reports. Unset leaves the browser's own — and a
    /// <see cref="Device"/>'s, which is part of what makes the emulation convincing.
    /// </summary>
    public string? UserAgent { get; set; }

    /// <summary>
    /// The locale the browser reports, as a BCP 47 tag — <c>en-GB</c>, <c>de-DE</c>. Decides the
    /// <c>Accept-Language</c> header and the formatting of dates and numbers the page renders.
    /// </summary>
    /// <remarks>
    /// Worth setting even where the application is single-language: unset, the locale is the
    /// machine's, so a date assertion that passes on a developer's laptop can fail on an agent in
    /// another region — with a failure that reads like a bug in the page.
    /// </remarks>
    public string? Locale { get; set; }

    /// <summary>
    /// The time zone the browser reports, as an IANA name — <c>Europe/London</c>,
    /// <c>America/New_York</c>. Unset leaves the machine's, with the same drift
    /// <see cref="Locale"/> describes and rather more of it around midnight.
    /// </summary>
    public string? TimezoneId { get; set; }

    /// <summary>
    /// The colour scheme the page's media queries see: <c>light</c>, <c>dark</c> or
    /// <c>no-preference</c>. Unset leaves Playwright's default, which is light.
    /// </summary>
    /// <example>
    /// <code>
    /// {
    ///   "Web": { "ColorScheme": "dark" }
    /// }
    /// </code>
    /// </example>
    public string? ColorScheme { get; set; }

    /// <summary>
    /// Browser permissions granted to every context up front, separated by spaces or commas —
    /// <c>geolocation</c>, <c>clipboard-read</c>, <c>notifications</c>.
    /// </summary>
    /// <remarks>
    /// Granting in advance is what stops a permission prompt no test can click. The names are the
    /// browser's own and are passed through untouched, so one Playwright does not recognise fails
    /// the context rather than being ignored. <c>geolocation</c> is added for you when
    /// <see cref="Geolocation"/> is set.
    /// </remarks>
    public string? Permissions { get; set; }

    /// <summary>
    /// The position the browser reports, as <c>LATITUDE,LONGITUDE</c> — <c>51.5074,-0.1278</c>.
    /// </summary>
    /// <remarks>
    /// One value rather than two numbers, for the reason <see cref="Resolution"/> is one: a
    /// coordinate is a pair or it is nothing, and a pipeline variable that could set only the
    /// latitude would put a run somewhere neither file meant. Setting it also grants the
    /// <c>geolocation</c> permission, without which the page is refused the position rather than
    /// given it, and the setting looks ignored.
    /// </remarks>
    public string? Geolocation { get; set; }

    /// <summary>
    /// The proxy every browser connection goes through — the corporate proxy an agent sits behind,
    /// or a recording proxy a suite runs against.
    /// </summary>
    /// <remarks>
    /// Applied when the browser is launched rather than per context, because the browser is launched
    /// once for the run and a process-wide connection setting cannot be varied per test.
    /// </remarks>
    /// <example>
    /// <code>
    /// {
    ///   "Web": { "Proxy": { "Server": "http://proxy.internal:8080", "Bypass": "localhost,*.internal" } }
    /// }
    /// </code>
    /// </example>
    public PreceptWebProxySettings? Proxy { get; set; }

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

    /// <summary>
    /// The engine to launch and the channel to launch it as: <see cref="Browser"/> resolved to one of
    /// <c>chromium</c>, <c>firefox</c> or <c>webkit</c>, paired with <see cref="Channel"/> or the
    /// channel the browser name implied.
    /// </summary>
    /// <remarks>
    /// <c>edge</c> is spelled <c>msedge</c> to Playwright and is translated here, because the
    /// browser is called Edge everywhere else a consumer reads about it.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// <see cref="Browser"/> is neither an engine nor a channel. Reported against the configuration
    /// key: the alternative is a launch failure worded in Playwright's terms, about a browser name
    /// the consumer will not find in their settings file.
    /// </exception>
    public (string Engine, string? Channel) ResolveEngine()
    {
        var channel = string.IsNullOrWhiteSpace(Channel) ? null : Channel.Trim();
        var name = Browser?.Trim().ToLowerInvariant();

        if (name is "edge" or "edge-beta" or "edge-dev" or "edge-canary")
        {
            name = "ms" + name;
        }

        return name switch
        {
            null or "" or "chromium" => ("chromium", channel),
            "firefox" => ("firefox", channel),
            "webkit" or "safari" => ("webkit", channel),
            "chrome" or "chrome-beta" or "chrome-dev" or "chrome-canary"
                or "msedge" or "msedge-beta" or "msedge-dev" or "msedge-canary" => ("chromium", channel ?? name),
            _ => throw new InvalidOperationException(
                $"'Web:Browser' in {PreceptSettings.BaseFileName} is not a browser: '{Browser}'. " +
                "Use 'chromium', 'firefox' or 'webkit', or a channel installed on the machine — " +
                "'chrome' or 'edge'."),
        };
    }

    /// <summary>
    /// What <c>playwright install</c> is asked for when the browser turns out to be missing: the
    /// channel when one is in play, otherwise the engine.
    /// </summary>
    /// <remarks>
    /// The two install different things — an engine is Playwright's own build, downloaded into its
    /// cache; a channel is the vendor's browser, installed on the machine — which is why the target
    /// follows whichever one is actually being launched.
    /// </remarks>
    public string InstallTarget()
    {
        var (engine, channel) = ResolveEngine();
        return channel ?? engine;
    }

    /// <summary>
    /// <see cref="Permissions"/> split into the permissions a context is granted. Empty when nothing
    /// is configured.
    /// </summary>
    public IReadOnlyList<string> ParsePermissions() =>
        string.IsNullOrWhiteSpace(Permissions)
            ? []
            : Permissions.Split(
                [' ', ',', ';', '\t'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// <see cref="ColorScheme"/> as Playwright's own value, or <see langword="null"/> when nothing is
    /// configured.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The value is not a colour scheme. Reported against the configuration key, because a scheme
    /// that was quietly ignored shows up as a suite asserting the light theme's colours against the
    /// dark one and calling the page broken.
    /// </exception>
    public ColorScheme? ResolveColorScheme()
    {
        if (string.IsNullOrWhiteSpace(ColorScheme))
        {
            return null;
        }

        return ColorScheme.Trim().ToLowerInvariant() switch
        {
            "light" => Microsoft.Playwright.ColorScheme.Light,
            "dark" => Microsoft.Playwright.ColorScheme.Dark,

            // The CSS spelling and the enum's, because a consumer copies whichever they last read.
            "no-preference" or "nopreference" => Microsoft.Playwright.ColorScheme.NoPreference,
            _ => throw new InvalidOperationException(
                $"'Web:ColorScheme' in {PreceptSettings.BaseFileName} is not a colour scheme: " +
                $"'{ColorScheme}'. Use 'light', 'dark' or 'no-preference'."),
        };
    }

    /// <summary>
    /// <see cref="Geolocation"/> as a position, or <see langword="null"/> when nothing is configured.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The value is not a coordinate pair. Reported against the configuration key and with the
    /// separator spelled out, since a decimal comma is the way this is most often written and splits
    /// into three numbers rather than two.
    /// </exception>
    public Geolocation? ResolveGeolocation()
    {
        if (string.IsNullOrWhiteSpace(Geolocation))
        {
            return null;
        }

        var parts = Geolocation.Split(',');

        if (parts.Length == 2
            && float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var latitude)
            && float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var longitude)
            && latitude is >= -90 and <= 90
            && longitude is >= -180 and <= 180)
        {
            return new Geolocation { Latitude = latitude, Longitude = longitude };
        }

        throw new InvalidOperationException(
            $"'Web:Geolocation' in {PreceptSettings.BaseFileName} is not a position: '{Geolocation}'. " +
            "Write it as 'LATITUDE,LONGITUDE' with a decimal point, such as '51.5074,-0.1278'.");
    }

    /// <summary>
    /// The timeout a context is given for navigations: <see cref="NavigationTimeoutMilliseconds"/>
    /// where it is set, <see cref="TimeoutMilliseconds"/> where it is not.
    /// </summary>
    public int ResolveNavigationTimeout() =>
        NavigationTimeoutMilliseconds is { } navigation && navigation >= 0 ? navigation : TimeoutMilliseconds;

    /// <summary>
    /// <see cref="Proxy"/> as Playwright's own option, or <see langword="null"/> when no server is
    /// configured — a section carrying only a bypass list is nothing to launch behind.
    /// </summary>
    public Proxy? ResolveProxy() =>
        Proxy is { Server: { } server } && !string.IsNullOrWhiteSpace(server)
            ? new Proxy
            {
                Server = server.Trim(),
                Bypass = string.IsNullOrWhiteSpace(Proxy.Bypass) ? null : Proxy.Bypass.Trim(),
                Username = string.IsNullOrWhiteSpace(Proxy.Username) ? null : Proxy.Username,
                Password = string.IsNullOrWhiteSpace(Proxy.Password) ? null : Proxy.Password,
            }
            : null;

    /// <summary>
    /// Applies these settings to the options a browser context is opened with, over whatever a
    /// <see cref="Device"/> already put there.
    /// </summary>
    /// <param name="options">
    /// Options to fill in — a fresh instance, or the emulation profile of the configured device.
    /// </param>
    /// <remarks>
    /// Public because a suite that opens a context of its own — a second user, a tab under a
    /// different identity — should be able to open it the way the run's own contexts are opened,
    /// rather than rebuilding the settings by hand and drifting from them one release later.
    /// </remarks>
    /// <example>
    /// <code>
    /// var options = new BrowserNewContextOptions();
    /// settings.ApplyTo(options);
    /// var context = await browser.NewContextAsync(options);
    /// </code>
    /// </example>
    public void ApplyTo(BrowserNewContextOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // A device carries a viewport of its own and is the more specific description of the two, so
        // the numbers only speak when no device did — they have defaults, and a default cannot be
        // told apart from a deliberate 1280x800. A named resolution outranks both: it is the one of
        // the three that an overlay or a pipeline variable can set without seeing what it overrides.
        if (options.ViewportSize is null || !string.IsNullOrWhiteSpace(Resolution))
        {
            var (width, height) = ResolveViewport();
            options.ViewportSize = new ViewportSize { Width = width, Height = height };
        }

        if (!string.IsNullOrWhiteSpace(BaseUrl))
        {
            options.BaseURL = BaseUrl;
        }

        if (!string.IsNullOrWhiteSpace(UserAgent))
        {
            options.UserAgent = UserAgent;
        }

        if (!string.IsNullOrWhiteSpace(Locale))
        {
            options.Locale = Locale.Trim();
        }

        if (!string.IsNullOrWhiteSpace(TimezoneId))
        {
            options.TimezoneId = TimezoneId.Trim();
        }

        if (ResolveColorScheme() is { } colorScheme)
        {
            options.ColorScheme = colorScheme;
        }

        if (IgnoreHttpsErrors)
        {
            options.IgnoreHTTPSErrors = true;
        }

        // The single entry goes last: Playwright uses the first match, an entry with no origin
        // matches everything, and the single one is usually that — the answer for whatever the
        // list did not name. One property or the other is set, never both, so a suite that
        // configures one credential hands Playwright exactly what it did before the list existed.
        var credentials = HttpCredentialsList.Append(HttpCredentials).Select(ToCredentials).OfType<HttpCredentials>().ToList();
        if (HttpCredentialsList.Count == 0)
        {
            options.HttpCredentials = credentials.FirstOrDefault();
        }
        else if (credentials.Count > 0)
        {
            options.HttpCredentialsList = credentials;
        }

        // A password with no user name is not a credential, and neither is an empty array element.
        static HttpCredentials? ToCredentials(PreceptWebHttpCredentials? entry) =>
            entry is { Username: { } username } && !string.IsNullOrWhiteSpace(username)
                ? new HttpCredentials
                {
                    Username = username,
                    Password = entry.Password ?? string.Empty,
                    Origin = string.IsNullOrWhiteSpace(entry.Origin) ? null : entry.Origin.Trim(),
                }
                : null;

        if (Headers.Count > 0)
        {
            options.ExtraHTTPHeaders = Headers;
        }

        var permissions = ParsePermissions();

        if (ResolveGeolocation() is { } geolocation)
        {
            options.Geolocation = geolocation;

            // A page is refused the position until it is allowed to ask for it, so a suite that set
            // only the coordinates sees a setting that looks ignored rather than one it half-applied.
            if (!permissions.Contains("geolocation", StringComparer.OrdinalIgnoreCase))
            {
                permissions = [.. permissions, "geolocation"];
            }
        }

        if (permissions.Count > 0)
        {
            options.Permissions = permissions;
        }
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

/// <summary>
/// When one of the browser recordings is kept and attached to the test. Set as
/// <c>Web:Screenshot</c>, <c>Web:Trace</c>, <c>Web:Video</c> and <c>Web:Har</c>.
/// </summary>
/// <remarks>
/// A recording that has to run for the whole test — the trace, the video, the HAR — is started
/// whenever the mode is not <see cref="Never"/>, because a failure cannot be recorded from the
/// moment it happens. The mode then decides what becomes of the file once the test has finished.
/// </remarks>
public enum PreceptCapture
{
    /// <summary>Never record. Nothing is started, and the test has no file of this kind.</summary>
    Never,

    /// <summary>
    /// Record, and keep the file only when the test fails. The default for screenshots and traces:
    /// a failure is explained by what it left behind, and a green suite leaves nothing to sweep up.
    /// </summary>
    OnFailure,

    /// <summary>
    /// Record, and keep the file whatever the outcome. For a suite whose runs are evidence — a
    /// regulated release, a demo of what was exercised, a network capture an API team reads — where
    /// a passing test's files are the point rather than clutter. Every test then carries the file,
    /// so a large suite is a large amount of disk and, where a reporter uploads artifacts, upload.
    /// </summary>
    Always,
}

/// <summary>
/// Where a saved storage state is kept between runs. Set as <c>Web:KeepStorageStates</c>.
/// </summary>
public enum PreceptStorageStateKeeping
{
    /// <summary>
    /// In memory, for this run only. The default: nothing a signed-in user owns is written to disk
    /// unless the suite asks for it.
    /// </summary>
    Never,

    /// <summary>
    /// In a file on a developer's machine, and in memory only on a build agent — where a file left
    /// behind would be read by the next pipeline to use the agent.
    /// </summary>
    Auto,

    /// <summary>
    /// In a file everywhere, a build agent included.
    /// </summary>
    Always,
}

/// <summary>
/// When a browser Playwright has not downloaded is installed rather than failing the run. Set as
/// <c>Web:InstallBrowsers</c>.
/// </summary>
public enum PreceptBrowserInstall
{
    /// <summary>
    /// Install when the launch finds nothing to drive, then launch again. The default: a new machine
    /// and a fresh agent image both work without a separate step, and a machine that already has the
    /// browser pays nothing, because the install only happens off a failed launch.
    /// </summary>
    Auto,

    /// <summary>
    /// Never install. The launch fails as Playwright words it, which is what an air-gapped agent —
    /// or an image that was supposed to bake the browsers in — wants to hear about.
    /// </summary>
    Never,

    /// <summary>
    /// Install before launching, every run. Costs a driver round trip per run to confirm what is
    /// already there; worth it where the browser is expected to be missing or out of date more often
    /// than not.
    /// </summary>
    Always,
}

/// <summary>
/// How much of the browser console reaches the test's log. Set as <c>Web:ConsoleLogging</c>.
/// </summary>
public enum PreceptConsoleLogging
{
    /// <summary>
    /// Nothing from the console is logged. For an application whose steady state is noisy, where the
    /// errors make every test's report bulky rather than one test's report useful. They are still
    /// collected, so a run can be failed by them or assert on them.
    /// </summary>
    None,

    /// <summary>
    /// The error lines only. The default: an error a test was not failed by is still an account of
    /// what went wrong, and the rest of a page's logging is normally noise.
    /// </summary>
    Errors,

    /// <summary>
    /// Every message the page writes, whatever its level. The application's own logging is
    /// occasionally the only account of what the page thought it was doing.
    /// </summary>
    All,
}

/// <summary>
/// Credentials for HTTP basic authentication, bound from <c>Web:HttpCredentials</c>.
/// </summary>
public sealed class PreceptWebHttpCredentials
{
    /// <summary>The user name.</summary>
    public string? Username { get; set; }

    /// <summary>The password. Belongs in an environment variable rather than in a settings file.</summary>
    public string? Password { get; set; }

    /// <summary>
    /// Restrict the credentials to this origin, scheme and port included —
    /// <c>https://staging.example.com</c>. Unset sends them wherever the page goes, including to a
    /// third-party host it happens to load an asset from.
    /// </summary>
    public string? Origin { get; set; }
}

/// <summary>
/// The proxy the browser is launched behind, bound from <c>Web:Proxy</c>.
/// </summary>
public sealed class PreceptWebProxySettings
{
    /// <summary>
    /// The proxy, as <c>http://host:port</c> or <c>socks5://host:port</c>. Nothing else here means
    /// anything without it.
    /// </summary>
    public string? Server { get; set; }

    /// <summary>
    /// Hosts to reach directly, comma-separated — <c>localhost,*.internal</c>. Normally where a
    /// container or a local stub goes, since a proxy cannot route to the agent's own loopback.
    /// </summary>
    public string? Bypass { get; set; }

    /// <summary>User name, where the proxy authenticates.</summary>
    public string? Username { get; set; }

    /// <summary>Password, where the proxy authenticates.</summary>
    public string? Password { get; set; }
}
