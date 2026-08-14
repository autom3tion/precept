using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Precept.Reporting.ReportPortal;

/// <summary>
/// The handful of ReportPortal endpoints a test run needs, over <see cref="HttpClient"/>.
/// </summary>
/// <remarks>
/// Written against the documented REST API rather than taken from ReportPortal's own client
/// package: five calls do not justify a dependency whose version has to track the server's, and
/// the whole surface is visible here when a deployment answers something unexpected.
/// </remarks>
internal sealed class ReportPortalClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly string _project;

    public ReportPortalClient(PreceptReportPortalSettings settings, HttpClient? client = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        _project = settings.Project!;
        _ownsClient = client is null;
        _client = client ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, settings.TimeoutSeconds)),
        };

        if (_client.BaseAddress is null && !string.IsNullOrWhiteSpace(settings.Endpoint))
        {
            _client.BaseAddress = new Uri(settings.Endpoint.TrimEnd('/') + "/", UriKind.Absolute);
        }

        if (_client.DefaultRequestHeaders.Authorization is null && !string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        }
    }

    /// <summary>ReportPortal wants milliseconds and a <c>Z</c>; it rejects the offset that <c>O</c> writes.</summary>
    public static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    /// <summary>Starts a launch and returns its UUID.</summary>
    public async Task<string> StartLaunchAsync(object request, CancellationToken cancellationToken) =>
        await PostForIdAsync($"api/v1/{_project}/launch", request, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// The launch's numeric id, which is what its page on the dashboard is addressed by — or
    /// <see langword="null"/> when this deployment will not say.
    /// </summary>
    /// <remarks>
    /// A launch is created and reported against by UUID, and the id the UI uses is a different
    /// number that only this call answers. It returns null rather than throwing on any refusal: the
    /// id buys a link on somebody else's card, and a run that has just opened its launch
    /// successfully must not be failed over a nicety.
    /// </remarks>
    public async Task<long?> GetLaunchIdAsync(string launchUuid, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _client
                .GetAsync($"api/v1/{_project}/launch/uuid/{launchUuid}", cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var launch = await response.Content
                .ReadFromJsonAsync<LaunchResource>(Json, cancellationToken)
                .ConfigureAwait(false);

            return launch?.Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Finishes the launch. Everything under it must already be finished.</summary>
    public Task FinishLaunchAsync(string launchUuid, object request, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Put, $"api/v1/{_project}/launch/{launchUuid}/finish", request, cancellationToken);

    /// <summary>Starts a test item, nested under <paramref name="parentUuid"/> when there is one.</summary>
    public async Task<string> StartItemAsync(string? parentUuid, object request, CancellationToken cancellationToken) =>
        await PostForIdAsync(
            parentUuid is null ? $"api/v1/{_project}/item" : $"api/v1/{_project}/item/{parentUuid}",
            request,
            cancellationToken).ConfigureAwait(false);

    /// <summary>Finishes a test item with its verdict.</summary>
    public Task FinishItemAsync(string itemUuid, object request, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Put, $"api/v1/{_project}/item/{itemUuid}", request, cancellationToken);

    /// <summary>
    /// Sends a batch of log entries, with the files any of them name.
    /// </summary>
    /// <remarks>
    /// Always <c>multipart/form-data</c>, attachments or not: a <c>json_request_part</c> holding the
    /// entries and one <c>file</c> part per attachment. The batch and the single-entry endpoint share
    /// a path, and it is the content type that tells them apart — <c>POST …/log</c> as plain JSON
    /// takes one entry <em>object</em> and answers a JSON array with 400, which is what silently cost
    /// every test its log. The part names are fixed by the server, and an entry whose
    /// <c>file.name</c> does not match a part's filename is stored without its attachment.
    /// </remarks>
    public async Task LogAsync(
        IReadOnlyList<object> entries,
        IReadOnlyList<ReportPortalFile> files,
        CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return;
        }

        using var form = new MultipartFormDataContent();

        var json = new StringContent(JsonSerializer.Serialize(entries, Json));
        json.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        form.Add(json, "json_request_part");

        foreach (var file in files)
        {
            var content = new ByteArrayContent(file.Content);
            content.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType);
            form.Add(content, "file", file.Name);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/v1/{_project}/log") { Content = form };
        using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    private async Task<string> PostForIdAsync(string path, object request, CancellationToken cancellationToken)
    {
        using var response = await _client.PostAsJsonAsync(path, request, Json, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var created = await response.Content.ReadFromJsonAsync<EntryCreated>(Json, cancellationToken).ConfigureAwait(false);

        return created?.Id
            ?? throw new InvalidOperationException($"ReportPortal accepted POST {path} but returned no id.");
    }

    private async Task SendAsync(HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body, options: Json),
        };

        using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fails with what ReportPortal actually said. Its errors are the useful part — a wrong project
    /// name, an expired key, an item finished twice all come back as a specific message that the
    /// status code alone does not carry.
    /// </summary>
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (body.Length > 500)
        {
            body = body[..500] + "…";
        }

        throw new InvalidOperationException(
            $"ReportPortal answered {(int)response.StatusCode} {response.ReasonPhrase} to " +
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath}. {body}");
    }

    private sealed record EntryCreated(string? Id);

    private sealed record LaunchResource(long? Id);
}

/// <summary>A file on its way up as the attachment of a log entry.</summary>
/// <param name="Name">File name, matching the entry's <c>file.name</c>.</param>
/// <param name="Content">The bytes.</param>
/// <param name="ContentType">Media type the dashboard renders it as.</param>
internal sealed record ReportPortalFile(string Name, byte[] Content, string ContentType);
