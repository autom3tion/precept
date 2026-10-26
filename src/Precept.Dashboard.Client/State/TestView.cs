namespace Precept.Dashboard.Client.State;

/// <summary>What the page knows about one test of one run, built up from the run's messages.</summary>
public sealed class TestView(string id)
{
    private readonly List<LogLine> _live = [];
    private readonly Dictionary<string, string> _browsers = [];
    private readonly Dictionary<string, string> _seen = [];

    public string Id { get; } = id;

    public string Name { get; set; } = id;

    public string ClassName { get; set; } = "";

    public bool IsRunning { get; set; } = true;

    public PreceptOutcome? Outcome { get; set; }

    public int Attempt { get; set; } = 1;

    public int MaxAttempts { get; set; } = 1;

    public long DurationMs { get; set; }

    /// <summary>
    /// When the test started, as the run said; until it says, when the page first heard of it: a
    /// snapshot row carries no times.
    /// </summary>
    public DateTimeOffset StartedAt { get; set; }

    /// <summary>When the verdict said the test ended; null while it runs, or when only a snapshot row is known.</summary>
    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>
    /// The verdict, with the test's whole log. Null while it runs, and also for a test known only from
    /// a snapshot row: the run sent its verdict before this dashboard was listening.
    /// </summary>
    internal TestFinishedMessage? Final { get; set; }

    /// <summary>
    /// Raised by every change, from one counter shared by the whole page, so a row or a detail pane can
    /// tell in one comparison whether it has anything new to draw.
    /// </summary>
    public long Version { get; set; }

    /// <summary>The lines logged so far while the test runs. Emptied when the verdict brings the whole log.</summary>
    public IReadOnlyList<LogLine> Live => _live;

    /// <summary>The browser sessions open now: session name to kind. The default session's name is "".</summary>
    public IReadOnlyDictionary<string, string> Browsers => _browsers;

    public string Status => IsRunning ? "running" : Outcome switch
    {
        PreceptOutcome.Passed => "passed",
        PreceptOutcome.Failed => "failed",
        PreceptOutcome.Inconclusive => "inconclusive",
        _ => "skipped",
    };

    /// <summary>
    /// Every browser session the test opened since it started, closed ones included. A browser is
    /// usually closed before the verdict arrives, and the Grid still shows a finished test's tile.
    /// </summary>
    public IReadOnlyDictionary<string, string> Seen => _seen;

    /// <summary>The session a thumbnail shows: the default one if the test has it, else the first it opened.</summary>
    public string? ThumbSession => _browsers.ContainsKey("") ? "" : _browsers.Keys.FirstOrDefault();

    public void AddLines(int attempt, IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            _live.Add(new LogLine(attempt, line));
        }
    }

    public void ClearLive() => _live.Clear();

    public void Attach(string session, string kind)
    {
        _browsers[session] = kind;
        _seen[session] = kind;
    }

    /// <summary>A new start: the browsers of an earlier run of the same test id are not this one's.</summary>
    public void ForgetSeen() => _seen.Clear();

    public void Detach(string session) => _browsers.Remove(session);

    /// <summary>
    /// The log as the reader sees it. A retried test gets the same "[Attempt n of m]" headers its
    /// finished log will have, so it reads the same before and after the verdict.
    /// </summary>
    public IReadOnlyList<string> LogLines()
    {
        if (Final is not null)
        {
            return Final.Messages;
        }

        if (MaxAttempts <= 1)
        {
            return [.. _live.Select(l => l.Text)];
        }

        var lines = new List<string>(_live.Count + MaxAttempts);
        var current = 0;
        foreach (var line in _live)
        {
            if (line.Attempt != current)
            {
                lines.Add($"[Attempt {line.Attempt} of {MaxAttempts}]");
                current = line.Attempt;
            }

            lines.Add(line.Text);
        }

        return lines;
    }
}

public readonly record struct LogLine(int Attempt, string Text);
