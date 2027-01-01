namespace Precept.Dashboard.Client.Runs;

/// <summary>
/// What the Runs views say about a run: its name, how it stands, and how far it has got. One place,
/// so a run's card, its row in history and its own page cannot disagree.
/// </summary>
internal static class RunText
{
    /// <summary>Said beside the counts of a run that no test failed, and that failed all the same.</summary>
    public const string FailedOutside = "Failed outside its tests";

    public static string NameOf(RunView run) => NameOf(run.Session?.ProjectPath, run.Session?.Assembly ?? "Run");

    public static string NameOf(RunSummaryView run) => NameOf(run.ProjectPath, run.Assembly);

    public static TestStatus StatusOf(TestView test) => test.IsRunning ? TestStatus.Running : test.Outcome switch
    {
        PreceptOutcome.Passed => TestStatus.Passed,
        PreceptOutcome.Failed => TestStatus.Failed,
        _ => TestStatus.Skipped,
    };

    /// <summary>
    /// A run as one status, by the rule a project's card uses for a past run: one that ended without
    /// finishing is stopped whatever it had counted, because the tests it never reached might have failed.
    /// </summary>
    public static TestStatus Verdict(RunView run)
    {
        switch (run.Session?.Status)
        {
            case SessionStatus.Running:
                return TestStatus.Running;
            case SessionStatus.Rejected:
                return TestStatus.Failed;
            case SessionStatus.Disconnected:
                return TestStatus.Stopped;
        }

        if (run.Summary?.Failure is not null)
        {
            return TestStatus.Failed;
        }

        var counts = run.Counts();
        return RecentRuns.OfCounts(counts.Failed, counts.Passed, counts.Skipped);
    }

    /// <summary>From 0 to 1, or null for a run that did not say how many tests it has.</summary>
    public static double? Fraction(RunView run)
    {
        var total = run.Session?.TestCount ?? 0;
        return total <= 0 ? null : Math.Clamp((double)Done(run.Counts()) / total, 0, 1);
    }

    public static string Progress(RunView run)
    {
        var counts = run.Counts();
        var total = run.Session?.TestCount ?? 0;
        var done = total > 0 ? $"{Done(counts)} of {total}" : $"{Done(counts)} done";
        return counts.Running > 0 ? $"{done} · {counts.Running} running" : done;
    }

    public static TimeSpan Duration(RunSummaryView run) => run.EndTime - run.StartTime;

    private static int Done(RunCounts counts) => counts.Passed + counts.Failed + counts.Skipped;

    // The project's file name, as the Grid names a run; the assembly for a run that could not tell.
    private static string NameOf(string? projectPath, string assembly) => string.IsNullOrEmpty(projectPath)
        ? assembly
        : Path.GetFileNameWithoutExtension(projectPath.Replace('\\', '/').Split('/')[^1]);
}
