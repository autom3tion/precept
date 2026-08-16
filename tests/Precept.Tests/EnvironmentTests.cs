namespace Precept.Tests;

/// <summary>
/// Covers how a run decides which environment it is against, and the file chain that decision
/// picks: <c>precept.json</c>, then <c>precept.{environment}.json</c>.
/// </summary>
/// <remarks>
/// These write real files and read real environment variables, because that is the whole mechanism
/// under test — a <see cref="Microsoft.Extensions.Configuration.IConfiguration"/> built by hand would
/// prove nothing about which overlay <see cref="PreceptSettings.Load"/> chooses.
/// </remarks>
[TestSuite("Environment selection")]
[TestCategory("unit")]
[NonParallelizable]
public class EnvironmentTests
{
    /// <summary>
    /// Runs <paramref name="action"/> against a throwaway directory holding the given files, with
    /// the environment variables that would otherwise decide the answer cleared.
    /// </summary>
    private static void InDirectory(Action<string> action, params (string Name, string Content)[] files)
    {
        var precept = Environment.GetEnvironmentVariable("PRECEPT_ENVIRONMENT");
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
        var directory = Path.Combine(Path.GetTempPath(), $"precept-env-{Guid.NewGuid():N}");

        Environment.SetEnvironmentVariable("PRECEPT_ENVIRONMENT", null);
        Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", null);
        Directory.CreateDirectory(directory);

        try
        {
            foreach (var (name, content) in files)
            {
                File.WriteAllText(Path.Combine(directory, name), content);
            }

            action(directory);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PRECEPT_ENVIRONMENT", precept);
            Environment.SetEnvironmentVariable("DOTNET_ENVIRONMENT", dotnet);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test("Nothing selecting an environment gives 'local'")]
    public void DefaultsToLocal() =>
        InDirectory(directory =>
            Check.Equal("local", PreceptSettings.Load(directory).Environment, "the default"));

    [Test("precept.json may name the team's default environment")]
    public void DeclaredInBaseFile() =>
        InDirectory(
            directory => Check.Equal("staging", PreceptSettings.Load(directory).Environment, "declared in precept.json"),
            ("precept.json", """{ "Environment": "staging" }"""));

    /// <summary>
    /// Runs <paramref name="action"/> with the environment a build would have stamped into
    /// <c>runtimeconfig.json</c>, then clears it again.
    /// </summary>
    /// <remarks>
    /// <c>AppDomain.SetData</c> writes to the same store <c>AppContext.GetData</c> reads, which is
    /// the only way to stand in for a build property from inside an already-running process.
    /// </remarks>
    private static void WithBuildEnvironment(string? environment, Action action)
    {
        AppDomain.CurrentDomain.SetData(PreceptSettings.EnvironmentBuildProperty, environment);

        try
        {
            action();
        }
        finally
        {
            AppDomain.CurrentDomain.SetData(PreceptSettings.EnvironmentBuildProperty, null);
        }
    }

    [Test("A build configuration can name the environment")]
    public void DeclaredByTheBuild() =>
        InDirectory(
            directory => WithBuildEnvironment(
                "stage",
                () => Check.Equal(
                    "stage",
                    PreceptSettings.Load(directory).Environment,
                    "the build configuration wins over the default in precept.json")),
            ("precept.json", """{ "Environment": "dev" }"""));

    [Test("A build that says nothing leaves precept.json in charge")]
    public void BuildWithoutAnEnvironment() =>
        InDirectory(
            directory => WithBuildEnvironment(
                null,
                () => Check.Equal("dev", PreceptSettings.Load(directory).Environment, "back to the declared default")),
            ("precept.json", """{ "Environment": "dev" }"""));

    [Test("PRECEPT_ENVIRONMENT overrides the build configuration")]
    public void VariableOverridesTheBuild() =>
        InDirectory(
            directory => WithBuildEnvironment(
                "stage",
                () =>
                {
                    Environment.SetEnvironmentVariable("PRECEPT_ENVIRONMENT", "ci");
                    Check.Equal("ci", PreceptSettings.Load(directory).Environment, "a shell or agent still wins");
                }),
            ("precept.json", """{ "Environment": "dev" }"""));

    [Test("An explicitly requested environment overrides the build configuration")]
    public void RequestedOverridesTheBuild() =>
        InDirectory(
            directory => WithBuildEnvironment(
                "stage",
                () => Check.Equal("prod", PreceptSettings.Load(directory, "prod").Environment, "the request wins")));

    [Test("PRECEPT_ENVIRONMENT overrides what precept.json declares")]
    public void VariableOverridesTheFile() =>
        InDirectory(
            directory =>
            {
                Environment.SetEnvironmentVariable("PRECEPT_ENVIRONMENT", "ci");
                Check.Equal("ci", PreceptSettings.Load(directory).Environment, "the variable wins");
            },
            ("precept.json", """{ "Environment": "staging" }"""));

    [Test("An overlay cannot name the environment: that decision is already made")]
    public void OverlayCannotNameTheEnvironment() =>
        InDirectory(
            directory => Check.Equal(
                "staging",
                PreceptSettings.Load(directory).Environment,
                "the overlay is chosen before it is read, so its own Environment key does nothing"),
            ("precept.json", """{ "Environment": "staging" }"""),
            ("precept.staging.json", """{ "Environment": "qa" }"""));

    [Test("An explicitly requested environment overrides everything")]
    public void RequestedOverridesEverything() =>
        InDirectory(
            directory =>
            {
                Environment.SetEnvironmentVariable("PRECEPT_ENVIRONMENT", "ci");

                // What --precept-environment supplies.
                Check.Equal("prod", PreceptSettings.Load(directory, "prod").Environment, "the request wins");
            },
            ("precept.json", """{ "Environment": "staging" }"""));

    [Test("The chosen environment decides which overlay is loaded")]
    public void OverlayFollowsTheEnvironment() =>
        InDirectory(
            directory =>
            {
                var settings = PreceptSettings.Load(directory);
                var service = settings.GetSection<ServiceSettings>();

                Check.Equal("staging", settings.Environment, "declared in precept.json");
                Check.Equal("https://staging.example.com", service.BaseUrl, "from the staging overlay");
                Check.Equal(45_000, service.TimeoutMilliseconds, "left alone by the overlay");
            },
            ("precept.json", """{ "Environment": "staging", "Service": { "BaseUrl": "https://base.example.com", "TimeoutMilliseconds": 45000 } }"""),
            ("precept.staging.json", """{ "Service": { "BaseUrl": "https://staging.example.com" } }"""),
            ("precept.local.json", """{ "Service": { "BaseUrl": "https://never.example.com" } }"""));

    [Test("An Environment key cannot contradict the overlay that was actually loaded")]
    public void EnvironmentIsNotOverwrittenByBinding() =>
        InDirectory(
            directory =>
            {
                var settings = PreceptSettings.Load(directory, "staging");

                // precept.json says 'qa', but 'staging' is what was asked for and what was loaded.
                Check.Equal("staging", settings.Environment, "reported environment matches the loaded overlay");
                Check.Equal(
                    "https://staging.example.com",
                    settings.GetSection<ServiceSettings>().BaseUrl,
                    "and the staging overlay really was read");
            },
            ("precept.json", """{ "Environment": "qa" }"""),
            ("precept.staging.json", """{ "Service": { "BaseUrl": "https://staging.example.com" } }"""),
            ("precept.qa.json", """{ "Service": { "BaseUrl": "https://qa.example.com" } }"""));

    [Test("The overlay path is reported whether or not the file exists")]
    public void ReportsTheOverlayPath() =>
        InDirectory(
            directory =>
            {
                var settings = PreceptSettings.Load(directory, "nope");

                Check.Equal(Path.Combine(directory, "precept.nope.json"), settings.EnvironmentFilePath, "the expected path");
                Check.False(File.Exists(settings.EnvironmentFilePath), "which is what lets the runner warn about it");
            });

    [Test("A filter is bound from configuration and replaced outright by an overlay")]
    public void FilterOverlaysCleanly() =>
        InDirectory(
            directory =>
            {
                Check.Equal("wip or name:*PayPal*", PreceptSettings.Load(directory, "local").Filter.Exclude, "the base filter");
                Check.Equal("wip", PreceptSettings.Load(directory, "prod").Filter.Exclude, "replaced by the overlay");
                Check.True(PreceptSettings.Load(directory, "sandbox").Filter.IsEmpty, "and cleared by an empty one");
            },
            ("precept.json", """{ "Filter": { "Exclude": "wip or name:*PayPal*" } }"""),
            ("precept.prod.json", """{ "Filter": { "Exclude": "wip" } }"""),
            ("precept.sandbox.json", """{ "Filter": { "Exclude": "" } }"""));

    /// <summary>
    /// A section of a suite's own, read back through <see cref="PreceptSettings.GetSection{T}"/> and
    /// bound to <c>"Service"</c> by the naming convention.
    /// </summary>
    /// <remarks>
    /// Declared here rather than borrowing a module's settings class, so that what the overlay chain
    /// does is asserted without this suite depending on whichever package happens to own a section
    /// today — the arrangement these tests exist to describe applies to every section equally.
    /// </remarks>
    private sealed class ServiceSettings
    {
        public string? BaseUrl { get; set; }

        public int TimeoutMilliseconds { get; set; }
    }
}
