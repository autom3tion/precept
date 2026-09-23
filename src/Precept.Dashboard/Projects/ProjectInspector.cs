using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Precept.Tooling.Projects;

namespace Precept.Dashboard.Projects;

internal sealed record ProjectFacts(
    string Name,
    string? PreceptVersion,
    string DefaultEnvironment,
    string DefaultEnvironmentOrigin,
    IReadOnlyList<string> Environments,
    string TargetPath,
    IReadOnlyList<string> TargetFrameworks,
    [property: JsonIgnore] bool IsTestProject = true)
{
    /// <summary>The verdict on a project that builds but has no tests to run; the catalog lists none of these.</summary>
    public static ProjectFacts NotATestProject(string name) => new(name, null, "", "", [], "", [], IsTestProject: false);
}

internal delegate Task<ProjectFacts> ProjectInspect(string projectPath, CancellationToken ct);

/// <summary>What the dashboard needs to know about a project before it can list or run its tests.</summary>
internal static partial class ProjectInspector
{
    public const string SourceVersion = "source";

    private const string Prefix = "precept.";
    private const string Suffix = ".json";

    public static async Task<ProjectFacts> InspectAsync(
        string projectPath,
        CancellationToken ct,
        ProjectEvaluator? evaluate = null,
        Func<string, string?>? variable = null)
    {
        var context = await ProjectContext.LoadAsync(projectPath, ct, evaluate);

        // Without evaluated values there is no TargetPath, and a project the dashboard cannot build
        // or run is better shown as an error with MSBuild's reason than as a project that fails later.
        if (!context.Evaluated)
        {
            throw new InvalidOperationException(context.Notes.FirstOrDefault() ?? "MSBuild could not evaluate the project.");
        }

        var name = context.Property("AssemblyName") is { Length: > 0 } assembly
            ? assembly
            : Path.GetFileNameWithoutExtension(context.ProjectFile.Name);

        if (!IsTestProject(context))
        {
            return ProjectFacts.NotATestProject(name);
        }

        var environment = EnvironmentResolution.Resolve(context, variable: variable);
        var defaultName = environment.Value!;

        return new ProjectFacts(
            name,
            Version(context),
            defaultName,
            environment.Source,
            Environments(context, defaultName),
            context.TargetPath,
            context.TargetFrameworks);
    }

    /// <summary>
    /// Whether the project is a test app the dashboard can run. The scan picks every project that
    /// mentions Precept.TestPlatform, which also finds a library of shared steps and a tool such as
    /// the MCP server; neither has a test to run.
    /// </summary>
    internal static bool IsTestProject(ProjectContext context)
    {
        if (string.Equals(context.Property("IsTestingPlatformApplication"), "false", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Before restore the package's props are not imported, and they are what make a test project
        // an Exe: unrestored, a test project reads as a library. It is kept until restore can tell;
        // restore's output is in the catalog's stamp, so the question is asked again then.
        if (!File.Exists(Path.Combine(context.Directory.FullName, "obj", "project.assets.json")))
        {
            return true;
        }

        return string.Equals(context.Property("OutputType"), "Exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Stable across restarts and across the page and the server, so a project can be named in a
    /// command without the command carrying a path.
    /// </summary>
    public static string IdFor(string projectPath) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(projectPath))))[..16];

    /// <summary>
    /// A ProjectReference into a Precept checkout restores as a project whose version is whatever the
    /// checkout declares, which would read as a released version it is not.
    /// </summary>
    private static string? Version(ProjectContext context)
    {
        if (!context.References("Precept.TestPlatform"))
        {
            try
            {
                if (TestPlatformProjectReference().IsMatch(File.ReadAllText(context.ProjectFile.FullName)))
                {
                    return SourceVersion;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Unreadable now though it was evaluated a moment ago; the restored version still answers.
            }
        }

        return PreceptVersions.ForProject(context)?.Version;
    }

    /// <summary>
    /// The default always comes first, whether or not a settings file names it: a run with no
    /// environment argument runs it, so it has to be offered.
    /// </summary>
    private static IReadOnlyList<string> Environments(ProjectContext context, string defaultName)
    {
        var overlays = context.SettingsFiles
            .Select(Path.GetFileName)
            .Select(file => file!)
            .Where(file => file.Length > Prefix.Length + Suffix.Length &&
                           file.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
                           file.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
            .Select(file => file[Prefix.Length..^Suffix.Length])
            .Where(overlay => overlay != defaultName)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);

        return [defaultName, .. overlays];
    }

    [GeneratedRegex("""<ProjectReference\s[^>]*Include\s*=\s*"[^"]*Precept\.TestPlatform""", RegexOptions.IgnoreCase)]
    private static partial Regex TestPlatformProjectReference();
}
