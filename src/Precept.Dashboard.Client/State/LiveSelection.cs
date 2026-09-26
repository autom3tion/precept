namespace Precept.Dashboard.Client.State;

/// <summary>What the reader picked on Live runs: a run, a test in it, one of its browsers, and a filter.</summary>
internal sealed class LiveSelection
{
    public event Action? Changed;

    // True once the reader picked a run or something in it; false while the page picked for them.
    private bool _chosen;

    public string? RunId { get; private set; }

    public string? TestId { get; private set; }

    /// <summary>The browser session the detail pane shows, or null for the test's default one.</summary>
    public string? Browser { get; private set; }

    public StatusFilter Status { get; private set; } = StatusFilter.All;

    public string Search { get; private set; } = "";

    public bool FilterActive => Status != StatusFilter.All || !string.IsNullOrWhiteSpace(Search);

    public void SelectRun(string runId)
    {
        RunId = runId;
        _chosen = true;
        TestId = null;
        Browser = null;
        Changed?.Invoke();
    }

    public void SelectTest(string testId)
    {
        TestId = testId;
        _chosen = true;
        Browser = null;
        Changed?.Invoke();
    }

    /// <summary>Opens one browser of one test in the list, as the Grid's "Open in results" does.</summary>
    public void Show(string runId, string testId, string browser)
    {
        RunId = runId;
        _chosen = true;
        TestId = testId;
        Browser = browser;
        Changed?.Invoke();
    }

    public void SelectBrowser(string session)
    {
        Browser = session;
        Changed?.Invoke();
    }

    public void Filter(StatusFilter status)
    {
        Status = status;
        Changed?.Invoke();
    }

    public void SearchFor(string text)
    {
        Search = text;
        Changed?.Invoke();
    }

    public void ClearFilter()
    {
        Status = StatusFilter.All;
        Search = "";
        Changed?.Invoke();
    }

    /// <summary>
    /// A run the page heard of. Picks one for a reader who has not, so a page opened mid-run shows it
    /// at once.
    /// </summary>
    /// <remarks>
    /// While the page catches up, the dashboard replays its runs oldest first, so the page's own pick
    /// moves to each in turn and ends on the newest, the run at the top of the list. Once caught up, a
    /// new run is picked only when nothing is. A run the reader picked is never replaced.
    /// </remarks>
    public void Offer(string runId, bool catchingUp)
    {
        if (RunId is null || (catchingUp && !_chosen))
        {
            RunId = runId;
        }
    }

    /// <summary>A forgotten run takes its selection with it.</summary>
    public void Forget(string runId)
    {
        if (RunId == runId)
        {
            RunId = null;
            _chosen = false;
            TestId = null;
            Browser = null;
        }
    }

    /// <summary>The browser the detail pane shows: the one picked, if the test still has it, else its default.</summary>
    public string? BrowserOf(TestView test) =>
        Browser is not null && test.Browsers.ContainsKey(Browser) ? Browser : test.ThumbSession;

    public bool MatchesSearch(TestView test)
    {
        var q = Search.Trim();
        return q.Length == 0 ||
            test.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            test.ClassName.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A running test passes any status: a run under way would otherwise look empty until its first verdict.</summary>
    public bool Matches(TestView test) =>
        MatchesSearch(test) && (test.IsRunning || Status == StatusFilter.All || Status == BucketOf(test));

    /// <summary>The same three buckets as <see cref="RunView.Counts"/>.</summary>
    public static StatusFilter BucketOf(TestView test) => test.Outcome switch
    {
        PreceptOutcome.Passed => StatusFilter.Passed,
        PreceptOutcome.Failed => StatusFilter.Failed,
        _ => StatusFilter.Skipped,
    };
}

internal enum StatusFilter
{
    All,
    Failed,
    Passed,
    Skipped,
}
