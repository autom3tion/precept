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
