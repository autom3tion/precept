using System.Text.Json.Serialization;

namespace Precept.Dashboard;

/// <summary>
/// One message between a run and the dashboard. A type the receiver does not know is read as this
/// base record and ignored, which is what lets either side add a message without a version bump.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", IgnoreUnrecognizedTypeDiscriminators = true)]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(WelcomeMessage), "welcome")]
[JsonDerivedType(typeof(RejectedMessage), "rejected")]
[JsonDerivedType(typeof(SnapshotMessage), "snapshot")]
[JsonDerivedType(typeof(TestStartingMessage), "testStarting")]
[JsonDerivedType(typeof(AttemptStartingMessage), "attemptStarting")]
[JsonDerivedType(typeof(LogMessage), "log")]
[JsonDerivedType(typeof(TestFinishedMessage), "testFinished")]
[JsonDerivedType(typeof(LiveSessionAttachedMessage), "liveSessionAttached")]
[JsonDerivedType(typeof(LiveSessionDetachedMessage), "liveSessionDetached")]
[JsonDerivedType(typeof(DroppedMessage), "dropped")]
[JsonDerivedType(typeof(RunFinishedMessage), "runFinished")]
[JsonDerivedType(typeof(WatchMessage), "watch")]
[JsonDerivedType(typeof(UnwatchMessage), "unwatch")]
[JsonDerivedType(typeof(StreamStartedMessage), "streamStarted")]
[JsonDerivedType(typeof(StreamEndedMessage), "streamEnded")]
internal record DashboardMessage;

/// <summary>The first thing a run says. The token is the only credential in the protocol.</summary>
internal sealed record HelloMessage : DashboardMessage
{
    public string Token { get; init; } = "";

    public int Protocol { get; init; }

    public string PreceptVersion { get; init; } = "";

    public string RunId { get; init; } = "";

    public string Assembly { get; init; } = "";

    public string Environment { get; init; } = "";

    public int Pid { get; init; }

    public int TestCount { get; init; }

    public int MaxParallelism { get; init; }

    public DateTimeOffset StartTime { get; init; }

    /// <summary>The project file the run was built from, or empty when it could not be told.</summary>
    public string ProjectPath { get; init; } = "";

    /// <summary>Set when a dashboard started this run: the launch the project view is waiting for.</summary>
    public string LaunchId { get; init; } = "";
}

internal sealed record WelcomeMessage : DashboardMessage
{
    public int Protocol { get; init; }
}

/// <summary>Why the dashboard will not take a run: <c>token</c> or <c>protocol</c>.</summary>
internal sealed record RejectedMessage : DashboardMessage
{
    public string Reason { get; init; } = "";

    /// <summary>The protocol the dashboard speaks, so the run can say which side is older.</summary>
    public int Protocol { get; init; }
}

internal enum DashboardTestState
{
    Running,
    Finished,
}

internal sealed record DashboardTestRow
{
    public string TestId { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string ClassName { get; init; } = "";

    public DashboardTestState State { get; init; }

    public PreceptOutcome? Outcome { get; init; }

    public long DurationMs { get; init; }

    public int Attempt { get; init; } = 1;

    public int MaxAttempts { get; init; } = 1;
}

internal sealed record DashboardLogEntry
{
    public string TestId { get; init; } = "";

    public int Attempt { get; init; } = 1;

    public IReadOnlyList<string> Lines { get; init; } = [];
}

internal sealed record DashboardLiveSession
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public string Kind { get; init; } = "";
}

/// <summary>What a dashboard that joined late has missed: every test so far, and the running ones' logs.</summary>
internal sealed record SnapshotMessage : DashboardMessage
{
    public IReadOnlyList<DashboardTestRow> Tests { get; init; } = [];

    public IReadOnlyList<DashboardLogEntry> Logs { get; init; } = [];

    public IReadOnlyList<DashboardLiveSession> Sessions { get; init; } = [];
}

internal sealed record TestStartingMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string ClassName { get; init; } = "";

    public string SuiteName { get; init; } = "";

    public DateTimeOffset StartTime { get; init; }

    public IReadOnlyList<string> Categories { get; init; } = [];

    public int MaxAttempts { get; init; } = 1;
}

/// <summary>A retry has begun. Without it the page could not say "attempt 2 of 3" until the test ended.</summary>
internal sealed record AttemptStartingMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public int Attempt { get; init; }
}

internal sealed record LogMessage : DashboardMessage
{
    public IReadOnlyList<DashboardLogEntry> Entries { get; init; } = [];
}

internal sealed record DashboardFailure
{
    public string Type { get; init; } = "";

    public string Message { get; init; } = "";

    public string? StackTrace { get; init; }
}

internal sealed record DashboardArtifact
{
    public string Path { get; init; } = "";

    public string Description { get; init; } = "";
}

/// <summary>A verdict, with the test's whole log: it replaces whatever live lines the page had.</summary>
internal sealed record TestFinishedMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string ClassName { get; init; } = "";

    public PreceptOutcome Outcome { get; init; }

    public DateTimeOffset StartTime { get; init; }

    public DateTimeOffset EndTime { get; init; }

    public long DurationMs { get; init; }

    public int Attempts { get; init; } = 1;

    public int MaxAttempts { get; init; } = 1;

    public string? SkipReason { get; init; }

    public DashboardFailure? Failure { get; init; }

    public IReadOnlyList<string> Messages { get; init; } = [];

    public IReadOnlyList<DashboardArtifact> Artifacts { get; init; } = [];
}

internal sealed record LiveSessionAttachedMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public string Kind { get; init; } = "";
}

internal sealed record LiveSessionDetachedMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";
}

/// <summary>Messages the run could not queue since it last said so.</summary>
internal sealed record DroppedMessage : DashboardMessage
{
    public int Count { get; init; }
}

internal sealed record RunFinishedMessage : DashboardMessage
{
    public DateTimeOffset EndTime { get; init; }

    public int Passed { get; init; }

    public int Failed { get; init; }

    public int Skipped { get; init; }

    public int Inconclusive { get; init; }
}

/// <summary>From the dashboard: start streaming this session, or switch it to <see cref="Mode"/>.</summary>
internal sealed record WatchMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    /// <summary><see cref="DashboardStreamMode.Thumb"/> or <see cref="DashboardStreamMode.Full"/>; anything else is ignored.</summary>
    public string Mode { get; init; } = "";
}

/// <summary>From the dashboard: stop streaming this session, or every session when <see cref="All"/> is set.</summary>
internal sealed record UnwatchMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public bool All { get; init; }
}

/// <summary>A stream began. Its frames carry <see cref="StreamId"/> in their binary header.</summary>
internal sealed record StreamStartedMessage : DashboardMessage
{
    public uint StreamId { get; init; }

    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public string Mode { get; init; } = "";
}

/// <summary>A stream ended: <c>unwatched</c>, <c>session ended</c>, <c>test ended</c>, <c>mode changed</c>, or <c>error: …</c>.</summary>
internal sealed record StreamEndedMessage : DashboardMessage
{
    public uint StreamId { get; init; }

    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public string Reason { get; init; } = "";
}
