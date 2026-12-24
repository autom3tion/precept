namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// Writes a run's record: the header when it starts, a line per finished test, and the header again
/// when it ends. A test thread only counts an outcome and makes one non-blocking write into a queue;
/// one task owns the file, so a slow or failing disk delays no test.
/// </summary>
/// <remarks>
/// Not an <see cref="IPreceptReporter"/>, for the reasons the dashboard feed is not: the reporting
/// pipeline does not exist when <c>Reporting:Enabled</c> is false, and the record is not optional.
/// </remarks>
internal sealed class RunRecordWriter
{
    public const int KeptRecords = 20;

    public const int QueueCapacity = 4096;

    // Wait with TryWrite, not DropWrite: both refuse to block the writer, but this pair says which
    // it did, and a record missing results has to be able to say so.
    private readonly Channel<(PreceptTestReport Report, int MaxAttempts)> _queue =
        Channel.CreateBounded<(PreceptTestReport, int)>(
            new BoundedChannelOptions(QueueCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    private readonly RunRecordHeader _header;
    private readonly PreceptReportDiagnostic _diagnostic;
    private readonly Func<string, Stream> _openResults;
    private readonly Task _pump;

    private int _passed;
    private int _failed;
    private int _skipped;
    private int _inconclusive;
    private int _missing;

    // Touched by the pump only, and by CompleteAsync once the pump has ended.
    private bool _writeFailed;
    private bool _unwritableReported;
    private int _written;

    private RunRecordWriter(RunRecordHeader header, string folder, PreceptReportDiagnostic diagnostic, Func<string, Stream> openResults)
    {
        _header = header;
        Folder = folder;
        _diagnostic = diagnostic;
        _openResults = openResults;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>The record's own folder, <c>PreceptRuns/&lt;run id&gt;</c> under the output folder.</summary>
    public string Folder { get; }

    public static RunRecordHeader HeaderFor(PreceptSettings settings, string runId, string assemblyName, int testCount, DateTimeOffset startTime)
    {
        var version = typeof(RunRecordWriter).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        var plus = version.IndexOf('+', StringComparison.Ordinal);

        return new RunRecordHeader
        {
            RunId = runId,
            Pid = System.Environment.ProcessId,
            PreceptVersion = plus < 0 ? version : version[..plus],
            ProjectPath = RunOrigin.ProjectPath(),
            Assembly = assemblyName,
            Environment = settings.Environment,
            TestCount = testCount,
            MaxParallelism = settings.MaxParallelism > 0 ? settings.MaxParallelism : System.Environment.ProcessorCount,
            StartTime = startTime,
            ArtifactDirectory = settings.ArtifactDirectory,
        };
    }

    /// <summary>
    /// Starts a record under <paramref name="outputDirectory"/>, or returns <see langword="null"/>
    /// after one warning when that folder cannot be written. Never throws for the disk: a run that
    /// cannot leave a record still runs.
    /// </summary>
    /// <param name="header">The run's facts, written at once as a run in progress.</param>
    /// <param name="outputDirectory">The folder the app was built into; the record goes under <c>PreceptRuns</c> in it.</param>
    /// <param name="diagnostic">Where the one warning goes.</param>
    /// <param name="openResults">Opens the results file for appending; a test passes a stream that fails.</param>
    public static async Task<RunRecordWriter?> StartAsync(
        RunRecordHeader header,
        string outputDirectory,
        PreceptReportDiagnostic diagnostic,
        Func<string, Stream>? openResults = null)
    {
        try
        {
            var root = Path.Combine(outputDirectory, RunRecord.FolderName);
            Prune(root, KeptRecords - 1);

            var folder = Path.Combine(root, header.RunId);
            Directory.CreateDirectory(folder);
            RunRecord.WriteHeader(folder, header);

            return new RunRecordWriter(header, folder, diagnostic, openResults ?? OpenForAppend);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await WarnAsync(diagnostic, $"[Precept] The run record could not be started: {ex.Message} The run carries on without it.").ConfigureAwait(false);
            return null;
        }
    }

    public void TestFinished(PreceptTestReport report, int maxAttempts)
    {
        switch (report.Outcome)
        {
            case PreceptOutcome.Passed:
                Interlocked.Increment(ref _passed);
                break;
            case PreceptOutcome.Skipped:
                Interlocked.Increment(ref _skipped);
                break;
            case PreceptOutcome.Inconclusive:
                Interlocked.Increment(ref _inconclusive);
                break;
            default:
                Interlocked.Increment(ref _failed);
                break;
        }

        // The report is queued as it is; trimming its log is the pump's work, not a test thread's.
        if (!_queue.Writer.TryWrite((report, maxAttempts)))
        {
            Interlocked.Increment(ref _missing);
        }
    }

    /// <summary>Writes what is queued, then the header with how the run ended.</summary>
    /// <param name="failure">What failed the run without failing a test, if anything did.</param>
    public async Task CompleteAsync(string? failure = null)
    {
        _queue.Writer.TryComplete();
        await _pump.ConfigureAwait(false);

        // The folder can be taken from under a run: a clean of the output, or a newer run's pruning.
        // The header below is then written into a fresh folder, and must not claim results it lost.
        if (_written > 0 && !File.Exists(Path.Combine(Folder, RunRecord.ResultsFile)))
        {
            Interlocked.Add(ref _missing, _written);
        }

        try
        {
            RunRecord.WriteHeader(Folder, _header with
            {
                State = RunRecordState.Finished,
                EndTime = DateTimeOffset.UtcNow,
                Passed = _passed,
                Failed = _failed,
                Skipped = _skipped,
                Inconclusive = _inconclusive,
                MissingResults = _missing,
                Failure = failure is null ? null : DashboardFeed.Cut(failure, DashboardFeed.MaxFailureFieldChars),
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Said only if the disk had not been reported already: one warning a run, not two.
            if (!_writeFailed)
            {
                await WarnAsync(_diagnostic, $"[Precept] The run record's end could not be written: {ex.Message}").ConfigureAwait(false);
            }
        }
    }

    /// <summary>Deletes all but the <paramref name="keep"/> most recently written folders under <paramref name="root"/>.</summary>
    internal static void Prune(string root, int keep)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var old in new DirectoryInfo(root).GetDirectories().OrderByDescending(folder => folder.LastWriteTimeUtc).Skip(keep))
        {
            // A folder's own timestamp stops moving once its results file exists, so a long run looks
            // old. Another run of the same app that is still going keeps its record.
            if (RunRecord.TryReadHeader(old.FullName) is { State: RunRecordState.Running } header && IsAlive(header.Pid))
            {
                continue;
            }

            try
            {
                old.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Something has a file in it open. The next run tries again.
            }
        }
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static RunRecordResult ResultFrom(PreceptTestReport report, int maxAttempts) => new()
    {
        TestId = report.TestId,
        DisplayName = report.DisplayName,
        ClassName = report.ClassName,
        Suite = report.SuiteName,
        Tags = report.Categories,
        Outcome = report.Outcome,
        StartTime = report.StartTime,
        EndTime = report.EndTime,
        DurationMs = (long)report.Duration.TotalMilliseconds,
        Attempts = report.Attempts,
        MaxAttempts = maxAttempts,
        SkipReason = report.SkipReason,
        Failure = report.Failure is { } failure
            ? new DashboardFailure
            {
                Type = failure.GetType().FullName ?? failure.GetType().Name,
                Message = DashboardFeed.Cut(failure.Message, DashboardFeed.MaxFailureFieldChars),
                StackTrace = failure.StackTrace is { } trace ? DashboardFeed.Cut(trace, DashboardFeed.MaxFailureFieldChars) : null,
            }
            : null,
        Messages = DashboardFeed.Trim(report.Messages),
        Artifacts = [.. report.Artifacts.Select(a => new DashboardArtifact { Path = Path.GetFullPath(a.Path), Description = a.Description })],
    };

    // Others may read while the run appends: that is how a tool follows a run in progress.
    private static Stream OpenForAppend(string path) =>
        new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);

    private async Task PumpAsync()
    {
        Stream? stream = null;
        try
        {
            await foreach (var (report, maxAttempts) in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                // Still reading after a failure: a reader that walks away lets the queue fill, and
                // every later result would then be counted as one the queue had no room for.
                if (_writeFailed)
                {
                    Interlocked.Increment(ref _missing);
                    continue;
                }

                byte[] line;
                try
                {
                    line = RunRecord.SerializeResult(ResultFrom(report, maxAttempts));
                }
                catch (Exception ex)
                {
                    // One result that cannot be put into words, an artifact with no path or an
                    // exception whose message throws, is not a disk that stopped: the rest still goes in.
                    Interlocked.Increment(ref _missing);
                    if (!_unwritableReported)
                    {
                        _unwritableReported = true;
                        await WarnAsync(_diagnostic, $"[Precept] The result of '{report.DisplayName}' could not be added to the run record: {ex.Message}").ConfigureAwait(false);
                    }

                    continue;
                }

                try
                {
                    stream ??= _openResults(Path.Combine(Folder, RunRecord.ResultsFile));
                    await stream.WriteAsync(line).ConfigureAwait(false);

                    // Per result, so a run that crashes has on disk every test it finished.
                    await stream.FlushAsync().ConfigureAwait(false);
                    _written++;
                }
                catch (Exception ex)
                {
                    _writeFailed = true;
                    Interlocked.Increment(ref _missing);
                    await WarnAsync(_diagnostic, $"[Precept] The run record stopped being written: {ex.Message} The run carries on.").ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (stream is not null)
            {
                try
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Closing a file on a failed disk fails too, and has already been reported.
                }
            }
        }
    }

    private static async Task WarnAsync(PreceptReportDiagnostic diagnostic, string message)
    {
        try
        {
            await diagnostic(message, PreceptReportSeverity.Warning, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A broken diagnostic sink must not turn a missing record into a failed run.
        }
    }
}
