using Microsoft.Extensions.Configuration;

namespace Precept;

/// <summary>
/// Run-wide settings, bound from <c>precept.json</c>, <c>precept.{environment}.json</c> and
/// <c>PRECEPT_*</c> environment variables, in that order of increasing precedence.
/// </summary>
public sealed class PreceptSettings
{
    /// <summary>The environment assumed when nothing selects one.</summary>
    public const string DefaultEnvironment = "local";

    /// <summary>The settings file every run starts from.</summary>
    public const string BaseFileName = "precept.json";

    /// <summary>
    /// The <c>runtimeconfig.json</c> property a build writes the environment to, read back through
    /// <see cref="AppContext.GetData"/>. Set it with the <c>PreceptEnvironment</c> MSBuild property
    /// rather than by hand.
    /// </summary>
    public const string EnvironmentBuildProperty = "Precept.Environment";

    /// <summary>Name of the environment under test, used to pick the settings overlay file.</summary>
    public string Environment { get; set; } = DefaultEnvironment;

    /// <summary>
    /// Whether this run is on a build agent. Detected from the variables the common CI systems set,
    /// and overridable like any other setting — <c>PRECEPT_ISCONTINUOUSINTEGRATION=true</c> makes a
    /// developer's run behave as a CI one for the evening, without a file to edit and revert.
    /// </summary>
    /// <remarks>
    /// This is a different axis from <see cref="Environment"/>, which says <em>what</em> is under
    /// test. Where the run happens decides other things: the shipped reporters are CI-only by
    /// default, so a suite that files results against a shared dashboard on the agent neither posts
    /// from a laptop nor complains there about the credentials a laptop has no business holding.
    /// See <see cref="PreceptReportingSettings.CiOnly"/>.
    /// </remarks>
    public bool IsContinuousIntegration { get; set; } = DetectedContinuousIntegration;

    /// <summary>
    /// How many units of work may be in flight at once, where a unit is whatever
    /// <see cref="ParallelScope"/> says it is. Defaults to the processor count. A run cannot exceed
    /// the number of units it actually has, so this is a ceiling and not a target.
    /// </summary>
    public int MaxParallelism { get; set; }

    /// <summary>Whether a class or a single test is one unit of parallel work. Defaults to the class.</summary>
    public PreceptParallelScope ParallelScope { get; set; } = PreceptParallelScope.Class;

    /// <summary>Default per-test timeout in milliseconds; 0 disables the default timeout.</summary>
    public int DefaultTimeoutMilliseconds { get; set; }

    /// <summary>
    /// How many times a failing test is rerun when it has no explicit <see cref="RetryAttribute"/>.
    /// 0 — the default — reruns nothing; 2 means a test may run three times in all.
    /// </summary>
    public int DefaultRetries { get; set; }

    /// <summary>Directory for run artifacts, relative to the test binary unless rooted.</summary>
    public string ArtifactDirectory { get; set; } = "PreceptArtifacts";

    /// <summary>Tests that this run pretends do not exist. See <see cref="PreceptFilterSettings"/>.</summary>
    public PreceptFilterSettings Filter { get; set; } = new();

    /// <summary>Settings for the web module.</summary>
    public PreceptWebSettings Web { get; set; } = new();

    /// <summary>Settings for the API module.</summary>
    public PreceptApiSettings Api { get; set; } = new();

    /// <summary>Settings for the assertion engine.</summary>
    public PreceptAssertionSettings Assertions { get; set; } = new();

    /// <summary>
    /// Settings for the reporting pipeline. Each reporter's own settings live in a subsection of
    /// the same <c>Reporting</c> block and are bound separately — see
    /// <see cref="PreceptReportingSettings"/>.
    /// </summary>
    public PreceptReportingSettings Reporting { get; set; } = new();

    /// <summary>Named database connection strings for the data module.</summary>
    public Dictionary<string, string> ConnectionStrings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The configuration these settings were bound from, including sections Precept knows nothing
    /// about. Read your own sections through <see cref="GetSection{T}"/> rather than going through
    /// this directly.
    /// </summary>
    public IConfiguration Configuration { get; private set; } = EmptyConfiguration;

    /// <summary>Directory the settings files were read from — normally the test binary's own.</summary>
    public string BasePath { get; private set; } = AppContext.BaseDirectory;

    /// <summary>
    /// Where the overlay for <see cref="Environment"/> would be, whether or not it exists. A run
    /// against an environment with no overlay is worth pointing out: usually the name is a typo, and
    /// the suite is quietly using the defaults from <c>precept.json</c>.
    /// </summary>
    public string EnvironmentFilePath => Path.Combine(BasePath, $"precept.{Environment}.json");

    private static readonly IConfiguration EmptyConfiguration = new ConfigurationBuilder().Build();

    /// <summary>
    /// Binds a configuration section onto a new <typeparamref name="T"/>. This is how a project adds
    /// settings of its own — auth credentials, feature flags, a service address — without Precept
    /// having to know the shape in advance.
    /// </summary>
    /// <typeparam name="T">Settings class with a parameterless constructor and settable properties.</typeparam>
    /// <param name="section">
    /// Section name. Defaults to the type's name with a <c>Precept</c> prefix and a
    /// <c>Settings</c> or <c>Options</c> suffix removed, so <c>AuthSettings</c> reads <c>"Auth"</c>.
    /// </param>
    /// <remarks>
    /// A missing section is not an error: you get an instance carrying its own property defaults, so
    /// a settings class with sensible defaults needs no entry in <c>precept.json</c> at all. Sections
    /// are overlaid and overridden by environment variables the same way the built-in ones are —
    /// <c>PRECEPT_AUTH__CLIENTSECRET</c> sets <c>Auth:ClientSecret</c>.
    /// </remarks>
    /// <example>
    /// <code>
    /// public sealed class AuthSettings
    /// {
    ///     public string? TokenEndpoint { get; set; }
    ///     public string? ClientId { get; set; }
    ///     public string? ClientSecret { get; set; }
    /// }
    ///
    /// var auth = settings.GetSection&lt;AuthSettings&gt;();
    /// </code>
    /// </example>
    public T GetSection<T>(string? section = null) where T : new()
    {
        var value = new T();
        Configuration.GetSection(section ?? SectionNameFor(typeof(T))).Bind(value);
        return value;
    }

    /// <summary>
    /// The configuration section a settings type binds to by default: its name without a
    /// <c>Precept</c> prefix or a <c>Settings</c>/<c>Options</c> suffix. <c>PreceptGrpcSettings</c>
    /// gives <c>Grpc</c>; a type left with nothing after trimming keeps its full name.
    /// </summary>
    public static string SectionNameFor(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        var name = type.Name.AsSpan();

        if (name.StartsWith("Precept", StringComparison.Ordinal))
        {
            name = name["Precept".Length..];
        }

        foreach (var suffix in (ReadOnlySpan<string>)["Settings", "Options", "Configuration", "Config"])
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal))
            {
                name = name[..^suffix.Length];
                break;
            }
        }

        return name.IsEmpty ? type.Name : name.ToString();
    }

    /// <summary>
    /// Binds settings from a configuration you built yourself, rather than from the standard sources.
    /// Useful when a suite already has a configuration pipeline, and in tests over settings classes.
    /// </summary>
    public static PreceptSettings FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var settings = new PreceptSettings();
        configuration.Bind(settings);
        settings.Configuration = configuration;
        return settings;
    }

    /// <summary>Loads settings using the standard Precept configuration sources.</summary>
    /// <param name="basePath">Directory the settings files are read from. Defaults to the test binary's.</param>
    /// <param name="environment">
    /// Environment to load, overriding every other source. This is what <c>--precept-environment</c>
    /// supplies; pass <see langword="null"/> to let <see cref="ResolveEnvironment"/> decide.
    /// </param>
    public static PreceptSettings Load(string? basePath = null, string? environment = null)
    {
        basePath ??= AppContext.BaseDirectory;
        environment = ResolveEnvironment(basePath, environment);

        var configuration = new ConfigurationBuilder()
            .SetBasePath(basePath)
            .AddJsonFile(BaseFileName, optional: true, reloadOnChange: false)
            .AddJsonFile($"precept.{environment}.json", optional: true, reloadOnChange: false)
            .AddEnvironmentVariables("PRECEPT_")
            .Build();

        var settings = new PreceptSettings();
        configuration.Bind(settings);
        settings.Configuration = configuration;
        settings.BasePath = basePath;

        // Assigned after the bind on purpose. The environment decided which overlay was loaded, so
        // an "Environment" key inside these files must not be able to contradict it — otherwise the
        // run reports one environment while holding the settings of another.
        settings.Environment = environment;

        if (settings.MaxParallelism <= 0)
        {
            settings.MaxParallelism = System.Environment.ProcessorCount;
        }

        if (!Path.IsPathRooted(settings.ArtifactDirectory))
        {
            settings.ArtifactDirectory = Path.Combine(basePath, settings.ArtifactDirectory);
        }

        return settings;
    }

    /// <summary>
    /// Works out which environment a run is against, first non-empty source winning:
    /// <paramref name="requested"/> (the command line), <c>PRECEPT_ENVIRONMENT</c>,
    /// <c>DOTNET_ENVIRONMENT</c>, the build configuration, <c>"Environment"</c> in
    /// <c>precept.json</c>, then <see cref="DefaultEnvironment"/>.
    /// </summary>
    /// <remarks>
    /// <c>precept.json</c> is read here rather than taken from the main chain, because the answer is
    /// what decides which overlay that chain loads. Nothing later can be consulted for it without
    /// the question becoming circular, which is why an <c>"Environment"</c> key in an overlay does
    /// nothing.
    /// </remarks>
    public static string ResolveEnvironment(string? basePath = null, string? requested = null)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return requested.Trim();
        }

        var fromVariable =
            System.Environment.GetEnvironmentVariable("PRECEPT_ENVIRONMENT") ??
            System.Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");

        if (!string.IsNullOrWhiteSpace(fromVariable))
        {
            return fromVariable.Trim();
        }

        if (EnvironmentFromBuild() is { } built)
        {
            return built;
        }

        var declared = new ConfigurationBuilder()
            .SetBasePath(basePath ?? AppContext.BaseDirectory)
            .AddJsonFile(BaseFileName, optional: true, reloadOnChange: false)
            .Build()["Environment"];

        return string.IsNullOrWhiteSpace(declared) ? DefaultEnvironment : declared.Trim();
    }

    /// <summary>
    /// The environment the build stamped into <c>runtimeconfig.json</c>, or <see langword="null"/>
    /// when the build said nothing.
    /// </summary>
    /// <remarks>
    /// This is what turns a build configuration into an environment: a project sets
    /// <c>&lt;PreceptEnvironment&gt;</c> under a <c>Condition</c> on <c>$(Configuration)</c>, and
    /// Precept's build targets carry it here through a <c>RuntimeHostConfigurationOption</c>.
    /// Picking <c>Stage</c> from an IDE's configuration list is then all a developer does — no file
    /// to edit, so nothing to leave modified in a working tree or push by accident.
    /// <para>
    /// It sits below the environment variables so that a shell or a build agent still overrides it,
    /// and above <c>precept.json</c> so that choosing a configuration overrides the team's default.
    /// </para>
    /// </remarks>
    private static string? EnvironmentFromBuild() =>
        AppContext.GetData(EnvironmentBuildProperty) is string value && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    /// <summary>
    /// Whether the variables given are a build agent's. Takes the lookup as a parameter so the rules
    /// can be tested without a process-wide environment, which parallel tests cannot share.
    /// </summary>
    /// <param name="variable">Where a variable is read from — normally <c>Environment.GetEnvironmentVariable</c>.</param>
    /// <remarks>
    /// Every name here is set by one system and by nothing else, so its presence is the whole test.
    /// <c>CI</c> is the exception: it is the closest thing to a convention, and it is also the one a
    /// person exports by hand — which is why <c>CI=false</c> has to mean what it says rather than
    /// counting as "present".
    /// </remarks>
    public static bool DetectContinuousIntegration(Func<string, string?> variable)
    {
        ArgumentNullException.ThrowIfNull(variable);

        if (variable("CI") is { } ci && !string.IsNullOrWhiteSpace(ci))
        {
            var value = ci.Trim();
            return !value.Equals("false", StringComparison.OrdinalIgnoreCase)
                   && !value.Equals("0", StringComparison.Ordinal)
                   && !value.Equals("no", StringComparison.OrdinalIgnoreCase);
        }

        foreach (var name in CiVariables)
        {
            if (!string.IsNullOrWhiteSpace(variable(name)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// One variable per system, and both spellings of Bamboo's because a lookup is case-insensitive
    /// on Windows and not on anything else. <c>BUILD_BUILDID</c> is there for the self-hosted Azure
    /// DevOps agent that exports the build variables without <c>TF_BUILD</c>.
    /// </summary>
    private static readonly string[] CiVariables =
    [
        "TF_BUILD",
        "BUILD_BUILDID",
        "GITHUB_ACTIONS",
        "GITLAB_CI",
        "JENKINS_URL",
        "HUDSON_URL",
        "TEAMCITY_VERSION",
        "bamboo_buildKey",
        "BAMBOO_BUILDKEY",
        "CIRCLECI",
        "APPVEYOR",
        "BUILDKITE",
        "DRONE",
        "CODEBUILD_BUILD_ID",
        "TRAVIS",
    ];

    /// <summary>
    /// Read once, and declared after <see cref="CiVariables"/> because static initialisers run in
    /// the order they are written. A process's environment does not change under it, and every
    /// settings object built during a run would otherwise walk the whole list again.
    /// </summary>
    private static readonly bool DetectedContinuousIntegration =
        DetectContinuousIntegration(System.Environment.GetEnvironmentVariable);
}

/// <summary>
/// Tests this run treats as though they had never been written: they are absent from the run, from
/// the report, and from a test explorer's tree, rather than reported as skipped.
/// </summary>
/// <remarks>
/// <para>
/// This is the environment's own policy — a suite that cannot pass against production data, a pack
/// that needs a payment sandbox — as opposed to <c>--precept-filter</c>, which selects among the
/// tests that exist. Both are <see cref="TestFilterExpression"/>s, and the command line cannot
/// select a test this filter has removed.
/// </para>
/// <para>
/// Both properties are single expressions rather than lists so that an overlay can replace them
/// outright: <c>precept.prod.json</c> setting <c>"Exclude": ""</c> clears whatever
/// <c>precept.json</c> asked for, and <c>PRECEPT_FILTER__EXCLUDE</c> overrides both from CI. A JSON
/// array could do neither — <see cref="IConfiguration"/> merges arrays element by element, and an
/// empty one clears nothing.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// {
///   "Filter": {
///     "Include": "smoke or regression",
///     "Exclude": "wip or name:*PayPal* or class:*.LegacyTests"
///   }
/// }
/// </code>
/// </example>
public sealed class PreceptFilterSettings
{
    /// <summary>Run only tests matching this expression. Empty runs everything.</summary>
    public string? Include { get; set; }

    /// <summary>Remove tests matching this expression, whatever <see cref="Include"/> says.</summary>
    public string? Exclude { get; set; }

    /// <summary>True when neither expression is set, and the filter therefore does nothing.</summary>
    public bool IsEmpty => string.IsNullOrWhiteSpace(Include) && string.IsNullOrWhiteSpace(Exclude);

    /// <summary>Parses <see cref="Include"/>, or <see langword="null"/> when it is not set.</summary>
    public TestFilterExpression? ParseInclude() => ParseOrThrow(Include, "Filter:Include");

    /// <summary>Parses <see cref="Exclude"/>, or <see langword="null"/> when it is not set.</summary>
    public TestFilterExpression? ParseExclude() => ParseOrThrow(Exclude, "Filter:Exclude");

    /// <summary>
    /// Reports a malformed expression against the configuration key it came from, so the message
    /// says where to go and fix it rather than only what was wrong.
    /// </summary>
    private static TestFilterExpression? ParseOrThrow(string? expression, string key)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return null;
        }

        if (!TestFilterExpression.TryParse(expression, out var parsed, out var error))
        {
            throw new InvalidOperationException($"'{key}' in precept.json is not a valid test filter. {error}");
        }

        return parsed;
    }
}

/// <summary>Browser automation settings.</summary>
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

/// <summary>
/// Settings for assertions that wait — those built with <c>Assert.Eventually</c>. An assertion over
/// a value already in hand is decided immediately and reads none of this.
/// </summary>
public sealed class PreceptAssertionSettings
{
    /// <summary>How long a waiting assertion keeps re-reading its value, in milliseconds.</summary>
    public int TimeoutMilliseconds { get; set; } = 5_000;

    /// <summary>How long to wait between attempts, in milliseconds.</summary>
    public int PollIntervalMilliseconds { get; set; } = 100;
}

/// <summary>HTTP API settings.</summary>
public sealed class PreceptApiSettings
{
    /// <summary>Base address that relative request paths are resolved against.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Request timeout in milliseconds.</summary>
    public int TimeoutMilliseconds { get; set; } = 30_000;

    /// <summary>Headers sent with every request.</summary>
    public Dictionary<string, string> DefaultHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Attach full request and response bodies to the test log.</summary>
    public bool LogPayloads { get; set; } = true;
}
