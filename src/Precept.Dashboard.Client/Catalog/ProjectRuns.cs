using Precept.Dashboard.Client.State;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>A test's status on the project page: its latest run's verdict, or what that run is doing now.</summary>
public enum TestStatus
{
    /// <summary>Not run in any run the page holds.</summary>
    Idle,
    Passed,
    Skipped,

    /// <summary>Its run said it was running, but the process that ran it is gone.</summary>
    Stopped,
    Running,
    Failed,
}

/// <summary>One test as the latest run of it saw it.</summary>
public sealed record LatestRun(RunView Run, TestView Test);

/// <summary>
/// Which runs belong to a project, and what they say about its tests. A run belongs when the project
/// launched it, or when it was built from the same project file: a run started from a terminal or an
/// IDE counts too. Only the same file: two checkouts of one project share every test id, and one's
/// failure is not the other's last run.
/// </summary>
internal sealed class ProjectRuns(ProjectsState projects, RunsState runs, RunHistory history)
{
    /// <summary>The project's runs, newest first.</summary>
    public IEnumerable<RunView> Of(string projectId)
    {
        var linked = projects.Launch(projectId)?.RunId;
        var path = projects.Project(projectId)?.Path;
        return runs.Runs.Where(r => r.Id == linked || (path is not null && r.Session?.ProjectPath == path));
    }

    /// <summary>
    /// The test's latest run in this project, whoever started it: a run of a few tags leaves the others
    /// alone. Null when it has none, and also while its latest is a stored run the page has not been
    /// sent yet; <see cref="Pending"/> tells the two apart.
    /// </summary>
    public LatestRun? Latest(string projectId, string testId)
    {
        var held = Of(projectId).Select(r => r.Test(testId) is { } test ? new LatestRun(r, test) : null).FirstOrDefault(found => found is not null);
        if (history.Latest(projectId, testId) is not { } stored)
        {
            return held;
        }

        // What the page holds wins when it is that very run or a newer one: a run of this sitting is
        // not in the store until it ends, so it is newer than anything the store has.
        if (held is not null && (held.Run.Id == stored.RunId || held.Run.Session!.StartTime >= stored.RunStartTime))
        {
            return held;
        }

        return runs.Run(stored.RunId) is { Session: not null } run && run.Test(testId) is { } result ? new LatestRun(run, result) : null;
    }

    /// <summary>The stored run that holds the test's latest result and has yet to be sent to the page, or null.</summary>
    public string? Pending(string projectId, string testId) =>
        Latest(projectId, testId) is null && history.Latest(projectId, testId) is { } stored && !history.IsGone(stored.RunId)
            ? stored.RunId
            : null;

    public TestStatus StatusOf(string projectId, string testId)
    {
        if (Latest(projectId, testId) is not { } found)
        {
            // The dot needs the verdict, not the log: the store's summary is enough, and the whole
            // run is fetched only when the reader opens the test.
            return history.Latest(projectId, testId)?.Outcome switch
            {
                null => TestStatus.Idle,
                nameof(PreceptOutcome.Passed) => TestStatus.Passed,
                nameof(PreceptOutcome.Failed) => TestStatus.Failed,
                _ => TestStatus.Skipped,
            };
        }

        var (run, test) = (found.Run, found.Test);
        if (test.IsRunning)
        {
            // A process that is gone runs nothing, whatever the run last said about the test. A launch
            // says so as soon as it is stopped; any other run once its connection closes.
            var launch = projects.Launch(projectId);
            var alive = run.Session?.Status == SessionStatus.Running && (launch?.RunId != run.Id || ProjectsState.IsActive(launch));
            return alive ? TestStatus.Running : TestStatus.Stopped;
        }

        return test.Outcome switch
        {
            PreceptOutcome.Passed => TestStatus.Passed,
            PreceptOutcome.Failed => TestStatus.Failed,
            _ => TestStatus.Skipped,
        };
    }

    /// <summary>The run a launch linked to, once it connected.</summary>
    public RunView? LinkedRun(LaunchView? launch) => launch?.RunId is { } id ? runs.Run(id) : null;

    /// <summary>
    /// Whether anything the project page shows of its runs changed: a new run, a new status, a verdict.
    /// A log line changes none of it, so the page does not redraw its lists for one.
    /// </summary>
    public long Signature(string projectId)
    {
        var hash = new HashCode();
        foreach (var run in Of(projectId))
        {
            hash.Add(run.Id);
            hash.Add(run.Session?.Status);
            foreach (var test in run.Tests)
            {
                hash.Add(test.Id);
                hash.Add(test.IsRunning);
                hash.Add(test.Outcome);
                hash.Add(test.DurationMs);
            }
        }

        hash.Add(history.LatestVersion(projectId));
        return hash.ToHashCode();
    }

    /// <summary>The worst status among a group's tests, for its row's dot: one failure makes the suite fail.</summary>
    public static TestStatus Worst(IEnumerable<TestStatus> statuses) =>
        statuses.DefaultIfEmpty(TestStatus.Idle).Max();

    /// <summary>The class a status's dot takes in app.css; an idle dot takes none.</summary>
    public static string DotClass(TestStatus status) =>
        status == TestStatus.Idle ? "dot" : "dot " + status.ToString().ToLowerInvariant();
}
