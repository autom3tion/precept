namespace Precept.Dashboard;

/// <summary>
/// A run's record, as the messages a session holds. The page has one way of reading a run, the
/// protocol's, so a run that was never followed is shown by saying what it would have said.
/// </summary>
internal static class RecordSessions
{
    public static HelloMessage Hello(RunRecordHeader header) => new()
    {
        Protocol = DashboardProtocol.Version,
        PreceptVersion = header.PreceptVersion,
        RunId = header.RunId,
        Assembly = header.Assembly,
        Environment = header.Environment,
        Pid = header.Pid,
        TestCount = header.TestCount,
        MaxParallelism = header.MaxParallelism,
        StartTime = header.StartTime,
        ProjectPath = header.ProjectPath,
    };

    public static TestFinishedMessage Finished(RunRecordResult result, RunRecordHeader header) => new()
    {
        TestId = result.TestId,
        DisplayName = result.DisplayName,
        ClassName = result.ClassName,
        Outcome = result.Outcome,
        StartTime = result.StartTime,
        EndTime = result.EndTime,
        DurationMs = result.DurationMs,
        Attempts = result.Attempts,
        MaxAttempts = result.MaxAttempts,
        SkipReason = result.SkipReason,
        Failure = result.Failure,
        // A record written by hand, or by something else, may say null where a run says an empty list.
        Messages = result.Messages ?? [],

        // Only what lies in the folder the run's header gives for its artifacts is passed on. That
        // keeps a results file honest against its own header and stops a stray path from a broken
        // run; it is not a wall, because the header is in the same folder and whoever can write one
        // can write the other. Whoever can write that folder can already have the dashboard build
        // and run its code, which is why only folders the user trusts are ever added.
        Artifacts = [.. (result.Artifacts ?? []).Where(artifact => artifact is not null && IsUnder(artifact.Path, header.ArtifactDirectory))],
    };

    public static RunFinishedMessage Summary(RunRecordHeader header) => new()
    {
        EndTime = header.EndTime ?? header.StartTime,
        Passed = header.Passed,
        Failed = header.Failed,
        Skipped = header.Skipped,
        Inconclusive = header.Inconclusive,
    };

    public static bool IsUnder(string path, string directory)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        // A relative path would be read against wherever the dashboard was started, which no run chose.
        if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(directory))
        {
            return false;
        }

        try
        {
            // Both made absolute first, which is what folds a ".." back onto where it really points.
            var full = Path.GetFullPath(path);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
