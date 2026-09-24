namespace Precept.Dashboard.Client.State;

/// <summary>One tile of the Grid: one browser of one test.</summary>
public sealed record GridTile(FrameKey Key, RunView Run, TestView Test, string Kind, bool Running, bool Kept)
{
    /// <summary>Only Chromium streams a screencast; any other browser shows its tile without a picture.</summary>
    public bool HasPreview => Kind == "chromium";
}

public enum GridEmpty
{
    /// <summary>No test has a browser open.</summary>
    Idle,

    /// <summary>Browsers are open, but the search hides every one.</summary>
    Filtered,
}

public enum TileSize
{
    S,
    M,
    L,
}

/// <summary>
/// The Grid: Live runs laid out as one tile per browser a test has open, across every run. It decides
/// what is on the wall and which tiles are streamed, and has no browser of its own: the page tells it
/// which tiles are near the screen and what time it is, so every rule here is testable.
/// </summary>
internal sealed class GridWall(RunsState runs, LiveSelection selection)
{
    /// <summary>Under the dashboard's 64 watches per page, with room left for a focused tile in full.</summary>
    public const int MaxThumbnails = 48;

    /// <summary>How long a finished test keeps its tile, unless <see cref="KeepFinished"/> holds it until its run ends.</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(10);

    private readonly HashSet<FrameKey> _near = [];

    /// <summary>The run whose tiles are shown, or null for every run.</summary>
    public string? RunFilter { get; set; }

    /// <summary>Holds finished tiles until their run ends, instead of for <see cref="Linger"/>.</summary>
    public bool KeepFinished { get; set; }

    /// <summary>The tile opened large, with its log beside it; null when none is.</summary>
    public FrameKey? Focused { get; private set; }

    /// <summary>Tiles on screen that were not streamed because the page already streams as many as it may.</summary>
    public IReadOnlySet<FrameKey> Capped { get; private set; } = new HashSet<FrameKey>();

    /// <summary>Browsers open right now, in every run: what the "Watch browsers" button counts.</summary>
    public int LiveCount => runs.Runs.Sum(r => r.Tests.Where(t => t.IsRunning).Sum(t => t.Browsers.Count));

    /// <summary>
    /// What is on the wall now: running tests' browsers, oldest first, then finished ones, most
    /// recently ended first. The search the list uses applies here too, and so does the run filter.
    /// </summary>
    public IReadOnlyList<GridTile> Tiles(DateTimeOffset now) => Collect(now, filtered: true);

    /// <summary>Why the wall is empty, or null when it is not.</summary>
    public GridEmpty? EmptyReason(DateTimeOffset now) =>
        Tiles(now).Count > 0 ? null
        : !string.IsNullOrWhiteSpace(selection.Search) && Collect(now, filtered: false).Count > 0 ? GridEmpty.Filtered
        : GridEmpty.Idle;

    /// <summary>
    /// The streams the Grid wants: a thumbnail for each running Chromium tile near the screen, up to
    /// <see cref="MaxThumbnails"/>, and the focused tile in full. Tiles past the limit are
    /// <see cref="Capped"/> and say so.
    /// </summary>
    public Dictionary<FrameKey, string> Watches(DateTimeOffset now)
    {
        var want = new Dictionary<FrameKey, string>();
        var capped = new HashSet<FrameKey>();
        foreach (var tile in Tiles(now).Where(t => t.Running && t.HasPreview && _near.Contains(t.Key)))
        {
            if (want.Count < MaxThumbnails)
            {
                want[tile.Key] = DashboardStreamMode.Thumb;
            }
            else
            {
                capped.Add(tile.Key);
            }
        }

        Capped = capped;
        if (FocusedTile() is { IsRunning: true } test && Focused is { } focused && test.Browsers.ContainsKey(focused.Name))
        {
            want[focused] = DashboardStreamMode.Full;
        }

        return want;
    }

    /// <summary>The page's IntersectionObserver: tiles that came within reach of the screen, and ones that left.</summary>
    public void SetNear(IEnumerable<FrameKey> came, IEnumerable<FrameKey> left)
    {
        _near.UnionWith(came);
        _near.ExceptWith(left);
    }

    public void Focus(FrameKey key) => Focused = key;

    public void Unfocus() => Focused = null;

    /// <summary>The focused tile's test, or null when nothing is focused or its run is gone.</summary>
    public TestView? FocusedTile() => Focused is { } key ? runs.Run(key.Run)?.Test(key.TestId) : null;

    /// <summary>The Grid left the screen: its tiles are gone, and nothing it watched is near any more.</summary>
    public void Hide()
    {
        _near.Clear();
        Capped = new HashSet<FrameKey>();
        Focused = null;
    }

    /// <summary>A run that is gone takes the filter with it, so the wall does not stay empty.</summary>
    public void ForgetRun(string runId)
    {
        if (RunFilter == runId)
        {
            RunFilter = null;
        }
    }

    private List<GridTile> Collect(DateTimeOffset now, bool filtered)
    {
        var running = new List<GridTile>();
        var finished = new List<GridTile>();
        foreach (var run in runs.Runs)
        {
            if (RunFilter is not null && run.Id != RunFilter)
            {
                continue;
            }

            foreach (var test in run.Tests)
            {
                if (filtered && !selection.MatchesSearch(test))
                {
                    continue;
                }

                if (test.IsRunning)
                {
                    running.AddRange(test.Browsers.Select(b => new GridTile(new FrameKey(run.Id, test.Id, b.Key), run, test, b.Value, Running: true, Kept: false)));
                }
                else if (test.EndedAt is { } ended && test.Seen.Count > 0)
                {
                    var kept = KeepFinished && run.IsActive;
                    if (!kept && now - ended >= Linger)
                    {
                        continue;
                    }

                    finished.AddRange(test.Seen.Select(b => new GridTile(new FrameKey(run.Id, test.Id, b.Key), run, test, b.Value, Running: false, kept)));
                }
            }
        }

        return
        [
            .. running.OrderBy(t => t.Test.StartedAt),
            .. finished.OrderByDescending(t => t.Test.EndedAt),
        ];
    }
}
