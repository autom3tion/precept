namespace Precept.Dashboard;

public enum SessionStatus
{
    Running,
    Finished,
    Disconnected,
    Rejected,
}

/// <summary>What the page is told about a run before it reads any of the run's messages.</summary>
public sealed record SessionView(
    string Id,
    string Assembly,
    string Environment,
    string PreceptVersion,
    int Protocol,
    int TestCount,
    int MaxParallelism,
    DateTimeOffset StartTime,
    SessionStatus Status,
    string? Detail,
    bool Truncated,
    string? ProjectPath);
