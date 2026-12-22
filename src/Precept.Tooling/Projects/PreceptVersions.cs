using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace Precept.Tooling.Projects;

/// <summary>The Precept a project is built against, and where that was read from.</summary>
/// <param name="Version">The version, without build metadata.</param>
/// <param name="Origin">The file it was read from, for a reader who wants to go and look.</param>
internal sealed record ProjectVersion(string Version, string Origin);

/// <summary>
/// Which Precept is answering, and which one the project actually runs.
/// </summary>
/// <remarks>
/// A tool package bundles its dependencies, so this server carries a copy of <c>Precept.Core</c> and
/// answers out of it: <c>precept_validate_filter</c> parses with <em>this</em> version's parser, and
/// the environment order and settings names it reports are this version's too. A global install is
/// one version for the whole machine, so a developer with two repositories on two Precept versions
/// gets a confidently wrong answer in one of them. Nothing here can prevent that — what it can do is
/// say so.
/// </remarks>
internal static class PreceptVersions
{
    /// <summary>The Precept this server answers with.</summary>
    /// <remarks>
    /// Read from <c>Precept.Core</c> rather than from the server's own assembly. The two are stamped
    /// together by the release, but it is Core that supplies the rules being reported, and naming the
    /// assembly the answer came out of is the point.
    /// </remarks>
    public static string Server { get; } = Read(typeof(PreceptSettings).Assembly);

    /// <summary>The Precept the project is built against, or <see langword="null"/> if it cannot be told.</summary>
    public static ProjectVersion? ForProject(ProjectContext context) =>
        FromRestore(context) ?? FromOutput(context);

    /// <summary>
    /// Whether two versions could answer differently. Precept's own rule: a major-level change bumps
    /// the minor while the major is 0, so at 0.x the minor is what carries a breaking change.
    /// </summary>
    public static bool Diverge(string server, string project)
    {
        var (serverMajor, serverMinor) = Parse(server);
        var (projectMajor, projectMinor) = Parse(project);

        if (serverMajor < 0 || projectMajor < 0)
        {
            // Something unparseable. Reporting a skew on a version neither side understood would be
            // crying wolf, and this warning is only worth anything if it stays rare.
            return false;
        }

        return serverMajor != projectMajor || (serverMajor == 0 && serverMinor != projectMinor);
    }

    /// <summary>Whether a version comes before the release that <paramref name="minimum"/> names. False when either is not a version.</summary>
    /// <remarks>Major and minor only: a feature arrives with one of those, and a release candidate of it has it too.</remarks>
    public static bool IsOlderThan(string version, string minimum)
    {
        var (actual, needed) = (Parse(version), Parse(minimum));

        return actual.Major >= 0 && needed.Major >= 0 && actual.CompareTo(needed) < 0;
    }

    /// <summary>One line stating which Precept produced an answer, and how far it can be trusted.</summary>
    public static string Provenance(ProjectContext context)
    {
        var project = ForProject(context);

        if (project is null)
        {
            return $"Answered out of the Precept {Server} this server carries. The project's own version " +
                   "could not be read — it has not been restored or built — so the two were not compared.";
        }

        return Diverge(Server, project.Version)
            ? $"Answered out of the Precept {Server} this server carries, but the project is built against " +
              $"{project.Version} ({project.Origin}). Where the two disagree the project's version is what " +
              "the run obeys, so treat any rule reported here as this server's rather than as the project's."
            : $"Answered out of the Precept {Server} this server carries, which agrees with the project's " +
              $"{project.Version}.";
    }

    /// <summary>
    /// What restore resolved, which is what the build uses. A <c>ProjectReference</c> into a source
    /// checkout appears here too, with the version that source declares.
    /// </summary>
    private static ProjectVersion? FromRestore(ProjectContext context)
    {
        var assets = Path.Combine(context.Directory.FullName, "obj", "project.assets.json");

        if (!File.Exists(assets))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(assets));

            if (!document.RootElement.TryGetProperty("libraries", out var libraries))
            {
                return null;
            }

            // Core is the one that matters — it holds the filter parser and the settings this server
            // reports on — but any Precept package pins the same release, so the first will do.
            var names = libraries.EnumerateObject().Select(library => library.Name).ToArray();
            var identity = names.FirstOrDefault(name => name.StartsWith("Precept.Core/", StringComparison.Ordinal))
                           ?? names.FirstOrDefault(name => name.StartsWith("Precept.", StringComparison.Ordinal));

            return identity?.Split('/') is [_, var version]
                ? new ProjectVersion(Strip(version), Path.Combine("obj", "project.assets.json"))
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>The assembly the run will actually load, for a project that has been built.</summary>
    private static ProjectVersion? FromOutput(ProjectContext context)
    {
        var assembly = Path.Combine(context.OutputDirectory, "Precept.Core.dll");

        if (!File.Exists(assembly))
        {
            return null;
        }

        try
        {
            var version = FileVersionInfo.GetVersionInfo(assembly).ProductVersion;

            return string.IsNullOrWhiteSpace(version)
                ? null
                : new ProjectVersion(Strip(version), Path.Combine(Path.GetFileName(context.OutputDirectory), "Precept.Core.dll"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Read(Assembly assembly) =>
        Strip(assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
              ?? assembly.GetName().Version?.ToString()
              ?? "unknown");

    /// <summary>Drops build metadata: <c>0.2.0+abc123</c> and <c>0.2.0</c> are the same release.</summary>
    private static string Strip(string version) => version.Split('+')[0].Trim();

    /// <summary>Major and minor, or <c>(-1, -1)</c> for anything that is not a version.</summary>
    private static (int Major, int Minor) Parse(string version)
    {
        var parts = version.Split('-')[0].Split('.');

        return parts.Length >= 2 &&
               int.TryParse(parts[0], out var major) &&
               int.TryParse(parts[1], out var minor)
            ? (major, minor)
            : (-1, -1);
    }
}
