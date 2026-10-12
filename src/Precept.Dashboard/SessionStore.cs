namespace Precept.Dashboard;

internal sealed class DashboardSession(HelloMessage hello)
{
    public HelloMessage Hello { get; } = hello;

    public string Id => Hello.RunId;

    public SessionStatus Status { get; set; } = SessionStatus.Running;

    public string? Detail { get; set; }

    public bool Truncated { get; set; }

    /// <summary>
    /// Bumped by every <see cref="SessionStore.Open"/>. A run that reconnects under the same run id
    /// gets the same session, so the old connection's handler must not mark it disconnected once a
    /// newer connection owns it.
    /// </summary>
    public long Generation { get; set; }

    /// <summary>The run's messages exactly as it sent them, replayed to a page that opens later.</summary>
    public List<(bool IsLog, byte[] Json)> Messages { get; } = [];

    /// <summary>How many of <see cref="Messages"/> are live log batches, so trimming knows whether there is anything cheap left to drop.</summary>
    public int LogCount { get; set; }

    /// <summary>
    /// Every artifact path the run reported: the only files <see cref="ArtifactEndpoint"/> serves for
    /// it. Read and written with <see cref="SessionStore.Gate"/> held.
    /// </summary>
    public HashSet<string> ArtifactPaths { get; } = new(ArtifactEndpoint.PathComparer);

    /// <summary>
    /// The tests this session already holds a result for, so a record read to catch up never adds
    /// one twice. Read and written with <see cref="SessionStore.Gate"/> held.
    /// </summary>
    public HashSet<string> FinishedTests { get; } = new(StringComparer.Ordinal);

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
        Truncated,
        FullProjectPath(Hello.ProjectPath));

    // In the catalog's form, so the page can match a run to a listed project by comparing strings. Null
    // when the run could not tell, which an older Precept or a run outside a project cannot.
    private static string? FullProjectPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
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
        session.Generation++;

        while (_sessions.Count > MaxSessions && _sessions.FindIndex(s => s.Status != SessionStatus.Running) is var index and >= 0)
        {
            evicted.Add(_sessions[index].Id);
            _sessions.RemoveAt(index);
        }

        return session;
    }

    /// <summary>
    /// Marks a run finished and drops its live log batches. Every finished test's message already
    /// carries its whole log, so the batches only repeat it; a page opening later reads it once.
    /// </summary>
    public void Finish(DashboardSession session)
    {
        session.Status = SessionStatus.Finished;
        DropLogs(session);
    }

    /// <summary>
    /// Records one message; <see langword="true"/> the first time the session is trimmed. Only that
    /// first trim is news to a page, and a run past the cap appends thousands more messages.
    /// </summary>
    public bool Append(DashboardSession session, byte[] json, bool isLog)
    {
        session.Messages.Add((isLog, json));
        if (isLog)
        {
            session.LogCount++;
        }

        if (session.Messages.Count <= MaxMessagesPerSession)
        {
            return false;
        }

        // Live log batches go first: a finished test's message carries its whole log again, so what
        // is lost is only the running commentary of tests that have already ended.
        if (session.LogCount > 0)
        {
            DropLogs(session);
        }

        if (session.Messages.Count > MaxMessagesPerSession)
        {
            session.Messages.RemoveRange(0, session.Messages.Count - MaxMessagesPerSession);
        }

        var first = !session.Truncated;
        session.Truncated = true;
        return first;
    }

    private static void DropLogs(DashboardSession session)
    {
        session.Messages.RemoveAll(m => m.IsLog);
        session.LogCount = 0;
    }
}
