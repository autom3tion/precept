using System.Text.Json.Serialization;

namespace Precept.Dashboard.Projects;

public enum LaunchState
{
    Building,
    Running,
    Finished,
    Failed,
    Stopped,
}

/// <summary>
/// A run the dashboard started, as the page sees it. <see cref="RunId"/> is set once the run connects.
/// <see cref="Scope"/> names what was asked to run ("All tests", a suite, a test), so a page that did
/// not click Run can still say.
/// </summary>
public sealed record LaunchView(string Id, string ProjectId, LaunchState State, string? RunId, int? ExitCode, string? Reason, DateTimeOffset StartedAt, string Scope)
{
    /// <summary>Building or running: the launch still holds the project, and a second one is refused.</summary>
    [JsonIgnore]
    public bool IsActive => State is LaunchState.Building or LaunchState.Running;
}
