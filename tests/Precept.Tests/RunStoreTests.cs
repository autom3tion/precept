namespace Precept.Tests;

[TestSuite("Dashboard run store")]
[TestCategory("unit")]
public class RunStoreTests
{
    private static readonly DateTimeOffset Day = new(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

    private static string TempDb() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-store").FullName, RunStore.FileName);

    private static RunStore Open(string? path = null) =>
        RunStore.TryOpen(path ?? TempDb(), out var problem) ?? throw new PreceptAssertionException($"the store did not open: {problem}");

    private static StoredRun Run(string id, string project = "/src/Acme.Tests/Acme.Tests.csproj", int minutes = 0, bool finished = true) => new(
        id, project, "Acme.Tests", "local", "1.2.3", TestCount: 2, MaxParallelism: 4,
        Day.AddMinutes(minutes), Day.AddMinutes(minutes + 1), finished, finished ? null : "The run ended without finishing.",
        Passed: 1, Failed: 1, Skipped: 0, Inconclusive: 0);

    private static StoredResult Result(string testId, string outcome = "Passed", int minutes = 0, params string[] artifacts) => new(
        testId, outcome, Day.AddMinutes(minutes), DurationMs: 5, Attempts: 1, MaxAttempts: 1,
        System.Text.Encoding.UTF8.GetBytes($$"""{"type":"testFinished","testId":"{{testId}}"}"""), artifacts);

    [Test("A saved run is found again, with its results in the order they were written")]
    public void SavedRunsAreFound()
    {
        using var store = Open();

        store.Save(Run("r1"), [Result("a"), Result("b", "Failed")]);

        Check.True(store.Contains("r1"), "the run is known");
        Check.Equal(Run("r1"), store.Find("r1")!, "every field came back as it went in");
        Check.Equal(2, store.Results("r1").Count, "with both results");
        Check.Contains("\"a\"", System.Text.Encoding.UTF8.GetString(store.Results("r1")[0]), "first written, first read");
        Check.True(store.Find("nope") is null && !store.Contains("nope"), "and a run never saved is not");
    }

    [Test("Saving a run again replaces it rather than adding to it")]
    public void SavingAgainReplaces()
    {
        using var store = Open();
        store.Save(Run("r1", finished: false), [Result("a")]);

        store.Save(Run("r1"), [Result("a"), Result("b")]);

        Check.Equal(1, store.List(null, null, 10).Count, "one run, however often it is imported");
        Check.True(store.Find("r1")!.Finished, "the later import is what is kept");
        Check.Equal(2, store.Results("r1").Count, "with the later results, not both sets");
    }

    [Test("The store survives being closed and opened")]
    public void SurvivesARestart()
    {
        var path = TempDb();
        using (var first = Open(path))
        {
            first.Save(Run("r1"), [Result("a")]);
            first.RetentionDays = 30;
        }

        using var again = Open(path);

        Check.True(again.Contains("r1"), "the run outlived the dashboard that saved it");
        Check.Equal(30, again.RetentionDays, "and so did the setting");
    }

    [Test("Runs are listed newest first, by project, a page at a time")]
    public void ListsByProjectInPages()
    {
        using var store = Open();
        store.Save(Run("old", minutes: 0), []);
        store.Save(Run("mid", "/src/Other/Other.csproj", minutes: 10), []);
        store.Save(Run("new", minutes: 20), []);

        Check.Equal("new,mid,old", string.Join(",", store.List(null, null, 10).Select(r => r.RunId)), "newest first");
        Check.Equal("new,old", string.Join(",", store.List("/src/Acme.Tests/Acme.Tests.csproj", null, 10).Select(r => r.RunId)), "one project's runs");
        Check.Equal("new", string.Join(",", store.List(null, null, 1).Select(r => r.RunId)), "no more than asked for");
        Check.Equal("mid,old", string.Join(",", store.List(null, Day.AddMinutes(20), 10).Select(r => r.RunId)), "and the page before a given start");
    }

    [Test("A project's latest run is its newest finished one")]
    public void LatestRunOfAProject()
    {
        using var store = Open();
        store.Save(Run("r1", minutes: 0), []);
        store.Save(Run("r2", minutes: 10), []);
        store.Save(Run("crashed", minutes: 20, finished: false), []);

        var latest = store.LatestOf("/src/Acme.Tests/Acme.Tests.csproj")!;

        Check.Equal(Day.AddMinutes(11), latest.At, "the newest run that reached its end");
        Check.Equal(1, latest.Passed, "with its counts");
        Check.Equal("local", latest.Environment!, "and where it ran");
        Check.False(latest.FailedOutsideTests, "it failed nowhere");
        Check.True(store.LatestOf("/src/Never/Never.csproj") is null, "a project never run has none");

        store.Save(Run("r3", minutes: 30) with { Detail = "[AfterSuite] threw" }, []);
        Check.True(store.LatestOf("/src/Acme.Tests/Acme.Tests.csproj")!.FailedOutsideTests, "a run can fail with every test passed");
    }

    [Test("Each test's latest result is from the newest run that ran it")]
    public void LatestResultPerTest()
    {
        using var store = Open();
        store.Save(Run("r1", minutes: 0), [Result("a", "Failed"), Result("b", "Passed")]);
        store.Save(Run("r2", minutes: 10), [Result("a", "Passed", minutes: 10)]);
        store.Save(Run("other", "/src/Other/Other.csproj", minutes: 20), [Result("a", "Skipped")]);

        var latest = store.LatestResults("/src/Acme.Tests/Acme.Tests.csproj").ToDictionary(r => r.TestId);

        Check.Equal("r2", latest["a"].RunId, "a run of one test moves that test on");
        Check.Equal("Passed", latest["a"].Outcome, "to its newer verdict");
        Check.Equal(Day.AddMinutes(10), latest["a"].RunStartTime, "and says when that run started");
        Check.Equal("r1", latest["b"].RunId, "and leaves the others where they were");
        Check.Equal(2, latest.Count, "another project's run of the same test id is not this project's");
    }

    [Test("An artifact is reported only by the run that reported it")]
    public void ArtifactsBelongToTheirRun()
    {
        using var store = Open();
        store.Save(Run("r1"), [Result("a", artifacts: "/out/PreceptArtifacts/a/failure.png")]);
        store.Save(Run("r2", minutes: 5), [Result("a")]);

        Check.True(store.Reported("r1", "/out/PreceptArtifacts/a/failure.png"), "the run that wrote it");
        Check.False(store.Reported("r2", "/out/PreceptArtifacts/a/failure.png"), "not another run");
        Check.False(store.Reported("r1", "/out/PreceptArtifacts/a/../a/failure.png"), "and only as it was written");
    }

    [Test("Pruning drops runs older than the retention, with everything they held")]
    public void PrunesOldRuns()
    {
        using var store = Open();
        store.Save(Run("old", minutes: 0), [Result("a", artifacts: "/out/a.png")]);
        store.Save(Run("new", minutes: 60 * 24 * 100), [Result("a")]);
        store.RetentionDays = 90;

        var dropped = store.Prune(Day.AddDays(101));

        Check.Equal(1, dropped, "one run was past ninety days");
        Check.False(store.Contains("old"), "it is gone");
        Check.Equal(0, store.Results("old").Count, "with its results");
        Check.False(store.Reported("old", "/out/a.png"), "and its artifacts");
        Check.True(store.Contains("new"), "the newer one stays");
    }

    [Test("Only the offered retentions are taken")]
    public void RetentionIsOneOfTheOffered()
    {
        using var store = Open();

        Check.Equal(RunStore.DefaultRetentionDays, store.RetentionDays, "ninety days unless told otherwise");
        store.RetentionDays = 7;
        Check.Equal(RunStore.DefaultRetentionDays, store.RetentionDays, "a value the page never offers is not stored");
        store.RetentionDays = 365;
        Check.Equal(365, store.RetentionDays, "one it does offer is");
    }

    [Test("A file that is not a database is kept aside and a new store started")]
    public void ADamagedFileIsKeptAside()
    {
        var path = TempDb();
        File.WriteAllText(path, "this is not a database, it is a sentence that is long enough to be read as a header");

        using var store = RunStore.TryOpen(path, out var problem);

        Check.True(store is not null, "the dashboard still has a store");
        Check.Contains(".bak", problem ?? "", "and says what it did with the old file");
        Check.True(File.Exists(path + ".bak"), "which is kept, not deleted");
        store!.Save(Run("r1"), []);
        Check.True(store.Contains("r1"), "the new store works");
    }

    [Test("A store written by a newer dashboard is left alone and not used")]
    public void ANewerStoreIsLeftAlone()
    {
        var path = TempDb();
        using (var first = Open(path))
        {
            first.Save(Run("r1"), []);
            first.SetSchemaVersionForTest(RunStore.SchemaVersion + 1);
        }

        var store = RunStore.TryOpen(path, out var problem);

        Check.True(store is null, "an older dashboard does not guess at a newer layout");
        Check.Contains("newer", problem ?? "", "and says why history is unavailable");
        Check.False(File.Exists(path + ".bak"), "the file is where it was");
    }

    [Test("The store is readable by its owner only")]
    public void OwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var path = TempDb();
        using var store = Open(path);

        Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path), "it holds logs and paths, like the other files beside it");
    }

    [Test("A record becomes a run and its results, and a crashed run counts what it got to")]
    public void FromARecord()
    {
        var header = new RunRecordHeader
        {
            RunId = "r1", ProjectPath = "/src/Acme.Tests/Acme.Tests.csproj", Assembly = "Acme.Tests", Environment = "local",
            PreceptVersion = "1.2.3", TestCount = 3, MaxParallelism = 4, StartTime = Day,
        };
        TestFinishedMessage[] results =
        [
            new() { TestId = "a", Outcome = PreceptOutcome.Passed, EndTime = Day.AddSeconds(1), DurationMs = 5, Attempts = 1, MaxAttempts = 1 },
            new() { TestId = "b", Outcome = PreceptOutcome.Failed, EndTime = Day.AddSeconds(2), Artifacts = [new DashboardArtifact { Path = "/out/b.png" }] },
        ];

        var (run, stored) = StoredRuns.From(header, finished: false, "The run ended without finishing.", results);

        Check.False(run.Finished, "it never said it finished");
        Check.Equal(1, run.Passed, "so its counts are what its results say");
        Check.Equal(1, run.Failed, "one of each");
        Check.Equal(Day.AddSeconds(2), run.EndTime, "and its end is its last result's");
        Check.Equal("Failed", stored[1].Outcome, "an outcome is stored as its name");
        Check.Equal("/out/b.png", stored[1].Artifacts.Single(), "with the paths it reported");
        Check.Contains("\"testFinished\"", System.Text.Encoding.UTF8.GetString(stored[0].Json), "and the message a page reads, as the protocol writes it");
    }
}
