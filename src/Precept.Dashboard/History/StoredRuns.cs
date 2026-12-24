namespace Precept.Dashboard.History;

/// <summary>One run as the store keeps it: what its record's header said, and how it ended.</summary>
/// <param name="RunId">The run's own id.</param>
/// <param name="ProjectPath">The project file it was built from, in the catalog's form, or empty when the run could not tell.</param>
/// <param name="Assembly">The test assembly.</param>
/// <param name="Environment">The environment it ran against.</param>
/// <param name="PreceptVersion">The Precept that ran it.</param>
/// <param name="TestCount">How many tests it selected.</param>
/// <param name="MaxParallelism">Its width.</param>
/// <param name="StartTime">When it started.</param>
/// <param name="EndTime">When it ended, or when its last result was written if it never said.</param>
/// <param name="Finished">False for a run whose process went away before it finished.</param>
/// <param name="Detail">
/// What the page says about a run that did not simply finish. Of a finished run, what failed it without
/// failing a test: a new meaning for an old column, which an older dashboard shows nothing of.
/// </param>
/// <param name="Passed">Tests that passed.</param>
/// <param name="Failed">Tests that failed.</param>
/// <param name="Skipped">Tests that were skipped.</param>
/// <param name="Inconclusive">Tests that were inconclusive.</param>
internal sealed record StoredRun(
    string RunId,
    string ProjectPath,
    string Assembly,
    string Environment,
    string PreceptVersion,
    int TestCount,
    int MaxParallelism,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    bool Finished,
    string? Detail,
    int Passed,
    int Failed,
    int Skipped,
    int Inconclusive);

/// <summary>
/// One finished test of a stored run. <see cref="Json"/> is the <c>testFinished</c> message a page
/// reads, kept as bytes so a past run is shown by the same code that shows a live one.
/// </summary>
internal sealed record StoredResult(
    string TestId,
    string Outcome,
    DateTimeOffset EndTime,
    long DurationMs,
    int Attempts,
    int MaxAttempts,
    byte[] Json,
    IReadOnlyList<string> Artifacts);

/// <summary>A test's newest result in a project, and the run that holds the rest of it.</summary>
internal sealed record StoredLatest(
    string TestId,
    string RunId,
    DateTimeOffset RunStartTime,
    string Outcome,
    DateTimeOffset EndTime,
    long DurationMs,
    int Attempts,
    int MaxAttempts);

internal static class StoredRuns
{
    public const string NewerPrecept = "Written by a newer Precept than this dashboard reads. Update the tool: dotnet tool update --global Precept.Dashboard.";

    /// <summary>A run that is over, as the store keeps it.</summary>
    /// <param name="header">The record's header.</param>
    /// <param name="finished">Whether the record says the run reached its end.</param>
    /// <param name="detail">What to say of a run that did not, or what failed one that did without failing a test, or null.</param>
    /// <param name="results">The record's results, already as the messages a page reads.</param>
    public static (StoredRun Run, IReadOnlyList<StoredResult> Results) From(
        RunRecordHeader header, bool finished, string? detail, IReadOnlyList<TestFinishedMessage> results)
    {
        StoredResult[] stored =
        [
            .. results.Select(result => new StoredResult(
                result.TestId,
                result.Outcome.ToString(),
                result.EndTime,
                result.DurationMs,
                result.Attempts,
                result.MaxAttempts,
                DashboardProtocol.Serialize(result),
                [.. result.Artifacts.Select(artifact => artifact.Path)])),
        ];

        // A run that never finished never wrote its counts: they are what its results add up to.
        int Count(PreceptOutcome outcome) => results.Count(result => result.Outcome == outcome);
        var failed = results.Count(result => result.Outcome is not (PreceptOutcome.Passed or PreceptOutcome.Skipped or PreceptOutcome.Inconclusive));

        var run = new StoredRun(
            header.RunId,
            FullPath(header.ProjectPath),
            header.Assembly,
            header.Environment,
            header.PreceptVersion,
            header.TestCount,
            header.MaxParallelism,
            header.StartTime,
            header.EndTime ?? (results.Count > 0 ? results.Max(result => result.EndTime) : header.StartTime),
            finished,
            detail,
            finished ? header.Passed : Count(PreceptOutcome.Passed),
            finished ? header.Failed : failed,
            finished ? header.Skipped : Count(PreceptOutcome.Skipped),
            finished ? header.Inconclusive : Count(PreceptOutcome.Inconclusive));

        return (run, stored);
    }

    // In the catalog's form, so a project's runs are found by comparing strings.
    private static string FullPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "";
        }
    }
}
