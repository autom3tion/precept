using Precept.Dashboard.Client.Wire;

namespace Precept.Dashboard.Client.State;

/// <summary>
/// Every run the dashboard told this page about, kept up to date from its messages. The dashboard
/// replays everything on connect, so a dropped connection throws this away rather than merging.
/// </summary>
internal sealed class RunsState(Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);

    // In arrival order; Runs reverses it so the newest run is on top.
    private readonly List<RunView> _order = [];
    private readonly Dictionary<string, RunView> _runs = [];
    private long _version;

    /// <summary>Raised after every message that changed something, and after <see cref="Clear"/>.</summary>
    public event Action? Changed;

    /// <summary>Raised when a run's test ended or the run was forgotten: its browser frames are stale.</summary>
    public event Action<string, string?>? FramesEnded;

    /// <summary>False from a new connection until the dashboard's replay of what it holds has ended.</summary>
    public bool Replayed { get; private set; }

    /// <summary>
    /// The runs the dashboard has described, newest first by when they started. Not by when the page
    /// heard of them: a past run opened from history arrives last and is not the newest run.
    /// </summary>
    public IEnumerable<RunView> Runs =>
        Enumerable.Reverse(_order).Where(r => r.Session is not null).OrderByDescending(r => r.Session!.StartTime);

    public RunView? Run(string? id) => id is not null && _runs.TryGetValue(id, out var run) ? run : null;

    public void Apply(UiMessage message)
    {
        switch (message)
        {
            case SessionMessage m:
                GetOrAddRun(m.Session.Id).Session = m.Session;
                break;
            case StoredSessionMessage m:
            {
                var stored = GetOrAddRun(m.Session.Id);
                stored.Session = m.Session;
                stored.Stored = true;
                break;
            }

            case RemovedMessage m:
                if (_runs.Remove(m.Id, out var removed))
                {
                    _order.Remove(removed);
                    FramesEnded?.Invoke(m.Id, null);
                }

                break;
            case RunMessage m:
                Apply(GetOrAddRun(m.Session), m.Message);
                break;
            case ReplayedMessage:
                Replayed = true;
                break;
            default:
                // A kind this page does not show yet: ignored, the protocol's rule.
                return;
        }

        Changed?.Invoke();
    }

    public void Clear()
    {
        _order.Clear();
        _runs.Clear();
        Replayed = false;
        Changed?.Invoke();
    }

    /// <summary>Drops a run the page no longer needs to hold, as a <c>removed</c> message does.</summary>
    public void Forget(string id)
    {
        if (_runs.Remove(id, out var removed))
        {
            _order.Remove(removed);
            FramesEnded?.Invoke(id, null);
            Changed?.Invoke();
        }
    }

    private void Apply(RunView run, DashboardMessage message)
    {
        switch (message)
        {
            case SnapshotMessage m:
                foreach (var row in m.Tests)
                {
                    var test = Touch(run, row.TestId);
                    test.Name = row.DisplayName;
                    test.ClassName = row.ClassName;
                    test.IsRunning = row.State == DashboardTestState.Running;
                    test.Outcome = row.Outcome;
                    test.Attempt = row.Attempt;
                    test.MaxAttempts = row.MaxAttempts;
                    test.DurationMs = row.DurationMs;
                }

                // A snapshot's log is a running test's log from its start: a run that reconnected sends
                // it again, so it replaces what the page has rather than adding to it.
                foreach (var testId in m.Logs.Select(e => e.TestId).Distinct())
                {
                    Touch(run, testId).ClearLive();
                }

                foreach (var entry in m.Logs)
                {
                    Touch(run, entry.TestId).AddLines(entry.Attempt, entry.Lines);
                }

                foreach (var session in m.Sessions)
                {
                    Touch(run, session.TestId).Attach(session.Session, session.Kind);
                }

                break;
            case TestStartingMessage m:
            {
                var test = Touch(run, m.TestId);
                test.Name = m.DisplayName;
                test.ClassName = m.ClassName;
                test.IsRunning = true;
                test.Outcome = null;
                test.Attempt = 1;
                test.MaxAttempts = m.MaxAttempts;
                test.Final = null;
                test.StartedAt = m.StartTime;
                test.EndedAt = null;
                test.ClearLive();
                test.ForgetSeen();
                break;
            }

            case AttemptStartingMessage m:
                Touch(run, m.TestId).Attempt = m.Attempt;
                break;
            case LogMessage m:
                foreach (var entry in m.Entries)
                {
                    Touch(run, entry.TestId).AddLines(entry.Attempt, entry.Lines);
                }

                break;
            case TestFinishedMessage m:
            {
                // The verdict carries the whole log, so the live lines are only a copy of it now.
                var test = Touch(run, m.TestId);
                test.Name = m.DisplayName;
                test.ClassName = m.ClassName;
                test.IsRunning = false;
                test.Outcome = m.Outcome;
                test.Attempt = m.Attempts;
                test.MaxAttempts = m.MaxAttempts;
                test.DurationMs = m.DurationMs;
                test.Final = m;
                test.EndedAt = m.EndTime;
                test.ClearLive();
                FramesEnded?.Invoke(run.Id, m.TestId);
                break;
            }

            case LiveSessionAttachedMessage m:
                Touch(run, m.TestId).Attach(m.Session, m.Kind);
                break;
            case LiveSessionDetachedMessage m:
                Touch(run, m.TestId).Detach(m.Session);
                break;
            case DroppedMessage m:
                run.Dropped += m.Count;
                break;
            case RunFinishedMessage m:
                run.Summary = m;
                break;
        }
    }

    private RunView GetOrAddRun(string id)
    {
        if (!_runs.TryGetValue(id, out var run))
        {
            run = new RunView(id);
            _runs.Add(id, run);
            _order.Add(run);
        }

        return run;
    }

    // Every change to a test goes through here, so every one is seen by whatever compares versions.
    private TestView Touch(RunView run, string testId)
    {
        var test = run.Test(testId) ?? run.AddTest(testId, _now());
        test.Version = ++_version;
        return test;
    }
}
