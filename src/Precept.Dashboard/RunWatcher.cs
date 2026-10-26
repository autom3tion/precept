using Precept.Dashboard.History;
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

    // A record can outlive its run, and a process id is reused: something alive under a dead run's id
    // looks like that run for ever. After this many connects nobody answered, it is taken for ended.
    public const int ConnectTries = 3;

    public static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(2);

    // A run the dashboard just started is one its page is waiting for: its record appears within
    // moments, and two seconds is a long time to show "Starting…" for a run that is already going.
    public static readonly TimeSpan HurryInterval = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan HurryFor = TimeSpan.FromSeconds(30);

    // Finding a project's run folders walks its bin, which a suite's artifacts can make large.
    public static readonly TimeSpan RootsInterval = TimeSpan.FromSeconds(30);

    // A connect to a run that died is not refused, it waits; this is what ends it.
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly HashSet<string> _watched = new(StringComparer.Ordinal);
    private readonly HashSet<string> _settled = new(StringComparer.Ordinal);
    private readonly HashSet<string> _following = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _unanswered = new(StringComparer.Ordinal);
    private readonly HashSet<string> _givenUpOn = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    // One look at a time: the loop's, or a test's. What a look decides rests on what the last one left.
    private readonly Lock _scanGate = new();
    private readonly Func<int, bool> _isAlive = isAlive ?? DashboardAddressFile.IsProcessAlive;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    private IReadOnlyList<string> _projectRoots = [];
    private long _projectRootsAt = long.MinValue;
    private bool _looked;
    private bool _historyFailed;
    private long _hurryUntil;

    // Completed by Hurry to end the loop's wait; replaced before every wait.
    private TaskCompletionSource _woken = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Whether <paramref name="name"/> is what a run names its pipe. On Unix a pipe "name" that is a
    /// rooted path is used as the path of a socket, so an unchecked one would have the dashboard
    /// connect to whatever a record cared to point at.
    /// </summary>
    internal static bool IsPipeName(string name) =>
        name.Length == 24
        && name.StartsWith("precept-", StringComparison.Ordinal)
        && name.AsSpan(8).IndexOfAnyExcept("0123456789abcdef") < 0;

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

    /// <summary>The list of projects changed: the next look finds their run folders afresh.</summary>
    public void ProjectsChanged() => Interlocked.Exchange(ref _projectRootsAt, long.MinValue);

    /// <summary>Told of every run the first time it is seen, with the process id and start time its record names.</summary>
    public Action<int, string, DateTimeOffset>? RunSeen { get; init; }

    /// <summary>The dashboard's own copy of results, or null when it could not be opened: runs are then only shown.</summary>
    public RunStore? History { get; init; }

    /// <summary>
    /// Raised after a run is written to <see cref="History"/>, with its id and the project file it
    /// was built from (empty when the run could not tell): the pages ask for the list again, and that
    /// project's card shows what is now its latest run.
    /// </summary>
    public Action<string, string>? HistoryChanged { get; init; }

    /// <summary>
    /// Looks every tenth of a second for the next half minute, instead of every two seconds, and
    /// ends the wait it is in now: called mid-delay, a hurried look two seconds away would be late.
    /// </summary>
    public void Hurry()
    {
        Interlocked.Exchange(ref _hurryUntil, Environment.TickCount64 + (long)HurryFor.TotalMilliseconds);
        Volatile.Read(ref _woken).TrySetResult();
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
                var woken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref _woken, woken);
                var hurried = Environment.TickCount64 < Interlocked.Read(ref _hurryUntil);
                await Task.WhenAny(Task.Delay(hurried ? HurryInterval : ScanInterval, stopping), woken.Task).ConfigureAwait(false);
                stopping.ThrowIfCancellationRequested();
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
        lock (_scanGate)
        {
            ScanOnce();
        }
    }

    private void ScanOnce()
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
                if (RunRecord.TryReadHeader(folder) is not { RunId.Length: > 0 } header)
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

            // With no store the page is all there is. A folder can hold twenty runs per project;
            // reading every one to show the last twenty overall would be wasted on the rest. With a
            // store, Handle sends every run of another sitting to history instead.
            if (History is null)
            {
                var over = ordered.Where(run => run.Header.Format <= RunRecord.FormatVersion && IsOver(run.Header)).ToList();
                foreach (var skipped in over.Take(Math.Max(0, over.Count - SessionStore.MaxSessions)))
                {
                    Settle(skipped.Header.RunId);
                    ordered.Remove(skipped);
                }
            }
        }

        foreach (var (folder, header) in ordered)
        {
            try
            {
                bool first;
                lock (_gate)
                {
                    first = _reported.Add(header.RunId);
                }

                if (first)
                {
                    RunSeen?.Invoke(header.Pid, header.RunId, header.StartTime);
                }

                Handle(folder, header);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Being written, or replaced, as it was read. The next look finds it whole.
            }
            catch (Exception)
            {
                // A record nothing here can make sense of. Set aside, so it is not what every later
                // look trips over on its way to the runs after it.
                Settle(header.RunId);
            }
        }
    }

    private bool IsOver(RunRecordHeader header) => header.State == RunRecordState.Finished || !IsAlive(header);

    private bool IsAlive(RunRecordHeader header)
    {
        // Process 0 and below are the system's own on every platform, and a header with no id reads as 0.
        if (header.Pid <= 0)
        {
            return false;
        }

        try
        {
            return _isAlive(header.Pid);
        }
        catch (Exception)
        {
            // Could not be asked. Taken for alive: the connect, and its limit of tries, settle it.
            return true;
        }
    }

    private void Handle(string folder, RunRecordHeader header)
    {
        // A format newer than this dashboard knows may mean something else by the same words: the
        // run is listed once it is over, so it is not simply missing, and none of it is read.
        if (header.Format > RunRecord.FormatVersion)
        {
            if (IsOver(header))
            {
                if (History is { } known && !known.Contains(header.RunId))
                {
                    Import(header, finished: false, StoredRuns.NewerPrecept, []);
                }

                Settle(header.RunId);
            }

            return;
        }

        // A run of another sitting goes to history and not onto the page, whenever it is found: at
        // the first look, in a folder added later, or under an output folder MSBuild has only now
        // named. Pushing it at every open page would put last week's runs above today's.
        if (History is not null && IsOver(header) && IsOfAnotherSitting(header))
        {
            var ended = header.State == RunRecordState.Finished;
            if (NeedsImport(header, ended))
            {
                Import(header, ended, ended ? null : EndedWithoutFinishing, ReadResults(folder, header));
            }

            Settle(header.RunId);
            return;
        }

        if (header.State == RunRecordState.Finished)
        {
            Show(folder, header, finished: true);
            Settle(header.RunId);
            return;
        }

        if (!IsAlive(header))
        {
            Show(folder, header, finished: false);
            Settle(header.RunId);
            return;
        }

        if (header.Pipe is not { Length: > 0 } pipe || !IsPipeName(pipe))
        {
            return;
        }

        bool giveUp;
        lock (_gate)
        {
            if (_givenUpOn.Contains(header.RunId))
            {
                return;
            }

            giveUp = _unanswered.GetValueOrDefault(header.RunId) >= ConnectTries;
            if (giveUp)
            {
                _givenUpOn.Add(header.RunId);
            }
        }

        if (giveUp)
        {
            // Not settled: if this was a run after all, its header will say finished and it is shown again then.
            Show(folder, header, finished: false);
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
            lock (_gate)
            {
                _unanswered[header.RunId] = channel is null ? _unanswered.GetValueOrDefault(header.RunId) + 1 : 0;
            }

            if (channel is null)
            {
                return;
            }

            await using (channel)
            {
                await RunConversation.ServeAsync(
                    channel,
                    store,
                    hub,
                    projects,
                    stopping,
                    () => [.. RunRecord.ReadResults(folder).Select(result => RecordSessions.Finished(result, header, folder))],
                    expectedRunId: header.RunId).ConfigureAwait(false);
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

    /// <summary>
    /// Shows a run that is over from its record and writes it to the store. A run followed live to
    /// its end is already shown: it is given whatever its record holds that the connection missed.
    /// </summary>
    private void Show(string folder, RunRecordHeader header, bool finished)
    {
        // Everything that can fail is done before the session is touched: a record that cannot be
        // read must not leave a run on the page that looks live and never ends.
        var hello = RecordSessions.Hello(header);
        var summary = RecordSessions.Summary(header);
        var messages = ReadResults(folder, header);
        var results = messages.ConvertAll(message => (Message: message, Json: DashboardProtocol.Serialize(message)));
        var summaryJson = DashboardProtocol.Serialize(summary);
        var healed = false;

        lock (store.Gate)
        {
            if (store.Sessions.FirstOrDefault(known => known.Id == header.RunId) is { Status: SessionStatus.Finished } followed)
            {
                // A test that finished while a dashboard was mid-handshake is in the run's snapshot as
                // a row and in no message; its result reached the record a moment after the catch-up
                // read it. The record is whole now, so the page gets what it lacks.
                foreach (var (message, json) in results)
                {
                    if (!followed.FinishedTests.Add(message.TestId))
                    {
                        continue;
                    }

                    followed.ArtifactPaths.UnionWith(message.Artifacts.Select(artifact => artifact.Path));
                    store.Append(followed, json, isLog: false);
                    hub.Broadcast(UiMessages.Message(followed.Id, json));
                }

                healed = true;
            }
            else
            {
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
                session.FinishedTests.Clear();
                hub.Broadcast(UiMessages.Session(session.View()));

                foreach (var (message, json) in results)
                {
                    session.ArtifactPaths.UnionWith(message.Artifacts.Select(artifact => artifact.Path));
                    session.FinishedTests.Add(message.TestId);
                    store.Append(session, json, isLog: false);
                    hub.Broadcast(UiMessages.Message(session.Id, json));
                }

                if (finished)
                {
                    store.Append(session, summaryJson, isLog: false);
                    hub.Broadcast(UiMessages.Message(session.Id, summaryJson));
                    store.Finish(session);
                }
                else
                {
                    session.Status = SessionStatus.Disconnected;
                    session.Detail = EndedWithoutFinishing;
                }

                hub.Broadcast(UiMessages.Session(session.View()));
            }
        }

        // Outside the gate: a save of a large run takes a moment, and no page should wait on it.
        Import(header, finished, finished ? null : EndedWithoutFinishing, messages);

        if (healed)
        {
            return;
        }

        // Only a run that ended while this dashboard was open: an older record must not put an older
        // run on a project's card than the one already there.
        if (finished && header.EndTime >= _startedAt)
        {
            projects.OnRunFinished(hello, summary);
        }
    }

    /// <summary>
    /// Writes a run that is over into the store, from its record alone. Never from the session: what
    /// a connection carried is not kept, so what the store holds is what the run itself wrote down.
    /// </summary>
    private void Import(RunRecordHeader header, bool finished, string? detail, IReadOnlyList<TestFinishedMessage> results)
    {
        if (History is not { } history)
        {
            return;
        }

        string project;
        try
        {
            // What the next prune would drop is not brought back: a record can outlive the retention
            // for as long as nobody cleans the build output.
            if (header.StartTime < DateTimeOffset.UtcNow.AddDays(-history.RetentionDays))
            {
                return;
            }

            var (run, stored) = StoredRuns.From(header, finished, detail, results);
            history.Save(run, stored);
            project = run.ProjectPath;
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            // InvalidOperationException too: a store that was closed says so with one, and so does a
            // record whose header left out something every run writes.
            // A full disk, or the file taken away. The run is still on the page; say once that
            // nothing is being kept, not once per run.
            if (!_historyFailed)
            {
                _historyFailed = true;
                Console.Error.WriteLine($"[Precept] Run history could not be written: {ex.Message}");
            }

            return;
        }

        try
        {
            HistoryChanged?.Invoke(header.RunId, project);
        }
        catch (Exception)
        {
            // The run is kept. Whoever was to be told failed, which is no reason to set the run aside.
        }
    }

    /// <summary>
    /// Whether a run was over before this dashboard started and was never on its page: one that
    /// finished earlier, or one whose process was already gone.
    /// </summary>
    private bool IsOfAnotherSitting(RunRecordHeader header)
    {
        lock (store.Gate)
        {
            if (store.Sessions.Any(known => known.Id == header.RunId))
            {
                return false;
            }
        }

        return header.State == RunRecordState.Finished
            ? (header.EndTime ?? header.StartTime) < _startedAt
            : header.StartTime < _startedAt;
    }

    /// <summary>
    /// Whether the store lacks this run, or holds less of it than the record now does: a run kept as
    /// "ended without finishing" because its process looked gone may have gone on to its end, and one
    /// kept as written by a newer Precept can be read once the tool is updated.
    /// </summary>
    private bool NeedsImport(RunRecordHeader header, bool finished) =>
        History?.Find(header.RunId) switch
        {
            null => true,
            { Finished: true } => false,
            var kept => finished || kept.Detail == StoredRuns.NewerPrecept,
        };

    private static List<TestFinishedMessage> ReadResults(string folder, RunRecordHeader header) =>
        [.. RunRecord.ReadResults(folder).Select(result => RecordSessions.Finished(result, header, folder))];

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
        var at = Interlocked.Read(ref _projectRootsAt);
        if (at == long.MinValue || now - at > (long)RootsInterval.TotalMilliseconds)
        {
            Interlocked.Exchange(ref _projectRootsAt, now);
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
