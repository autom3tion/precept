namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// What a run tells the dashboard about where it came from: the project it was built from, so the
/// dashboard can list it as a card, and the launch that started it, so a project view can follow
/// the run it asked for.
/// </summary>
internal static class RunOrigin
{
    public const string ProjectPathProperty = "Precept.ProjectPath";
    public const string LaunchVariable = "PRECEPT_DASHBOARD_LAUNCH";

    private const int MaxLevels = 6;

    public static string ProjectPath(Func<string, object?>? getData = null, string? baseDirectory = null)
    {
        if ((getData ?? AppContext.GetData)(ProjectPathProperty) is string recorded &&
            !string.IsNullOrWhiteSpace(recorded) && File.Exists(recorded))
        {
            return Path.GetFullPath(recorded);
        }

        // A project that references Precept's source projects gets no build targets from a package,
        // so nothing recorded the path; the output folder sits under the project, a few levels down.
        var directory = new DirectoryInfo(baseDirectory ?? AppContext.BaseDirectory);
        for (var level = 0; directory is not null && level <= MaxLevels; level++, directory = directory.Parent)
        {
            FileInfo[] projects;
            try
            {
                projects = directory.GetFiles("*.csproj");
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                return "";
            }

            if (projects.Length == 1)
            {
                return projects[0].FullName;
            }

            if (projects.Length > 1)
            {
                return "";
            }
        }

        return "";
    }

    public static string LaunchId(Func<string, string?>? variable = null) =>
        (variable ?? Environment.GetEnvironmentVariable)(LaunchVariable)?.Trim() ?? "";
}
