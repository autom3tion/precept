namespace Precept.Dashboard.Projects;

internal sealed record ProjectView(
    string Id,
    string Path,
    ProjectSource Source,
    string State,
    string? Error,
    ProjectFacts? Facts,
    LastRun? LastRun,
    int? TestCount);

/// <summary>
/// The projects the dashboard offers: found under folders the user added, or learned from runs that
/// connected. Every method may be called from any thread; <c>changed</c> and <c>removed</c> are raised
/// outside the lock, so a handler may call back in.
/// </summary>
internal sealed class ProjectCatalog(
    string catalogPath,
    ProjectInspect inspect,
    Action<ProjectView> changed,
    Action<string> removed)
{
    public const string Inspecting = "inspecting";
    public const string Ready = "ready";
    public const string Failed = "error";

    private readonly Lock _gate = new();

    // Taken around snapshot-and-write together, so two saves racing cannot land the older list last.
    private readonly Lock _fileGate = new();

    // MSBuild evaluation is a process each; a folder of fifty projects must not start fifty.
    private readonly SemaphoreSlim _slots = new(2);

    private readonly List<string> _folders = [];
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    // Inspections outlive the request that started them, so they run under the dashboard's lifetime.
    private CancellationToken _lifetime;

    public IReadOnlyList<string> Folders
    {
        get
        {
            lock (_gate)
            {
                return [.. _folders];
            }
        }
    }

    public IReadOnlyList<ProjectView> Projects
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Values.Where(e => !e.Removed).OrderBy(e => e.Path, StringComparer.Ordinal).Select(e => e.View())];
            }
        }
    }

    public string? LoadProblem { get; private set; }

    public ProjectView? Find(string id)
    {
        lock (_gate)
        {
            return _entries.Values.FirstOrDefault(e => e.Id == id && !e.Removed)?.View();
        }
    }

    public async Task StartAsync(CancellationToken ct)
    {
        _lifetime = ct;
        var data = CatalogFile.Read(catalogPath, out var problem);
        LoadProblem = problem;

        lock (_gate)
        {
            _folders.AddRange(data.Folders.Distinct(StringComparer.Ordinal));
            foreach (var saved in data.Projects)
            {
                _entries[saved.Path] = new Entry(saved.Path, saved.Source)
                {
                    Removed = saved.Removed,
                    LastRun = saved.LastRun,
                };
            }
        }

        await RefreshAsync(ct);
    }

    public async Task<string?> AddFolderAsync(string path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return "Give the folder's full path.";
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(full))
        {
            return $"The folder {full} does not exist.";
        }

        lock (_gate)
        {
            if (!_folders.Contains(full, StringComparer.Ordinal))
            {
                _folders.Add(full);
            }
        }

        Save();

        var scan = await Task.Run(() => ProjectScanner.Scan(full, ct), ct);
        Merge(scan.Projects);

        return scan.Note;
    }

    /// <summary>
    /// Takes the folder's projects off the list with it, unless another folder still covers them or a
    /// run brought them in. A project the user removed keeps its marker, in case the folder comes back.
    /// </summary>
    public void RemoveFolder(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        List<string> dropped = [];

        lock (_gate)
        {
            if (_folders.RemoveAll(folder => string.Equals(folder, full, StringComparison.Ordinal)) == 0)
            {
                return;
            }

            foreach (var entry in _entries.Values.ToList())
            {
                if (entry is { Source: ProjectSource.Folder, Removed: false } &&
                    IsUnder(entry.Path, full) &&
                    !_folders.Any(folder => IsUnder(entry.Path, folder)))
                {
                    _entries.Remove(entry.Path);
                    dropped.Add(entry.Id);
                }
            }
        }

        Save();
        dropped.ForEach(removed);
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        var folders = Folders;
        var found = new List<string>();
        foreach (var folder in folders)
        {
            found.AddRange((await Task.Run(() => ProjectScanner.Scan(folder, ct), ct)).Projects);
        }

        List<string> dropped = [];
        lock (_gate)
        {
            foreach (var entry in _entries.Values.ToList())
            {
                if (!File.Exists(entry.Path))
                {
                    _entries.Remove(entry.Path);
                    if (!entry.Removed)
                    {
                        dropped.Add(entry.Id);
                    }
                }
            }
        }

        if (dropped.Count > 0)
        {
            Save();
            dropped.ForEach(removed);
        }

        Merge(found);
    }

    public void RemoveProject(string id)
    {
        lock (_gate)
        {
            var entry = _entries.Values.FirstOrDefault(e => e.Id == id && !e.Removed);
            if (entry is null)
            {
                return;
            }

            entry.Removed = true;
        }

        Save();
        removed(id);
    }

    public void Learn(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return;
        }

        var full = Path.GetFullPath(projectPath);
        if (!File.Exists(full))
        {
            return;
        }

        Entry entry;
        lock (_gate)
        {
            // A removed project stays removed: it ran, but the user said they do not want it listed.
            if (_entries.ContainsKey(full))
            {
                return;
            }

            entry = new Entry(full, ProjectSource.Run);
            _entries[full] = entry;
        }

        Save();
        StartInspection(entry, Stamp(full));
    }

    public void RecordRun(string projectPath, LastRun run)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return;
        }

        ProjectView? view;
        lock (_gate)
        {
            if (!_entries.TryGetValue(Path.GetFullPath(projectPath), out var entry))
            {
                return;
            }

            entry.LastRun = run;
            view = entry.Removed ? null : entry.View();
        }

        Save();
        if (view is not null)
        {
            changed(view);
        }
    }

    public void SetTestCount(string id, int count)
    {
        ProjectView view;
        lock (_gate)
        {
            var entry = _entries.Values.FirstOrDefault(e => e.Id == id && !e.Removed);
            if (entry is null)
            {
                return;
            }

            entry.TestCount = count;
            view = entry.View();
        }

        changed(view);
    }

    /// <summary>
    /// Adds what a scan found and re-inspects anything whose files changed since it was last looked at.
    /// Every known project is checked, not only the found ones, so a project learned from a run is
    /// refreshed too.
    /// </summary>
    private void Merge(IEnumerable<string> found)
    {
        List<string> known;
        lock (_gate)
        {
            known = [.. _entries.Values.Where(e => !e.Removed).Select(e => e.Path)];
        }

        // Read before taking the lock: timestamps are file system calls, and the lock is for memory only.
        var stamps = found.Concat(known)
            .Distinct(StringComparer.Ordinal)
            .Select(path => (Path: path, Stamp: Stamp(path)))
            .ToList();

        var added = false;
        List<(Entry Entry, DateTime Stamp)> stale = [];
        lock (_gate)
        {
            foreach (var (path, stamp) in stamps)
            {
                if (!_entries.TryGetValue(path, out var entry))
                {
                    entry = new Entry(path, ProjectSource.Folder);
                    _entries[path] = entry;
                    added = true;
                }

                if (!entry.Removed && (entry.Stamp is not { } seen || stamp > seen))
                {
                    stale.Add((entry, stamp));
                }
            }
        }

        if (added)
        {
            Save();
        }

        foreach (var (entry, stamp) in stale)
        {
            StartInspection(entry, stamp);
        }
    }

    private void StartInspection(Entry entry, DateTime stamp)
    {
        ProjectView view;
        lock (_gate)
        {
            if (entry.Busy || entry.Removed)
            {
                return;
            }

            entry.Busy = true;
            entry.State = Inspecting;
            view = entry.View();
        }

        changed(view);
        _ = Task.Run(() => InspectAsync(entry, stamp));
    }

    private async Task InspectAsync(Entry entry, DateTime stamp)
    {
        var ct = _lifetime;
        ProjectFacts? facts = null;
        string? error = null;

        try
        {
            await _slots.WaitAsync(ct);
            try
            {
                facts = await inspect(entry.Path, ct);
            }
            finally
            {
                _slots.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            lock (_gate)
            {
                entry.Busy = false;
            }

            return;
        }
        catch (Exception ex)
        {
            error = FirstLine(ex.Message);
        }

        ProjectView? view;
        lock (_gate)
        {
            entry.Busy = false;
            entry.Stamp = entry.Stamp is { } seen && seen > stamp ? seen : stamp;
            entry.State = facts is null ? Failed : Ready;
            entry.Error = error;
            entry.Facts = facts ?? entry.Facts;

            var current = _entries.TryGetValue(entry.Path, out var live) && ReferenceEquals(live, entry);
            view = current && !entry.Removed ? entry.View() : null;
        }

        if (view is not null)
        {
            changed(view);
        }
    }

    private void Save()
    {
        lock (_fileGate)
        {
            CatalogData data;
            lock (_gate)
            {
                data = new CatalogData(
                    [.. _folders],
                    [.. _entries.Values
                        .OrderBy(e => e.Path, StringComparer.Ordinal)
                        .Select(e => new CatalogEntry(e.Path, e.Source, e.Removed, e.LastRun))]);
            }

            CatalogFile.Write(catalogPath, data);
        }
    }

    /// <summary>
    /// The newest write among the project file and the settings files beside it: editing either can
    /// change what inspection reports.
    /// </summary>
    private static DateTime Stamp(string projectPath)
    {
        try
        {
            var latest = File.GetLastWriteTimeUtc(projectPath);
            foreach (var settings in Directory.EnumerateFiles(Path.GetDirectoryName(projectPath)!, "precept*.json"))
            {
                var written = File.GetLastWriteTimeUtc(settings);
                latest = written > latest ? written : latest;
            }

            return latest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static string FirstLine(string message) =>
        message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? message;

    private sealed class Entry(string path, ProjectSource source)
    {
        public string Path { get; } = path;

        public string Id { get; } = ProjectInspector.IdFor(path);

        public ProjectSource Source { get; } = source;

        public bool Removed { get; set; }

        public LastRun? LastRun { get; set; }

        public string State { get; set; } = Inspecting;

        public string? Error { get; set; }

        public ProjectFacts? Facts { get; set; }

        public int? TestCount { get; set; }

        /// <summary>The newest file time the facts were read at; null until the first inspection ends.</summary>
        public DateTime? Stamp { get; set; }

        public bool Busy { get; set; }

        public ProjectView View() => new(Id, Path, Source, State, Error, Facts, LastRun, TestCount);
    }
}
