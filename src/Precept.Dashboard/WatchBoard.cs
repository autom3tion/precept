namespace Precept.Dashboard;

internal readonly record struct WatchKey(string Run, string TestId, string Session);

/// <summary>What a run should now do for one session: stream in <see cref="Mode"/>, or stop when it is null.</summary>
internal readonly record struct WatchChange(WatchKey Key, string? Mode);

/// <summary>
/// Every open page's watches, merged into one mode per session. A run is told only when the merged
/// mode changes, so two pages watching the same test cost the run one stream, at the closer of the two.
/// </summary>
/// <remarks>Not thread-safe: the hub calls it with <see cref="SessionStore.Gate"/> held.</remarks>
internal sealed class WatchBoard
{
    /// <summary>A page has no business watching more than a screenful; this bounds what a broken one can start.</summary>
    public const int MaxWatchesPerPage = 64;

    private readonly Dictionary<Guid, Dictionary<WatchKey, string>> _pages = [];
    private readonly Dictionary<WatchKey, string> _effective = [];

    public IReadOnlyList<WatchChange> Set(Guid page, WatchKey key, string? mode)
    {
        if (mode is not null && !DashboardStreamMode.IsKnown(mode))
        {
            return [];
        }

        if (!_pages.TryGetValue(page, out var watches))
        {
            if (mode is null)
            {
                return [];
            }

            _pages[page] = watches = [];
        }

        if (mode is null)
        {
            watches.Remove(key);
        }
        else if (watches.ContainsKey(key) || watches.Count < MaxWatchesPerPage)
        {
            watches[key] = mode;
        }
        else
        {
            return [];
        }

        return Recompute([key]);
    }

    public IReadOnlyList<WatchChange> Clear(Guid page)
    {
        if (!_pages.Remove(page, out var watches))
        {
            return [];
        }

        return Recompute([.. watches.Keys]);
    }

    public IReadOnlyList<(WatchKey Key, string Mode)> ForRun(string run) =>
        [.. _effective.Where(e => e.Key.Run == run).Select(e => (e.Key, e.Value))];

    public IReadOnlyList<Guid> Watchers(WatchKey key) =>
        [.. _pages.Where(p => p.Value.ContainsKey(key)).Select(p => p.Key)];

    private List<WatchChange> Recompute(IEnumerable<WatchKey> keys)
    {
        var changes = new List<WatchChange>();
        foreach (var key in keys)
        {
            string? merged = null;
            foreach (var watches in _pages.Values)
            {
                if (watches.TryGetValue(key, out var mode) && (merged is null || mode == DashboardStreamMode.Full))
                {
                    merged = mode;
                }
            }

            _effective.TryGetValue(key, out var before);
            if (merged == before)
            {
                continue;
            }

            if (merged is null)
            {
                _effective.Remove(key);
            }
            else
            {
                _effective[key] = merged;
            }

            changes.Add(new WatchChange(key, merged));
        }

        return changes;
    }
}
