using Precept.Web;

namespace Precept.Tests;

/// <summary>
/// <c>Web:KeepStorageStates</c>: a saved state written beside the test app, and the next run's
/// sessions seeded from it. No browser is launched; the factory's own seeding is called directly.
/// </summary>
[TestSuite("Web kept storage states")]
[TestCategory("unit")]
public class WebKeptStorageStateTests
{
    private const string State = """{"cookies":[{"name":"session","value":"abc"}],"origins":[]}""";

    private static string AppFolder() => Directory.CreateTempSubdirectory("precept-kept").FullName;

    private static string StateFolder(string app) => Path.Combine(app, BrowserFactory.StorageStateFolderName);

    private static BrowserFactory Factory(string app, PreceptStorageStateKeeping keep, bool? ci = false, string? storageState = null) =>
        new(new PreceptWebSettings { KeepStorageStates = keep, StorageState = storageState }, ci, app);

    [Test("Auto keeps a saved state on a developer's machine, owner-only, beside the app")]
    public void AutoKeepsLocally()
    {
        var app = AppFolder();

        Factory(app, PreceptStorageStateKeeping.Auto).SaveStorageState("alice", State);

        var file = Path.Combine(StateFolder(app), "session-alice.json");
        Check.Equal(State, File.ReadAllText(file), "the state, as Playwright wrote it");
        Check.Equal(1, Directory.GetFiles(StateFolder(app)).Length, "and no temporary file left behind");

        if (!OperatingSystem.IsWindows())
        {
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file), "readable by its owner only");
            Check.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(StateFolder(app)),
                "and so is the folder");
        }
    }

    [Test("Never, Auto on a build agent, and a factory nobody told where it runs keep nothing on disk")]
    public void NothingIsKeptUnlessAsked()
    {
        foreach (var (keep, ci, because) in new (PreceptStorageStateKeeping, bool?, string)[]
        {
            (PreceptStorageStateKeeping.Never, false, "Never, the default"),
            (PreceptStorageStateKeeping.Auto, true, "Auto on a build agent"),
            (PreceptStorageStateKeeping.Auto, null, "Auto when nobody said whether this is a build agent"),
        })
        {
            var app = AppFolder();
            var factory = Factory(app, keep, ci);

            factory.SaveStorageState("alice", State);

            Check.False(Directory.Exists(StateFolder(app)), because);
            Check.Equal(State, factory.StorageStateFor("alice")!, $"{because} still keeps it for the run");
        }
    }

    [Test("Always keeps a saved state on a build agent too")]
    public void AlwaysKeepsOnAnAgent()
    {
        var app = AppFolder();

        Factory(app, PreceptStorageStateKeeping.Always, ci: true).SaveStorageState(string.Empty, State);

        Check.True(File.Exists(Path.Combine(StateFolder(app), "default.json")), "the default session's file");
    }

    [Test("The next run's sessions start from the states the last one kept")]
    public void NextRunIsSeeded()
    {
        var app = AppFolder();
        var first = Factory(app, PreceptStorageStateKeeping.Auto);
        first.SaveStorageState(string.Empty, """{"cookies":["default"]}""");
        first.SaveStorageState("alice", """{"cookies":["alice"]}""");
        first.SaveStorageState("a b/ü_", """{"cookies":["odd"]}""");

        var next = Factory(app, PreceptStorageStateKeeping.Auto);
        next.SeedStorageState();

        Check.Equal("""{"cookies":["default"]}""", next.StorageStateFor(string.Empty)!, "the default session");
        Check.Equal("""{"cookies":["alice"]}""", next.StorageStateFor("alice")!, "a named one");
        Check.Equal("""{"cookies":["odd"]}""", next.StorageStateFor("a b/ü_")!, "and one whose name no file name could hold as it is");
    }

    [Test("Web:StorageState still wins for the default session, and Never reads nothing kept")]
    public async Task ConfiguredFileWinsAndNeverIgnoresTheFolder()
    {
        var app = AppFolder();
        Factory(app, PreceptStorageStateKeeping.Auto).SaveStorageState(string.Empty, """{"cookies":["kept"]}""");
        var configured = Path.Combine(app, "auth.json");
        await File.WriteAllTextAsync(configured, """{"cookies":["configured"]}""");

        var withFile = Factory(app, PreceptStorageStateKeeping.Auto, storageState: configured);
        withFile.SeedStorageState();
        Check.Equal("""{"cookies":["configured"]}""", withFile.StorageStateFor(string.Empty)!, "the file the settings name");

        var never = Factory(app, PreceptStorageStateKeeping.Never);
        never.SeedStorageState();
        Check.True(never.StorageStateFor(string.Empty) is null, "a suite that turned it off is not seeded from an old run");
    }

    [Test("A kept file that is not a state is deleted, and the others still seed their sessions")]
    public async Task BrokenFileIsDropped()
    {
        var app = AppFolder();
        Factory(app, PreceptStorageStateKeeping.Auto).SaveStorageState("alice", State);
        var broken = Path.Combine(StateFolder(app), "session-bob.json");
        await File.WriteAllTextAsync(broken, "{ not json");
        var foreign = Path.Combine(StateFolder(app), "notes.json");
        await File.WriteAllTextAsync(foreign, "{ also not json");

        var next = Factory(app, PreceptStorageStateKeeping.Auto);
        next.SeedStorageState();

        Check.False(File.Exists(broken), "the broken state is gone, so bob signs in once rather than failing every run");
        Check.True(next.StorageStateFor("bob") is null, "and bob starts signed out");
        Check.Equal(State, next.StorageStateFor("alice")!, "alice is still seeded");
        Check.True(File.Exists(foreign), "a file Precept did not write is left alone");
    }

    [Test("Parallel saves of one session, from two runs at once, leave one whole state and no temporary file")]
    public async Task ParallelSavesStayWhole()
    {
        var app = AppFolder();
        var thisRun = Factory(app, PreceptStorageStateKeeping.Auto);
        var otherRun = Factory(app, PreceptStorageStateKeeping.Auto);
        var states = Enumerable.Range(0, 64)
            .Select(i => $$"""{"cookies":[{"name":"session","value":"{{i}}{{new string('x', 20_000)}}"}],"origins":[]}""")
            .ToArray();

        // Readers alongside the writers, the way another run seeding itself would read the folder.
        using var stop = new CancellationTokenSource();
        var reads = 0;
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                var next = Factory(app, PreceptStorageStateKeeping.Auto);
                next.SeedStorageState();
                if (next.StorageStateFor("alice") is { } seen)
                {
                    Check.True(states.Contains(seen), "a reader never sees half of a state");
                    Interlocked.Increment(ref reads);
                }
            }
        });

        await Parallel.ForEachAsync(states.Select((state, i) => (state, i)), (item, _) =>
        {
            (item.i % 2 == 0 ? thisRun : otherRun).SaveStorageState("alice", item.state);
            return ValueTask.CompletedTask;
        });

        await stop.CancelAsync();
        await reader;

        var files = Directory.GetFiles(StateFolder(app));
        Check.Equal(1, files.Length, "one file, and no temporary file left behind");
        Check.True(states.Contains(File.ReadAllText(files[0])), "holding one of the states whole");
        Check.True(reads > 0, "and the reader did read while the saves went on");
    }

    [Test("Session names map to file names and back, and the default cannot collide with a session called default")]
    public void FileNames()
    {
        Check.Equal("default.json", BrowserFactory.StateFileName(string.Empty), "the default session");
        Check.Equal("session-default.json", BrowserFactory.StateFileName("default"), "a session named default");
        Check.Equal("session-AT001.json", BrowserFactory.StateFileName("AT001"), "a user code stays readable");

        foreach (var name in new[] { "", "default", "AT001", "a b", "x/y\\z", "_", "ü", "con" })
        {
            Check.Equal(name, BrowserFactory.SessionNameOf(BrowserFactory.StateFileName(name))!, $"'{name}' round-trips");
        }

        Check.True(BrowserFactory.SessionNameOf("session-_Z.json") is null, "a malformed escape is not taken for a session");
        Check.True(BrowserFactory.SessionNameOf("auth.json") is null, "nor is a file Precept did not name");
    }
}
