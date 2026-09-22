namespace Precept.Dashboard;

internal enum SessionStatus
{
    Running,
    Finished,
    Disconnected,
    Rejected,
}

/// <summary>What the page is told about a run before it reads any of the run's messages.</summary>
internal sealed record SessionView(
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
    bool Truncated);

internal sealed class DashboardSession(HelloMessage hello)
{
    public HelloMessage Hello { get; } = hello;

    public string Id => Hello.RunId;

    public SessionStatus Status { get; set; } = SessionStatus.Running;

    public string? Detail { get; set; }

    public bool Truncated { get; set; }

    /// <summary>The run's messages exactly as it sent them, replayed to a page that opens later.</summary>
    public List<(bool IsLog, byte[] Json)> Messages { get; } = [];

    public SessionView View() => new(
        Id,
        Hello.Assembly,
        Hello.Environment,
        Hello.PreceptVersion,
        Hello.Protocol,
        Hello.TestCount,
        Hello.MaxParallelism,
        Hello.StartTime,
        Status,
        Detail,
        Truncated);
}

/// <summary>
/// The runs the dashboard remembers, in memory only. The page interprets messages; the store keeps
/// them raw and replays them, so there is one interpretation of the protocol and it is the page's.
/// </summary>
/// <remarks>
/// One lock, <see cref="Gate"/>, covers the store and every broadcast to open pages. Holding it
/// across both is what guarantees a page opening mid-run neither misses a message nor sees one twice.
/// </remarks>
internal sealed class SessionStore
{
    public const int MaxSessions = 20;
    public const int MaxMessagesPerSession = 50_000;

    private readonly List<DashboardSession> _sessions = [];

    public Lock Gate { get; } = new();

    /// <summary>Oldest first. Read with <see cref="Gate"/> held.</summary>
    public IReadOnlyList<DashboardSession> Sessions => _sessions;

    /// <summary>
    /// Adds a run, or takes back one that reconnected under the same run id, and evicts the oldest
    /// finished runs beyond <see cref="MaxSessions"/> into <paramref name="evicted"/>.
    /// </summary>
    public DashboardSession Open(HelloMessage hello, SessionStatus status, string? detail, List<string> evicted)
    {
        var session = _sessions.Find(s => s.Id == hello.RunId);
        if (session is null)
        {
            session = new DashboardSession(hello);
            _sessions.Add(session);
        }

        session.Status = status;
        session.Detail = detail;

        while (_sessions.Count > MaxSessions && _sessions.FindIndex(s => s.Status != SessionStatus.Running) is var index and >= 0)
        {
            evicted.Add(_sessions[index].Id);
            _sessions.RemoveAt(index);
        }

        return session;
    }

    /// <summary>Records one message; <see langword="true"/> when this append trimmed the session.</summary>
    public bool Append(DashboardSession session, byte[] json, bool isLog)
    {
        session.Messages.Add((isLog, json));
        if (session.Messages.Count <= MaxMessagesPerSession)
        {
            return false;
        }

        // Live log batches go first: a finished test's message carries its whole log again, so what
        // is lost is only the running commentary of tests that have already ended.
        session.Messages.RemoveAll(m => m.IsLog);
        if (session.Messages.Count > MaxMessagesPerSession)
        {
            session.Messages.RemoveRange(0, session.Messages.Count - MaxMessagesPerSession);
        }

        session.Truncated = true;
        return true;
    }
}
