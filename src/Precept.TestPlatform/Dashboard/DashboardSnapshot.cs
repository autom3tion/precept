namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// Rows are read and written under the feed gate. Attempts can start or end on test threads
/// without that gate. Only the feed loop advances or rewinds their log cursors.
/// </summary>
internal sealed class DashboardSnapshot
{
    private const int MaxSnapshotRowsPerMessage = 1_000;
    private readonly Dictionary<string, DashboardTestRow> _tests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RunningAttempt> _running = new(StringComparer.Ordinal);

    public void Record(DashboardTestRow row) => _tests[row.TestId] = row;

    public void StartAttempt(PreceptTestContext context) => _running[context.TestId] = new RunningAttempt(context);

    public void EndAttempt(string testId) => _running.TryRemove(testId, out _);

    public void Retry(string testId, int attempt)
    {
        if (_tests.TryGetValue(testId, out var row))
        {
            Record(row with { Attempt = attempt });
        }
    }

    /// <summary>
    /// A late joiner's catch-up, as one or more messages: the page applies each as an upsert, so
    /// splitting the test rows into chunks costs nothing on the page and keeps any one message well
    /// under the dashboard's size limit even for a run with tens of thousands of tests. The running
    /// logs and the live sessions are not test rows — they go with the first chunk only. Called with
    /// the gate held, from the loop.
    /// </summary>
    public IEnumerable<SnapshotMessage> Build(IReadOnlyList<DashboardLiveSession> sessions)
    {
        var logs = TakeLogs(replay: true);
        var rows = _tests.Values.ToArray();

        if (rows.Length == 0)
        {
            yield return new SnapshotMessage { Tests = [], Logs = logs, Sessions = sessions };
            yield break;
        }

        for (var offset = 0; offset < rows.Length; offset += MaxSnapshotRowsPerMessage)
        {
            var count = Math.Min(MaxSnapshotRowsPerMessage, rows.Length - offset);
            yield return new SnapshotMessage
            {
                Tests = new ArraySegment<DashboardTestRow>(rows, offset, count),
                Logs = offset == 0 ? logs : [],
                Sessions = offset == 0 ? sessions : [],
            };
        }
    }

    public IReadOnlyList<DashboardLogEntry> TakeLogs(bool replay = false)
    {
        List<DashboardLogEntry>? entries = null;
        var budget = DashboardFeed.MaxBatchChars;
        foreach (var attempt in _running.Values)
        {
            // A new connection must rewind even the attempts that only fit on a later tick.
            if (replay)
            {
                attempt.Sent = 0;
            }
            else if (budget <= 0)
            {
                break;
            }

            if (attempt.Take(ref budget) is { } entry)
            {
                (entries ??= []).Add(entry);
            }
        }

        return entries ?? [];
    }

    private sealed class RunningAttempt(PreceptTestContext context)
    {
        /// <summary>Only ever touched from the loop.</summary>
        public int Sent;

        /// <summary>
        /// Takes up to <see cref="DashboardFeed.MaxLinesPerTick"/> lines, but stops early once <paramref name="charBudget"/>
        /// — shared with whatever else is going into the same message — runs out. What is left unsent
        /// stays unsent: <see cref="Sent"/> only advances past what was actually taken, so the rest goes
        /// out on a later tick with a fresh budget. The first line of a batch always goes out even if it
        /// alone exceeds the budget, so one very long line cannot stall an attempt forever.
        /// </summary>
        public DashboardLogEntry? Take(ref int charBudget)
        {
            if (charBudget <= 0 || context.MessageCount <= Sent)
            {
                return null;
            }

            var lines = new List<string>();

            foreach (var raw in context.Messages.Skip(Sent).Take(DashboardFeed.MaxLinesPerTick))
            {
                var line = DashboardFeed.Cut(raw);

                if (lines.Count > 0 && line.Length > charBudget)
                {
                    break;
                }

                lines.Add(line);
                charBudget -= line.Length;

                if (charBudget <= 0)
                {
                    break;
                }
            }

            if (lines.Count == 0)
            {
                return null;
            }

            Sent += lines.Count;
            return new DashboardLogEntry { TestId = context.TestId, Attempt = context.Attempt, Lines = lines };
        }
    }
}
