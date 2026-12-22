namespace Precept.Dashboard.Projects;

/// <summary>
/// One instance per listed folder. Re-adding a path creates another instance, so an old worker
/// can never change the new search's progress. The catalog gate protects membership and progress
/// together, including the decision to start a search.
/// </summary>
internal sealed class FolderScanCoordinator(string path, Lock gate, Action changed)
{
    private DateTimeOffset? _searchedAt;
    private FolderSearch? _searching;

    public string Path { get; } = path;

    public FolderView View(int count) => new(Path, count, _searchedAt, _searching);

    public bool TryReserve()
    {
        if (_searching is not null)
        {
            return false;
        }

        _searching = new FolderSearch(0, 0);
        return true;
    }

    public async Task<ScanResult> RunAsync(
        Action? save,
        Action<string, CancellationToken>? started,
        Action<IReadOnlyList<string>> merge,
        CancellationToken ct)
    {
        try
        {
            save?.Invoke();
            changed();
            var scan = await Task.Run(() =>
            {
                started?.Invoke(Path, ct);
                return ProjectScanner.Scan(Path, ct,
                    onFolder: looked => Progress(looked, 0),
                    onFound: _ => Progress(null, 1));
            }, ct);

            // The page reads the project count as soon as it sees the search end.
            merge(scan.Projects);
            return scan;
        }
        finally
        {
            lock (gate)
            {
                _searchedAt = DateTimeOffset.UtcNow;
                _searching = null;
            }

            changed();
        }
    }

    private void Progress(int? looked, int foundDelta)
    {
        lock (gate)
        {
            var current = _searching!;
            _searching = new FolderSearch(looked ?? current.Looked, current.Found + foundDelta);
        }

        changed();
    }
}
