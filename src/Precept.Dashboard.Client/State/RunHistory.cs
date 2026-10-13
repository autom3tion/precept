using Precept.Dashboard.Client.Connection;

namespace Precept.Dashboard.Client.State;

/// <summary>
/// What the page knows of the past: the list of runs the dashboard keeps, the past runs the reader
/// opened, each open project's latest results, and the dashboard's settings. It asks for all of it,
/// and only when something on screen needs it: a page that opens is sent none of it.
/// </summary>
internal sealed class RunHistory(ICommandChannel connection, RunsState runs)
{
    /// <summary>Opened past runs held at once. Each can be thousands of results with their logs.</summary>
    public const int MaxOpened = 8;

    /// <summary>The retentions the settings menu offers; the dashboard takes no other.</summary>
    public static readonly IReadOnlyList<int> RetentionChoices = [30, 90, 180, 365];

    private readonly List<RunSummaryView> _runs = [];
    private readonly Dictionary<string, Dictionary<string, LatestResultView>> _latest = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _latestVersions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _latestAsked = new(StringComparer.Ordinal);

    // By project file. What was shown stays until a newer answer replaces it.
    private readonly Dictionary<string, IReadOnlyList<RunSummaryView>> _recent = new(StringComparer.Ordinal);
    private readonly HashSet<string> _recentAsked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _asked = new(StringComparer.Ordinal);
    private readonly HashSet<string> _gone = new(StringComparer.Ordinal);

    // Runs the dashboard said it has kept, whatever the list is filtered to.
    private readonly HashSet<string> _stored = new(StringComparer.Ordinal);

    // Oldest opened first.
    private readonly List<string> _opened = [];
    private bool _listAsked;
    private int _generation = -1;

    public event Action? Changed;

    /// <summary>Past runs, newest first, under the current filter.</summary>
    public IReadOnlyList<RunSummaryView> Runs => _runs;

    /// <summary>The dashboard has older runs than the ones listed.</summary>
    public bool More { get; private set; }

    /// <summary>False until the first answer under the current filter: "no runs" and "not asked yet" look different.</summary>
    public bool Loaded { get; private set; }

    /// <summary>A project file whose runs alone are listed, or null for every project's.</summary>
    public string? ProjectFilter { get; private set; }

    public int RetentionDays { get; private set; } = 90;

    /// <summary>False when the dashboard could not open its store: runs are shown and not kept.</summary>
    public bool Kept { get; private set; } = true;

    public string? Problem { get; private set; }

    public bool Has(string runId) => _runs.Any(run => run.Id == runId);

    public bool IsGone(string runId) => _gone.Contains(runId);

    /// <summary>
    /// Whether a run the page holds belongs at the top, above history: one still going, one the
    /// dashboard refused, and one that is over and not kept yet. With no history kept, every run of
    /// this sitting does.
    /// </summary>
    /// <remarks>
    /// A finished run is history's only once the dashboard has it there. Until then, and for good
    /// if the store could not take it, it stays at the top: a run must never be on neither list.
    /// </remarks>
    public bool IsNow(RunView run)
    {
        if (run.Stored || run.Session is not { } session)
        {
            return false;
        }

        if (!Kept)
        {
            return true;
        }

        var kept = Has(run.Id) || _stored.Contains(run.Id);
        return session.Status switch
        {
            SessionStatus.Running or SessionStatus.Rejected => true,
            SessionStatus.Disconnected => !kept,

            // Only once the list has answered, and only where the list would show it: before that
            // every finished run would flash at the top, and a filtered list is silent about the rest.
            _ => !kept && Loaded && (ProjectFilter is null || session.ProjectPath == ProjectFilter),
        };
    }

    /// <summary>The test's newest stored result in a project, or null when the store has none or was not asked yet.</summary>
    public LatestResultView? Latest(string projectId, string testId) =>
        _latest.TryGetValue(projectId, out var results) ? results.GetValueOrDefault(testId) : null;

    /// <summary>A project's newest kept runs, newest first; none until the dashboard has answered.</summary>
    public IReadOnlyList<RunSummaryView> Recent(string projectPath) => _recent.GetValueOrDefault(projectPath) ?? [];

    /// <summary>
    /// Asks for the recent runs of the projects on screen: each once, and again on a new connection
    /// or when the dashboard says history changed. Called after a draw, never during one.
    /// </summary>
    public void WantRecent(IEnumerable<string> projectPaths)
    {
        if (!connection.IsOpen)
        {
            return;
        }

        NewConnection();
        foreach (var path in projectPaths)
        {
            if (_recentAsked.Add(path) && !connection.Send(new UiCommand("recentRuns", null, null, null, null, path, null)))
            {
                _recentAsked.Remove(path);
            }
        }
    }

    /// <summary>Goes up when a project's stored results arrive, so the project page knows to redraw.</summary>
    public int LatestVersion(string projectId) => _latestVersions.GetValueOrDefault(projectId);

    public void FilterBy(string? projectPath)
    {
        var filter = string.IsNullOrEmpty(projectPath) ? null : projectPath;
        if (filter == ProjectFilter)
        {
            return;
        }

        ProjectFilter = filter;
        _runs.Clear();
        More = false;
        Loaded = false;
        _listAsked = false;
        Changed?.Invoke();
    }

    public void LoadOlder()
    {
        if (More && _runs.Count > 0)
        {
            connection.Send(new UiCommand("history", null, null, null, null, ProjectFilter, null) { Before = _runs[^1].StartTime });
        }
    }

    /// <summary>Asks for a past run in full, once per connection, unless the page holds it or knows it is gone.</summary>
    public void Want(string runId)
    {
        if (runs.Run(runId)?.Session is not null || _gone.Contains(runId) || !_asked.Add(runId))
        {
            return;
        }

        if (!connection.Send(new UiCommand("openRun", runId, null, null, null, null, null)))
        {
            _asked.Remove(runId);
        }
    }

    public void SetRetention(int days) =>
        connection.Send(new UiCommand("setRetention", null, null, null, null, null, null) { Days = days });

    public void Apply(UiMessage message)
    {
        switch (message)
        {
            case HistoryMessage m:
                // An answer to a filter the reader has since changed.
                if (m.ProjectPath != ProjectFilter)
                {
                    return;
                }

                if (m.Before is null)
                {
                    // The newest page again, after a change. Older runs the reader had loaded stay
                    // below it: one run ending must not throw someone back to the top of the list.
                    List<RunSummaryView> older = m.More && m.Runs.Count > 0
                        ? [.. _runs.Where(run => run.StartTime < m.Runs[^1].StartTime)]
                        : [];
                    var hadMore = More;
                    _runs.Clear();
                    _runs.AddRange(m.Runs);
                    _runs.AddRange(older);
                    More = older.Count > 0 ? hadMore : m.More;
                }
                else
                {
                    _runs.AddRange(m.Runs.Where(run => !Has(run.Id)));
                    More = m.More;
                }

                Loaded = true;
                break;

            case HistoryChangedMessage m:
                if (m.RunId is { } kept)
                {
                    _stored.Add(kept);
                }

                // Asked for again by the next Sync, and only by a page that is showing it.
                _listAsked = false;
                _latestAsked.Clear();
                _recentAsked.Clear();

                // "Gone" was true of history as it was. A run asked for before the dashboard had
                // imported it is there now.
                _asked.ExceptWith(_gone);
                _gone.Clear();
                break;

            case StoredSessionMessage m:
                _opened.Remove(m.Session.Id);
                _opened.Add(m.Session.Id);
                break;

            case RunGoneMessage m:
                _gone.Add(m.Id);
                break;

            case ProjectResultsMessage m:
                _latest[m.Id] = m.Results.ToDictionary(result => result.TestId, StringComparer.Ordinal);
                _latestVersions[m.Id] = LatestVersion(m.Id) + 1;
                break;

            case RecentRunsMessage m:
                _recent[m.ProjectPath] = m.Runs;
                break;

            case SettingsMessage m:
                RetentionDays = m.RetentionDays;
                Kept = m.HistoryKept;
                Problem = m.Problem;
                break;

            default:
                return;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Sends whatever what is on screen still lacks. Called after every redraw, so it must ask for
    /// each thing once: again only on a new connection, or when the dashboard says history changed.
    /// </summary>
    /// <param name="showingRuns">The Runs tab's list is on screen.</param>
    /// <param name="selectedRun">The run picked on the Runs tab, if any.</param>
    /// <param name="openProject">The project whose page is open, if any.</param>
    public void Sync(bool showingRuns, string? selectedRun, string? openProject)
    {
        if (!connection.IsOpen)
        {
            return;
        }

        NewConnection();

        if (showingRuns && !_listAsked)
        {
            _listAsked = connection.Send(new UiCommand("history", null, null, null, null, ProjectFilter, null));
        }

        if (selectedRun is not null)
        {
            Want(selectedRun);
        }

        if (openProject is not null && _latestAsked.Add(openProject) &&
            !connection.Send(new UiCommand("projectResults", null, null, null, null, null, openProject)))
        {
            _latestAsked.Remove(openProject);
        }

        // The oldest opened goes first, but never the one on screen.
        while (_opened.Count > MaxOpened && _opened.FirstOrDefault(id => id != selectedRun) is { } oldest)
        {
            _opened.Remove(oldest);
            _asked.Remove(oldest);
            runs.Forget(oldest);
        }
    }

    // Every answer owed on the old connection died with it.
    private void NewConnection()
    {
        if (connection.Generation != _generation)
        {
            _generation = connection.Generation;
            _listAsked = false;
            _asked.Clear();
            _latestAsked.Clear();
            _recentAsked.Clear();
        }
    }

    /// <summary>The connection closed: the dashboard answers everything again on the next one.</summary>
    public void Clear()
    {
        _runs.Clear();
        _latest.Clear();
        _opened.Clear();
        _gone.Clear();
        _stored.Clear();
        More = false;
        Loaded = false;
        Changed?.Invoke();
    }
}
