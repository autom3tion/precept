namespace Precept.Reporting.AzureDevOps;

/// <summary>
/// Files a Precept run as an Azure DevOps test run, with each result linked to the Test Case work
/// item its scenario names — in a tag, or in its own title.
/// </summary>
/// <remarks>
/// <para>
/// Results are batched — <see cref="PreceptAzureDevOpsSettings.BatchSize"/> at a time — so a large
/// suite costs a handful of requests rather than one per scenario. Precept pumps this reporter on
/// its own queue, so the batching costs a run nothing: the buffer fills from the queue, never from
/// a test's thread.
/// </para>
/// <para>
/// This is the Test Results API rather than a <c>.trx</c> published by the
/// <c>PublishTestResults</c> task. The difference is the link: a result posted here carries a
/// <c>testCase.id</c>, so the Test Case work item shows its own latest automated outcome, and a
/// test plan reports coverage from the run instead of from a file of names.
/// </para>
/// <para>
/// Under a <see cref="PreceptAzureDevOpsSettings.TestPlanId"/> the run is a <em>planned</em> one and
/// the rules are stricter: Azure DevOps rejects the whole batch unless every result names the test
/// point it fills. The suite's points — every suite below it included — are read once, on the
/// first batch that needs them, so a run pays a request per page of the suite and nothing per result.
/// </para>
/// </remarks>
public sealed class AzureDevOpsReporter : IPreceptReporter, IDisposable
{

    private readonly PreceptAzureDevOpsSettings _settings;
    private readonly HttpClient _http;
    private readonly AzureDevOpsClient _client;
    private readonly PreceptRunLinks? _links;
    private readonly bool _ownsClient;
    private readonly List<Pending> _pending = [];

    private TestPlanLookup? _plan;
    private int? _runId;
    private string? _runUrl;
    private string? _runComment;
    private object? _identity;
    private Regex? _titlePattern;
    private int _withoutTestCase;
    private int _withoutPoint;

    /// <summary>Creates the reporter with a client of its own.</summary>
    /// <param name="settings">The reporter's settings.</param>
    /// <param name="links">
    /// Where the test run's address is posted for the run's other reporters, so a Teams card can
    /// carry a button to it. Optional.
    /// </param>
    public AzureDevOpsReporter(PreceptAzureDevOpsSettings settings, PreceptRunLinks? links = null)
        : this(settings, client: null, links)
    {
    }

    /// <summary>Creates the reporter over a client you own — a proxy-aware one, or a fake in a test.</summary>
    /// <param name="settings">The reporter's settings.</param>
    /// <param name="client">The client the calls go out on.</param>
    /// <param name="links">Where the test run's address is posted for the run's other reporters.</param>
    public AzureDevOpsReporter(PreceptAzureDevOpsSettings settings, HttpClient? client, PreceptRunLinks? links = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _links = links;
        _ownsClient = client is null;
        _http = client ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.TimeoutSeconds)),
        };
        _client = new AzureDevOpsClient(_http, settings);
    }

    /// <inheritdoc />
    public string Name => "AzureDevOps";

    /// <inheritdoc />
    public bool IsEnabled => _settings.Enabled;

    /// <inheritdoc />
    public bool CiOnly => _settings.CiOnly;

    /// <summary>The run Azure DevOps created, once it has, for anything that wants to link to it.</summary>
    public string? RunUrl => _runUrl;

    /// <summary>Whether this run belongs to a test plan, and so may carry planned results only.</summary>
    private bool IsPlanned => _settings.TestPlanId is not null;

    /// <inheritdoc />
    public async Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        Require(_settings.OrganizationUrl, "OrganizationUrl");
        Require(_settings.Project, "Project");
        Require(_settings.PersonalAccessToken, "PersonalAccessToken");

        // Compiled here rather than in the constructor so a pattern that does not compile is
        // reported while somebody is still watching the console, like every other bad setting.
        _titlePattern = TitlePattern(_settings.TestCaseTitlePattern);

        if (_settings.TestSuiteId is not null && _settings.TestPlanId is null)
        {
            throw new InvalidOperationException(
                "'Reporting:AzureDevOps:TestSuiteId' narrows the plan a run is filed under, so it " +
                "needs 'TestPlanId' as well.");
        }

        // A planned run can carry nothing but planned results, so a plan with no way to read a work
        // item out of a scenario would file an empty run — worth saying now rather than at the end.
        if (IsPlanned && _titlePattern is null && string.IsNullOrEmpty(_settings.TestCaseTagPrefix))
        {
            throw new InvalidOperationException(
                $"'Reporting:AzureDevOps:TestPlanId' is set to {_settings.TestPlanId}, and a result " +
                "can only be filed under a test plan when it names the Test Case work item it " +
                "covers — but both 'TestCaseTagPrefix' and 'TestCaseTitlePattern' are empty, so no " +
                "test can name one.");
        }

        _client.Authenticate();

        _identity = await ResolveIdentityAsync(cancellationToken).ConfigureAwait(false);
        _runComment = $"Precept run {run.RunId}, {run.TestCount} tests against '{run.Environment}'.";

        var created = await _client.PostAsync<TestRunCreated>(
            _client.Url("test/runs"),
            new
            {
                name = _settings.RunName ?? $"{run.AssemblyName} ({run.Environment})",
                automated = true,
                startedDate = Timestamp(run.StartTime),
                state = "InProgress",
                plan = _settings.TestPlanId is { } plan ? new { id = plan.ToString(CultureInfo.InvariantCulture) } : null,
                build = _settings.BuildId is { } build ? new { id = build.ToString(CultureInfo.InvariantCulture) } : null,
                owner = _identity,
                comment = _runComment,
            },
            cancellationToken).ConfigureAwait(false);

        _runId = created?.Id ?? throw new InvalidOperationException("Azure DevOps created a test run but returned no id.");
        _runUrl = created.WebAccessUrl;

        // Posted now rather than when the run is completed: the card that renders it is written at
        // the end of the Precept run, on a pump of its own, and would find nothing there.
        _links?.Add("Azure DevOps", _runUrl);
    }

    /// <inheritdoc />
    public async Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(test);

        if (_runId is null)
        {
            return;
        }

        var testCaseIds = TestCaseIds(test);

        if (_settings.OnlyMappedTests && testCaseIds.Count == 0)
        {
            return;
        }

        // A scenario naming two work items covers both, and Azure DevOps records coverage per test
        // case — so it is two results, not one result with a list.
        if (testCaseIds.Count == 0)
        {
            // Nothing to file it against under a plan: a planned result fills a test point, and a
            // test naming no work item names no point. Counted so the run can say what it is missing.
            if (IsPlanned)
            {
                _withoutTestCase++;
                return;
            }

            _pending.Add(new Pending(test, TestCaseId: null));
        }
        else
        {
            _pending.AddRange(testCaseIds.Select(id => new Pending(test, id)));
        }

        if (_pending.Count >= Math.Max(1, _settings.BatchSize))
        {
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task OnRunFinishedAsync(PreceptRunSummary run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        if (_runId is null)
        {
            return;
        }

        try
        {
            await FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Whatever became of the last results: nothing else ever closes the run, and one left open
            // reads as in progress in Azure DevOps for good.
            await _client.PatchAsync(
                _client.Url($"test/runs/{_runId}"),
                new { state = "Completed", completedDate = Timestamp(run.EndTime), comment = Unfiled() },
                cancellationToken).ConfigureAwait(false);

            _runId = null;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }

    /// <summary>
    /// The Test Case work items a test covers, read from its tags. Exposed because the mapping is
    /// the part of this integration a suite has to get right, and it is worth being able to check
    /// it without a pipeline.
    /// </summary>
    public static IReadOnlyList<int> TestCaseIds(IEnumerable<string> categories, string? prefix)
    {
        ArgumentNullException.ThrowIfNull(categories);

        if (string.IsNullOrEmpty(prefix))
        {
            return [];
        }

        List<int>? ids = null;

        foreach (var category in categories)
        {
            if (!category.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(category.AsSpan(prefix.Length).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                continue;
            }

            (ids ??= []).Add(id);
        }

        return (IReadOnlyList<int>?)ids ?? [];
    }

    /// <summary>
    /// The Test Case work items a test names in its title, read with
    /// <see cref="PreceptAzureDevOpsSettings.TestCaseTitlePattern"/>. Exposed for the same reason as
    /// the tag mapping: a suite that keeps its ids in scenario titles wants to check the pattern
    /// against its titles before a pipeline does.
    /// </summary>
    public static IReadOnlyList<int> TestCaseIdsInTitle(string displayName, string? pattern) =>
        TestCaseIdsInTitle(displayName, TitlePattern(pattern));

    /// <summary>Maps a Precept verdict onto the outcomes Azure DevOps records.</summary>
    public static string Outcome(PreceptOutcome outcome) => outcome switch
    {
        PreceptOutcome.Passed => "Passed",
        PreceptOutcome.Failed => "Failed",
        PreceptOutcome.Skipped => "NotExecuted",
        _ => "Inconclusive",
    };

    private IReadOnlyList<int> TestCaseIds(PreceptTestReport test)
    {
        var tagged = TestCaseIds(test.Categories, _settings.TestCaseTagPrefix);
        var titled = TestCaseIdsInTitle(test.DisplayName, _titlePattern);

        if (titled.Count == 0)
        {
            return tagged;
        }

        // A scenario that both carries the tag and spells the id in its title covers one work item,
        // and one work item is one result.
        return tagged.Count == 0 ? titled : tagged.Union(titled).ToArray();
    }

    private static IReadOnlyList<int> TestCaseIdsInTitle(string displayName, Regex? pattern)
    {
        if (pattern is null || string.IsNullOrEmpty(displayName))
        {
            return [];
        }

        List<int>? ids = null;

        foreach (Match match in pattern.Matches(displayName))
        {
            // Every capture of the group, not just its last value: a repeated group is how a single
            // pattern reads "[41207][41208] …" as two work items.
            foreach (Capture capture in match.Groups["id"].Captures)
            {
                if (int.TryParse(capture.ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                {
                    (ids ??= []).Add(id);
                }
            }
        }

        return (IReadOnlyList<int>?)ids ?? [];
    }

    /// <summary>
    /// Compiles the title pattern, with the two mistakes it can contain reported as settings rather
    /// than as a regular expression nobody asked to write.
    /// </summary>
    private static Regex? TitlePattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return null;
        }

        Regex regex;

        try
        {
            // A pattern comes from configuration, so it is worth a timeout: backtracking on a
            // thousand titles is a hang, and a hang here is a run that never files its results.
            regex = new Regex(
                pattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException exception)
        {
            throw new InvalidOperationException(
                $"'Reporting:AzureDevOps:TestCaseTitlePattern' is not a valid regular expression: {exception.Message}",
                exception);
        }

        if (!regex.GetGroupNames().Contains("id", StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "'Reporting:AzureDevOps:TestCaseTitlePattern' must capture the work item in a group " +
                @"named 'id', as in ""^\s*\[(?<id>\d+)\]"".");
        }

        return regex;
    }

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (_pending.Count == 0)
        {
            return;
        }

        var batch = _pending.ToArray();
        _pending.Clear();

        if (IsPlanned)
        {
            batch = await PlanAsync(batch, cancellationToken).ConfigureAwait(false);

            if (batch.Length == 0)
            {
                return;
            }
        }

        var created = await _client.PostAsync<ResultList>(
            _client.Url($"test/runs/{_runId}/results"),
            batch.Select(BuildResult).ToArray(),
            cancellationToken).ConfigureAwait(false);

        if (!_settings.AttachArtifacts || created?.Value is not { Length: > 0 } results)
        {
            return;
        }

        // Azure DevOps returns the created results in the order they were posted, which is the only
        // way to learn the ids an attachment has to be filed against.
        for (var i = 0; i < results.Length && i < batch.Length; i++)
        {
            await AttachAsync(results[i].Id, batch[i].Test, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Who the run and its results are attributed to, as an identity Azure DevOps can store.
    /// </summary>
    /// <remarks>
    /// Azure DevOps leaves <em>Run by</em> empty unless it is told, even though it knows perfectly
    /// well whose token posted the run — so a run that says nothing reads as <c>Unassigned</c>. It is
    /// asked once, and best-effort like the revisions: <c>connectionData</c> is an organization-level
    /// call rather than a test one, and a run is worth more than the name on it.
    /// </remarks>
    private async Task<object?> ResolveIdentityAsync(CancellationToken cancellationToken)
    {
        if (_settings.RunBy is { Length: > 0 } runBy)
        {
            // An identity is stored by GUID; a name is something Azure DevOps has to look up, and
            // uniqueName is the one it resolves — a display name matches nobody.
            return Guid.TryParse(runBy, out _)
                ? new { id = runBy }
                : new { uniqueName = runBy, displayName = runBy };
        }

        using var response = await _client
            .GetAsync(_client.OrganizationUrl("connectionData", $"{_settings.ApiVersion}-preview"), cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var user = (await AzureDevOpsClient.ReadAsync<ConnectionData>(response, cancellationToken)
            .ConfigureAwait(false))?.AuthenticatedUser;

        return user?.Id is { Length: > 0 } id ? new { id, displayName = user.ProviderDisplayName } : null;
    }

    /// <summary>
    /// Turns each pending result into the test point it fills, dropping the ones the plan has no
    /// slot for.
    /// </summary>
    /// <remarks>
    /// A run created under a plan is a planned run, and Azure DevOps answers a batch of results with
    /// <c>400 TestPointId, testCaseId, testCaseRevision, testCaseTitle must be specified for planned
    /// test results</c> unless every one of them carries all four. A test point is a plan, a suite, a
    /// configuration and a test case together, so it cannot be read off a scenario's tag — it has to
    /// be looked up.
    /// </remarks>
    private async Task<Pending[]> PlanAsync(Pending[] batch, CancellationToken cancellationToken)
    {
        _plan ??= new TestPlanLookup(_client, _settings.TestPlanId!.Value, _settings.TestSuiteId);

        var plan = await _plan.PointsAsync(cancellationToken).ConfigureAwait(false);

        await _plan.ReadRevisionsAsync(
            batch.Select(pending => pending.TestCaseId!.Value).Where(plan.ContainsKey),
            cancellationToken).ConfigureAwait(false);

        var planned = new List<Pending>(batch.Length);

        foreach (var pending in batch)
        {
            var testCase = pending.TestCaseId!.Value;

            if (plan.GetValueOrDefault(testCase) is not { Length: > 0 } points)
            {
                _withoutPoint++;
                continue;
            }

            // The same test case can sit in two suites under the one being filed, or under two
            // configurations, and each of those is its own planned slot: the scenario covered all of them.
            planned.AddRange(points.Select(point => pending with
            {
                TestPointId = point,

                // A revision has to be on a planned result, and Azure DevOps records the one it is
                // given rather than checking it — so a work item whose revision did not come back
                // is filed against its first, not left out of the run.
                TestCaseRevision = _plan.RevisionOf(testCase),
            }));
        }

        return [.. planned];
    }

    /// <summary>
    /// What the run says when it completes about the results it could not file, and the one field it
    /// could not read. There is nowhere else to say it: a reporter has no console of its own, and a
    /// planned run that silently holds half a suite is worse than one that says which half is missing.
    /// </summary>
    private string? Unfiled()
    {
        if (_withoutTestCase == 0 && _withoutPoint == 0 && _plan?.RevisionsUnreadable is not true)
        {
            return null;
        }

        var comment = new StringBuilder(_runComment);

        if (_withoutTestCase > 0)
        {
            comment.Append(CultureInfo.InvariantCulture, $" {_withoutTestCase} test(s) named no Test Case work item and were left out of this planned run.");
        }

        if (_withoutPoint > 0)
        {
            var suite = _settings.TestSuiteId is { } id ? $", suite {id} or a suite below it" : string.Empty;

            comment.Append(CultureInfo.InvariantCulture, $" {_withoutPoint} result(s) named a Test Case with no test point in plan {_settings.TestPlanId}{suite}.");
        }

        if (_plan?.RevisionsUnreadable is true)
        {
            comment.Append(
                " Test case revisions were recorded as 1: this token may not read work items. Add " +
                "'Work Items (read)' to it for the real revision.");
        }

        return AzureDevOpsClient.Shorten(comment.ToString(), 4000);
    }

    private object BuildResult(Pending pending)
    {
        var test = pending.Test;

        return new
        {
            testCaseTitle = test.DisplayName,
            automatedTestName = $"{test.ClassName}.{test.MethodName}",
            automatedTestStorage = test.ClassName,
            automatedTestType = "Precept",
            outcome = Outcome(test.Outcome),
            state = "Completed",
            startedDate = Timestamp(test.StartTime),
            completedDate = Timestamp(test.EndTime),
            durationInMs = test.Duration.TotalMilliseconds,
            errorMessage = AzureDevOpsClient.Shorten(test.FailureMessage ?? test.SkipReason, 4000),
            stackTrace = AzureDevOpsClient.Shorten(test.FailureStackTrace, 4000),
            comment = Comment(test),
            runBy = _identity,
            testCase = pending.TestCaseId is { } id ? new { id = id.ToString(CultureInfo.InvariantCulture) } : null,
            testPoint = pending.TestPointId is { } point ? new { id = point.ToString(CultureInfo.InvariantCulture) } : null,
            testCaseRevision = pending.TestCaseRevision,
        };
    }

    private static string? Comment(PreceptTestReport test)
    {
        if (test.Attempts <= 1 && test.Messages.Count == 0)
        {
            return null;
        }

        var comment = new StringBuilder();

        if (test.Attempts > 1)
        {
            comment.Append(CultureInfo.InvariantCulture, $"Took {test.Attempts} attempts.");
        }

        foreach (var message in test.Messages)
        {
            if (comment.Length > 0)
            {
                comment.AppendLine();
            }

            comment.Append(message);
        }

        return AzureDevOpsClient.Shorten(comment.ToString(), 4000);
    }

    private async Task AttachAsync(int resultId, PreceptTestReport test, CancellationToken cancellationToken)
    {
        if (test.Outcome is PreceptOutcome.Passed)
        {
            return;
        }

        foreach (var artifact in test.Artifacts)
        {
            var file = new FileInfo(artifact.Path);
            if (!file.Exists || file.Length == 0 || file.Length > _settings.MaxAttachmentBytes)
            {
                continue;
            }

            var content = await File.ReadAllBytesAsync(artifact.Path, cancellationToken).ConfigureAwait(false);

            await _client.PostAsync(
                _client.Url($"test/runs/{_runId}/results/{resultId}/attachments", "7.1-preview.1"),
                new
                {
                    stream = Convert.ToBase64String(content),
                    fileName = Path.GetFileName(artifact.Path),
                    comment = artifact.Description,
                    attachmentType = "GeneralAttachment",
                },
                cancellationToken).ConfigureAwait(false);
        }
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static void Require(string? value, string key)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"Azure DevOps reporting is enabled but 'Reporting:AzureDevOps:{key}' is not set. Set it in " +
                $"precept.json, or from CI as PRECEPT_REPORTING__AZUREDEVOPS__{key.ToUpperInvariant()}.");
        }
    }

    /// <summary>
    /// One result waiting to be sent: the test, the work item it is filed against, and — in a
    /// planned run, once the plan has been asked — the point it fills.
    /// </summary>
    private readonly record struct Pending(
        PreceptTestReport Test,
        int? TestCaseId,
        int? TestPointId = null,
        int? TestCaseRevision = null);

    private sealed record TestRunCreated(int Id, string? WebAccessUrl);

    private sealed record ResultList(TestResultCreated[]? Value);

    private sealed record TestResultCreated(int Id);

    private sealed record ConnectionData(Identity? AuthenticatedUser);

    private sealed record Identity(string? Id, string? ProviderDisplayName);
}
