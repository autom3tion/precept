namespace Precept.Dashboard.Client.Catalog;

/// <summary>What a project's card says about its recent runs: each one's verdict, and how long they take.</summary>
internal static class RecentRuns
{
    /// <summary>
    /// One past run as one colour. A run that ended without finishing is stopped whatever it had
    /// counted: the tests it never reached might have failed.
    /// </summary>
    public static TestStatus Verdict(RunSummaryView run) =>
        !run.Finished ? TestStatus.Stopped
        : run.Failed > 0 ? TestStatus.Failed
        : run.Passed > 0 ? TestStatus.Passed
        : run.Skipped > 0 ? TestStatus.Skipped
        : TestStatus.Idle;

    /// <summary>The average time of the runs that finished; a run cut short would skew it. Null when none did.</summary>
    public static TimeSpan? Average(IReadOnlyList<RunSummaryView> runs)
    {
        var finished = runs.Where(run => run.Finished).ToList();
        return finished.Count == 0 ? null : TimeSpan.FromTicks((long)finished.Average(run => (run.EndTime - run.StartTime).Ticks));
    }
}
