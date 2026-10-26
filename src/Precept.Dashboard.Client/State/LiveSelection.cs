using Precept.Dashboard.Client.Catalog;

namespace Precept.Dashboard.Client.State;

/// <summary>An open run's tests as its page lists them: the running ones, then the finished ones by class.</summary>
internal sealed record RunTestsView(IReadOnlyList<TestView> Running, IReadOnlyList<RunTestGroup> Finished)
{
    public bool IsEmpty => Running.Count == 0 && Finished.Count == 0;
}

internal sealed record RunTestGroup(string ClassName, IReadOnlyList<TestView> Tests);

/// <summary>
/// What the reader picked inside a run: a test, one of its browsers, and a filter. Which run is open
/// is not here: the address says that, so a reload and a shared link open the same run.
/// </summary>
internal sealed class LiveSelection
{
    /// <summary>The statuses a run's tests can be filtered by. A run has no test it has not run.</summary>
    public static readonly IReadOnlyList<TestFilter> RunFilters = [TestFilter.All, TestFilter.Failed, TestFilter.Passed, TestFilter.Skipped];

    // The run the selected test is in. Two runs of one project have the same test ids, so a test
    // picked in one must not be selected in the other.
    private string? _runId;
    private string? _testId;

    public event Action? Changed;

    /// <summary>The browser session the detail panel shows, or null for the test's default one.</summary>
    public string? Browser { get; private set; }

    public TestFilter Status { get; private set; } = TestFilter.All;

    public string Search { get; private set; } = "";

    public bool FilterActive => Status != TestFilter.All || !string.IsNullOrWhiteSpace(Search);

    /// <summary>The selected test, if it is in this run.</summary>
    public string? TestIn(string? runId) => runId is not null && runId == _runId ? _testId : null;

    public void SelectTest(string runId, string testId)
    {
        _runId = runId;
        _testId = testId;
        Browser = null;
        Changed?.Invoke();
    }

    /// <summary>One browser of one test, as the Grid's "Open in results" asks for.</summary>
    public void Show(string runId, string testId, string browser)
    {
        _runId = runId;
        _testId = testId;
        Browser = browser;
        Changed?.Invoke();
    }

    public void CloseTest()
    {
        _runId = null;
        _testId = null;
        Browser = null;
        Changed?.Invoke();
    }

    public void SelectBrowser(string session)
    {
        Browser = session;
        Changed?.Invoke();
    }

    public void Filter(TestFilter status)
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
        Status = TestFilter.All;
        Search = "";
        Changed?.Invoke();
    }

    /// <summary>A forgotten run takes its selection with it.</summary>
    public void Forget(string runId)
    {
        if (_runId == runId)
        {
            _runId = null;
            _testId = null;
            Browser = null;
        }
    }

    /// <summary>The browser the detail panel shows: the one picked, if the test still has it, else its default.</summary>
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
        MatchesSearch(test) && (test.IsRunning || Status == TestFilter.All || Status == BucketOf(test));

    /// <summary>How many tests each filter would show, of what the search leaves.</summary>
    public IReadOnlyDictionary<TestFilter, int> Counts(RunView? run)
    {
        var tests = run?.Tests.Where(MatchesSearch).ToList() ?? [];
        return RunFilters.ToDictionary(
            filter => filter,
            filter => filter == TestFilter.All ? tests.Count : tests.Count(test => !test.IsRunning && BucketOf(test) == filter));
    }

    public RunTestsView View(RunView run)
    {
        var shown = run.Tests.Where(Matches).ToList();
        return new RunTestsView(
            [.. shown.Where(test => test.IsRunning)],
            [.. shown.Where(test => !test.IsRunning).GroupBy(test => test.ClassName).Select(group => new RunTestGroup(group.Key, [.. group]))]);
    }

    /// <summary>The same three buckets as <see cref="RunView.Counts"/>.</summary>
    public static TestFilter BucketOf(TestView test) => test.Outcome switch
    {
        PreceptOutcome.Passed => TestFilter.Passed,
        PreceptOutcome.Failed => TestFilter.Failed,
        _ => TestFilter.Skipped,
    };
}
