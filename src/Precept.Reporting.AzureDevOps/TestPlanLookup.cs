namespace Precept.Reporting.AzureDevOps;

/// <summary>
/// What a planned run has to know about its test plan: the points each test case occupies, and the
/// revision of each test case.
/// </summary>
/// <param name="client">The API the plan is read through.</param>
/// <param name="plan">The test plan.</param>
/// <param name="suite">The suite the run is filed under; null for the whole plan.</param>
internal sealed class TestPlanLookup(AzureDevOpsClient client, int plan, int? suite)
{
    /// <summary>
    /// The Test Plan API, pinned rather than following <see cref="PreceptAzureDevOpsSettings.ApiVersion"/>:
    /// <c>isRecursive</c>, which is what brings a suite's children along, is documented from 7.1.
    /// </summary>
    private const string TestPlanApiVersion = "7.1";

    /// <summary>Work items per revision lookup, the documented cap of the batch read.</summary>
    private const int WorkItemQueryBatch = 200;

    // Test case → the points it occupies under the suite, and its work item revision. Both are read
    // once and kept: a plan does not move under a run. A test case missing from _points is not under
    // the suite; one in _revisionsAsked has been asked about, whatever the answer was.
    private readonly Dictionary<int, int> _revisions = [];
    private readonly HashSet<int> _revisionsAsked = [];
    private Dictionary<int, int[]>? _points;
    private bool _revisionsUnreadable;

    /// <summary>Whether this token was refused the revisions, so every one of them is a guess.</summary>
    public bool RevisionsUnreadable => _revisionsUnreadable;

    /// <summary>Test case to points, read the first time it is asked for.</summary>
    public async Task<IReadOnlyDictionary<int, int[]>> PointsAsync(CancellationToken cancellationToken) =>
        _points ??= await ReadPointsAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>The revision read for a test case, or its first when none was.</summary>
    public int RevisionOf(int testCaseId) => _revisions.GetValueOrDefault(testCaseId, 1);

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
    public async Task ReadRevisionsAsync(IEnumerable<int> testCaseIds, CancellationToken cancellationToken)
    {
        if (_revisionsUnreadable)
        {
            return;
        }

        foreach (var chunk in testCaseIds.Where(_revisionsAsked.Add).ToArray().Chunk(WorkItemQueryBatch))
        {
            using var response = await client.GetAsync(
                client.Url("wit/workitems") + $"&ids={string.Join(',', chunk)}&fields=System.Rev",
                cancellationToken).ConfigureAwait(false);

            // Asked once. A token that may not read work items will not start being allowed to
            // halfway through a run, and a refusal per batch is a run of noise for a field nobody
            // validates.
            if (!response.IsSuccessStatusCode)
            {
                _revisionsUnreadable = true;
                return;
            }

            var items = await AzureDevOpsClient.ReadAsync<WorkItemList>(response, cancellationToken)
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
        var root = suite ?? await RootSuiteAsync(cancellationToken).ConfigureAwait(false);
        var points = new Dictionary<int, List<int>>();
        string? continuation = null;

        do
        {
            var url = client.Url($"testplan/Plans/{plan}/Suites/{root}/TestPoint", TestPlanApiVersion) + "&isRecursive=true" +
                (continuation is null ? string.Empty : $"&continuationToken={Uri.EscapeDataString(continuation)}");

            using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
            await AzureDevOpsClient.EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

            // An empty list is an answer: the suite holds no test cases. A missing one is not, and
            // reading it as "no points" would quietly leave the whole run out.
            var page = (await AzureDevOpsClient.ReadAsync<TestPointList>(response, cancellationToken)
                .ConfigureAwait(false))?.Value ?? throw new InvalidOperationException(
                    $"Azure DevOps returned no test points for suite {root} of plan {plan}. The response was not a test point list.");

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
    private async Task<int> RootSuiteAsync(CancellationToken cancellationToken)
    {
        using var response = await client
            .GetAsync(client.Url($"testplan/plans/{plan}", TestPlanApiVersion), cancellationToken)
            .ConfigureAwait(false);
        await AzureDevOpsClient.EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var details = await AzureDevOpsClient.ReadAsync<TestPlanDetails>(response, cancellationToken).ConfigureAwait(false);

        return details?.RootSuite?.Id ?? throw new InvalidOperationException(
            $"Azure DevOps returned no root suite for test plan {plan}.");
    }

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
