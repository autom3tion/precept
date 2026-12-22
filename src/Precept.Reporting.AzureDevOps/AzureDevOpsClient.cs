namespace Precept.Reporting.AzureDevOps;

/// <summary>
/// The Azure DevOps REST API as this reporter speaks it: addresses, signing in, JSON, and an error
/// that says what the service answered.
/// </summary>
/// <remarks>It never disposes the <see cref="HttpClient"/>, which may be the caller's.</remarks>
internal sealed class AzureDevOpsClient(HttpClient client, PreceptAzureDevOpsSettings settings)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// A personal access token goes up as HTTP basic auth with an empty user name, which is how
    /// every Azure DevOps REST client authenticates.
    /// </summary>
    public void Authenticate()
    {
        if (client.DefaultRequestHeaders.Authorization is not null)
        {
            return;
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($":{settings.PersonalAccessToken}")));
    }

    /// <summary>An address inside the project the run is filed in.</summary>
    public string Url(string path, string? apiVersion = null) =>
        $"{settings.OrganizationUrl!.TrimEnd('/')}/{settings.Project}/_apis/{path}" +
        $"?api-version={apiVersion ?? settings.ApiVersion}";

    /// <summary>An address of the organization's, outside any project.</summary>
    public string OrganizationUrl(string path, string apiVersion) =>
        $"{settings.OrganizationUrl!.TrimEnd('/')}/_apis/{path}?api-version={apiVersion}";

    /// <summary>The bare answer, refusals included: some callers can do without what they asked for.</summary>
    public Task<HttpResponseMessage> GetAsync(string url, CancellationToken cancellationToken) =>
        client.GetAsync(url, cancellationToken);

    public async Task<T?> PostAsync<T>(string url, object body, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(url, body, Json, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        return await ReadAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task PostAsync(string url, object body, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync(url, body, Json, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public async Task PatchAsync(string url, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = JsonContent.Create(body, options: Json),
        };

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    public static Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken) =>
        response.Content.ReadFromJsonAsync<T>(Json, cancellationToken);

    /// <summary>
    /// Fails with what Azure DevOps said. Its 401 for a token missing test-management scope arrives
    /// as an HTML sign-in page rather than as JSON, so the body is worth having even when it is not
    /// a message.
    /// </summary>
    public static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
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

    public static string? Shorten(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength), "…");
    }
}
