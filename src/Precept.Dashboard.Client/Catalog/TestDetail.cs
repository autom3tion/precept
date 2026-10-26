using Precept.Dashboard.Client.Connection;
using Precept.Dashboard.Client.State;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

public enum DetailTab
{
    Source,
    Run,
}

/// <summary>
/// The project page's detail panel: one test's scenario or method beside its last run. It asks the
/// dashboard for the test's source, which the dashboard answers to the asking page only.
/// </summary>
internal sealed class TestDetail(ICommandChannel connection, ProjectRuns runs, RenderSchedule schedule, Func<DateTimeOffset>? clock = null)
{
    // Holding ↑/↓ walks the list faster than the dashboard can read files: a request that follows
    // another within this long waits it out, so only the row the reader stops on is read.
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(120);

    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    private int _sequence;
    private DateTimeOffset _lastRequestAt = DateTimeOffset.MinValue;
    private bool _waiting;

    // The connection the source request went out on: a reply lost with a dropped connection is asked for again.
    private int? _sentOn;

    public string? ProjectId { get; private set; }

    public string? TestId { get; private set; }

    public DetailTab Tab { get; private set; }

    /// <summary>A scenario shown with the whole feature around it, rather than alone.</summary>
    public bool Whole { get; private set; }

    public bool Loading { get; private set; }

    public TestSource? Source { get; private set; }

    public string? Problem { get; private set; }

    public bool IsOpen => TestId is not null;

    public string? SelectedFor(string projectId) => ProjectId == projectId ? TestId : null;

    /// <summary>Opens a test. A failed test opens on its last run, any other on its source; the same test keeps its tab.</summary>
    public void Open(string projectId, string testId, DetailTab? tab = null)
    {
        if (ProjectId == projectId && TestId == testId)
        {
            Tab = tab ?? Tab;
        }
        else
        {
            ProjectId = projectId;
            TestId = testId;
            Whole = false;
            Tab = tab ?? (runs.StatusOf(projectId, testId) == TestStatus.Failed ? DetailTab.Run : DetailTab.Source);
            Request();
        }

        schedule.Request();
    }

    public void Close()
    {
        ProjectId = null;
        TestId = null;
        Loading = false;
        _waiting = false;
        schedule.Request();
    }

    public void ShowTab(DetailTab tab)
    {
        Tab = tab;
        schedule.Request();
    }

    public void ToggleWhole()
    {
        Whole = !Whole;
        schedule.Request();
    }

    /// <summary>Only the newest request's answer counts: an older one is for a test the reader has moved on from.</summary>
    public void OnSourceResult(TestSourceResultMessage result)
    {
        if (!IsOpen || result.RequestId != _sequence.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            return;
        }

        Loading = false;
        Source = result.Ok ? result.Source : null;
        Problem = Source is null ? result.Problem ?? "The source could not be read." : null;
    }

    /// <summary>
    /// A new listing for the open project. A dashboard that restarted answers "still being listed"
    /// until the project is listed again, and a new listing can bring a source location the old one
    /// lacked: either way the source is worth asking for again.
    /// </summary>
    public void OnListing(string projectId)
    {
        if (ProjectId == projectId && !Loading && Problem is not null)
        {
            Request();
        }
    }

    /// <summary>Called on every redraw: asks again once there is a connection to ask on, if the first answer died with the old one.</summary>
    public void Sync(string? routeProject)
    {
        if (IsOpen && routeProject != ProjectId)
        {
            Close();
            return;
        }

        if (IsOpen && Loading && !_waiting && _sentOn != connection.Generation && connection.IsOpen)
        {
            Request();
        }
    }

    private void Request()
    {
        _sequence++;
        Source = null;
        Problem = null;
        Loading = true;
        _sentOn = null;
        var now = _now();
        var rapid = now - _lastRequestAt < Settle;
        _lastRequestAt = now;
        if (rapid)
        {
            _ = SendLaterAsync(_sequence);
        }
        else
        {
            Send();
        }
    }

    private async Task SendLaterAsync(int sequence)
    {
        _waiting = true;
        await Task.Delay(Settle);
        if (sequence == _sequence && IsOpen)
        {
            _waiting = false;
            Send();
        }
    }

    private void Send()
    {
        var command = new UiCommand("testSource", null, TestId, null, null, null, ProjectId)
        {
            RequestId = _sequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        _sentOn = connection.Send(command) ? connection.Generation : null;
    }
}
