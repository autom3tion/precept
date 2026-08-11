using Microsoft.Extensions.Configuration;

namespace Precept;

/// <summary>
/// Run-wide settings, bound from <c>precept.json</c>, <c>precept.{environment}.json</c> and
/// <c>PRECEPT_*</c> environment variables, in that order of increasing precedence.
/// </summary>
public sealed class PreceptSettings
{
    /// <summary>Name of the environment under test, used to pick the settings overlay file.</summary>
    public string Environment { get; set; } = "local";

    /// <summary>How many tests may run concurrently. Defaults to the processor count.</summary>
    public int MaxParallelism { get; set; }

    /// <summary>Default per-test timeout in milliseconds; 0 disables the default timeout.</summary>
    public int DefaultTimeoutMilliseconds { get; set; }

    /// <summary>Default retry count applied to tests without an explicit <see cref="PreceptRetryAttribute"/>.</summary>
    public int DefaultRetryAttempts { get; set; } = 1;

    /// <summary>Directory for run artifacts, relative to the test binary unless rooted.</summary>
    public string ArtifactDirectory { get; set; } = "PreceptArtifacts";

    /// <summary>Settings for the web module.</summary>
    public PreceptWebSettings Web { get; set; } = new();

    /// <summary>Settings for the API module.</summary>
    public PreceptApiSettings Api { get; set; } = new();

    /// <summary>Named database connection strings for the data module.</summary>
    public Dictionary<string, string> ConnectionStrings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The configuration these settings were bound from, including sections Precept knows nothing
    /// about. Read your own sections through <see cref="GetSection{T}"/> rather than going through
    /// this directly.
    /// </summary>
    public IConfiguration Configuration { get; private set; } = EmptyConfiguration;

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
    public static PreceptSettings Load(string? basePath = null)
    {
        basePath ??= AppContext.BaseDirectory;

        var environment =
            System.Environment.GetEnvironmentVariable("PRECEPT_ENVIRONMENT") ??
            System.Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ??
            "local";

        var configuration = new ConfigurationBuilder()
            .SetBasePath(basePath)
            .AddJsonFile("precept.json", optional: true, reloadOnChange: false)
            .AddJsonFile($"precept.{environment}.json", optional: true, reloadOnChange: false)
            .AddEnvironmentVariables("PRECEPT_")
            .Build();

        var settings = new PreceptSettings { Environment = environment };
        configuration.Bind(settings);
        settings.Configuration = configuration;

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
