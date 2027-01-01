namespace Precept.Dashboard.Client.Catalog;

/// <summary>What a project's card says about its recent runs: each one's verdict, and how long they take.</summary>
internal static class RecentRuns
{
    /// <summary>
    /// One past run as one colour. A run that ended without finishing is stopped whatever it had
    /// counted: the tests it never reached might have failed. One that failed outside its tests is failed,
    /// because its process says so with its exit code.
    /// </summary>
    public static TestStatus Verdict(RunSummaryView run) =>
        !run.Finished ? TestStatus.Stopped
        : run.Detail is not null ? TestStatus.Failed
        : OfCounts(run.Failed, run.Passed, run.Skipped);

    /// <summary>The verdict of counted results, for a run that is over: failed beats passed beats skipped.</summary>
    public static TestStatus OfCounts(int failed, int passed, int skipped) =>
        failed > 0 ? TestStatus.Failed
        : passed > 0 ? TestStatus.Passed
        : skipped > 0 ? TestStatus.Skipped
        : TestStatus.Idle;

    /// <summary>The strip in words, for a reader who cannot see its colours: "Last 3 runs: 2 passed, 1 failed".</summary>
    public static string Describe(IReadOnlyList<RunSummaryView> runs)
    {
        if (runs.Count == 0)
        {
            return "";
        }

        var verdicts = runs.GroupBy(Verdict).OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => $"{g.Count()} {Theme.StatusStyle.Of(g.Key).Label}");
        return $"{(runs.Count == 1 ? "Last run" : $"Last {runs.Count} runs")}: {string.Join(", ", verdicts)}";
    }

    /// <summary>The average time of the runs that finished; a run cut short would skew it. Null when none did.</summary>
    public static TimeSpan? Average(IReadOnlyList<RunSummaryView> runs)
    {
        var finished = runs.Where(run => run.Finished).ToList();
        return finished.Count == 0 ? null : TimeSpan.FromTicks((long)finished.Average(run => (run.EndTime - run.StartTime).Ticks));
    }
}
