namespace Precept.Dashboard.Client.State;

/// <summary>One browser session of one test of one run: what a watch and a frame are addressed to.</summary>
public readonly record struct FrameKey(string Run, string TestId, string Name)
{
    private const char Separator = '\u001f';

    /// <summary>
    /// The <c>data-frame</c> value of the <c>img</c> elements that show this stream, and the
    /// <c>data-tile</c> of a Grid tile. The separator is a control character, which no run id, test id
    /// or session name contains.
    /// </summary>
    public string Id => $"{Run}{Separator}{TestId}{Separator}{Name}";

    public static FrameKey? Parse(string id) =>
        id.Split(Separator) is [var run, var testId, var name] ? new FrameKey(run, testId, name) : null;
}

/// <summary>
/// Turns what the page wants to watch into commands, and remembers what it asked for. It has no socket
/// and no browser, so its rules are testable alone. What to watch comes from the view on screen:
/// <see cref="ListWatches"/> for an open run, <see cref="GridWall.Watches"/> for the Grid.
/// </summary>
internal sealed class WatchPlanner(RunsState runs, LiveSelection selection)
{
    private readonly Dictionary<FrameKey, string> _sent = [];

    /// <summary>A frame for a stream the page no longer watches is dropped: it may still be in flight.</summary>
    public bool IsWatching(FrameKey key) => _sent.ContainsKey(key);

    /// <summary>
    /// The commands that take the page from what it watches now to what it should watch. Unwatches go
    /// first: the dashboard refuses a page's 65th watch outright, so swapping many streams for many
    /// others must never pass through both at once.
    /// </summary>
    public IReadOnlyList<UiCommand> Plan(IReadOnlyDictionary<FrameKey, string> want)
    {
        var commands = new List<UiCommand>();
        foreach (var key in _sent.Keys.Where(k => !want.ContainsKey(k)).ToList())
        {
            commands.Add(Unwatch(key));
            _sent.Remove(key);
        }

        foreach (var (key, mode) in want)
        {
            if (_sent.TryGetValue(key, out var sentMode) && sentMode == mode)
            {
                continue;
            }

            commands.Add(new UiCommand("watch", key.Run, key.TestId, key.Name, mode, null, null));
            _sent[key] = mode;
        }

        return commands;
    }

    /// <summary>
    /// A test ended, or a run was forgotten (<paramref name="testId"/> null). Its watches go at once,
    /// not at the next plan: a frame still in flight would otherwise pass <see cref="IsWatching"/>.
    /// </summary>
    public IReadOnlyList<UiCommand> Forget(string run, string? testId)
    {
        var gone = _sent.Keys.Where(k => k.Run == run && (testId is null || k.TestId == testId)).ToList();
        foreach (var key in gone)
        {
            _sent.Remove(key);
        }

        return [.. gone.Select(Unwatch)];
    }

    /// <summary>The connection dropped: the dashboard dropped this page's watches with it.</summary>
    public void Reset() => _sent.Clear();

    public IReadOnlyCollection<FrameKey> Watched => _sent.Keys;

    /// <summary>
    /// What an open run's page watches: a thumbnail for every running test with a browser that the
    /// filter shows, and the full view for the selected test's selected browser.
    /// </summary>
    public Dictionary<FrameKey, string> ListWatches(string? runId)
    {
        var want = new Dictionary<FrameKey, string>();
        var run = runs.Run(runId);
        if (run is null)
        {
            return want;
        }

        foreach (var test in run.Tests)
        {
            if (test.IsRunning && test.ThumbSession is { } thumb && selection.Matches(test))
            {
                want[new FrameKey(run.Id, test.Id, thumb)] = DashboardStreamMode.Thumb;
            }
        }

        if (run.Test(selection.TestIn(run.Id)) is { IsRunning: true } selected && selection.BrowserOf(selected) is { } shown)
        {
            want[new FrameKey(run.Id, selected.Id, shown)] = DashboardStreamMode.Full;
        }

        return want;
    }

    private static UiCommand Unwatch(FrameKey key) => new("unwatch", key.Run, key.TestId, key.Name, null, null, null);
}
