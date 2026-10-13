using Precept.Dashboard.Client.Browser;
using Precept.Dashboard.Client.Catalog;
using Precept.Dashboard.Client.Connection;
using Precept.Dashboard.Client.Feedback;
using Precept.Dashboard.Client.Navigation;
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
    RunHistory history,
    ProjectsState projects,
    LiveSelection selection,
    WatchPlanner watches,
    FrameDisplay frames,
    RenderSchedule schedule,
    BrowserPage browser,
    HashRouter router,
    Toasts toasts,
    GridWall grid,
    ProjectPage projectPage,
    TestDetail detail,
    FolderCatalog folders)
{
    public void Start()
    {
        connection.MessageReceived += OnMessage;
        connection.FrameReceived += frames.Show;
        connection.Closed += OnClosed;
        connection.StateChanged += OnConnectionStateChanged;
        router.Changed += schedule.Request;
        runs.Changed += schedule.Request;
        history.Changed += schedule.Request;
        projects.Changed += schedule.Request;
        runs.FramesEnded += OnFramesEnded;
        selection.Changed += schedule.Request;
        browser.VisibilityChanged += OnVisibilityChanged;

        // After every redraw, because what is on screen decides what is watched.
        schedule.Tick += SyncWatches;
    }

    private void OnMessage(UiMessage message)
    {
        runs.Apply(message);
        projects.Apply(message);
        history.Apply(message);
        switch (message)
        {
            case ReplayedMessage:
                projects.ForgetRunsOtherThan(runs.Runs.Select(r => r.Id));
                break;
            case TestSourceResultMessage m:
                detail.OnSourceResult(m);
                break;
            case TestsMessage { Listing: not null } m:
                detail.OnListing(m.Id);
                break;
            case FolderSuggestionsMessage m:
                folders.AddDialog?.OnSuggestions(m);
                break;
            case FolderPreviewMessage m:
                folders.AddDialog?.OnPreview(m);
                break;
            case FolderListingMessage m:
                folders.Browser?.OnListing(m);
                break;
            case FoldersMessage:
                folders.OnFolders();
                break;
            case SessionMessage m:
                selection.Offer(m.Session.Id, catchingUp: !runs.Replayed);
                break;
            case RemovedMessage m:
                selection.Forget(m.Id);
                grid.ForgetRun(m.Id);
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
        history.Clear();
        projects.Clear();
        projectPage.Reset();
        folders.AddDialog?.OnReconnect();
        folders.Browser?.OnReconnect();
    }

    private void OnFramesEnded(string run, string? testId)
    {
        foreach (var command in watches.Forget(run, testId))
        {
            connection.Send(command);
        }

        frames.Forget(run, testId);
    }

    private void OnConnectionStateChanged()
    {
        // Requests the Add folder dialog made before the page's first connection are sent once it opens.
        if (connection.State == ConnectionState.Live)
        {
            folders.AddDialog?.OnOpen();
            folders.Browser?.OnOpen();
        }

        // A locked page is not reconnecting: it waits for a new link, and is not "offline" either.
        browser.SetOffline(connection.State is ConnectionState.Connecting or ConnectionState.Reconnecting);

        // What was open answered the old dashboard, and its buttons would send to one that no longer
        // knows this page.
        if (connection.State == ConnectionState.Locked)
        {
            toasts.Clear();
        }

        schedule.Request();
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

        // The project page's own requests: its tests, once per visit, and a source asked for again
        // when its answer died with a connection.
        projectPage.Sync();

        // What the page shows of the past is asked for, never pushed: the Runs list while it is on
        // screen, the run picked there, and the open project's latest results.
        var onRuns = router.Current is { Tab: PageTab.Live, Layout: LiveLayout.List };
        history.Sync(onRuns, onRuns ? selection.RunId : null, router.Current is { Tab: PageTab.Projects } ? router.Current.ProjectId : null);

        // The panel belongs to one project's page: another project's, or the grid, closes it. Runs
        // does not, so going to a test's log and back finds the panel as it was left.
        if (router.Current is { Tab: PageTab.Projects })
        {
            detail.Sync(router.Current.ProjectId);
        }

        // A hidden tab watches nothing, and neither does a view without browsers: every stream stops.
        var want = !browser.IsVisible ? []
            : router.Current is { Tab: PageTab.Live, Layout: LiveLayout.Grid } ? grid.Watches(DateTimeOffset.UtcNow)
            : router.Current is { Tab: PageTab.Live } ? watches.ListWatches()
            : [];
        foreach (var command in watches.Plan(want))
        {
            connection.Send(command);
        }
    }
}
