using System.Text.Json;
using Precept.Dashboard.Client.Connection;
using Precept.Dashboard.Client.Feedback;
using Precept.Dashboard.Client.Navigation;
using Precept.Dashboard.Client.State;
using Precept.Dashboard.Client.Wire;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>
/// What a run bar shows for a project's latest launch. A launch message says neither what the launch
/// was asked to run nor whether the reader closed its bar, so both come from the click that started
/// it, matched by launch id, and outlive a reconnect.
/// </summary>
public sealed record RunBarState(string LaunchId, string? Scope, int? Total, bool Dismissed, DateTimeOffset? EndedAt, string? Environment = null);

/// <summary>A run this page asked for and has not heard back about: what it asked to run, which button asked, and the environment that button named.</summary>
public sealed record PendingRun(string Scope, int? Total, string Key, string? Environment = null);

/// <summary>The project page's filter by a test's latest status.</summary>
public enum TestFilter
{
    All,
    Failed,
    Passed,
    Skipped,
    NotRun,
}

/// <summary>How a project's tests stand by their latest run.</summary>
public sealed record OutcomeCounts(int Passed, int Failed, int Skipped, int NotRun);

/// <summary>
/// Everything the project page's two panes show, worked out once per redraw. <see cref="Groups"/>
/// are narrowed by both filters; <see cref="Complete"/> holds each whole group by key, because a
/// row's status and a run of it are the whole group's, whatever the filters hide.
/// <see cref="Counts"/> are of what the name filter leaves, so each status chip says how many
/// tests it would show. <see cref="Summary"/> is of the whole project. <see cref="Statuses"/> is
/// every test's status by id, so neither pane looks one up again.
/// </summary>
public sealed record ExplorerView(
    GroupBy By,
    IReadOnlyList<TestGroup> Groups,
    IReadOnlyList<TestGroup> Selected,
    IReadOnlyDictionary<string, TestGroup> Complete,
    IReadOnlyDictionary<TestFilter, int> Counts,
    OutcomeCounts Summary,
    bool Filtered,
    IReadOnlyDictionary<string, TestStatus> Statuses)
{
    /// <summary>A group's status, for its row: the worst among its tests, from the statuses already looked up.</summary>
    public TestStatus StatusOf(TestGroup group) =>
        ProjectRuns.Worst(group.Tests.Select(t => Statuses.GetValueOrDefault(t.Id)));
}

/// <summary>
/// The Projects view's behaviour: what the reader chose on each project page, the run bar, and the
/// commands the page sends. The markup is in the components; every rule about what a click does or
/// what a message means is here.
/// </summary>
internal sealed class ProjectPage
{
    /// <summary>A launch running this long with no run connected back probably never will: an older Precept, or the dashboard switched off.</summary>
    public static readonly TimeSpan NoRunIdAfter = TimeSpan.FromSeconds(10);

    // The dashboard answers a refresh it skips with nothing, so the click's own busy look cannot wait on it.
    private static readonly TimeSpan RefreshLooksBusyFor = TimeSpan.FromSeconds(3);

    private readonly ProjectsState _projects;
    private readonly ProjectRuns _runs;
    private readonly ICommandChannel _connection;
    private readonly Toasts _toasts;
    private readonly HashRouter _router;
    private readonly LiveSelection _live;
    private readonly RenderSchedule _schedule;
    private readonly Func<TimeSpan, Task> _wait;
    private readonly Func<DateTimeOffset> _now;

    private readonly Dictionary<string, GroupBy> _groupBy = [];
    private readonly Dictionary<(string Project, GroupBy By), List<string>> _picked = [];
    private readonly Dictionary<string, string> _environment = [];
    private readonly Dictionary<string, TestFilter> _statusFilter = [];
    private readonly Dictionary<string, RunBarState> _runBar = [];
    private readonly Dictionary<string, PendingRun> _pending = [];
    private readonly HashSet<string> _stopping = [];
    private readonly HashSet<string> _refreshing = [];
    private readonly HashSet<string> _unlinked = [];
    private readonly HashSet<string> _openOutput = [];

    // The project this page last asked to run, and the one whose launch it still has to announce. Every
    // page hears every launch and refusal; only the page that clicked says anything about them.
    private string? _lastAsked;
    private string? _pendingToast;

    // A toast's "Open live run" clicked before the run connected: it waits for the link rather than
    // open an empty view. At most one: a later early click takes the slot and closes the one before.
    private (string ProjectId, string LaunchId, Toast Toast)? _openWhenLinked;

    // The project whose tests this page asked for on this connection.
    private string? _requested;

    public ProjectPage(
        ProjectsState projects,
        ProjectRuns runs,
        ICommandChannel connection,
        Toasts toasts,
        HashRouter router,
        LiveSelection live,
        RenderSchedule schedule,
        Func<TimeSpan, Task>? wait = null,
        Func<DateTimeOffset>? clock = null)
    {
        _projects = projects;
        _runs = runs;
        _connection = connection;
        _toasts = toasts;
        _router = router;
        _live = live;
        _schedule = schedule;
        _wait = wait ?? (delay => Task.Delay(delay));
        _now = clock ?? (() => DateTimeOffset.UtcNow);
        projects.LaunchChanged += OnLaunch;
        projects.Refused += OnRefused;
        projects.Listed += OnListed;
    }

    /// <summary>The projects grid's search, by name or path.</summary>
    public string Search { get; set; } = "";

    /// <summary>Whether the Projects list shows a project for a search: by its name or any part of its path.</summary>
    public static bool Matches(ProjectView project, string search) =>
        CatalogText.NameOf(project).Contains(search, StringComparison.OrdinalIgnoreCase) ||
        project.Path.Contains(search, StringComparison.OrdinalIgnoreCase);

    /// <summary>A project page's test filter, by name. One for every project page.</summary>
    public string Filter { get; set; } = "";

    public TestFilter StatusFilterOf(string projectId) => _statusFilter.GetValueOrDefault(projectId);

    public void SetStatusFilter(string projectId, TestFilter filter)
    {
        _statusFilter[projectId] = filter;
        _schedule.Request();
    }

    /// <summary>Takes both filters off: the way out of "no test matches".</summary>
    public void ClearFilters(string projectId)
    {
        Filter = "";
        _statusFilter.Remove(projectId);
        _schedule.Request();
    }

    /// <summary>The filter a status is counted under. A running test has no verdict yet, so none.</summary>
    public static TestFilter? BucketOf(TestStatus status) => status switch
    {
        TestStatus.Passed => TestFilter.Passed,
        TestStatus.Failed => TestFilter.Failed,
        TestStatus.Skipped => TestFilter.Skipped,
        TestStatus.Running => null,
        _ => TestFilter.NotRun,
    };

    /// <summary>Whether a filter shows a test. A running test is shown under every one: the test running now is never what a filter is for hiding.</summary>
    public static bool Shows(TestFilter filter, TestStatus status) =>
        filter == TestFilter.All || status == TestStatus.Running || BucketOf(status) == filter;

    /// <summary>
    /// What the project page shows. Each test's status is looked up once here and used for the
    /// filter, the counts and the summary, rather than once in each pane: a status is a search of
    /// the project's runs and of the store, and a large project has thousands of tests.
    /// </summary>
    public ExplorerView Explorer(string projectId, TestListing? listing, bool alphabetically)
    {
        var tests = listing?.Tests ?? [];
        var by = GroupByOf(projectId);
        var all = TestGroups.Of(tests, by, alphabetically);
        var name = Filter.Trim();
        var filter = StatusFilterOf(projectId);
        var statuses = tests.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => _runs.StatusOf(projectId, g.Key));

        bool Named(ListedTestView test) => name.Length == 0 || test.Name.Contains(name, StringComparison.OrdinalIgnoreCase);
        var filtered = name.Length > 0 || filter != TestFilter.All;
        IReadOnlyList<TestGroup> groups = !filtered ? all
            : [.. all.Select(g => g.WithTests([.. g.Tests.Where(t => Named(t) && Shows(filter, statuses[t.Id]))])).Where(g => g.Tests.Count > 0)];

        var named = tests.Where(Named).ToList();
        var counts = Enum.GetValues<TestFilter>().ToDictionary(
            f => f,
            f => f == TestFilter.All ? named.Count : named.Count(t => BucketOf(statuses[t.Id]) == f));

        int Of(TestFilter bucket) => statuses.Values.Count(s => BucketOf(s) == bucket);
        var summary = new OutcomeCounts(
            Of(TestFilter.Passed),
            Of(TestFilter.Failed),
            Of(TestFilter.Skipped),
            statuses.Count - Of(TestFilter.Passed) - Of(TestFilter.Failed) - Of(TestFilter.Skipped));

        return new ExplorerView(by, groups, Selected(projectId, groups), all.ToDictionary(g => g.Key), counts, summary, filtered, statuses);
    }

    /// <summary>A tag's suite the reader jumped to, as JSON of [tag, suite]; marked on both sides.</summary>
    public string? FocusedSub { get; set; }

    public GroupBy GroupByOf(string projectId) => _groupBy.GetValueOrDefault(projectId);

    public void SetGroupBy(string projectId, GroupBy by)
    {
        _groupBy[projectId] = by;
        FocusedSub = null;
        _schedule.Request();
    }

    public IReadOnlyList<string> Picked(string projectId, GroupBy by) =>
        _picked.TryGetValue((projectId, by), out var keys) ? keys : [];

    /// <summary>The rows shown on the right. The first row stands in when none of the picked ones is on the list.</summary>
    public IReadOnlyList<TestGroup> Selected(string projectId, IReadOnlyList<TestGroup> groups)
    {
        var keys = Picked(projectId, GroupByOf(projectId));
        var selected = groups.Where(g => keys.Contains(g.Key)).ToList();
        return selected.Count > 0 ? selected : groups.Count > 0 ? [groups[0]] : [];
    }

    public void Pick(string projectId, string key)
    {
        _picked[(projectId, GroupByOf(projectId))] = [key];
        FocusedSub = null;
        _schedule.Request();
    }

    /// <summary>
    /// Adds a row to the selection, or takes it out; the checkbox beside each row. It works on what
    /// the reader picked, not on what is on screen: a filter hides picked rows without unpicking
    /// them, and rebuilding the selection from the screen lost every pick the filter was hiding.
    /// What is on screen stands in only when nothing was picked yet, which is the first row.
    /// </summary>
    public void Toggle(string projectId, IReadOnlyList<TestGroup> selected, string key)
    {
        var picked = Picked(projectId, GroupByOf(projectId));
        var now = picked.Count > 0 ? picked.ToList() : selected.Select(g => g.Key).ToList();
        _picked[(projectId, GroupByOf(projectId))] = now.Contains(key) ? [.. now.Where(k => k != key)] : [.. now, key];
        FocusedSub = null;
        _schedule.Request();
    }

    /// <summary>The environment the select shows: the reader's pick while the project still offers it, else its default.</summary>
    public string EnvironmentOf(ProjectView project)
    {
        var offered = project.Facts?.Environments ?? [];
        return _environment.TryGetValue(project.Id, out var chosen) && offered.Contains(chosen)
            ? chosen
            : project.Facts?.DefaultEnvironment ?? offered.FirstOrDefault() ?? "";
    }

    public void ChooseEnvironment(string projectId, string environment)
    {
        _environment[projectId] = environment;
        _schedule.Request();
    }

    /// <summary>
    /// What a run button says: what it runs, and on which environment. Read from
    /// <see cref="EnvironmentOf"/>, the same answer the command is built from, so a pick is never
    /// shown as one environment and sent as another. A project that offers none is not said to run
    /// on one. One gap is left open on purpose: with no pick the command names no environment and
    /// the run resolves its own, as a terminal run would, while the label shows the default the
    /// dashboard last read. A default edited on disk since then is used by the run before it is
    /// shown here.
    /// </summary>
    public string RunLabel(ProjectView project, string what) =>
        EnvironmentOf(project) is { Length: > 0 } environment ? $"{what} on {environment}" : what;

    /// <summary>The dashboard refuses a run while the project is being listed, is not ready, or already runs.</summary>
    public bool CanRun(ProjectView project) =>
        project.State == ProjectState.Ready && project.Facts is not null && !_projects.IsListing(project.Id) &&
        !ProjectsState.IsActive(_projects.Launch(project.Id)) && !_pending.ContainsKey(project.Id);

    /// <summary>The button that asked for a run this page has not heard back about shows busy until it does.</summary>
    public bool IsPending(string projectId, string key) => _pending.GetValueOrDefault(projectId)?.Key == key;

    public bool IsRefreshing(string projectId) => _refreshing.Contains(projectId) || _projects.IsListing(projectId);

    public bool IsStopping(LaunchView launch) => _stopping.Contains(launch.Id);

    /// <summary>A launch that has run for a while with no run connecting back: live status is not coming.</summary>
    public bool IsUnlinked(LaunchView launch) => _unlinked.Contains(launch.Id);

    /// <summary>The run bar of the project's latest launch, or null when there is none or the reader closed it.</summary>
    public RunBarState? RunBar(string projectId, LaunchView launch) =>
        _runBar.TryGetValue(projectId, out var bar) && bar.LaunchId == launch.Id ? bar : null;

    public bool BarDismissed(string projectId, LaunchView launch) => RunBar(projectId, launch)?.Dismissed == true;

    /// <summary>
    /// "Running n / m": n finished in the linked run, m the tests the launch was asked to run (or the
    /// run says it has). With no total to show, the bar sweeps instead of filling.
    /// </summary>
    public (string Text, double? Fraction) Progress(LaunchView launch)
    {
        var run = _runs.LinkedRun(launch);
        var finished = run?.Tests.Count(t => !t.IsRunning) ?? 0;
        var selected = RunBar(launch.ProjectId, launch)?.Total ?? run?.Session?.TestCount;
        return selected is > 0 ? ($"Running {finished} / {selected}", (double)finished / selected.Value) : ($"Running {finished}", null);
    }

    /// <summary>This page's own label first, from the click; else the dashboard's.</summary>
    public string ScopeOf(string projectId, LaunchView launch) => RunBar(projectId, launch)?.Scope ?? (launch.Scope.Length > 0 ? launch.Scope : "Tests");

    /// <summary>
    /// What a launch came to, for its bar's colour and icon: under way, failed, stopped, or the
    /// worst of what its run's tests did. A run that left a test running is stopped, not passed:
    /// the process that ran it is gone.
    /// </summary>
    public TestStatus Verdict(LaunchView launch)
    {
        switch (launch.State)
        {
            case LaunchState.Building or LaunchState.Running:
                return TestStatus.Running;
            case LaunchState.Failed:
                return TestStatus.Failed;
            case LaunchState.Stopped:
                return TestStatus.Stopped;
        }

        var run = _runs.LinkedRun(launch);
        var counts = run?.Counts();
        return counts?.Failed > 0 || (run is null && launch.ExitCode is not null and not 0) ? TestStatus.Failed
            : counts?.Running > 0 ? TestStatus.Stopped
            : counts?.Skipped > 0 ? TestStatus.Skipped
            : counts?.Passed > 0 ? TestStatus.Passed
            : TestStatus.Idle;
    }

    /// <summary>
    /// The environment a launch runs on: the run's own word once it has connected, and until then
    /// what the button named when it was clicked. The two can differ — a default edited on disk
    /// since the dashboard last read it — and the run is the one that knows.
    /// </summary>
    public string? LaunchEnvironment(string projectId, LaunchView launch) =>
        _runs.LinkedRun(launch)?.Session?.Environment is { Length: > 0 } said ? said : RunBar(projectId, launch)?.Environment;

    /// <summary>
    /// How long a launch took: the run's own time when it said it finished; else from the launch to
    /// when this page saw it end, which a launch replayed after a reconnect does not have.
    /// </summary>
    public TimeSpan? RunTime(string projectId, LaunchView launch)
    {
        var run = _runs.LinkedRun(launch);
        return run?.Summary?.EndTime is { } end && run.Session is { } session ? end - session.StartTime
            : RunBar(projectId, launch)?.EndedAt is { } ended ? ended - launch.StartedAt
            : null;
    }

    /// <summary>Whether the output panel should open by itself: a build that failed, or a run that ended without saying why. Asked once.</summary>
    public bool TakeOpenOutput(string projectId) => _openOutput.Remove(projectId);

    /// <summary>
    /// Asks the dashboard for the open project's tests, once per visit, once it can be built: the
    /// dashboard ignores the request before the project's facts are known. Called on every redraw.
    /// </summary>
    public void Sync()
    {
        var route = _router.Current;
        if (route is not { Tab: PageTab.Projects, ProjectId: { } id })
        {
            _requested = null;
            return;
        }

        if (_requested == id || _projects.Project(id)?.Facts is null || !_connection.IsOpen)
        {
            return;
        }

        if (_connection.Send(Command("openProject", id)))
        {
            _requested = id;
            _projects.AskedToList(id);
        }
    }

    /// <summary>Whether this page asked for the project's tests on this connection and is still waiting for the first answer.</summary>
    public bool AwaitingFirstListing(string projectId) =>
        _requested == projectId && !_projects.Answered(projectId) && !ProjectsState.IsActive(_projects.Launch(projectId));

    public void RunAll(ProjectView project)
    {
        var count = _projects.Listing(project.Id)?.Tests.Count ?? project.TestCount;
        Run(project, Command("run", project.Id) with { Scope = "all" }, new PendingRun("All tests", count, "run-all"));
    }

    /// <summary>
    /// Runs every test in any of the rows. Suites run by class and tags by tag, not by the listed ids,
    /// so a test added since the listing runs too.
    /// </summary>
    public void RunGroups(ProjectView project, GroupBy by, IReadOnlyList<TestGroup> groups, string key)
    {
        var command = by == GroupBy.Tag
            ? Command("run", project.Id) with { Scope = "tag", Tags = [.. groups.Select(g => g.Tag ?? "")] }
            : Command("run", project.Id) with { Scope = "suite", ClassNames = [.. groups.SelectMany(g => g.ClassNames).Distinct()] };
        Run(project, command, new PendingRun(TestGroups.Label(by, groups), TestGroups.DistinctTests(groups), key));
    }

    /// <summary>A tag's share of one suite: the suite's classes, but only the tests carrying the tag.</summary>
    public void RunTagInSuite(ProjectView project, TestGroup tag, TestGroup suite, string key)
    {
        var total = tag.Tests.Count(t => TestGroups.SuiteOf(t) == suite.Name);
        var command = Command("run", project.Id) with { Scope = "tag", Tags = [tag.Tag ?? ""], ClassNames = suite.ClassNames };
        Run(project, command, new PendingRun($"{tag.Name} · {suite.Name}", total, key));
    }

    public void RunTest(ProjectView project, ListedTestView test, string? key = null) =>
        Run(project, Command("run", project.Id) with { Scope = "tests", TestIds = [test.Id] }, new PendingRun(test.Name, 1, key ?? $"run-test:{test.Id}"));

    public void Refresh(string projectId)
    {
        _refreshing.Add(projectId);
        _connection.Send(Command("refreshProject", projectId));
        _schedule.Request();
        _ = ForgetRefreshAsync(projectId);
    }

    public void Stop(string projectId, LaunchView launch)
    {
        _stopping.Add(launch.Id);
        _connection.Send(Command("stop", projectId));
        _schedule.Request();
    }

    public void DismissBar(string projectId, LaunchView launch)
    {
        var bar = RunBar(projectId, launch) ?? new RunBarState(launch.Id, null, null, false, null);
        _runBar[projectId] = bar with { Dismissed = true };
        _schedule.Request();
    }

    /// <summary>Takes a project off the list; the caller has asked the reader first.</summary>
    public bool Remove(string projectId) => _connection.Send(Command("removeProject", projectId));

    /// <summary>
    /// Asks for one of a project's variable sets to be replaced; null is the set every environment
    /// gets. Null when it was sent, or why it was not; the answer carries <paramref name="requestId"/>.
    /// </summary>
    public string? SaveVariables(string projectId, string? environment, IReadOnlyList<VariableEdit> variables, string requestId)
    {
        var command = Command("setVariables", projectId) with { Environment = environment, Variables = variables, RequestId = requestId };

        // The dashboard closes the connection on a command this large, and nothing would say why.
        var size = JsonSerializer.SerializeToUtf8Bytes(command, WireJson.Default.UiCommand).Length;
        if (size > UiCommand.MaxBytes)
        {
            return $"These variables take {(size + 1023) / 1024} KB, and at most {UiCommand.MaxBytes / 1024} KB can be saved in one set, so nothing was saved. " +
                   "Remove some, or put some in the set every environment gets.";
        }

        return _connection.Send(command) ? null : "The dashboard is not connected, so nothing was saved.";
    }

    /// <summary>Asks for a project's settings on an environment; false when the page is offline and nothing was sent.</summary>
    public bool RequestSettings(string projectId, string environment, string requestId) =>
        _connection.Send(Command("projectSettings", projectId) with { Environment = environment, RequestId = requestId });

    /// <summary>Opens a run on its own page, with nothing in it selected yet.</summary>
    public void OpenLiveRun(string runId) => _router.Go(Route.Run(runId));

    /// <summary>Opens a test's latest run, with the test selected.</summary>
    public void OpenLog(string runId, string testId)
    {
        _live.SelectTest(runId, testId);
        _router.Go(Route.Run(runId));
    }

    /// <summary>The connection dropped: whatever was in flight on it is lost, and the replay brings the data back.</summary>
    public void Reset()
    {
        _pending.Clear();
        _pendingToast = null;
        StopWaiting();
        _lastAsked = null;
        _refreshing.Clear();
        _openOutput.Clear();
        _requested = null;
    }

    private void Run(ProjectView project, UiCommand command, PendingRun asked)
    {
        if (!CanRun(project))
        {
            return;
        }

        // Only the reader's own pick is sent: EnvironmentOf falls back to the default for the select's
        // sake, and null lets the run resolve its environment the way a terminal run would.
        var picked = _environment.GetValueOrDefault(project.Id);
        var environment = picked is not null && picked == EnvironmentOf(project) && picked != project.Facts!.DefaultEnvironment ? picked : null;
        // What the button named, kept for the run bar until the run says its own.
        _pending[project.Id] = asked with { Environment = EnvironmentOf(project) is { Length: > 0 } named ? named : null };
        _lastAsked = project.Id;
        _pendingToast = project.Id;
        _connection.Send(command with { Environment = environment });
        _schedule.Request();
    }

    private void OnRefused(string projectId, string reason)
    {
        if (_lastAsked == projectId && _pending.ContainsKey(projectId))
        {
            _toasts.Show($"The run was not started. {reason}", ToastKind.Error);
            if (_pendingToast == projectId)
            {
                _pendingToast = null;
            }
        }

        _pending.Remove(projectId);
    }

    // Only a listing a build just produced opens the output by itself; one replayed after a reconnect
    // would reopen a panel the reader had closed.
    private void OnListed(string projectId, TestListing? listing, bool fromBuild)
    {
        _refreshing.Remove(projectId);
        if (fromBuild && listing is not null && NeedsOutput(listing))
        {
            _openOutput.Add(projectId);
        }
    }

    /// <summary>The build failed or listed nothing: the reason is in the output, not in the lists.</summary>
    public static bool NeedsOutput(TestListing listing) =>
        listing.FromLastGoodBuild || (listing.Tests.Count == 0 && !string.IsNullOrEmpty(listing.Note));

    private void OnLaunch(string projectId, LaunchView? previous, LaunchView launch)
    {
        if (previous?.Id != launch.Id)
        {
            // A replay after a reconnect is not new to the run bar, which keeps what it was asked to run
            // and whether it was closed.
            if (_runBar.GetValueOrDefault(projectId)?.LaunchId != launch.Id)
            {
                var asked = _pending.GetValueOrDefault(projectId);
                _runBar[projectId] = new RunBarState(launch.Id, asked?.Scope, asked?.Total, Dismissed: false, EndedAt: null, asked?.Environment);
            }

            _pending.Remove(projectId);
            if (_pendingToast == projectId)
            {
                _pendingToast = null;
                LaunchToast(projectId, launch);
            }
        }

        var ended = previous?.Id == launch.Id && ProjectsState.IsActive(previous) && !ProjectsState.IsActive(launch);
        if (ended && _runBar.TryGetValue(projectId, out var bar) && bar.LaunchId == launch.Id)
        {
            _runBar[projectId] = bar with { EndedAt = _now() };
        }

        if (!ProjectsState.IsActive(launch))
        {
            _stopping.Remove(launch.Id);
        }

        if (_openWhenLinked is { } waiting && waiting.LaunchId == launch.Id)
        {
            FollowLink(launch);
        }
        else if (_openWhenLinked?.ProjectId == projectId)
        {
            // Another launch took the project's place: the one the toast was waiting on will never link now.
            StopWaiting();
        }

        if (launch.State == LaunchState.Running && launch.RunId is null)
        {
            _ = MarkUnlinkedLaterAsync(projectId, launch.Id);
        }

        // An app that ran and ended without a run linking to it never will. A build that failed or was
        // stopped ran no app, and a stop is the reader's own doing: neither needs explaining.
        var ranApp = launch.State == LaunchState.Finished || (launch.State != LaunchState.Stopped && previous?.Id == launch.Id && previous.State == LaunchState.Running);
        if (!ProjectsState.IsActive(launch) && launch.RunId is null && ranApp)
        {
            _unlinked.Add(launch.Id);
        }

        // Only a launch this page saw end opens the output: one replayed after a reconnect would reopen a
        // panel the reader had closed.
        if (ended && LaunchNeedsOutput(launch))
        {
            _openOutput.Add(projectId);
        }
    }

    // A failed test explains a non-zero exit by itself; without one, the reason is in the output.
    private bool LaunchNeedsOutput(LaunchView launch) =>
        launch.State == LaunchState.Failed ||
        (launch.State == LaunchState.Finished && launch.ExitCode is not null and not 0 &&
         _runs.LinkedRun(launch)?.Tests.Any(t => t.Outcome == PreceptOutcome.Failed) != true);

    private void LaunchToast(string projectId, LaunchView launch)
    {
        var total = RunBar(projectId, launch)?.Total;
        var counted = total is { } n ? $" · {n} test{(n == 1 ? "" : "s")}" : "";
        Toast? toast = null;
        toast = _toasts.Show(
            $"▶ {ScopeOf(projectId, launch)} launched{counted}",
            action: new ToastAction("Open live run →", () => OpenLaunchedRun(projectId, launch, toast!)),
            // Let go of by the reader, the toast no longer wants the live view opened when the run links.
            onClose: () =>
            {
                if (_openWhenLinked?.Toast == toast)
                {
                    _openWhenLinked = null;
                }
            });
    }

    private bool OpenLaunchedRun(string projectId, LaunchView launched, Toast toast)
    {
        var current = _projects.Launch(projectId);
        if (current?.Id == launched.Id && current.RunId is { } runId)
        {
            OpenLiveRun(runId);
            return true;
        }

        if (current?.Id == launched.Id && ProjectsState.IsActive(current))
        {
            if (_openWhenLinked?.Toast != toast)
            {
                StopWaiting();
            }

            Toasts.Keep(toast);
            toast.Busy = true;
            _openWhenLinked = (projectId, launched.Id, toast);
            return false;
        }

        NoLiveRun(current?.Id == launched.Id ? current : launched);
        return true;
    }

    private void FollowLink(LaunchView launch)
    {
        if (launch.RunId is { } runId)
        {
            StopWaiting();
            OpenLiveRun(runId);
        }
        else if (!ProjectsState.IsActive(launch))
        {
            StopWaiting();
            NoLiveRun(launch);
        }
    }

    // The slot is emptied before the toast closes, so its onClose finds nothing left to cancel.
    private void StopWaiting()
    {
        var waiting = _openWhenLinked;
        _openWhenLinked = null;
        if (waiting is { } w)
        {
            _ = _toasts.CloseAsync(w.Toast);
        }
    }

    private void NoLiveRun(LaunchView launch)
    {
        var why = launch.State switch
        {
            LaunchState.Failed => launch.Reason ?? "The build failed.",
            LaunchState.Stopped => "The run was stopped.",
            _ => "The dashboard never saw the run. Output shows everything.",
        };
        _toasts.Show($"There is no live run to open. {why}");
    }

    private async Task MarkUnlinkedLaterAsync(string projectId, string launchId)
    {
        await _wait(NoRunIdAfter);
        var current = _projects.Launch(projectId);
        if (current?.Id == launchId && current.State == LaunchState.Running && current.RunId is null)
        {
            _unlinked.Add(launchId);
            _schedule.Request();
        }
    }

    private async Task ForgetRefreshAsync(string projectId)
    {
        await _wait(RefreshLooksBusyFor);
        if (_refreshing.Remove(projectId))
        {
            _schedule.Request();
        }
    }

    private static UiCommand Command(string kind, string projectId) => new(kind, null, null, null, null, null, projectId);
}
