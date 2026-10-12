using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>
/// Finds runs from the records they leave. A run never looks for the dashboard: it writes
/// <c>PreceptRuns/&lt;run id&gt;/run.json</c> beside its app and holds a pipe, and this is what goes
/// and looks. A record of a run in progress is connected to; one that has ended, or whose process
/// is gone, is shown from what it wrote.
/// </summary>
internal sealed class RunWatcher(
    SessionStore store,
    UiHub hub,
    ProjectsHub projects,
    Func<IReadOnlyList<string>> projectRoots,
    CancellationToken stopping,
    Func<int, bool>? isAlive = null)
{
    public const string EndedWithoutFinishing = "The run ended without finishing.";

    public static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(2);

    // Finding a project's run folders walks its bin, which a suite's artifacts can make large.
    public static readonly TimeSpan RootsInterval = TimeSpan.FromSeconds(30);

    // A connect to a run that died is not refused, it waits; this is what ends it.
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly HashSet<string> _watched = new(StringComparer.Ordinal);
    private readonly HashSet<string> _settled = new(StringComparer.Ordinal);
    private readonly HashSet<string> _following = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    private readonly Func<int, bool> _isAlive = isAlive ?? DashboardAddressFile.IsProcessAlive;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    private IReadOnlyList<string> _projectRoots = [];
    private long _projectRootsAt = long.MinValue;
    private bool _looked;

    /// <summary>The run folders of a project: the one MSBuild names, and any other under its <c>bin</c>.</summary>
    public static IEnumerable<string> RootsOf(ProjectView project)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (project.Facts?.TargetPath is { Length: > 0 } target && Path.GetDirectoryName(target) is { Length: > 0 } output)
        {
            var named = Path.Combine(output, RunRecord.FolderName);
            seen.Add(named);
            yield return named;
        }

        if (Path.GetDirectoryName(project.Path) is not { Length: > 0 } folder)
        {
            yield break;
        }

        string[] found;
        try
        {
            var bin = Path.Combine(folder, "bin");

            // Deep enough for bin/<configuration>/<framework>/<runtime>/PreceptRuns, and no deeper:
            // a Release run or another framework started from a terminal writes there.
            found = Directory.Exists(bin)
                ? Directory.GetDirectories(bin, RunRecord.FolderName, new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = 3,
                    IgnoreInaccessible = true,
                })
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            found = [];
        }

        foreach (var root in found)
        {
            if (seen.Add(root))
            {
                yield return root;
            }
        }
    }

    /// <summary>Adds a run folder to look in, beside those of the listed projects.</summary>
    public void Watch(string root)
    {
        lock (_gate)
        {
            _watched.Add(Path.GetFullPath(root));
        }
    }

    public bool IsFollowing(string runId)
    {
        lock (_gate)
        {
            return _following.Contains(runId);
        }
    }

    public async Task RunAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                Scan();
            }
            catch (Exception)
            {
                // A folder that vanished mid-scan, a record half replaced: the next pass sees it whole.
            }

            try
            {
                await Task.Delay(ScanInterval, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One look at every run folder. Internal so a test need not wait for the clock.</summary>
    internal void Scan()
    {
        var found = new List<(string Folder, RunRecordHeader Header)>();
        foreach (var root in Roots())
        {
            string[] folders;
            try
            {
                folders = Directory.Exists(root) ? Directory.GetDirectories(root) : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var folder in folders)
            {
                // A format newer than this dashboard knows may mean something else by the same words.
                if (RunRecord.TryReadHeader(folder) is not { RunId.Length: > 0 } header || header.Format > RunRecord.FormatVersion)
                {
                    continue;
                }

                lock (_gate)
                {
                    if (_settled.Contains(header.RunId) || _following.Contains(header.RunId))
                    {
                        continue;
                    }
                }

                found.Add((folder, header));
            }
        }

        // Oldest first, so that when the store makes room it is the older runs that go.
        var ordered = found.OrderBy(run => run.Header.StartTime).ToList();

        if (!_looked)
        {
            _looked = true;

            // A folder can hold twenty runs per project. Reading every one to show the last twenty
            // overall would be wasted on the rest.
            var over = ordered.Where(run => IsOver(run.Header)).ToList();
            foreach (var skipped in over.Take(Math.Max(0, over.Count - SessionStore.MaxSessions)))
            {
                Settle(skipped.Header.RunId);
                ordered.Remove(skipped);
            }
        }

        foreach (var (folder, header) in ordered)
        {
            Handle(folder, header);
        }
    }

    private bool IsOver(RunRecordHeader header) => header.State == RunRecordState.Finished || !_isAlive(header.Pid);

    private void Handle(string folder, RunRecordHeader header)
    {
        if (header.State == RunRecordState.Finished)
        {
            Show(folder, header, finished: true);
            Settle(header.RunId);
            return;
        }

        if (!_isAlive(header.Pid))
        {
            Show(folder, header, finished: false);
            Settle(header.RunId);
            return;
        }

        if (header.Pipe is not { Length: > 0 } pipe)
        {
            return;
        }

        lock (_gate)
        {
            // Refused for its protocol: asking again every two seconds would only be refused again.
            // Its record is still read when it ends, which needs no protocol at all.
            if (_refused.Contains(header.RunId) || !_following.Add(header.RunId))
            {
                return;
            }
        }

        _ = FollowAsync(folder, header, pipe);
    }

    private async Task FollowAsync(string folder, RunRecordHeader header, string pipe)
    {
        try
        {
            var channel = await PipeRunChannel.ConnectAsync(pipe, ConnectTimeout, stopping).ConfigureAwait(false);
            if (channel is null)
            {
                return;
            }

            await using (channel)
            {
                await RunConversation.ServeAsync(
                    channel,
                    token: null,
                    store,
                    hub,
                    projects,
                    stopping,
                    () => [.. RunRecord.ReadResults(folder).Select(result => RecordSessions.Finished(result, header))]).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Nothing a run's connection does may take the watcher down; the next scan decides what the run is now.
        }
        finally
        {
            bool refused;
            lock (store.Gate)
            {
                refused = store.Sessions.FirstOrDefault(session => session.Id == header.RunId) is { Status: SessionStatus.Rejected };
            }

            lock (_gate)
            {
                if (refused)
                {
                    _refused.Add(header.RunId);
                }

                _following.Remove(header.RunId);
            }
        }
    }

    /// <summary>Shows a run that is over from its record, unless it was followed to its end already.</summary>
    private void Show(string folder, RunRecordHeader header, bool finished)
    {
        var results = RunRecord.ReadResults(folder);
        var hello = RecordSessions.Hello(header);
        var summary = RecordSessions.Summary(header);

        lock (store.Gate)
        {
            if (store.Sessions.FirstOrDefault(known => known.Id == header.RunId) is { Status: SessionStatus.Finished })
            {
                return;
            }

            var evicted = new List<string>();

            // Opened as running so the store, making room, cannot pick this very run to drop.
            var session = store.Open(hello, SessionStatus.Running, null, evicted);
            foreach (var id in evicted)
            {
                hub.Broadcast(UiMessages.Removed(id));
            }

            // Whatever a lost connection left is replaced: the record is the whole of what the run wrote.
            session.Messages.Clear();
            session.LogCount = 0;
            session.ArtifactPaths.Clear();
            hub.Broadcast(UiMessages.Session(session.View()));

            foreach (var result in results)
            {
                var message = RecordSessions.Finished(result, header);
                var bytes = DashboardProtocol.Serialize(message);
                session.ArtifactPaths.UnionWith(message.Artifacts.Select(artifact => artifact.Path));
                store.Append(session, bytes, isLog: false);
                hub.Broadcast(UiMessages.Message(session.Id, bytes));
            }

            if (finished)
            {
                var bytes = DashboardProtocol.Serialize(summary);
                store.Append(session, bytes, isLog: false);
                hub.Broadcast(UiMessages.Message(session.Id, bytes));
                store.Finish(session);
            }
            else
            {
                session.Status = SessionStatus.Disconnected;
                session.Detail = EndedWithoutFinishing;
            }

            hub.Broadcast(UiMessages.Session(session.View()));
        }

        // Only a run that ended while this dashboard was open: an older record must not put an older
        // run on a project's card than the one already there.
        if (finished && header.EndTime >= _startedAt)
        {
            projects.OnRunFinished(hello, summary);
        }
    }

    private void Settle(string runId)
    {
        lock (_gate)
        {
            _settled.Add(runId);
        }
    }

    private List<string> Roots()
    {
        var now = Environment.TickCount64;
        if (_projectRootsAt == long.MinValue || now - _projectRootsAt > (long)RootsInterval.TotalMilliseconds)
        {
            _projectRootsAt = now;
            try
            {
                _projectRoots = projectRoots();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _projectRoots = [];
            }
        }

        lock (_gate)
        {
            return [.. _watched.Concat(_projectRoots).Distinct(StringComparer.Ordinal)];
        }
    }
}
