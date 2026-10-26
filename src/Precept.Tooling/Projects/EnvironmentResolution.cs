using System.Text.Json;

namespace Precept.Tooling.Projects;

/// <summary>One place the environment could have come from, and what it said.</summary>
/// <param name="Source">Human name of the source, in precedence order.</param>
/// <param name="Value">What it supplied, or <see langword="null"/> when it supplied nothing.</param>
/// <param name="Origin">Where the value was read from, for a reader who wants to go and look.</param>
internal sealed record EnvironmentCandidate(string Source, string? Value, string Origin);

/// <summary>
/// Replays <c>PreceptSettings.ResolveEnvironment</c> against a project on disk and reports which
/// source won.
/// </summary>
/// <remarks>
/// Not a call into <c>PreceptSettings.ResolveEnvironment</c>, deliberately: that reads the build
/// property through <see cref="AppContext"/>, which in this process is the MCP server's own
/// <c>runtimeconfig.json</c> and never the target project's. The order below has to match Core's,
/// and the one thing that keeps it honest is that both are documented in the same place — see the
/// configuration section of the root README.
/// </remarks>
internal static class EnvironmentResolution
{
    /// <summary>Walks the sources in precedence order.</summary>
    /// <param name="context">The project.</param>
    /// <param name="requested">A <c>--precept-environment</c> value, if one would be passed.</param>
    /// <param name="variable">Environment-variable lookup; the server's own process by default.</param>
    public static IReadOnlyList<EnvironmentCandidate> Candidates(
        ProjectContext context,
        string? requested = null,
        Func<string, string?>? variable = null)
    {
        variable ??= System.Environment.GetEnvironmentVariable;

        return
        [
            new("--precept-environment", Trim(requested), "command line"),
            new("PRECEPT_ENVIRONMENT", Trim(variable("PRECEPT_ENVIRONMENT")), "environment variable"),
            new("DOTNET_ENVIRONMENT", Trim(variable("DOTNET_ENVIRONMENT")), "environment variable"),
            BuildProperty(context),
            SettingsFile(context),
            new("default", PreceptSettings.DefaultEnvironment, "PreceptSettings.DefaultEnvironment"),
        ];
    }

    /// <summary>The environment that wins, and the candidate that supplied it.</summary>
    public static EnvironmentCandidate Resolve(
        ProjectContext context,
        string? requested = null,
        Func<string, string?>? variable = null) =>
        Candidates(context, requested, variable).First(candidate => !string.IsNullOrWhiteSpace(candidate.Value));

    /// <summary>
    /// Prefers the built <c>runtimeconfig.json</c> over the evaluated MSBuild property. The property
    /// only reaches the run by way of that file, so a project whose <c>PreceptEnvironment</c> was
    /// changed since the last build is still running the old value — which is exactly the confusion
    /// this tool exists to clear up.
    /// </summary>
    private static EnvironmentCandidate BuildProperty(ProjectContext context)
    {
        var assembly = context.Properties.GetValueOrDefault("AssemblyName");

        if (!string.IsNullOrWhiteSpace(assembly))
        {
            var runtimeConfig = Path.Combine(context.OutputDirectory, $"{assembly}.runtimeconfig.json");

            if (File.Exists(runtimeConfig) && ReadRuntimeConfig(runtimeConfig) is { } built)
            {
                return new("PreceptEnvironment (built)", built, runtimeConfig);
            }
        }

        var property = Trim(context.Properties.GetValueOrDefault("PreceptEnvironment"));

        return property is null
            ? new("PreceptEnvironment", null, "MSBuild property")
            : new("PreceptEnvironment (not yet built)", property, "MSBuild property — rebuild for it to take effect");
    }

    private static string? ReadRuntimeConfig(string path)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(path));

            return document.RootElement.TryGetProperty("runtimeOptions", out var options) &&
                   options.TryGetProperty("configProperties", out var properties) &&
                   properties.TryGetProperty(PreceptSettings.EnvironmentBuildProperty, out var value)
                ? Trim(value.GetString())
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private static EnvironmentCandidate SettingsFile(ProjectContext context)
    {
        using var document = context.ReadSettings(PreceptSettings.BaseFileName);

        var value = document is not null &&
                    document.RootElement.TryGetProperty("Environment", out var environment)
            ? Trim(environment.GetString())
            : null;

        return new($"\"Environment\" in {PreceptSettings.BaseFileName}", value, PreceptSettings.BaseFileName);
    }

    private static string? Trim(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
