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

    /// <param name="result">One line of the record's results.</param>
    /// <param name="header">The record's header, which names the folder its artifacts are in.</param>
    /// <param name="recordFolder">Where the record was found: <c>PreceptRuns/&lt;run id&gt;</c> beside the app.</param>
    public static TestFinishedMessage Finished(RunRecordResult result, RunRecordHeader header, string recordFolder) => new()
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

        Artifacts = [.. (result.Artifacts ?? []).Where(artifact => artifact is not null && IsServable(artifact.Path, header.ArtifactDirectory, recordFolder))],
    };

    /// <summary>
    /// Whether a record may have the dashboard serve <paramref name="path"/>. The header is in the
    /// same folder as the results and whoever writes one writes the other, so the header's
    /// <c>ArtifactDirectory</c> is not taken on its word: it must lie in the app folder the record
    /// was found in, and the artifact in it, both with every link followed. Without that a record
    /// naming <c>/Users</c> as its artifact folder, or a link planted beside a screenshot, had the
    /// dashboard serve any file the user can read. A run whose artifacts are somewhere else entirely
    /// still shows them while it is followed live, where the pipe only lets the user's own processes in.
    /// </summary>
    internal static bool IsServable(string path, string artifactDirectory, string recordFolder)
    {
        // PreceptRuns/<run id> under the app's folder, so the app's folder is two up.
        if (Path.GetDirectoryName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(recordFolder))) is not { } appFolder)
        {
            return false;
        }

        return IsUnder(path, artifactDirectory)
            && RealPaths.IsReallyInside(artifactDirectory, appFolder)
            && RealPaths.IsReallyInside(path, artifactDirectory);
    }

    public static RunFinishedMessage Summary(RunRecordHeader header) => new()
    {
        EndTime = header.EndTime ?? header.StartTime,
        Passed = header.Passed,
        Failed = header.Failed,
        Skipped = header.Skipped,
        Inconclusive = header.Inconclusive,
        Failure = header.Failure,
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
