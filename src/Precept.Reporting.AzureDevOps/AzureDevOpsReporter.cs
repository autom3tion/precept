using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Precept.Reporting.AzureDevOps;

/// <summary>
/// Files a Precept run as an Azure DevOps test run, with each result linked to the Test Case work
/// item its scenario is tagged with.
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
/// </remarks>
public sealed class AzureDevOpsReporter : IPreceptReporter, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly PreceptAzureDevOpsSettings _settings;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly List<Pending> _pending = [];

    private int? _runId;
    private string? _runUrl;

    /// <summary>Creates the reporter with a client of its own.</summary>
    public AzureDevOpsReporter(PreceptAzureDevOpsSettings settings)
        : this(settings, client: null)
    {
    }

    /// <summary>Creates the reporter over a client you own — a proxy-aware one, or a fake in a test.</summary>
    public AzureDevOpsReporter(PreceptAzureDevOpsSettings settings, HttpClient? client)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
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

    /// <summary>The run Azure DevOps created, once it has, for anything that wants to link to it.</summary>
    public string? RunUrl => _runUrl;

    /// <inheritdoc />
    public async Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        Require(_settings.OrganizationUrl, "OrganizationUrl");
        Require(_settings.Project, "Project");
        Require(_settings.PersonalAccessToken, "PersonalAccessToken");

        Authenticate();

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
                comment = $"Precept run {run.RunId}, {run.TestCount} tests against '{run.Environment}'.",
            },
            cancellationToken).ConfigureAwait(false);

        _runId = created?.Id ?? throw new InvalidOperationException("Azure DevOps created a test run but returned no id.");
        _runUrl = created.WebAccessUrl;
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

        // A scenario tagged with two work items covers both, and Azure DevOps records coverage per
        // test case — so it is two results, not one result with a list.
        if (testCaseIds.Count == 0)
        {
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
                new { state = "Completed", completedDate = Timestamp(run.EndTime) },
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
    public static IReadOnlyList<int> TestCaseIds(IEnumerable<string> categories, string prefix)
    {
        ArgumentNullException.ThrowIfNull(categories);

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

    /// <summary>Maps a Precept verdict onto the outcomes Azure DevOps records.</summary>
    public static string Outcome(PreceptOutcome outcome) => outcome switch
    {
        PreceptOutcome.Passed => "Passed",
        PreceptOutcome.Failed => "Failed",
        PreceptOutcome.Skipped => "NotExecuted",
        _ => "Inconclusive",
    };

    private IReadOnlyList<int> TestCaseIds(PreceptTestReport test) =>
        TestCaseIds(test.Categories, _settings.TestCaseTagPrefix);

    private async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (_pending.Count == 0)
        {
            return;
        }

        var batch = _pending.ToArray();
        _pending.Clear();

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
            testCase = pending.TestCaseId is { } id ? new { id = id.ToString(CultureInfo.InvariantCulture) } : null,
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

    /// <summary>One result waiting to be sent: the test, and the work item it is filed against.</summary>
    private readonly record struct Pending(PreceptTestReport Test, int? TestCaseId);

    private sealed record TestRunCreated(int Id, string? WebAccessUrl);

    private sealed record ResultList(TestResultCreated[]? Value);

    private sealed record TestResultCreated(int Id);
}
