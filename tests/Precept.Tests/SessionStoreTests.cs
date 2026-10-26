using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard session store")]
[TestCategory("unit")]
public class SessionStoreTests
{
    private static HelloMessage Hello(int i) => new() { RunId = $"run-{i}", Assembly = "Acme.Tests", Protocol = DashboardProtocol.Version };

    [Test("The dashboard remembers at most twenty finished runs, oldest out first")]
    public void EvictsTheOldestFinished()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            for (var i = 0; i < 25; i++)
            {
                store.Open(Hello(i), SessionStatus.Finished, null, evicted);
            }

            Check.Equal(SessionStore.MaxSessions, store.Sessions.Count, "capped at twenty");
            Check.Equal("run-0,run-1,run-2,run-3,run-4", string.Join(",", evicted), "the oldest went first");
        }
    }

    [Test("A running run is never evicted")]
    public void KeepsRunningRuns()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            for (var i = 0; i < 25; i++)
            {
                store.Open(Hello(i), SessionStatus.Running, null, evicted);
            }

            Check.Equal(25, store.Sessions.Count, "all still running, all kept");
            Check.Equal(0, evicted.Count, "nothing evicted");
        }
    }

    [Test("A run that reconnects gets its own session back")]
    public void ReconnectReusesTheSession()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            var first = store.Open(Hello(1), SessionStatus.Running, null, evicted);
            first.Status = SessionStatus.Disconnected;
            var again = store.Open(Hello(1), SessionStatus.Running, null, evicted);

            Check.True(ReferenceEquals(first, again), "the same run id is the same session");
            Check.Equal(SessionStatus.Running, again.Status, "and it is running again");
        }
    }

    [Test("A session tells the page which project the run was built from, and nothing when the run did not say")]
    public void ViewCarriesTheProjectPath()
    {
        var store = new SessionStore();
        var evicted = new List<string>();
        var project = Path.Combine(Path.GetTempPath(), "acme", "Acme.Tests.csproj");

        lock (store.Gate)
        {
            var named = store.Open(Hello(1) with { ProjectPath = project }, SessionStatus.Running, null, evicted).View();
            var unnamed = store.Open(Hello(2), SessionStatus.Running, null, evicted).View();

            Check.Equal(Path.GetFullPath(project), named.ProjectPath, "the path from the hello, in the catalog's form");
            Check.Equal(null, unnamed.ProjectPath, "no path is null, never a guess");
            var json = System.Text.Encoding.UTF8.GetString(UiMessages.Session(named));
            Check.True(json.Contains("\"projectPath\"", StringComparison.Ordinal), "the page receives it as projectPath");
            Check.False(System.Text.Encoding.UTF8.GetString(UiMessages.Session(unnamed)).Contains("projectPath", StringComparison.Ordinal),
                "and a run without one sends no key at all");
        }
    }

    [Test("A session that grows too large drops live log batches first")]
    public void TrimsLogsFirst()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            var session = store.Open(Hello(1), SessionStatus.Running, null, evicted);
            store.Append(session, "\"start\""u8.ToArray(), isLog: false);

            var trimmed = false;
            for (var i = 0; i < SessionStore.MaxMessagesPerSession; i++)
            {
                trimmed |= store.Append(session, "\"log\""u8.ToArray(), isLog: true);
            }

            Check.True(trimmed, "the append that crossed the limit says so");
            Check.True(session.Truncated, "the page is told");
            Check.True(session.Messages.All(m => !m.IsLog), "only the live log was dropped");
            Check.Equal(1, session.Messages.Count, "the test events survive");
        }
    }

    [Test("A run that reconnects starts a new connection generation")]
    public void ReconnectBumpsTheGeneration()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            var first = store.Open(Hello(1), SessionStatus.Running, null, evicted).Generation;
            var second = store.Open(Hello(1), SessionStatus.Running, null, evicted).Generation;

            Check.True(second > first, "the newer connection owns the session");
        }
    }

    [Test("Finishing a run drops its live log batches and keeps everything else in order")]
    public void FinishDropsLiveLogs()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            var session = store.Open(Hello(1), SessionStatus.Running, null, evicted);
            store.Append(session, "\"start\""u8.ToArray(), isLog: false);
            store.Append(session, "\"log\""u8.ToArray(), isLog: true);
            store.Append(session, "\"finished\""u8.ToArray(), isLog: false);
            store.Append(session, "\"end\""u8.ToArray(), isLog: false);
            store.Finish(session);

            Check.Equal(SessionStatus.Finished, session.Status, "the run is finished");
            Check.Equal(
                "\"start\",\"finished\",\"end\"",
                string.Join(",", session.Messages.Select(m => System.Text.Encoding.UTF8.GetString(m.Json))),
                "only the live log went");
        }
    }
}
