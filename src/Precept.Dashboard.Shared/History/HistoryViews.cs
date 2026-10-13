namespace Precept.Dashboard;

/// <summary>One past run as the history list shows it. <c>Skipped</c> counts inconclusive tests too, as a run's card does.</summary>
public sealed record RunSummaryView(
    string Id,
    string Assembly,
    string Environment,
    string? ProjectPath,
    DateTimeOffset StartTime,
    DateTimeOffset EndTime,
    bool Finished,
    string? Detail,
    int TestCount,
    int Passed,
    int Failed,
    int Skipped);

/// <summary>
/// A test's newest result in a project, without its log: enough for a status dot, and the run to ask
/// for when the reader wants the rest.
/// </summary>
public sealed record LatestResultView(
    string TestId,
    string RunId,
    DateTimeOffset RunStartTime,
    string Outcome,
    DateTimeOffset EndTime,
    long DurationMs,
    int Attempts,
    int MaxAttempts);
