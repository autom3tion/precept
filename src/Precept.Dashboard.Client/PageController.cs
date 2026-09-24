using Precept.Dashboard.Client.Browser;
using Precept.Dashboard.Client.Connection;
using Precept.Dashboard.Client.State;
using Precept.Dashboard.Client.Wire;

namespace Precept.Dashboard.Client;

/// <summary>
/// Connects the page's parts: messages into state, frames onto the screen, changes into redraws, and
/// what is on screen into watches. Every rule that spans two parts is here, and nowhere else.
/// </summary>
internal sealed class PageController(
    DashboardConnection connection,
    RunsState runs,
    LiveSelection selection,
    WatchPlanner watches,
    FrameDisplay frames,
    RenderSchedule schedule,
    BrowserPage browser)
{
    public void Start()
    {
        connection.MessageReceived += OnMessage;
        connection.FrameReceived += frames.Show;
        connection.Closed += OnClosed;
        connection.StateChanged += schedule.Request;
        runs.Changed += schedule.Request;
        runs.FramesEnded += OnFramesEnded;
        selection.Changed += schedule.Request;
        browser.VisibilityChanged += OnVisibilityChanged;

        // After every redraw, because what is on screen decides what is watched.
        schedule.Tick += SyncWatches;
    }

    private void OnMessage(UiMessage message)
    {
        runs.Apply(message);
        switch (message)
        {
            case SessionMessage m:
                selection.SelectRunIfNone(m.Session.Id);
                break;
            case RemovedMessage m:
                selection.Forget(m.Id);
                break;
        }
    }

    // The dashboard replays everything on the next connection, and dropped this page's watches with
    // the old one, so nothing of the old view is kept.
    private void OnClosed()
    {
        watches.Reset();
        frames.Clear();
        runs.Clear();
    }

    private void OnFramesEnded(string run, string? testId)
    {
        foreach (var command in watches.Forget(run, testId))
        {
            connection.Send(command);
        }

        frames.Forget(run, testId);
    }

    // A hidden tab watches nothing: every source in every run stops until it is shown again.
    private void OnVisibilityChanged(bool visible)
    {
        if (!visible && connection.Send(new UiCommand("unwatchAll", null, null, null, null, null, null)))
        {
            watches.Reset();
        }

        schedule.Request();
    }

    private void SyncWatches()
    {
        if (!connection.IsOpen)
        {
            return;
        }

        foreach (var command in watches.Plan(browser.IsVisible))
        {
            connection.Send(command);
        }
    }
}
