using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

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
    /// <summary>
    /// The Test Plan API, pinned rather than following <see cref="PreceptAzureDevOpsSettings.ApiVersion"/>:
    /// <c>isRecursive</c>, which is what brings a suite's children along, is documented from 7.1.
    /// </summary>
    private const string TestPlanApiVersion = "7.1";

    /// <summary>Work items per revision lookup, the documented cap of the batch read.</summary>
    private const int WorkItemQueryBatch = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly PreceptAzureDevOpsSettings _settings;
    private readonly HttpClient _client;
    private readonly PreceptRunLinks? _links;
    private readonly bool _ownsClient;
    private readonly List<Pending> _pending = [];

    // Test case → the points it occupies under the suite, and its work item revision. Both are read
    // once and kept: a plan does not move under a run. A test case missing from _points is not under
    // the suite; one in _revisionsAsked has been asked about, whatever the answer was.
    private readonly Dictionary<int, int> _revisions = [];
    private readonly HashSet<int> _revisionsAsked = [];
    private Dictionary<int, int[]>? _points;

    private int? _runId;
    private string? _runUrl;
    private string? _runComment;
    private object? _identity;
    private Regex? _titlePattern;
    private bool _revisionsUnreadable;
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
        _client = client ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.TimeoutSeconds)),
        };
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

        Authenticate();

        _identity = await ResolveIdentityAsync(cancellationToken).ConfigureAwait(false);
        _runComment = $"Precept run {run.RunId}, {run.TestCount} tests against '{run.Environment}'.";

        var created = await PostAsync<TestRunCreated>(
            Url("test/runs"),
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

        await FlushAsync(cancellationToken).ConfigureAwait(false);

        using var request = new HttpRequestMessage(HttpMethod.Patch, Url($"test/runs/{_runId}"))
        {
            Content = JsonContent.Create(
                new { state = "Completed", completedDate = Timestamp(run.EndTime), comment = Unfiled() },
                options: Json),
        };

        using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        _runId = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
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

        var created = await PostAsync<ResultList>(
            Url($"test/runs/{_runId}/results"),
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
            .GetAsync(
                $"{_settings.OrganizationUrl!.TrimEnd('/')}/_apis/connectionData?api-version={_settings.ApiVersion}-preview",
                cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var user = (await response.Content.ReadFromJsonAsync<ConnectionData>(Json, cancellationToken)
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
        var plan = _points ??= await ReadPointsAsync(cancellationToken).ConfigureAwait(false);

        await ResolveRevisionsAsync(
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
                TestCaseRevision = _revisions.GetValueOrDefault(testCase, 1),
            }));
        }

        return [.. planned];
    }

    /// <summary>
    /// Reads every point under the suite being filed — the one named, or the plan's root suite when
    /// none is — and every suite below it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The plan-scoped Test Plan API rather than the project-wide points query. That query filters by
    /// test case and nothing else, so it answers with the test case's points in every plan of the
    /// project, cut off at a thousand: a test case cloned into a plan per sprint filled the page with
    /// other plans' points, the ones in this plan fell off the end, and the results were dropped as
    /// "no test point in plan". This read names the plan and the suite, so nothing else competes for
    /// the page, and it follows the continuation token to the end.
    /// </para>
    /// <para>
    /// <c>isRecursive</c> is what makes a parent suite mean its children. A point belongs to the suite
    /// its test case was added to, never to the suites above it, so a static suite that groups its
    /// test cases into child suites holds no points of its own.
    /// </para>
    /// </remarks>
    private async Task<Dictionary<int, int[]>> ReadPointsAsync(CancellationToken cancellationToken)
    {
        var plan = _settings.TestPlanId!.Value;
        var suite = _settings.TestSuiteId ?? await RootSuiteAsync(plan, cancellationToken).ConfigureAwait(false);
        var points = new Dictionary<int, List<int>>();
        string? continuation = null;

        do
        {
            var url = Url($"testplan/Plans/{plan}/Suites/{suite}/TestPoint", TestPlanApiVersion) + "&isRecursive=true" +
                (continuation is null ? string.Empty : $"&continuationToken={Uri.EscapeDataString(continuation)}");

            using var response = await _client.GetAsync(url, cancellationToken).ConfigureAwait(false);
            await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

            // An empty list is an answer: the suite holds no test cases. A missing one is not, and
            // reading it as "no points" would quietly leave the whole run out.
            var page = (await response.Content.ReadFromJsonAsync<TestPointList>(Json, cancellationToken)
                .ConfigureAwait(false))?.Value ?? throw new InvalidOperationException(
                    $"Azure DevOps returned no test points for suite {suite} of plan {plan}. The response was not a test point list.");

            foreach (var point in page)
            {
                if (point.TestCaseReference?.Id is { } testCase)
                {
                    (points.TryGetValue(testCase, out var ids) ? ids : points[testCase] = []).Add(point.Id);
                }
            }

            var next = response.Headers.TryGetValues("x-ms-continuationtoken", out var tokens) ? tokens.FirstOrDefault() : null;

            // A token handed back unchanged would be the same page forever.
            continuation = string.IsNullOrEmpty(next) || next == continuation ? null : next;
        }
        while (continuation is not null);

        return points.ToDictionary(entry => entry.Key, entry => entry.Value.Distinct().ToArray());
    }

    /// <summary>The suite every other suite of a plan sits under, which is what "the whole plan" is.</summary>
    private async Task<int> RootSuiteAsync(int plan, CancellationToken cancellationToken)
    {
        using var response = await _client
            .GetAsync(Url($"testplan/plans/{plan}", TestPlanApiVersion), cancellationToken)
            .ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var details = await response.Content.ReadFromJsonAsync<TestPlanDetails>(Json, cancellationToken).ConfigureAwait(false);

        return details?.RootSuite?.Id ?? throw new InvalidOperationException(
            $"Azure DevOps returned no root suite for test plan {plan}.");
    }

    /// <summary>
    /// Reads the work item revisions a planned result carries, as far as this token is allowed to.
    /// </summary>
    /// <remarks>
    /// Deliberately best-effort, and the one call here that is not fatal. This is the Work Items API,
    /// not the test one: a token scoped to <c>Test Management</c> alone — the build service's, and
    /// every token that files results today — reads test points happily and answers <c>401</c> here.
    /// Azure DevOps only requires a revision to be <em>present</em> on a planned result and records
    /// what it is given rather than checking it against the work item, so a run that cannot read one
    /// files the first revision instead of filing nothing. Adding <c>Work Items (read)</c> to the
    /// token is what makes the number the real one.
    /// </remarks>
    private async Task ResolveRevisionsAsync(IEnumerable<int> testCaseIds, CancellationToken cancellationToken)
    {
        if (_revisionsUnreadable)
        {
            return;
        }

        foreach (var chunk in testCaseIds.Where(_revisionsAsked.Add).ToArray().Chunk(WorkItemQueryBatch))
        {
            using var response = await _client.GetAsync(
                Url("wit/workitems") + $"&ids={string.Join(',', chunk)}&fields=System.Rev",
                cancellationToken).ConfigureAwait(false);

            // Asked once. A token that may not read work items will not start being allowed to
            // halfway through a run, and a refusal per batch is a run of noise for a field nobody
            // validates.
            if (!response.IsSuccessStatusCode)
            {
                _revisionsUnreadable = true;
                return;
            }

            var items = await response.Content.ReadFromJsonAsync<WorkItemList>(Json, cancellationToken)
                .ConfigureAwait(false);

            foreach (var item in items?.Value ?? [])
            {
                if (item.Revision is { } revision)
                {
                    _revisions[item.Id] = revision;
                }
            }
        }
    }

    /// <summary>
    /// What the run says when it completes about the results it could not file, and the one field it
    /// could not read. There is nowhere else to say it: a reporter has no console of its own, and a
    /// planned run that silently holds half a suite is worse than one that says which half is missing.
    /// </summary>
    private string? Unfiled()
    {
        if (_withoutTestCase == 0 && _withoutPoint == 0 && !_revisionsUnreadable)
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

        if (_revisionsUnreadable)
        {
            comment.Append(
                " Test case revisions were recorded as 1: this token may not read work items. Add " +
                "'Work Items (read)' to it for the real revision.");
        }

        return Shorten(comment.ToString(), 4000);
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
            errorMessage = Shorten(test.FailureMessage ?? test.SkipReason, 4000),
            stackTrace = Shorten(test.FailureStackTrace, 4000),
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

        return Shorten(comment.ToString(), 4000);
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

            using var response = await _client.PostAsJsonAsync(
                Url($"test/runs/{_runId}/results/{resultId}/attachments", "7.1-preview.1"),
                new
                {
                    stream = Convert.ToBase64String(content),
                    fileName = Path.GetFileName(artifact.Path),
                    comment = artifact.Description,
                    attachmentType = "GeneralAttachment",
                },
                Json,
                cancellationToken).ConfigureAwait(false);

            await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// A personal access token goes up as HTTP basic auth with an empty user name, which is how
    /// every Azure DevOps REST client authenticates.
    /// </summary>
    private void Authenticate()
    {
        if (_client.DefaultRequestHeaders.Authorization is not null)
        {
            return;
        }

        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($":{_settings.PersonalAccessToken}")));
    }

    private string Url(string path, string? apiVersion = null) =>
        $"{_settings.OrganizationUrl!.TrimEnd('/')}/{_settings.Project}/_apis/{path}" +
        $"?api-version={apiVersion ?? _settings.ApiVersion}";

    private async Task<T?> PostAsync<T>(string url, object body, CancellationToken cancellationToken)
    {
        using var response = await _client.PostAsJsonAsync(url, body, Json, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fails with what Azure DevOps said. Its 401 for a token missing test-management scope arrives
    /// as an HTML sign-in page rather than as JSON, so the body is worth having even when it is not
    /// a message.
    /// </summary>
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        throw new InvalidOperationException(
            $"Azure DevOps answered {(int)response.StatusCode} {response.ReasonPhrase} to " +
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath}. {Shorten(body, 500)}");
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static string? Shorten(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength), "…");
    }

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

    private sealed record TestPointList(TestPoint[]? Value);

    private sealed record TestPoint(int Id, Reference? TestCaseReference);

    private sealed record TestPlanDetails(Reference? RootSuite);

    /// <summary>The Test Plan API writes its ids as numbers, unlike the older test API.</summary>
    private sealed record Reference(int? Id);

    private sealed record WorkItemList(WorkItem[]? Value);

    /// <summary>
    /// A work item read for its revision alone. The batch read answers with <c>rev</c> beside the
    /// fields that were asked for, but which of the two carries it has moved between api-versions,
    /// so both are read.
    /// </summary>
    private sealed record WorkItem(int Id, int? Rev, Dictionary<string, JsonElement>? Fields)
    {
        public int? Revision => Rev ?? (Fields?.TryGetValue("System.Rev", out var value) is true &&
            value.TryGetInt32(out var revision) ? revision : null);
    }
}
