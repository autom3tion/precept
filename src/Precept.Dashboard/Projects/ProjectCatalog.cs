using Precept.Tooling.Projects;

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

/// <summary>How far a folder's own scan has gotten: folders read so far, and projects found so far.</summary>
internal sealed record FolderSearch(int Looked, int Found);

/// <summary>A folder on the list, with what it holds and whether it is being searched right now.</summary>
internal sealed record FolderView(string Path, int ProjectCount, DateTimeOffset? SearchedAt, FolderSearch? Searching);

/// <summary>
/// The projects the dashboard offers: found under folders the user added, or learned from runs that
/// connected. Every method may be called from any thread; <c>changed</c>, <c>removed</c> and
/// <c>foldersChanged</c> are raised outside the lock, so a handler may call back in.
/// </summary>
internal sealed class ProjectCatalog(
    string catalogPath,
    ProjectInspect inspect,
    Action<ProjectView> changed,
    Action<string> removed,
    Action? foldersChanged = null)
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

    // Keyed by full folder path, under _gate like everything else a page's folder chip reads.
    private readonly Dictionary<string, (DateTimeOffset? SearchedAt, FolderSearch? Searching)> _folderState = new(StringComparer.Ordinal);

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
                return [.. _folders];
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
                    var count = _entries.Values.Count(e => e.Listed && e.Source == ProjectSource.Folder && IsUnder(e.Path, folder));
                    var (searchedAt, searching) = _folderState.TryGetValue(folder, out var state) ? state : default;
                    return new FolderView(folder, count, searchedAt, searching);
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

        lock (_gate)
        {
            _folders.AddRange(data.Folders.Distinct(StringComparer.Ordinal));
            foreach (var saved in data.Projects)
            {
                _entries[saved.Path] = new Entry(saved.Path, saved.Source)
                {
                    Removed = saved.Removed,
                    LastRun = saved.LastRun,
                    TestCount = saved.TestCount,
                };
            }
        }

        await RefreshAsync(ct);
    }

    /// <summary>
    /// Stores the folder and lists the projects under it, including any the user removed from the list
    /// before: adding the folder is asking for its projects, and nothing else can bring one back.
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

        lock (_gate)
        {
            if (!_folders.Contains(full, StringComparer.Ordinal))
            {
                _folders.Add(full);
            }

            foreach (var entry in _entries.Values.Where(e => e.Removed && IsUnder(e.Path, full)))
            {
                entry.Removed = false;

                // Its last inspection may be from before it was removed; Merge looks again at no stamp.
                entry.Stamp = null;
            }
        }

        Save();

        var scan = await ScanTrackedAsync(full, ct);

        return scan.Note;
    }

    /// <summary>
    /// Searches one already-listed folder again, the way <see cref="AddFolderAsync"/> does for a folder
    /// it already knows, so a project added since is picked up without touching every other folder. A
    /// folder already being searched - by this call, an <see cref="AddFolderAsync"/> just made, or a
    /// <see cref="RefreshAsync"/> in flight - is refused rather than started a second time, which would
    /// have the two scans' progress overwrite each other.
    /// </summary>
    public async Task<string?> RescanFolderAsync(string path, CancellationToken ct)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExpandHome(path)));

        bool listed;
        bool alreadySearching;
        lock (_gate)
        {
            listed = _folders.Contains(full, StringComparer.Ordinal);
            alreadySearching = listed && _folderState.TryGetValue(full, out var state) && state.Searching is not null;
        }

        if (!listed)
        {
            return "This folder is not on the list.";
        }

        if (alreadySearching)
        {
            return "Already searching this folder.";
        }

        var scan = await ScanTrackedAsync(full, ct);

        return scan.Note;
    }

    /// <summary>
    /// Takes the folder's projects off the list with it, unless another folder still covers them or a
    /// run brought them in. A project the user removed keeps its marker, in case the folder comes back.
    /// </summary>
    public void RemoveFolder(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExpandHome(path)));
        List<string> dropped = [];

        lock (_gate)
        {
            if (_folders.RemoveAll(folder => string.Equals(folder, full, StringComparison.Ordinal)) == 0)
            {
                return;
            }

            _folderState.Remove(full);

            foreach (var entry in _entries.Values.ToList())
            {
                if (entry is { Source: ProjectSource.Folder, Removed: false } &&
                    IsUnder(entry.Path, full) &&
                    !_folders.Any(folder => IsUnder(entry.Path, folder)))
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
        var folders = Folders;
        var found = new List<string>();
        foreach (var folder in folders)
        {
            found.AddRange((await ScanTrackedAsync(folder, ct)).Projects);
        }

        List<string> dropped = [];
        lock (_gate)
        {
            foreach (var entry in _entries.Values.ToList())
            {
                if (!File.Exists(entry.Path))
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

        Merge(found);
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

    /// <summary>
    /// Scans one folder with its progress tracked in <see cref="_folderState"/> and broadcast through
    /// <see cref="FoldersChanged"/>: searching before the scan starts, updated as it reads folders and
    /// finds projects, merged into the catalog once the scan itself is done, and only then - in a
    /// <c>finally</c>, so a cancelled or failed scan still clears it - marked finished with a fresh
    /// <c>SearchedAt</c>. The merge has to happen before that last mark: a page told a folder's search
    /// is over reads its project count right then, and a count that still excludes what the search just
    /// found would be a wrong answer dressed as a right one.
    /// </summary>
    private async Task<ScanResult> ScanTrackedAsync(string folder, CancellationToken ct)
    {
        StartSearch(folder);

        try
        {
            var scan = await Task.Run(() =>
            {
                SearchStartedHook?.Invoke(folder, ct);
                return ProjectScanner.Scan(
                    folder,
                    ct,
                    onFolder: looked => Progress(folder, looked, null),
                    onFound: _ => Progress(folder, null, 1));
            }, ct);

            Merge(scan.Projects);
            return scan;
        }
        finally
        {
            FinishSearch(folder);
        }
    }

    // StartSearch, Progress and FinishSearch all write only while the folder is still on the list: a
    // scan started before RemoveFolder ran must not resurrect the state RemoveFolder already dropped.
    private void StartSearch(string folder)
    {
        lock (_gate)
        {
            if (!_folders.Contains(folder, StringComparer.Ordinal))
            {
                return;
            }

            var previous = _folderState.TryGetValue(folder, out var state) ? state.SearchedAt : null;
            _folderState[folder] = (previous, new FolderSearch(0, 0));
        }

        FoldersChanged();
    }

    /// <summary>Updates one folder's in-progress search tuple and raises <see cref="FoldersChanged"/>.</summary>
    private void Progress(string folder, int? looked, int? foundDelta)
    {
        lock (_gate)
        {
            if (!_folders.Contains(folder, StringComparer.Ordinal))
            {
                return;
            }

            var (searchedAt, searching) = _folderState.TryGetValue(folder, out var state) ? state : default;
            searching ??= new FolderSearch(0, 0);
            _folderState[folder] = (searchedAt, new FolderSearch(looked ?? searching.Looked, searching.Found + (foundDelta ?? 0)));
        }

        FoldersChanged();
    }

    private void FinishSearch(string folder)
    {
        lock (_gate)
        {
            if (!_folders.Contains(folder, StringComparer.Ordinal))
            {
                return;
            }

            _folderState[folder] = (DateTimeOffset.UtcNow, null);
        }

        FoldersChanged();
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

        var foundSet = found.ToHashSet(StringComparer.Ordinal);

        // Read before taking the lock: timestamps are file system calls, and the lock is for memory only.
        var stamps = foundSet.Concat(known)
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
                    // The scan ran without the lock, so its folder may have been removed, or the
                    // project dropped, since. Only a folder that is still listed may add a project,
                    // and a known project that has gone since is not brought back.
                    if (!foundSet.Contains(path) || !_folders.Any(folder => IsUnder(path, folder)))
                    {
                        continue;
                    }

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
            FoldersChanged();
        }

        foreach (var (entry, stamp) in stale)
        {
            StartInspection(entry, stamp);
        }
    }

    private void StartInspection(Entry entry, DateTime stamp)
    {
        ProjectView? view;
        lock (_gate)
        {
            if (entry.Busy || entry.Removed)
            {
                return;
            }

            entry.Busy = true;
            entry.State = Inspecting;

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
            entry.State = facts is null ? Failed : Ready;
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
                    [.. _folders],
                    [.. _entries.Values
                        .Where(e => !e.NotATest || e.Removed)
                        .OrderBy(e => e.Path, StringComparer.Ordinal)
                        .Select(e => new CatalogEntry(e.Path, e.Source, e.Removed, e.LastRun, e.TestCount))]);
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

        public string State { get; set; } = Inspecting;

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
