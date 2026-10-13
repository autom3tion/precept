namespace Precept.Dashboard.Client.State;

/// <summary>One run: what the dashboard says about it, and its tests as its messages describe them.</summary>
public sealed class RunView(string id)
{
    private readonly Dictionary<string, TestView> _tests = [];

    public string Id { get; } = id;

    /// <summary>Null until the dashboard's <c>session</c> message arrives; a run without one is not shown.</summary>
    public SessionView? Session { get; set; }

    /// <summary>Opened from history rather than seen in this sitting: it is not a run that has just appeared.</summary>
    public bool Stored { get; set; }

    /// <summary>Messages the run could not queue, so the page knows its picture has holes.</summary>
    public int Dropped { get; set; }

    internal RunFinishedMessage? Summary { get; set; }

    /// <summary>In the order the page first heard of them.</summary>
    public IEnumerable<TestView> Tests => _tests.Values;

    public TestView? Test(string? id) => id is not null && _tests.TryGetValue(id, out var test) ? test : null;

    public TestView AddTest(string id, DateTimeOffset firstHeard)
    {
        var test = new TestView(id) { StartedAt = firstHeard };
        _tests.Add(id, test);
        return test;
    }

    /// <summary>Still streaming: its tests can still start and finish. A Grid tile kept after its test ends is kept only this long.</summary>
    public bool IsActive => Session?.Status == SessionStatus.Running && Summary is null;

    /// <summary>
    /// What the Grid calls the run: its project's file name, or the assembly for a run that could not
    /// tell its project, then its start time.
    /// </summary>
    public string Label
    {
        get
        {
            var path = Session?.ProjectPath;
            var name = string.IsNullOrEmpty(path)
                ? Session?.Assembly ?? "Run"
                : System.IO.Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/')[^1]);
            return Session is null ? name : $"{name} · {Session.StartTime.ToLocalTime():HH:mm:ss}";
        }
    }

    /// <summary>The run's overall state for its card: a refused or broken run counts as failed.</summary>
    public string Status
    {
        get
        {
            switch (Session?.Status)
            {
                case SessionStatus.Running:
                    return "running";
                case SessionStatus.Rejected or SessionStatus.Disconnected:
                    return "failed";
            }

            var counts = Counts();
            return counts.Failed > 0 ? "failed" : counts.Passed > 0 ? "passed" : "idle";
        }
    }

    public RunCounts Counts()
    {
        int passed = 0, failed = 0, skipped = 0, running = 0;
        foreach (var test in _tests.Values)
        {
            if (test.IsRunning)
            {
                running++;
            }
            else if (test.Outcome == PreceptOutcome.Passed)
            {
                passed++;
            }
            else if (test.Outcome == PreceptOutcome.Failed)
            {
                failed++;
            }
            else
            {
                skipped++;
            }
        }

        var pending = Math.Max(0, (Session?.TestCount ?? 0) - _tests.Count);
        return new RunCounts(passed, failed, skipped, running, pending);
    }
}

/// <summary>Anything that neither passed nor failed counts as skipped, inconclusive included.</summary>
public readonly record struct RunCounts(int Passed, int Failed, int Skipped, int Running, int Pending);
