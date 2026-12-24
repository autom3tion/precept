namespace Precept.Dashboard.Projects;

public enum ProjectSource
{
    Folder,

    /// <summary>
    /// Added because it ran, by a build of the dashboard that learned projects from runs. Nothing
    /// adds one now; the value stays so a project list saved then can still be read.
    /// </summary>
    Run,
}

/// <summary>
/// The latest run of a project, as its card shows it. <c>Environment</c> and <c>StartedAt</c> are
/// optional because catalogs saved before they were recorded have neither. <c>FailedOutsideTests</c> is a
/// run that no test failed, and that failed all the same: a teardown hook threw, for example.
/// </summary>
public sealed record LastRun(int Passed, int Failed, int Skipped, DateTimeOffset At, string? Environment = null, DateTimeOffset? StartedAt = null, bool FailedOutsideTests = false);

/// <summary>Where the dashboard is with a project: asking MSBuild about it, ready to build and run, or unable to read it.</summary>
public enum ProjectState
{
    Inspecting,
    Ready,
    Error,
}

public sealed record ProjectView(
    string Id,
    string Path,
    ProjectSource Source,
    ProjectState State,
    string? Error,
    ProjectFacts? Facts,
    LastRun? LastRun,
    int? TestCount);

/// <summary>How far a folder's own scan has gotten: folders read so far, and projects found so far.</summary>
public sealed record FolderSearch(int Looked, int Found);

/// <summary>A folder on the list, with what it holds and whether it is being searched right now.</summary>
public sealed record FolderView(string Path, int ProjectCount, DateTimeOffset? SearchedAt, FolderSearch? Searching);

public sealed record ProjectFacts(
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
