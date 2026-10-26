using System.Text.Json;
using Precept.Dashboard;
using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Test lister")]
[TestCategory("unit")]
public class TestListerTests
{
    private sealed class FakeRunner : IProcessRunner
    {
        public List<ProcessSpec> Started { get; } = [];

        public Func<ProcessSpec, Action<string>, int> Behaviour { get; set; } = (_, _) => 0;

        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine)
        {
            Started.Add(spec);
            return new Done(Behaviour(spec, onLine));
        }

        private sealed class Done(int code) : IRunningProcess
        {
            public int Id => 0;

            public Task<int> Exited { get; } = Task.FromResult(code);

            public void Kill()
            {
            }
        }
    }

    private static ProjectFacts Facts(string app, params string[] frameworks) =>
        new("Acme.Tests", "0.13.0", "local", "default", ["local"], app, frameworks.Length == 0 ? ["net10.0"] : frameworks);

    private readonly List<DirectoryInfo> _dirs = [];

    [AfterTest]
    public void DeleteDirs()
    {
        foreach (var dir in _dirs)
        {
            try
            {
                dir.Delete(recursive: true);
            }
            catch (IOException)
            {
                // A catalog save still in flight may hold a file; the temp folder is cleaned eventually.
            }
        }
    }

    private DirectoryInfo TempDir(string prefix)
    {
        var dir = Directory.CreateTempSubdirectory(prefix);
        _dirs.Add(dir);
        return dir;
    }

    private string Project()
    {
        var dir = TempDir("precept-lister");
        var path = Path.Combine(dir.FullName, "Acme.Tests.csproj");
        File.WriteAllText(path, "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
        return path;
    }

    [Test("A project is built, then asked for its tests as JSON")]
    public async Task BuildThenList()
    {
        var project = Project();
        var runner = new FakeRunner
        {
            Behaviour = (spec, _) =>
            {
                var at = spec.Arguments.ToList().IndexOf("--precept-list-tests-json");
                if (at >= 0)
                {
                    File.WriteAllText(spec.Arguments[at + 1], """
                        { "preceptVersion": "0.13.0", "tests": [ { "id": "t1", "name": "Pays", "suite": "Checkout", "className": "Acme.Checkout", "tags": ["smoke"], "file": null, "line": null, "maxAttempts": 1 } ] }
                        """);
                }

                return 0;
            },
        };

        var listing = await new TestLister(runner, () => Path.GetTempFileName()).ListAsync(project, Facts("/out/Acme.Tests.dll"), null, _ => { }, CancellationToken.None);

        Check.Equal("build", runner.Started[0].Arguments[0], "built first");
        Check.Equal("/out/Acme.Tests.dll", runner.Started[1].Arguments[0], "then the built app is asked");
        Check.True(runner.Started[1].Arguments.Contains("--list-tests"), "as a discovery request");
        Check.Equal("Checkout", listing.Tests.Single().Suite, "with its suite");
        Check.False(listing.NamesOnly, "the full listing");
    }

    [Test("A test's source file is shown relative to its project")]
    public async Task FileIsRelative()
    {
        var project = Project();
        var source = Path.Combine(Path.GetDirectoryName(project)!, "Features", "Checkout.feature");
        var runner = new FakeRunner
        {
            Behaviour = (spec, _) =>
            {
                var at = spec.Arguments.ToList().IndexOf("--precept-list-tests-json");
                if (at >= 0)
                {
                    File.WriteAllText(spec.Arguments[at + 1], System.Text.Json.JsonSerializer.Serialize(new
                    {
                        preceptVersion = "0.13.0",
                        tests = new[] { new { id = "t1", name = "Pays", suite = "Checkout", className = "Acme.Checkout", tags = Array.Empty<string>(), file = source, line = 4, maxAttempts = 2 } },
                    }));
                }

                return 0;
            },
        };

        var listing = await new TestLister(runner, () => Path.GetTempFileName()).ListAsync(project, Facts("/out/a.dll"), null, _ => { }, CancellationToken.None);

        Check.Equal(Path.Combine("Features", "Checkout.feature"), listing.Tests.Single().File, "under the project folder");
        Check.Equal(2, listing.Tests.Single().MaxAttempts, "and the rest as written");
    }

    [Test("A failed build keeps the last good listing, marked")]
    public async Task FailedBuildKeepsPrevious()
    {
        var previous = new TestListing([new("t1", "Pays", "Checkout", "Acme.Checkout", [], null, null, 1)], "0.13.0", false, false, null, DateTimeOffset.UtcNow);
        var runner = new FakeRunner { Behaviour = (spec, onLine) => { onLine("error CS1002: ; expected"); return spec.Arguments[0] == "build" ? 1 : 0; } };
        var output = new List<string>();

        var listing = await new TestLister(runner, () => Path.GetTempFileName()).ListAsync(Project(), Facts("/out/a.dll"), previous, output.Add, CancellationToken.None);

        Check.True(listing.FromLastGoodBuild, "marked as old");
        Check.Equal(1, listing.Tests.Count, "the old tests are still shown");
        Check.Contains("error CS1002", string.Join("\n", output), "and the errors are in Output");
    }

    [Test("A failed build with nothing listed before says so")]
    public async Task FailedBuildWithoutPrevious()
    {
        var runner = new FakeRunner { Behaviour = (_, _) => 1 };

        var listing = await new TestLister(runner, () => Path.GetTempFileName()).ListAsync(Project(), Facts("/out/a.dll"), null, _ => { }, CancellationToken.None);

        Check.Equal(0, listing.Tests.Count, "nothing to show");
        Check.Equal("The build failed. See Output.", listing.Note, "and why");
        Check.Equal(1, runner.Started.Count, "the app is never asked");
    }

    [Test("A multi-target project is listed for its first framework, with a note")]
    public async Task MultiTargetNote()
    {
        var runner = new FakeRunner();

        var listing = await new TestLister(runner, () => Path.GetTempFileName()).ListAsync(Project(), Facts("/out/a.dll", "net10.0", "net9.0"), null, _ => { }, CancellationToken.None);

        Check.Contains("Listed for net10.0; this project also builds for net9.0", listing.Note ?? "", "the note");
    }

    [Test("An older Precept is listed by name only, with a note")]
    public async Task OldPreceptFallsBack()
    {
        var runner = new FakeRunner
        {
            Behaviour = (spec, onLine) =>
            {
                if (spec.Arguments.Contains("--precept-list-tests-json"))
                {
                    return 5;
                }

                if (spec.Arguments.Contains("--list-tests"))
                {
                    onLine("The following tests are available:");
                    onLine("  Pays with a saved card");
                    onLine("  Signs in");
                }

                return 0;
            },
        };

        var listing = await new TestLister(runner, () => Path.GetTempFileName()).ListAsync(Project(), Facts("/out/a.dll"), null, _ => { }, CancellationToken.None);

        Check.True(listing.NamesOnly, "names only");
        Check.Equal("Pays with a saved card,Signs in", string.Join(",", listing.Tests.Select(t => t.Name)), "every name");
        Check.Equal("Acme.Tests", listing.Tests[0].Suite, "in one suite named after the project");
        Check.Contains("Update Precept", listing.Note ?? "", "and why");
    }

    [Test("Names are read from the platform's own list output, in any language")]
    public void NamesFromPlainOutput()
    {
        string[] output =
        [
            "[Precept] Environment 'local'. Up to 12 classes in parallel.",
            "",
            "  Pays with a saved card",
            "  Adding numbers (1, 2, 3)",
            "",
            "Сводка по обнаружению тестов: найдены тесты (2) - /out/a.dll (net10.0|arm64)",
            "  длительность: 32ms",
        ];

        Check.Equal("Pays with a saved card|Adding numbers (1, 2, 3)", string.Join("|", TestLister.TestNames(output)), "only the names");
    }

    [Test("A project with no tests lists none, not the platform's summary")]
    public void NoNamesFromEmptyOutput()
    {
        string[] output =
        [
            "[Precept] Environment 'local'. Up to 12 classes in parallel.",
            "",
            "",
            "Test discovery summary: found 0 test(s) - /out/a.dll (net10.0|arm64)",
            "  duration: 32ms",
        ];

        Check.Equal(0, TestLister.TestNames(output).Count, "the duration line is not a test");
    }

    [Test("Killing everything ends a running build and refuses the next")]
    public async Task KillAllEndsBuilds()
    {
        var runner = new HangingRunner();
        var lister = new TestLister(runner, () => Path.GetTempFileName());

        var listing = lister.ListAsync(Project(), Facts("/out/a.dll"), null, _ => { }, CancellationToken.None);
        await Eventually.Until(() => runner.Starts == 1, "the build started");
        lister.KillAll();

        Check.True(runner.Killed, "the running build was killed");
        Check.Equal("The build failed. See Output.", (await listing.WaitAsync(TimeSpan.FromSeconds(10))).Note, "and the listing ended");
    }

    [Test("A build that runs past its limit is killed, with a note")]
    public async Task BuildTimeout()
    {
        var runner = new HangingRunner();
        var lister = new TestLister(runner, () => Path.GetTempFileName()) { Limits = limit => limit == TestLister.BuildTimeout ? TimeSpan.FromMilliseconds(50) : limit };

        var listing = await lister.ListAsync(Project(), Facts("/out/a.dll"), null, _ => { }, CancellationToken.None);

        Check.True(runner.Killed, "the build was killed");
        Check.Equal("Cancelled after 10 minutes.", listing.Note, "and the page is told");
    }

    [Test("A listing is stale once a source file is newer than it")]
    public void Staleness()
    {
        var project = Project();
        var listing = new TestListing([], null, false, false, null, DateTimeOffset.UtcNow.AddMinutes(-1));

        Check.False(TestLister.IsStale(project, listing with { ListedAt = DateTimeOffset.UtcNow.AddMinutes(1) }), "nothing changed since");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(project)!, "New.cs"), "class New {}");
        Check.True(TestLister.IsStale(project, listing), "a new file makes it stale");
    }

    [Test("Build output, test results and generated code-behind do not make a listing stale")]
    public void StalenessIgnoresOutput()
    {
        var project = Project();
        var folder = Path.GetDirectoryName(project)!;
        var listing = new TestListing([], null, false, false, null, DateTimeOffset.UtcNow.AddMinutes(1));
        File.SetLastWriteTimeUtc(project, DateTime.UtcNow.AddMinutes(-5));

        foreach (var sub in new[] { "bin", "obj", "TestResults", ".vs" })
        {
            Directory.CreateDirectory(Path.Combine(folder, sub));
            var file = Path.Combine(folder, sub, "x.txt");
            File.WriteAllText(file, "x");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5));
        }

        var codeBehind = Path.Combine(folder, "Checkout.feature.cs");
        File.WriteAllText(codeBehind, "// generated");
        File.SetLastWriteTimeUtc(codeBehind, DateTime.UtcNow.AddMinutes(5));

        Check.False(TestLister.IsStale(project, listing), "only sources count");
    }

    private static int WriteListing(ProcessSpec spec, Action<string> onLine)
    {
        onLine($"ran {spec.Arguments[0]}");
        var at = spec.Arguments.ToList().IndexOf("--precept-list-tests-json");
        if (at >= 0)
        {
            File.WriteAllText(spec.Arguments[at + 1], """
                { "preceptVersion": "0.13.0", "tests": [ { "id": "t1", "name": "Pays", "suite": "Checkout", "className": "Acme.Checkout", "tags": [], "file": null, "line": null, "maxAttempts": 1 } ] }
                """);
        }

        return 0;
    }

    private async Task<(ProjectCatalog Catalog, string Id)> Known(string project)
    {
        var home = TempDir("precept-lister-home");
        var catalog = new ProjectCatalog(
            Path.Combine(home.FullName, CatalogFile.FileName),
            (_, _) => Task.FromResult(Facts("/out/a.dll")),
            _ => { },
            _ => { });
        await catalog.AddFolderAsync(Path.GetDirectoryName(project)!, CancellationToken.None);
        await Eventually.Until(() => catalog.Projects.SingleOrDefault()?.State == ProjectState.Ready, "the project is inspected");
        return (catalog, catalog.Projects.Single().Id);
    }

    private static UiCommand Command(string kind, string id) => new(kind, null, null, null, null, null, id);

    private static string Kind(byte[] payload) => JsonDocument.Parse(payload).RootElement.GetProperty("kind").GetString()!;

    [Test("Opening a project lists it once, and a page that opens later is replayed the listing and output")]
    public async Task HubListsOnOpen()
    {
        var project = Project();
        var (catalog, id) = await Known(project);
        var gate = new Lock();
        var sent = new List<byte[]>();
        var runner = new FakeRunner { Behaviour = WriteListing };
        var hub = new ProjectsHub(catalog, b => { lock (sent) { sent.Add(b); } }, new TestLister(runner, () => Path.GetTempFileName()), gate, runner, CancellationToken.None);

        await hub.HandleAsync(Command("openProject", id), CancellationToken.None);
        await hub.HandleAsync(Command("openProject", id), CancellationToken.None);

        Check.Equal(2, runner.Started.Count, "built and listed once; the second open found it fresh");
        var last = JsonDocument.Parse(sent.Last()).RootElement;
        Check.Equal("tests", last.GetProperty("kind").GetString(), "the listing is the last message");
        Check.Equal("Checkout", last.GetProperty("listing").GetProperty("tests")[0].GetProperty("suite").GetString(), "with its tests");
        Check.True(JsonDocument.Parse(sent[0]).RootElement.GetProperty("busy").GetBoolean(), "busy was said first");
        Check.Equal(1, catalog.Projects.Single().TestCount, "the card learns the count");

        List<byte[]> replay;
        lock (gate)
        {
            replay = [.. hub.Replay()];
        }

        var output = replay.Select(p => JsonDocument.Parse(p).RootElement).Single(m => m.GetProperty("kind").GetString() == "output");
        Check.True(output.GetProperty("reset").GetBoolean(), "replayed output starts afresh");
        Check.Equal("ran build,ran /out/a.dll", string.Join(",", output.GetProperty("lines").EnumerateArray().Select(l => l.GetString())), "every line, in order");
        Check.True(replay.Any(p => Kind(p) == "tests"), "and the listing");

        await hub.HandleAsync(Command("refreshProject", id), CancellationToken.None);
        Check.Equal(4, runner.Started.Count, "a refresh always lists again");
    }

    [Test("A second listing request while one runs is ignored")]
    public async Task OneListingAtATime()
    {
        var (catalog, id) = await Known(Project());
        var runner = new HangingRunner();
        var hub = new ProjectsHub(catalog, _ => { }, new TestLister(runner, () => Path.GetTempFileName()), new Lock(), runner, CancellationToken.None);
        using var cts = new CancellationTokenSource();

        var first = hub.HandleAsync(Command("refreshProject", id), cts.Token);
        await Eventually.Until(() => runner.Starts == 1, "the build started");
        await hub.HandleAsync(Command("refreshProject", id), CancellationToken.None);
        Check.Equal(1, runner.Starts, "no second build");

        await cts.CancelAsync();
        await Check.ThrowsAsync<OperationCanceledException>(() => first, "the first stops with the dashboard");
        Check.True(runner.Killed, "and its build was killed");
    }

    private sealed class HangingRunner : IProcessRunner
    {
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _starts;

        public bool Killed { get; private set; }

        public int Starts => Volatile.Read(ref _starts);

        public IRunningProcess Start(ProcessSpec spec, Action<string> onLine)
        {
            Interlocked.Increment(ref _starts);
            return new Hanging(this);
        }

        private sealed class Hanging(HangingRunner owner) : IRunningProcess
        {
            public int Id => 0;

            public Task<int> Exited => owner._exit.Task;

            public void Kill()
            {
                owner.Killed = true;
                owner._exit.TrySetResult(137);
            }
        }
    }
}
