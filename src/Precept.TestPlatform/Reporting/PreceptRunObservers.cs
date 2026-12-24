namespace Precept.TestPlatform.Reporting;

/// <summary>
/// Everything that follows a run without taking part in it: the reporters, the live feed a dashboard
/// reads, and the record left on disk. Starts them, hands each test to them, and finishes them.
/// </summary>
/// <remarks>
/// They have two lifetimes. The feed and the record belong to one run request; the reporters are
/// finished when the session closes, after the project's own teardown, or when a next run starts.
/// One that does not start, or does not close, is named on the console and the tests go on.
/// </remarks>
internal sealed class PreceptRunObservers(
    PreceptSettings settings,
    IServiceProvider services,
    string assemblyName,
    string recordDirectory,
    PreceptRunOutput output)
{
    private PreceptReportDispatcher? _reports;
    private DashboardFeed? _dashboard;
    private RunRecordWriter? _record;

    /// <summary>What the executor tells of a test's attempts: the live feed, when there is one.</summary>
    public ITestAttemptObserver? AttemptObserver => _dashboard;

    /// <summary>Opens what follows one run: its pipe, its record and its live feed.</summary>
    public async Task StartRunAsync(int testCount)
    {
        // One id for the run, wherever it is written down: the record on disk and the live feed
        // describe the same run, and whatever reads both matches them by it.
        var runId = Guid.NewGuid().ToString("N");

        // The pipe before the record, because the record is where a tool learns the pipe's name.
        var pipe = await OpenPipeAsync().ConfigureAwait(false);
        _record = await StartRecordAsync(runId, testCount, pipe?.Name).ConfigureAwait(false);
        _dashboard = await StartDashboardAsync(runId, testCount, pipe).ConfigureAwait(false);
    }

    /// <summary>
    /// Brings the reporting pipeline up for a run, and only for a run — a discovery request, or
    /// <c>--list-tests</c>, must not open a ReportPortal launch or post to a Teams channel.
    /// </summary>
    public async Task StartReportingAsync(int testCount, CancellationToken cancellationToken)
    {
        // A guard: the platform builds a framework for every request, so today there is no earlier run
        // here. Its contract would allow one, and the session's end finishes only the last run's
        // reporters, which would leave the earlier one's launch open for good.
        await CompleteReportingAsync(cancellationToken).ConfigureAwait(false);

        _reports = await PreceptReportDispatcher.CreateAsync(
            services,
            settings,
            assemblyName,
            output.ReportAsync,
            cancellationToken).ConfigureAwait(false);

        if (_reports is null)
        {
            return;
        }

        _reports.RunStarting(testCount);

        await output.InformAsync(
            $"[Precept] Reporting to {string.Join(", ", _reports.ReporterNames)} (run {_reports.RunId}).",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A test is about to run, or to be published without running.</summary>
    public void TestStarting(PreceptTestCase test)
    {
        var starting = Starting(test);
        _reports?.TestStarting(starting);
        _dashboard?.TestStarting(starting, test.MaxAttempts);
    }

    /// <summary>A test is over and the platform has its verdict.</summary>
    public void TestFinished(PreceptTestCase test, PreceptTestResult result)
    {
        if (_reports is not null || _dashboard is not null || _record is not null)
        {
            var report = BuildReport(test, result);
            _reports?.TestFinished(report);
            _dashboard?.TestFinished(report, test.MaxAttempts);
            _record?.TestFinished(report, test.MaxAttempts);
        }
    }

    /// <summary>Closes what <see cref="StartRunAsync"/> opened. Does nothing when nothing is open.</summary>
    /// <param name="failure">What failed the run without failing a test, if anything did.</param>
    public async Task CompleteRunAsync(string? failure)
    {
        await CompleteDashboardAsync(failure).ConfigureAwait(false);
        await CompleteRecordAsync(failure).ConfigureAwait(false);
    }

    /// <summary>
    /// Lets the reporters finish, and makes sure that whatever they do while finishing cannot lose
    /// the run its results — the tests are over and their verdicts are already published.
    /// </summary>
    public async Task CompleteReportingAsync(CancellationToken cancellationToken)
    {
        if (_reports is null)
        {
            return;
        }

        try
        {
            await _reports.CompleteAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await output.ReportAsync($"[Precept] Shutting the reporting pipeline down failed: {ex.Message}", PreceptReportSeverity.Error, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _reports = null;
        }
    }

    /// <summary>Turns a finished test into the shape a reporter sees.</summary>
    internal static PreceptTestReport BuildReport(PreceptTestCase test, PreceptTestResult result) => new()
    {
        TestId = test.Uid,
        DisplayName = test.DisplayName,
        ClassName = test.DeclaringClass.Type.FullName ?? test.DeclaringClass.Type.Name,
        SuiteName = test.DeclaringClass.SuiteName,
        SuiteDescription = test.DeclaringClass.SuiteDescription,
        MethodName = test.Method.Name,
        Categories = test.Categories,
        Outcome = result.Outcome,
        SkipReason = result.SkipReason,
        Failure = result.Failure,
        StartTime = result.StartTime,
        EndTime = result.EndTime,
        Duration = result.Duration,
        Attempts = result.Attempts,
        Messages = [.. result.Messages],
        Artifacts = [.. result.Artifacts],
        SourceFile = test.SourceFile,
        SourceLine = test.SourceLine,
    };

    private static PreceptTestStarting Starting(PreceptTestCase test) => new()
    {
        TestId = test.Uid,
        DisplayName = test.DisplayName,
        ClassName = test.DeclaringClass.Type.FullName ?? test.DeclaringClass.Type.Name,
        SuiteName = test.DeclaringClass.SuiteName,
        SuiteDescription = test.DeclaringClass.SuiteDescription,
        StartTime = DateTimeOffset.UtcNow,
        Categories = test.Categories,
    };

    /// <summary>
    /// Opens what a tool on this machine connects to in order to follow the run. None when the
    /// <c>Dashboard</c> setting says so — by default on a build agent — and none when the system
    /// refuses: a run that cannot be followed is still a run.
    /// </summary>
    private async Task<RunPipe?> OpenPipeAsync()
    {
        if (!settings.DashboardEnabled)
        {
            return null;
        }

        var pipe = RunPipe.TryOpen(out var error);
        if (pipe is null)
        {
            await output.ReportAsync($"[Precept] This run cannot be followed live: {error}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }

        return pipe;
    }

    /// <summary>
    /// Starts serving whoever connects to the run's pipe, for a run and never for a discovery
    /// request. Nothing here waits for anyone: the run does not know, and does not ask, whether a
    /// dashboard exists.
    /// </summary>
    private async Task<DashboardFeed?> StartDashboardAsync(string runId, int testCount, RunPipe? pipe)
    {
        try
        {
            var feed = DashboardFeed.Create(
                settings,
                runId,
                assemblyName,
                testCount,
                output.ReportAsync,
                services.GetService<LiveViewRegistry>(),
                pipe);

            feed?.Start();
            return feed;
        }
        catch (Exception ex)
        {
            // The one feed entry point outside the feed's own guards. An exception here would leave
            // ExecuteRequestAsync, which the platform treats as a crash, for a run nobody was following.
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            await output.ReportAsync($"[Precept] The run's live feed could not start: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
            return null;
        }
    }

    private async Task CompleteDashboardAsync(string? failure)
    {
        if (_dashboard is not { } feed)
        {
            return;
        }

        _dashboard = null;

        try
        {
            await feed.CompleteAsync(failure).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await output.ReportAsync($"[Precept] Closing the dashboard feed failed: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts the run's record, for a run and never for a discovery request: this is called from
    /// <see cref="StartRunAsync"/> only, and only where the <c>Dashboard</c> setting allows it. The
    /// record is the dashboard's, so a build agent writes none unless that says <c>Always</c>: it
    /// holds every test's log a second time, beside the TRX, where nothing on the agent reads it.
    /// </summary>
    private async Task<RunRecordWriter?> StartRecordAsync(string runId, int testCount, string? pipeName)
    {
        if (!settings.DashboardEnabled)
        {
            return null;
        }

        try
        {
            var header = RunRecordWriter.HeaderFor(settings, runId, assemblyName, testCount, DateTimeOffset.UtcNow) with { Pipe = pipeName };
            return await RunRecordWriter.StartAsync(header, recordDirectory, output.ReportAsync).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // The writer handles the disk itself. Anything else here would leave ExecuteRequestAsync,
            // which the platform treats as a crash, for a run that only failed to write a note.
            await output.ReportAsync($"[Precept] The run record could not be started: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
            return null;
        }
    }

    private async Task CompleteRecordAsync(string? failure)
    {
        if (_record is not { } record)
        {
            return;
        }

        _record = null;

        try
        {
            await record.CompleteAsync(failure).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await output.ReportAsync($"[Precept] Closing the run record failed: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }
}
