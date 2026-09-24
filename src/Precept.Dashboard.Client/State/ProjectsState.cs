using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.State;

/// <summary>
/// The projects the dashboard offers, and which run each launch became. Live runs needs only the
/// second, to link a run to the project page it was started from; the Projects view will build on
/// the first.
/// </summary>
internal sealed class ProjectsState
{
    private readonly Dictionary<string, ProjectView> _projects = [];

    // Run id -> the project and scope it was launched with. Remembered per run from every launch
    // message: the dashboard keeps only each project's latest launch, so a suite run straight after
    // another would otherwise take the first one's link with it.
    private readonly Dictionary<string, RunOrigin> _launchedFrom = [];

    public event Action? Changed;

    public ProjectView? Project(string? id) => id is not null && _projects.GetValueOrDefault(id) is { } project ? project : null;

    /// <summary>The project a run was launched from, if the dashboard launched it and still lists the project.</summary>
    public RunOrigin? OriginOf(string runId) =>
        _launchedFrom.TryGetValue(runId, out var origin) && _projects.ContainsKey(origin.ProjectId) ? origin : null;

    public void Apply(UiMessage message)
    {
        switch (message)
        {
            case ProjectMessage m:
                _projects[m.Project.Id] = m.Project;
                break;
            case ProjectRemovedMessage m:
                _projects.Remove(m.Id);
                break;
            case LaunchMessage { Launch.RunId: { } runId } m:
                // The first word on a run is the right one: a relaunch of the project is a new run id.
                _launchedFrom.TryAdd(runId, new RunOrigin(m.Id, string.IsNullOrEmpty(m.Launch.Scope) ? "Tests" : m.Launch.Scope));
                break;
            case RemovedMessage m:
                _launchedFrom.Remove(m.Id);
                break;
            default:
                return;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Forgets the launches of runs the dashboard no longer holds. Called at the end of a replay: the
    /// catalog is replayed before the runs, so that is the first moment a missing run means a gone one.
    /// </summary>
    public void ForgetRunsOtherThan(IEnumerable<string> knownRuns)
    {
        var known = knownRuns.ToHashSet();
        foreach (var runId in _launchedFrom.Keys.Where(id => !known.Contains(id)).ToList())
        {
            _launchedFrom.Remove(runId);
        }
    }

    public void Clear()
    {
        _projects.Clear();
        _launchedFrom.Clear();
        Changed?.Invoke();
    }
}

/// <summary>Where a run came from: the project page it was launched on, and what it was asked to run.</summary>
public sealed record RunOrigin(string ProjectId, string Scope);
