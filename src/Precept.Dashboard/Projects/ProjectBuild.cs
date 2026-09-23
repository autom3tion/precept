namespace Precept.Dashboard.Projects;

/// <summary>
/// The processes a listing and a launch both start before the app itself: the build, and for a
/// multi-target project the question of where the built app is. One definition, so a listing and a
/// launch never disagree about which app they ran.
/// </summary>
internal static class ProjectBuild
{
    private static readonly IReadOnlyDictionary<string, string> NoVariables = new Dictionary<string, string>();

    public static string Folder(string projectPath) => Path.GetDirectoryName(Path.GetFullPath(projectPath))!;

    public static ProcessSpec Build(string projectPath) =>
        new("dotnet", ["build", projectPath, "-nologo", "-v", "q"], Folder(projectPath), NoVariables);

    /// <summary>
    /// A multi-target project evaluates to no TargetPath at all: only an inner build, one per
    /// framework, has an output. Asked for the first framework, the one a plain <c>dotnet run</c> picks.
    /// </summary>
    public static ProcessSpec TargetPath(string projectPath, string framework) =>
        new("dotnet", ["msbuild", projectPath, "-nologo", "-getProperty:TargetPath", $"-p:TargetFramework={framework}"], Folder(projectPath), NoVariables);

    /// <summary>What <see cref="TargetPath"/> printed: the path is its last line.</summary>
    public static string? ReadTargetPath(IEnumerable<string> lines) =>
        lines.LastOrDefault(line => !string.IsNullOrWhiteSpace(line))?.Trim();
}
