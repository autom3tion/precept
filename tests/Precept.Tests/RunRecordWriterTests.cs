namespace Precept.Tests;

[TestSuite("Run record writer")]
[TestCategory("unit")]
public class RunRecordWriterTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 9, 0, 0, TimeSpan.Zero);

    private sealed class Warnings
    {
        public List<string> Lines { get; } = [];

        public Task Report(string message, PreceptReportSeverity severity, CancellationToken cancellationToken)
        {
            lock (Lines)
            {
                Lines.Add(message);
            }

            return Task.CompletedTask;
        }
    }

    /// <summary>A results file on a disk with no room: it opens, and every write fails.</summary>
    private sealed class FullDisk : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => 0;

        public override long Position { get; set; }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("No space left on device");
    }

    private static string NewOutput() => Directory.CreateTempSubdirectory("precept-run-writer").FullName;

    private static RunRecordHeader Header(string runId = "run1") => new()
    {
        RunId = runId,
        Pid = 42,
        Assembly = "Acme.Tests",
        Environment = "local",
        TestCount = 3,
        StartTime = Start,
    };

    private static PreceptTestReport Report(
        string id,
        PreceptOutcome outcome = PreceptOutcome.Passed,
        IReadOnlyList<string>? messages = null,
        Exception? failure = null,
        IReadOnlyList<PreceptArtifact>? artifacts = null) => new()
    {
        TestId = id,
        DisplayName = $"Test {id}",
        ClassName = "Acme.CheckoutTests",
        SuiteName = "Checkout",
        MethodName = id,
        Outcome = outcome,
        StartTime = Start,
        EndTime = Start.AddSeconds(2),
        Duration = TimeSpan.FromSeconds(2),
        Categories = ["smoke", "checkout"],
        Attempts = 2,
        Messages = messages ?? [],
        Failure = failure,
        Artifacts = artifacts ?? [],
    };

    [Test("While the run is going, its header says running and its folder is named after the run")]
    public async Task ARunInProgressHasARunningHeader()
    {
        var output = NewOutput();

        var writer = await RunRecordWriter.StartAsync(Header("abc"), output, new Warnings().Report);

        Check.True(writer is not null, "a writable folder gets a record");
        Check.Equal(Path.Combine(output, RunRecord.FolderName, "abc"), writer!.Folder, "PreceptRuns/<run id> beside the app");
        Check.Equal(RunRecordState.Running, RunRecord.TryReadHeader(writer.Folder)!.State, "the header is on disk before the first test");

        await writer.CompleteAsync();
    }

    [Test("A finished run's record holds every result and a header with the counts")]
    public async Task AFinishedRunIsRecorded()
    {
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), new Warnings().Report))!;

        writer.TestFinished(Report("a"), maxAttempts: 3);
        writer.TestFinished(Report("b", PreceptOutcome.Failed, failure: new InvalidOperationException("boom")), maxAttempts: 1);
        writer.TestFinished(Report("c", PreceptOutcome.Skipped), maxAttempts: 1);
        writer.TestFinished(Report("d", PreceptOutcome.Inconclusive), maxAttempts: 1);
        await writer.CompleteAsync(new string('x', DashboardFeed.MaxFailureFieldChars + 1));

        var header = RunRecord.TryReadHeader(writer.Folder)!;
        var results = RunRecord.ReadResults(writer.Folder);

        Check.Equal(RunRecordState.Finished, header.State, "the end is written");
        Check.True(header.EndTime is not null, "with when it ended");
        Check.Equal("1/1/1/1", $"{header.Passed}/{header.Failed}/{header.Skipped}/{header.Inconclusive}", "and one of each outcome");
        Check.Equal(0, header.MissingResults, "nothing was lost");
        Check.Equal(DashboardFeed.MaxFailureFieldChars + 1, header.Failure!.Length, "what failed the run is kept, cut to the limit and marked");
        Check.Equal("a,b,c,d", string.Join(",", results.Select(r => r.TestId)), "every result, in order");
    }

    [Test("A result carries the test's suite, tags, attempts and failure")]
    public async Task AResultCarriesTheTestsFacts()
    {
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), new Warnings().Report))!;

        writer.TestFinished(Report("a", PreceptOutcome.Failed, ["Given a basket"], new InvalidOperationException("boom")), maxAttempts: 3);
        await writer.CompleteAsync();

        var result = RunRecord.ReadResults(writer.Folder).Single();

        Check.Equal("Checkout", result.Suite, "the suite");
        Check.Equal("smoke,checkout", string.Join(",", result.Tags), "the tags");
        Check.Equal(2, result.Attempts, "how many times it ran");
        Check.Equal(3, result.MaxAttempts, "out of how many");
        Check.Equal(2000L, result.DurationMs, "how long it took");
        Check.Equal(typeof(InvalidOperationException).FullName, result.Failure?.Type, "what it failed with");
        Check.Equal("boom", result.Failure?.Message, "and the message");
        Check.Equal("Given a basket", result.Messages.Single(), "and its log");
    }

    [Test("An artifact's path is recorded in full")]
    public async Task ArtifactPathsAreAbsolute()
    {
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), new Warnings().Report))!;

        writer.TestFinished(Report("a", artifacts: [new PreceptArtifact("shot.png", "Screenshot")]), maxAttempts: 1);
        await writer.CompleteAsync();

        var artifact = RunRecord.ReadResults(writer.Folder).Single().Artifacts.Single();

        Check.True(Path.IsPathRooted(artifact.Path), "a reader in another working directory can still find the file");
        Check.Equal("Screenshot", artifact.Description, "with its description");
    }

    [Test("A log past the limits is trimmed and a huge failure message is cut")]
    public async Task ALongLogIsTrimmed()
    {
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), new Warnings().Report))!;
        string[] log = [.. Enumerable.Range(0, DashboardFeed.MaxLogLines + 500).Select(i => $"line {i}")];
        var huge = new string('x', DashboardFeed.MaxFailureFieldChars * 3);

        writer.TestFinished(Report("a", PreceptOutcome.Failed, log, new InvalidOperationException(huge)), maxAttempts: 1);
        await writer.CompleteAsync();

        var result = RunRecord.ReadResults(writer.Folder).Single();

        Check.True(result.Messages.Count <= DashboardFeed.MaxLogLines + 1, "the newest lines, plus one saying what was left out");
        Check.Contains("trimmed", result.Messages[0], "the first line says so");
        Check.Equal($"line {log.Length - 1}", result.Messages[^1], "the end of the log is what is kept");
        Check.True(result.Failure!.Message.Length <= DashboardFeed.MaxFailureFieldChars + 1, "the failure is cut to its limit");
    }

    [Test("A disk that stops taking writes costs one warning and no test")]
    public async Task AFailingDiskCostsOneWarning()
    {
        var warnings = new Warnings();
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), warnings.Report, _ => new FullDisk()))!;

        writer.TestFinished(Report("a"), maxAttempts: 1);
        writer.TestFinished(Report("b", PreceptOutcome.Failed), maxAttempts: 1);
        writer.TestFinished(Report("c"), maxAttempts: 1);
        await writer.CompleteAsync();

        var header = RunRecord.TryReadHeader(writer.Folder)!;

        Check.Equal(1, warnings.Lines.Count, "said once, not once per test");
        Check.Contains("No space left on device", warnings.Lines[0], "with the reason");
        Check.Equal(RunRecordState.Finished, header.State, "the run still ends");
        Check.Equal("2/1", $"{header.Passed}/{header.Failed}", "the counts are still right");
        Check.Equal(3, header.MissingResults, "and the record says how many results it does not hold");
    }

    [Test("A folder that cannot be written starts no record and says so once")]
    public async Task AnUnwritableFolderStartsNoRecord()
    {
        var warnings = new Warnings();
        var notAFolder = Path.Combine(NewOutput(), "app.dll");
        await File.WriteAllTextAsync(notAFolder, "");

        var writer = await RunRecordWriter.StartAsync(Header(), notAFolder, warnings.Report);

        Check.True(writer is null, "the run carries on without a record");
        Check.Equal(1, warnings.Lines.Count, "and says why");
        Check.Contains("run record", warnings.Lines[0], "in words that name what is missing");
    }

    [Test("Starting a run keeps the newest 20 records, itself included")]
    public async Task OldRecordsArePruned()
    {
        var output = NewOutput();
        var root = Path.Combine(output, RunRecord.FolderName);
        for (var i = 0; i < 25; i++)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, $"old{i:00}"));
            folder.LastWriteTimeUtc = DateTime.UtcNow.AddHours(-100 + i);
        }

        var writer = (await RunRecordWriter.StartAsync(Header("new"), output, new Warnings().Report))!;
        await writer.CompleteAsync();

        string[] kept = [.. Directory.GetDirectories(root).Select(path => Path.GetFileName(path)!)];

        Check.Equal(RunRecordWriter.KeptRecords, kept.Length, "twenty folders");
        Check.True(kept.Contains("new"), "the run's own");
        Check.True(kept.Contains("old24"), "and the newest of the old ones");
        Check.False(kept.Contains("old05"), "but not the oldest");
    }

    [Test("A record of a run that is still going is not pruned, however old its folder looks")]
    public async Task ARunningRecordIsNotPruned()
    {
        var output = NewOutput();
        var root = Path.Combine(output, RunRecord.FolderName);
        var live = Directory.CreateDirectory(Path.Combine(root, "live"));
        RunRecord.WriteHeader(live.FullName, Header("live") with { Pid = System.Environment.ProcessId });
        var crashed = Directory.CreateDirectory(Path.Combine(root, "crashed"));
        RunRecord.WriteHeader(crashed.FullName, Header("crashed") with { Pid = int.MaxValue });
        live.LastWriteTimeUtc = DateTime.UtcNow.AddHours(-500);
        crashed.LastWriteTimeUtc = DateTime.UtcNow.AddHours(-500);
        for (var i = 0; i < 25; i++)
        {
            Directory.CreateDirectory(Path.Combine(root, $"old{i:00}")).LastWriteTimeUtc = DateTime.UtcNow.AddHours(-100 + i);
        }

        var writer = (await RunRecordWriter.StartAsync(Header("new"), output, new Warnings().Report))!;
        await writer.CompleteAsync();

        Check.True(Directory.Exists(live.FullName), "another run of the same app is still writing there");
        Check.False(Directory.Exists(crashed.FullName), "a run whose process is gone is pruned like any other");
    }

    [Test("A record whose results were deleted under it says they are missing")]
    public async Task DeletedResultsAreCountedAsMissing()
    {
        // Windows refuses to delete a folder holding a file the run has open, so this cannot happen there.
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), new Warnings().Report))!;
        var results = Path.Combine(writer.Folder, RunRecord.ResultsFile);

        writer.TestFinished(Report("a"), maxAttempts: 1);
        writer.TestFinished(Report("b"), maxAttempts: 1);
        for (var i = 0; i < 200 && RunRecord.ReadResults(writer.Folder).Count < 2; i++)
        {
            await Task.Delay(10);
        }

        Directory.Delete(writer.Folder, recursive: true);
        await writer.CompleteAsync();

        var header = RunRecord.TryReadHeader(writer.Folder)!;

        Check.False(File.Exists(results), "the results are gone");
        Check.Equal(2, header.Passed, "the counts are still the run's");
        Check.Equal(2, header.MissingResults, "and the record does not claim to hold what it lost");
    }

    [Test("A result that cannot be written down costs that result only")]
    public async Task AnUnwritableResultCostsOnlyItself()
    {
        var warnings = new Warnings();
        var writer = (await RunRecordWriter.StartAsync(Header(), NewOutput(), warnings.Report))!;

        writer.TestFinished(Report("a", artifacts: [new PreceptArtifact("", "a file with no path")]), maxAttempts: 1);
        writer.TestFinished(Report("b"), maxAttempts: 1);
        writer.TestFinished(Report("c"), maxAttempts: 1);
        await writer.CompleteAsync();

        var header = RunRecord.TryReadHeader(writer.Folder)!;

        Check.Equal("b,c", string.Join(",", RunRecord.ReadResults(writer.Folder).Select(r => r.TestId)), "the results after it are still written");
        Check.Equal(1, header.MissingResults, "and only the one is counted as missing");
        Check.Equal(1, warnings.Lines.Count, "said once");
    }

    [Test("The header for a run carries the run's facts")]
    public void TheHeaderCarriesTheRunsFacts()
    {
        var settings = new PreceptSettings
        {
            Environment = "dev",
            MaxParallelism = 6,
            ArtifactDirectory = Path.Combine(Path.GetTempPath(), "precept-tests"),
            IsContinuousIntegration = true,
        };

        var header = RunRecordWriter.HeaderFor(settings, "abc", "Acme.Tests", 12, Start);

        Check.Equal("abc", header.RunId, "the run's id");
        Check.Equal(System.Environment.ProcessId, header.Pid, "the process a reader can check is alive");
        Check.Equal("Acme.Tests", header.Assembly, "the assembly");
        Check.Equal("dev", header.Environment, "the environment");
        Check.Equal(12, header.TestCount, "how many tests are coming");
        Check.Equal(6, header.MaxParallelism, "how wide it runs");
        Check.Equal(settings.ArtifactDirectory, header.ArtifactDirectory, "where its tests write their files");
        Check.Equal(Start, header.StartTime, "when it started");
        Check.False(header.PreceptVersion.Contains('+', StringComparison.Ordinal), "the version without the commit suffix");
        Check.Equal(RunRecordState.Running, header.State, "and that it is running");
    }
}
