namespace Precept.Dashboard.Projects;

/// <summary>
/// The projects the dashboard offers: found under folders the user added. Every method may be called from any thread; <c>changed</c>, <c>removed</c> and
/// <c>foldersChanged</c> are raised outside the lock, so a handler may call back in.
/// </summary>
internal sealed class ProjectCatalog(
    string catalogPath,
    ProjectInspect inspect,
    Action<ProjectView> changed,
    Action<string> removed,
    Action? foldersChanged = null,
    Func<string, LastRun?>? latestRun = null)
{
    private readonly Lock _gate = new();

    // Taken around snapshot-and-write together, so two saves racing cannot land the older list last.
    private readonly Lock _fileGate = new();

    // MSBuild evaluation is a process each; a folder of fifty projects must not start fifty.
    private readonly SemaphoreSlim _slots = new(2);

    private readonly List<FolderScanCoordinator> _folders = [];
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    // Inspections outlive the request that started them, so they run under the dashboard's lifetime.
    private CancellationToken _lifetime;
    private int _started;

    // Set when the file could not be read but was left in place. It may hold a list that was only
    // locked for a moment, and saving the empty list over it would lose that list for good.
    private volatile bool _savesHeld;

    public IReadOnlyList<string> Folders
    {
        get
        {
            lock (_gate)
            {
                return [.. _folders.Select(folder => folder.Path)];
            }
        }
    }

    public IReadOnlyList<FolderView> FolderViews
    {
        get
        {
            lock (_gate)
            {
                return [.. _folders.Select(folder =>
                {
                    var count = _entries.Values.Count(e => e.Listed && e.Source == ProjectSource.Folder && IsUnder(e.Path, folder.Path));
                    return folder.View(count);
                })];
            }
        }
    }

    public IReadOnlyList<ProjectView> Projects
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Values.Where(e => e.Listed).OrderBy(e => e.Path, StringComparer.Ordinal).Select(e => e.View())];
            }
        }
    }

    public string? LoadProblem { get; private set; }

    /// <summary>
    /// Why the last save failed, or null once one succeeds. The list in memory is still right; only
    /// the copy that survives a restart is behind, which is no reason to fail a run's hello over.
    /// </summary>
    public string? SaveProblem { get; private set; }

    public ProjectView? Find(string id)
    {
        lock (_gate)
        {
            return _entries.Values.FirstOrDefault(e => e.Id == id && e.Listed)?.View();
        }
    }

    /// <summary>Every project on the list, as it is now.</summary>
    public IReadOnlyList<ProjectView> Listed
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Values.Where(e => e.Listed).Select(e => e.View())];
            }
        }
    }

    public async Task StartAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("The project catalog has already been started.");
        }

        _lifetime = ct;
        var data = CatalogFile.Read(catalogPath, out var problem);
        LoadProblem = problem;

        // A file that would not parse has been moved aside, so writing a new one is safe. One still in
        // place after a failed read is the user's list, unread.
        if (problem is not null && File.Exists(catalogPath))
        {
            _savesHeld = true;
            SaveProblem = "The project list could not be read, so changes are not saved until the dashboard restarts.";
        }

        var restored = data.Projects.Select(saved => new Entry(saved.Path, saved.Source)
        {
            Removed = saved.Removed,
            LastRun = ReadLatest(saved.Path) ?? saved.LastRun,
            TestCount = saved.TestCount,
        }).ToArray();

        lock (_gate)
        {
            _folders.AddRange(data.Folders.Distinct(StringComparer.Ordinal).Select(CreateFolder));
            foreach (var entry in restored)
            {
                _entries[entry.Path] = entry;
            }
        }

        await RefreshAsync(ct);
    }

    /// <summary>
    /// Stores the folder and lists the projects under it, including any the user removed from the list
    /// before: adding the folder is asking for its projects, and nothing else can bring one back. That
    /// holds while the folder is already being searched, though no second search starts.
    /// Returns why the folder was refused, or a note about the scan (such as reaching the project
    /// limit) for a folder that was stored all the same.
    /// </summary>
    public async Task<string?> AddFolderAsync(string path, CancellationToken ct)
    {
        path = ExpandHome(path);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            return "Give the folder's full path.";
        }

        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(full))
        {
            return $"The folder {full} does not exist.";
        }

        var scan = await ScanTrackedAsync(full, ct, add: true);

        return scan.Note;
    }

    /// <summary>Searches one listed folder without touching every other folder.</summary>
    public async Task<string?> RescanFolderAsync(string path, CancellationToken ct)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExpandHome(path)));
        var scan = await ScanTrackedAsync(full, ct);

        return scan.Note;
    }

    /// <summary>
    /// Takes the folder's projects off the list with it, unless another folder still covers them or an
    /// earlier build of the dashboard learned them from a run. A project the user removed keeps its marker, in case the folder comes back.
    /// </summary>
    public void RemoveFolder(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExpandHome(path)));
        List<string> dropped = [];

        lock (_gate)
        {
            if (_folders.RemoveAll(folder => folder.Path == full) == 0)
            {
                return;
            }

            foreach (var entry in _entries.Values.ToList())
            {
                if (entry is { Source: ProjectSource.Folder, Removed: false } &&
                    IsUnder(entry.Path, full) &&
                    !_folders.Any(folder => IsUnder(entry.Path, folder.Path)))
                {
                    _entries.Remove(entry.Path);
                    if (entry.Listed)
                    {
                        dropped.Add(entry.Id);
                    }
                }
            }
        }

        Save();
        dropped.ForEach(Removed);
        FoldersChanged();
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        var refreshed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in Folders)
        {
            await ScanTrackedAsync(folder, ct, refreshed: refreshed);
        }

        Entry[] known;
        lock (_gate)
        {
            known = [.. _entries.Values];
        }

        var missing = known.Where(entry => !File.Exists(entry.Path)).ToArray();
        List<string> dropped = [];
        lock (_gate)
        {
            foreach (var entry in missing)
            {
                // A folder may have been removed and re-added during the filesystem check.
                if (_entries.GetValueOrDefault(entry.Path) == entry)
                {
                    _entries.Remove(entry.Path);
                    if (entry.Listed)
                    {
                        dropped.Add(entry.Id);
                    }
                }
            }
        }

        if (dropped.Count > 0)
        {
            Save();
            dropped.ForEach(Removed);
        }

        // Each scan already inspected its own results. Check the remaining known paths once.
        InspectKnownExcept(refreshed);
    }

    public void RemoveProject(string id)
    {
        lock (_gate)
        {
            var entry = _entries.Values.FirstOrDefault(e => e.Id == id && e.Listed);
            if (entry is null)
            {
                return;
            }

            entry.Removed = true;
        }

        Save();
        Removed(id);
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
            view = entry.Listed ? entry.View() : null;
        }

        Save();
        if (view is not null)
        {
            Changed(view);
        }
    }

    public void SetTestCount(string id, int count)
    {
        ProjectView view;
        lock (_gate)
        {
            var entry = _entries.Values.FirstOrDefault(e => e.Id == id && e.Listed);
            if (entry is null)
            {
                return;
            }

            if (entry.TestCount == count)
            {
                return;
            }

            entry.TestCount = count;
            view = entry.View();
        }

        // Saved so the card can show the count after a restart, before the project is opened again.
        Save();
        Changed(view);
    }

    /// <summary>
    /// Called on the scan's own thread once a folder is marked as searching, before it is read. Tests
    /// hold a search open here, since a real scan of a small folder ends before a throttle window does.
    /// </summary>
    internal Action<string, CancellationToken>? SearchStartedHook { get; set; }

    private FolderScanCoordinator CreateFolder(string path) => new(path, _gate, FoldersChanged);

    private async Task<ScanResult> ScanTrackedAsync(string path, CancellationToken ct, bool add = false, HashSet<string>? refreshed = null)
    {
        FolderScanCoordinator? folder;
        bool reserved;
        lock (_gate)
        {
            folder = _folders.FirstOrDefault(item => item.Path == path);
            if (folder is null)
            {
                if (!add)
                {
                    return new ScanResult([], "This folder is not on the list.");
                }

                folder = CreateFolder(path);
                _folders.Add(folder);
            }

            if (add)
            {
                foreach (var entry in _entries.Values.Where(e => e.Removed && IsUnder(e.Path, path)))
                {
                    entry.Removed = false;
                    entry.Stamp = null;
                }
            }

            reserved = folder.TryReserve();
        }

        if (!reserved)
        {
            if (add)
            {
                // The scan may already have merged before this add restored the hidden projects.
                Save();
                FoldersChanged();
                InspectKnownExcept();
            }

            return new ScanResult([], "Already searching this folder.");
        }

        return await folder.RunAsync(add ? Save : null, SearchStartedHook, projects =>
        {
            Merge(folder, projects, refreshed);
            if (refreshed is null)
            {
                InspectKnownExcept(projects.ToHashSet(StringComparer.Ordinal));
            }
        }, ct);
    }

    private void Merge(FolderScanCoordinator owner, IReadOnlyList<string> projects, HashSet<string>? refreshed)
    {
        string[] newPaths;
        lock (_gate)
        {
            newPaths = [.. projects.Where(path => !_entries.ContainsKey(path))];
        }

        // Reading the last run can wait on SQLite. The user can remove this folder meanwhile.
        var candidates = newPaths.Select(path => new Entry(path, ProjectSource.Folder)
        {
            LastRun = ReadLatest(path),
        }).ToArray();

        var added = false;
        List<Entry> inspect = [];
        lock (_gate)
        {
            if (!_folders.Contains(owner))
            {
                return;
            }

            foreach (var candidate in candidates)
            {
                added |= _entries.TryAdd(candidate.Path, candidate);
            }

            foreach (var path in projects)
            {
                // A refresh may cover both a folder and one of its subfolders.
                if (_entries.TryGetValue(path, out var entry) && !entry.Removed && (refreshed is null || refreshed.Add(path)))
                {
                    inspect.Add(entry);
                }
            }
        }

        if (added)
        {
            Save();
            FoldersChanged();
        }

        foreach (var entry in inspect)
        {
            InspectIfChanged(entry);
        }
    }

    private void InspectKnownExcept(HashSet<string>? inspected = null)
    {
        Entry[] remaining;
        lock (_gate)
        {
            remaining = [.. _entries.Values.Where(e => !e.Removed && inspected?.Contains(e.Path) != true)];
        }

        foreach (var entry in remaining)
        {
            InspectIfChanged(entry);
        }
    }

    private void InspectIfChanged(Entry entry)
    {
        var stamp = Stamp(entry.Path);
        ProjectView? view;
        lock (_gate)
        {
            if (entry.Busy || entry.Removed || _entries.GetValueOrDefault(entry.Path) != entry ||
                entry.Stamp is { } seen && stamp <= seen)
            {
                return;
            }

            entry.Busy = true;
            entry.State = ProjectState.Inspecting;

            // A project already found not to be a test project is looked at again quietly: its files
            // changed, but until the new verdict it is still not one, and the page has no card for it.
            view = entry.NotATest ? null : entry.View();
        }

        if (view is not null)
        {
            Changed(view);
        }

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
            error = ex.Message;
        }

        ProjectView? view;
        bool wasListed;
        bool nowListed;
        lock (_gate)
        {
            var current = _entries.TryGetValue(entry.Path, out var live) && ReferenceEquals(live, entry);
            wasListed = current && entry.Listed;
            entry.Busy = false;
            entry.State = facts is null ? ProjectState.Error : ProjectState.Ready;
            entry.Error = error;
            entry.NotATest = facts is { IsTestProject: false };
            entry.Facts = entry.NotATest ? null : facts ?? entry.Facts;

            // An error or an unrestored project is not a result worth keeping: the fix (a restore, a
            // repaired SDK) may touch none of the files the stamp watches, so the next refresh asks again.
            // A project that is not a test project is: without this, every refresh would evaluate it again.
            entry.Stamp = facts is { PreceptVersion: not null } or { IsTestProject: false }
                ? entry.Stamp is { } seen && seen > stamp ? seen : stamp
                : null;

            nowListed = current && entry.Listed;
            view = nowListed ? entry.View() : null;
        }

        if (wasListed != nowListed)
        {
            // It joins or leaves the saved list, which holds only the projects the page shows. A
            // folder's own view counts only listed, Folder-sourced entries, so this verdict can also
            // change what a folder chip reads - a library found where a test project once was, say.
            Save();
            FoldersChanged();
        }

        if (view is not null)
        {
            Changed(view);
        }
        else if (wasListed && entry.NotATest)
        {
            // Dropped the way a folder's other projects are never shown: no error card, no note.
            Removed(entry.Id);
        }
    }

    private LastRun? ReadLatest(string path)
    {
        try
        {
            return latestRun?.Invoke(path);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            // A card without its last run is a small loss; a catalog that will not start is not.
            return null;
        }
    }

    private void Save()
    {
        if (_savesHeld)
        {
            return;
        }

        lock (_fileGate)
        {
            CatalogData data;
            lock (_gate)
            {
                data = new CatalogData(
                    [.. _folders.Select(folder => folder.Path)],
                    [.. _entries.Values
                        .Where(e => !e.NotATest || e.Removed)
                        .OrderBy(e => e.Path, StringComparer.Ordinal)
                        .Select(e => new CatalogEntry(e.Path, e.Source, e.Removed, latestRun is null ? e.LastRun : null, e.TestCount))]);
            }

            try
            {
                CatalogFile.Write(catalogPath, data);
                SaveProblem = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SaveProblem = $"The project list could not be saved to {catalogPath}: {ex.Message}";
            }
        }
    }

    // A handler that throws must not fault an inspection nobody awaits, nor stop the catalog midway
    // through a change it has already made.
    private void Changed(ProjectView view)
    {
        try
        {
            changed(view);
        }
        catch (Exception)
        {
        }
    }

    private void FoldersChanged()
    {
        try
        {
            foldersChanged?.Invoke();
        }
        catch (Exception)
        {
        }
    }

    private void Removed(string id)
    {
        try
        {
            removed(id);
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// The newest write among the files that can change what inspection reports: the project, the
    /// settings beside it, the nearest shared MSBuild props, and restore's output.
    /// </summary>
    private static DateTime Stamp(string projectPath)
    {
        try
        {
            var directory = new DirectoryInfo(Path.GetDirectoryName(projectPath)!);
            IEnumerable<string?> files =
            [
                projectPath,
                Path.Combine(directory.FullName, "obj", "project.assets.json"),
                ProjectContext.FindUpwards(directory, "Directory.Build.props")?.FullName,
                ProjectContext.FindUpwards(directory, "Directory.Packages.props")?.FullName,
                .. directory.EnumerateFiles("precept*.json").Select(file => file.FullName),
            ];

            var latest = DateTime.MinValue;
            foreach (var file in files)
            {
                if (file is not null && File.Exists(file))
                {
                    var written = File.GetLastWriteTimeUtc(file);
                    latest = written > latest ? written : latest;
                }
            }

            return latest;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>
    /// A folder typed into the page as <c>~/dev</c>. The shell expands <c>~</c>, not .NET, which would
    /// otherwise read it as a relative folder named "~".
    /// </summary>
    internal static string ExpandHome(string path, string? home = null)
    {
        if (path != "~" && !path.StartsWith("~/", StringComparison.Ordinal) &&
            !path.StartsWith("~" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return path;
        }

        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return path.Length == 1 ? home : Path.Combine(home, path[2..].Replace('/', Path.DirectorySeparatorChar));
    }

    private static bool IsUnder(string path, string folder) =>
        path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private sealed class Entry(string path, ProjectSource source)
    {
        public string Path { get; } = path;

        public string Id { get; } = ProjectInspector.IdFor(path);

        public ProjectSource Source { get; } = source;

        public bool Removed { get; set; }

        /// <summary>Inspected and found not to be a test project: kept only so it is not inspected again.</summary>
        public bool NotATest { get; set; }

        /// <summary>Whether the page shows a card for it.</summary>
        public bool Listed => !Removed && !NotATest;

        public LastRun? LastRun { get; set; }

        public ProjectState State { get; set; } = ProjectState.Inspecting;

        public string? Error { get; set; }

        public ProjectFacts? Facts { get; set; }

        public int? TestCount { get; set; }

        /// <summary>
        /// The newest file time a kept result was read at; null until there is one, which makes the
        /// next refresh inspect again.
        /// </summary>
        public DateTime? Stamp { get; set; }

        public bool Busy { get; set; }

        public ProjectView View() => new(Id, Path, Source, State, Error, Facts, LastRun, TestCount);
    }
}
