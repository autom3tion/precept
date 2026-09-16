using System.Globalization;
using System.Runtime.ExceptionServices;

namespace Precept.Reporting.ReportPortal;

/// <summary>
/// Reports a run to ReportPortal: a launch for the run, a suite for each test class — named by its
/// feature title, when it has one — and a test item for each scenario, carrying its log lines and
/// captured files.
/// </summary>
/// <remarks>
/// <para>
/// Precept calls a reporter one event at a time on a queue of its own, so the state this class
/// keeps — the launch UUID, and the open suite per class — needs no locking, and a slow upload
/// holds up nothing but ReportPortal's own view of the run.
/// </para>
/// <para>
/// A test item is started and finished from the finished event, with the timestamps the test
/// actually had, rather than started when the test starts. The dashboard shows the same durations
/// either way, and it halves both the calls and the state — a scenario that fails between the two
/// events cannot leave an item open forever.
/// </para>
/// <para>
/// A <em>suite</em> is the exception: it is opened from the starting event, because ReportPortal
/// refuses a child that begins before its parent (<c>40025</c>) and an item's start time cannot be
/// corrected afterwards. Opened when the class's first test finishes, a suite would carry the start
/// time of whichever test finished first — and any sibling that started earlier would then be
/// rejected. Every child is clamped to its suite as well, for the case where the two events race.
/// </para>
/// </remarks>
public sealed class ReportPortalReporter : IPreceptReporter, IDisposable
{
    private readonly PreceptReportPortalSettings _settings;
    private readonly HttpClient? _client;
    private readonly PreceptRunLinks? _links;
    private readonly Dictionary<string, Suite> _suites = new(StringComparer.Ordinal);

    private ReportPortalClient? _api;
    private string? _launchUuid;
    private DateTimeOffset _launchStart;

    /// <summary>Creates the reporter with a client of its own.</summary>
    /// <param name="settings">The reporter's settings.</param>
    /// <param name="links">
    /// Where the launch's address is posted for the run's other reporters, so a Teams card can carry
    /// a button to the dashboard. Optional.
    /// </param>
    public ReportPortalReporter(PreceptReportPortalSettings settings, PreceptRunLinks? links = null)
        : this(settings, client: null, links)
    {
    }

    /// <summary>Creates the reporter over a client you own — a proxy-aware one, or a fake in a test.</summary>
    /// <param name="settings">The reporter's settings.</param>
    /// <param name="client">The client the calls go out on.</param>
    /// <param name="links">Where the launch's address is posted for the run's other reporters.</param>
    public ReportPortalReporter(PreceptReportPortalSettings settings, HttpClient? client, PreceptRunLinks? links = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _client = client;
        _links = links;
    }

    /// <inheritdoc />
    public string Name => "ReportPortal";

    /// <inheritdoc />
    public bool IsEnabled => _settings.Enabled;

    /// <inheritdoc />
    public bool CiOnly => _settings.CiOnly;

    /// <inheritdoc />
    public async Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        Require(_settings.Endpoint, "Endpoint");
        Require(_settings.Project, "Project");
        Require(_settings.ApiKey, "ApiKey");

        _api = new ReportPortalClient(_settings, _client);
        _launchStart = run.StartTime;

        var attributes = new List<object> { new { key = "environment", value = run.Environment } };
        attributes.AddRange(_settings.Attributes.Select(a => (object)new { key = a.Key, value = a.Value }));

        _launchUuid = await _api.StartLaunchAsync(
            new
            {
                name = _settings.LaunchName ?? run.AssemblyName,
                description = LaunchDescription(run, _settings),
                startTime = ReportPortalClient.Timestamp(run.StartTime),
                mode = _settings.LaunchMode,
                attributes,
                rerun = _settings.Rerun ? true : (bool?)null,
                rerunOf = _settings.Rerun ? _settings.RerunOf : null,
            },
            cancellationToken).ConfigureAwait(false);

        // Posted as soon as the launch exists rather than when it is finished, because the reporter
        // that wants it — the Teams card — posts at the end of the run and would find nothing there.
        if (_links is not null)
        {
            _links.Add("ReportPortal", await LaunchUrlAsync(_launchUuid, cancellationToken).ConfigureAwait(false));
        }
    }

    /// <summary>
    /// The launch's page on the dashboard, or <see langword="null"/> when the deployment would not
    /// give up the id it is addressed by.
    /// </summary>
    private async Task<string?> LaunchUrlAsync(string launchUuid, CancellationToken cancellationToken)
    {
        if (_api is null || await _api.GetLaunchIdAsync(launchUuid, cancellationToken).ConfigureAwait(false) is not { } id)
        {
            return null;
        }

        return $"{_settings.Endpoint!.TrimEnd('/')}/ui/#{_settings.Project}/launches/all/{id.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <inheritdoc />
    public async Task OnTestStartingAsync(PreceptTestStarting test, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(test);

        if (_api is null || _launchUuid is null)
        {
            return;
        }

        // Only to fix the suite's start time at the moment its first test really started. Nothing is
        // reported about the test itself until it has a verdict.
        await GetOrStartSuiteAsync(
            test.ClassName,
            test.SuiteName,
            test.SuiteDescription,
            test.StartTime,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(test);

        if (_api is null || _launchUuid is null)
        {
            return;
        }

        var suite = await GetOrStartSuiteAsync(
            test.ClassName,
            test.SuiteName,
            test.SuiteDescription,
            test.StartTime,
            cancellationToken).ConfigureAwait(false);

        // Never earlier than the suite: ReportPortal rejects a child that begins before its parent,
        // and the two events can reach the queue out of order when a class's tests run in parallel.
        // The few milliseconds this moves a start by are worth more than losing the test to a 406.
        var startTime = Later(test.StartTime, suite.StartTime);

        var itemUuid = await _api.StartItemAsync(
            suite.Uuid,
            new
            {
                name = test.DisplayName,
                type = "STEP",
                launchUuid = _launchUuid,
                startTime = ReportPortalClient.Timestamp(startTime),
                description = Describe(test),
                attributes = Attributes(test),
                // No `retry` flag, however many attempts it took: to ReportPortal a retry is another
                // item for a test it has already been told about, which it then nests under that
                // first item and leaves out of the launch's statistics. Precept reports a retried
                // test once, with its final verdict — the attempts are in the description.
                hasStats = true,
            },
            cancellationToken).ConfigureAwait(false);

        // The verdict is the load-bearing call and a log entry is not: an item left IN_PROGRESS is
        // what makes ReportPortal interrupt the whole launch, so a rejected log costs this test its
        // log lines and nothing else. The failure is rethrown once the item is closed, so the run
        // still hears about it.
        Exception? logFailure = null;
        try
        {
            await SendLogsAsync(itemUuid, test, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logFailure = ex;
        }

        await _api.FinishItemAsync(
            itemUuid,
            new
            {
                launchUuid = _launchUuid,
                // And never before its own start, which a clamped start could otherwise overtake for
                // a test that finished in under a millisecond.
                endTime = ReportPortalClient.Timestamp(Later(test.EndTime, startTime)),
                status = Status(test.Outcome),
                // Without this, every skipped test lands in ReportPortal's "To Investigate" queue
                // and somebody has to triage a test that was never meant to run.
                issue = test.Outcome is PreceptOutcome.Skipped ? new { issueType = "NOT_ISSUE" } : null,
            },
            cancellationToken).ConfigureAwait(false);

        suite.EndTime = Later(test.EndTime, suite.EndTime);

        if (logFailure is not null)
        {
            ExceptionDispatchInfo.Capture(logFailure).Throw();
        }
    }

    /// <inheritdoc />
    public async Task OnRunFinishedAsync(PreceptRunSummary run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (_api is null || _launchUuid is null)
        {
            return;
        }

        // Suites before the launch: ReportPortal refuses to finish a launch that still has an open
        // item under it, and answers with an error naming an id nobody can do anything with. One
        // suite that will not close must not stop the others or the launch, or a single bad item
        // leaves the run open for ReportPortal's own job to find later and mark interrupted.
        Exception? suiteFailure = null;

        foreach (var suite in _suites.Values)
        {
            try
            {
                await _api.FinishItemAsync(
                    suite.Uuid,
                    new { launchUuid = _launchUuid, endTime = ReportPortalClient.Timestamp(suite.EndTime) },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                suiteFailure ??= ex;
            }
        }

        _suites.Clear();

        await _api.FinishLaunchAsync(
            _launchUuid,
            new { endTime = ReportPortalClient.Timestamp(run.EndTime) },
            cancellationToken).ConfigureAwait(false);

        _launchUuid = null;

        if (suiteFailure is not null)
        {
            ExceptionDispatchInfo.Capture(suiteFailure).Throw();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _api?.Dispose();

    /// <summary>
    /// The launch's description: whatever was configured, or a line naming the environment, and —
    /// when the run is on an Azure DevOps agent — a link to the build it belongs to.
    /// </summary>
    /// <param name="run">The run being opened.</param>
    /// <param name="settings">The reporter's settings.</param>
    /// <param name="variable">Where the pipeline variables are read from. Defaults to the environment.</param>
    /// <remarks>
    /// The link is what turns a launch somebody opened from a chat message back into the build that
    /// produced it, without anybody having to configure the build's own address into the test project
    /// — an agent already knows it, and a developer's machine has no build to point at.
    /// </remarks>
    public static string LaunchDescription(
        PreceptRunStarting run,
        PreceptReportPortalSettings settings,
        Func<string, string?>? variable = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(settings);

        var description = settings.Description is { Length: > 0 } configured
            ? configured
            : $"Precept run against '{run.Environment}'.";

        return BuildLink(variable ?? System.Environment.GetEnvironmentVariable) is { } link
            ? $"{description}{System.Environment.NewLine}{System.Environment.NewLine}{link}"
            : description;
    }

    /// <summary>
    /// A link to the Azure DevOps build, built from the variables an agent sets: <c>BUILD_BUILDID</c>
    /// identifies it, <c>SYSTEM_TEAMFOUNDATIONCOLLECTIONURI</c> and <c>SYSTEM_TEAMPROJECT</c> address
    /// it, and <c>BUILD_BUILDNUMBER</c> is what the pipeline calls it on screen. Nothing outside a
    /// pipeline sets <c>BUILD_BUILDID</c>, which is what makes its presence the whole test.
    /// </summary>
    private static string? BuildLink(Func<string, string?> variable)
    {
        if (Variable(variable, "BUILD_BUILDID") is not { } buildId)
        {
            return null;
        }

        var label = Variable(variable, "BUILD_BUILDNUMBER") ?? buildId;
        var collection = Variable(variable, "SYSTEM_TEAMFOUNDATIONCOLLECTIONURI")
                         ?? Variable(variable, "SYSTEM_TEAMFOUNDATIONSERVERURI");

        // A self-hosted agent can be given the build id without the addressing variables, and the id
        // alone is still worth carrying: it is what somebody types into the pipeline's own search.
        if (collection is null || Variable(variable, "SYSTEM_TEAMPROJECT") is not { } project)
        {
            return $"Azure DevOps build {label}.";
        }

        var url = $"{collection.TrimEnd('/')}/{Uri.EscapeDataString(project)}/_build/results" +
                  $"?buildId={Uri.EscapeDataString(buildId)}&view=results";

        // ReportPortal renders a launch description as Markdown, so this is a link on the dashboard.
        return $"[Azure DevOps build {label}]({url})";
    }

    /// <summary>A pipeline variable, with a blank one — which an agent does set — read as absent.</summary>
    private static string? Variable(Func<string, string?> variable, string name) =>
        variable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private async Task<Suite> GetOrStartSuiteAsync(
        string className,
        string suiteName,
        string? suiteDescription,
        DateTimeOffset startTime,
        CancellationToken cancellationToken)
    {
        if (_suites.TryGetValue(className, out var existing))
        {
            return existing;
        }

        // Never earlier than the launch, for the same reason a test item is never earlier than its
        // suite: the launch is the parent here, and ReportPortal checks the pair.
        startTime = Later(startTime, _launchStart);

        // Named by the suite's title — the Gherkin feature title for a generated class — but keyed
        // by the class name, which is the one that is unique: two features may share a title.
        var uuid = await _api!.StartItemAsync(
            parentUuid: null,
            new
            {
                name = suiteName,
                type = "SUITE",
                launchUuid = _launchUuid,
                startTime = ReportPortalClient.Timestamp(startTime),
                // The feature narrative, when the suite has one. Null is dropped by the client's
                // serializer rather than sent as an empty description.
                description = suiteDescription,
                hasStats = true,
            },
            cancellationToken).ConfigureAwait(false);

        // The end time starts at the start time and only moves forward as tests finish under it, so
        // a suite is never closed before it opened however its tests are scheduled.
        var suite = new Suite(uuid, startTime) { EndTime = startTime };
        _suites[className] = suite;
        return suite;
    }

    /// <summary>The later of two instants, for keeping a child inside its parent's window.</summary>
    private static DateTimeOffset Later(DateTimeOffset left, DateTimeOffset right) => left > right ? left : right;

    private static DateTimeOffset Earlier(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;

    private async Task SendLogsAsync(string itemUuid, PreceptTestReport test, CancellationToken cancellationToken)
    {
        var entries = new List<object>();

        if (_settings.LogMessages)
        {
            // ReportPortal orders a test's log by time and keeps no order of its own among equal
            // stamps, so lines that all carried the test's start came back shuffled — a retried
            // scenario showed the second attempt's steps mixed in among the first's. A line has no
            // time of its own, so each is stamped a millisecond after the one before it, which is
            // the resolution ReportPortal reads, and never later than the failure that closes the
            // log at the test's end.
            entries.AddRange(test.Messages.Select((message, index) =>
                LogEntry(itemUuid, Earlier(test.StartTime.AddMilliseconds(index), test.EndTime), "INFO", message)));
        }

        if (test.Failure is { } failure)
        {
            entries.Add(LogEntry(
                itemUuid,
                test.EndTime,
                "ERROR",
                failure.StackTrace is { Length: > 0 } stack
                    ? $"{failure.Message}{System.Environment.NewLine}{stack}"
                    : failure.Message));
        }
        else if (test.SkipReason is { Length: > 0 } reason)
        {
            entries.Add(LogEntry(itemUuid, test.EndTime, "WARN", reason));
        }

        await _api!.LogAsync(entries, [], cancellationToken).ConfigureAwait(false);

        if (_settings.AttachArtifacts && (_settings.AttachOnSuccess || test.Outcome is not PreceptOutcome.Passed))
        {
            await AttachAsync(itemUuid, test, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task AttachAsync(string itemUuid, PreceptTestReport test, CancellationToken cancellationToken)
    {
        foreach (var artifact in test.Artifacts)
        {
            // The file is written by a module that may have cleaned up after itself, and its size is
            // not known until it is on disk — so both are checked here rather than trusted.
            var file = new FileInfo(artifact.Path);
            if (!file.Exists || file.Length == 0 || file.Length > _settings.MaxAttachmentBytes)
            {
                continue;
            }

            var content = await File.ReadAllBytesAsync(artifact.Path, cancellationToken).ConfigureAwait(false);
            var name = Path.GetFileName(artifact.Path);

            // One call per artifact rather than one batch for the test: two artifacts sharing a file
            // name would otherwise be two parts ReportPortal cannot tell apart, and a run's traces
            // are large enough that a request per file is the kinder shape anyway.
            await _api!.LogAsync(
                [
                    new
                    {
                        launchUuid = _launchUuid,
                        itemUuid,
                        time = ReportPortalClient.Timestamp(test.EndTime),
                        level = test.Outcome is PreceptOutcome.Failed ? "ERROR" : "INFO",
                        message = artifact.Description,
                        file = new { name },
                    },
                ],
                [new ReportPortalFile(name, content, ContentTypeOf(name))],
                cancellationToken).ConfigureAwait(false);
        }
    }

    private object LogEntry(string itemUuid, DateTimeOffset time, string level, string message) => new
    {
        launchUuid = _launchUuid,
        itemUuid,
        time = ReportPortalClient.Timestamp(time),
        level,
        message,
    };

    private object[] Attributes(PreceptTestReport test) =>
        _settings.ReportCategoriesAsAttributes
            ? [.. test.Categories.Select(c => new { value = c })]
            : [];

    private static string Describe(PreceptTestReport test)
    {
        var description = $"`{test.ClassName}.{test.MethodName}`";

        if (test.SourceFile is { Length: > 0 })
        {
            description += $"{System.Environment.NewLine}{Path.GetFileName(test.SourceFile)}:{test.SourceLine}";
        }

        if (test.Attempts > 1)
        {
            description += $"{System.Environment.NewLine}Took {test.Attempts} attempts.";
        }

        return description;
    }

    /// <summary>
    /// Maps a verdict onto ReportPortal's own. It has no state for "inconclusive", and skipped is
    /// the closest honest answer — a pending step is not a passing test and not a regression.
    /// </summary>
    private static string Status(PreceptOutcome outcome) => outcome switch
    {
        PreceptOutcome.Passed => "PASSED",
        PreceptOutcome.Failed => "FAILED",
        _ => "SKIPPED",
    };

    private static string ContentTypeOf(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webm" => "video/webm",
        ".mp4" => "video/mp4",
        ".zip" => "application/zip",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".html" or ".htm" => "text/html",
        ".txt" or ".log" => "text/plain",
        _ => "application/octet-stream",
    };

    private static void Require(string? value, string key)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"ReportPortal reporting is enabled but 'Reporting:ReportPortal:{key}' is not set. Set it in " +
                $"precept.json, or from CI as PRECEPT_REPORTING__REPORTPORTAL__{key.ToUpperInvariant()}.");
        }
    }

    /// <summary>
    /// An open suite item: the start time every test under it has to be at or after, and the latest
    /// end time seen among them.
    /// </summary>
    private sealed class Suite(string uuid, DateTimeOffset startTime)
    {
        public string Uuid { get; } = uuid;

        public DateTimeOffset StartTime { get; } = startTime;

        public DateTimeOffset EndTime { get; set; }
    }
}
