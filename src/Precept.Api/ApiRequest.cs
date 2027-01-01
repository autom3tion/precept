namespace Precept.Api;

/// <summary>
/// A request under construction. Every method returns the same instance, so calls chain, and
/// nothing is sent until <see cref="SendAsync"/> is awaited.
/// </summary>
/// <example>
/// <code>
/// var response = await Rest.Post("/orders")
///     .WithHeader("X-Tenant", "acme")
///     .WithJsonBody(new { sku = "ABC", quantity = 2 })
///     .SendAsync();
///
/// response.ShouldHaveStatus(HttpStatusCode.Created);
/// </code>
/// </example>
public sealed class ApiRequest
{
    private readonly HttpClient _client;
    private readonly PreceptApiSettings _settings;
    private readonly HttpMethod _method;
    private readonly string _path;
    private readonly Dictionary<string, string> _headers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<KeyValuePair<string, string>> _query = [];

    // Built anew for each send, because sending a message disposes its content with it.
    private Func<HttpContent>? _content;
    private string? _bodyForLog;

    internal ApiRequest(HttpClient client, PreceptApiSettings settings, HttpMethod method, string path)
    {
        _client = client;
        _settings = settings;
        _method = method;
        _path = path;
    }

    /// <summary>Adds or replaces a request header. A <c>Content-Type</c> replaces the one the body came with.</summary>
    public ApiRequest WithHeader(string name, string value)
    {
        _headers[name] = value;
        return this;
    }

    /// <summary>Adds a bearer token to the <c>Authorization</c> header.</summary>
    public ApiRequest WithBearerToken(string token) => WithHeader("Authorization", $"Bearer {token}");

    /// <summary>Appends a query string parameter. Values are URL-encoded.</summary>
    public ApiRequest WithQuery(string name, string value)
    {
        _query.Add(new KeyValuePair<string, string>(name, value));
        return this;
    }

    /// <summary>Serializes <paramref name="body"/> as JSON and sends it as the request body.</summary>
    public ApiRequest WithJsonBody<T>(T body, JsonSerializerOptions? options = null)
    {
        var json = JsonSerializer.Serialize(body, options ?? ApiJson.Options);
        _bodyForLog = json;
        _content = () => new StringContent(json, Encoding.UTF8, "application/json");
        return this;
    }

    /// <summary>
    /// Serializes <paramref name="body"/> as XML with its data contract and sends it as
    /// <c>application/xml</c>.
    /// </summary>
    /// <param name="body">The value to write. A <c>[DataContract]</c> type, or any type
    /// <see cref="DataContractSerializer"/> accepts.</param>
    /// <param name="settings">The serializer's own settings — a root name, known types, a
    /// surrogate — passed through untouched.</param>
    /// <remarks>
    /// The data contract decides the XML: its <c>Namespace</c> replaces the serializer's default of
    /// <c>http://schemas.datacontract.org/2004/07/…</c>, and members are written in <c>Order</c>
    /// where one is given and alphabetically where none is. An API whose schema uses XML attributes
    /// is outside what a data contract can express; write that body with <see cref="WithBody"/>.
    /// </remarks>
    public ApiRequest WithXmlBody<T>(T body, DataContractSerializerSettings? settings = null)
    {
        var serializer = settings is null
            ? new DataContractSerializer(typeof(T))
            : new DataContractSerializer(typeof(T), settings);

        using var stream = new MemoryStream();
        serializer.WriteObject(stream, body);
        stream.Position = 0;

        // Read back through a reader rather than decoding the bytes, so a byte order mark the
        // writer chose to emit is not carried into the body as a character.
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var xml = reader.ReadToEnd();

        _bodyForLog = xml;
        _content = () => new StringContent(xml, Encoding.UTF8, "application/xml");
        return this;
    }

    /// <summary>Sends <paramref name="body"/> verbatim with the given content type.</summary>
    public ApiRequest WithBody(string body, string contentType = "text/plain")
    {
        // Parsed here, so that a content type that is not one fails on the line that wrote it.
        var mediaType = new MediaTypeHeaderValue(contentType, Encoding.UTF8.WebName);

        _bodyForLog = body;
        _content = () => new StringContent(body, mediaType);
        return this;
    }

    /// <summary>Sends the values as an <c>application/x-www-form-urlencoded</c> body.</summary>
    public ApiRequest WithFormBody(IEnumerable<KeyValuePair<string, string>> values)
    {
        var list = values.ToList();
        _bodyForLog = string.Join("&", list.Select(p => $"{p.Key}={p.Value}"));
        _content = () => new FormUrlEncodedContent(list);
        return this;
    }

    /// <summary>Sends the request and reads the full response.</summary>
    public async Task<ApiResponse> SendAsync(CancellationToken cancellationToken = default)
    {
        var test = PreceptTestContext.Current;
        var token = cancellationToken == default && test is not null ? test.CancellationToken : cancellationToken;

        using var message = new HttpRequestMessage(_method, BuildUri()) { Content = _content?.Invoke() };

        foreach (var (name, value) in _headers)
        {
            if (!message.Headers.TryAddWithoutValidation(name, value))
            {
                message.Content ??= new StringContent(string.Empty);

                // The content comes with a Content-Type of its own, and adding to it sends both. Asked
                // through NonValidated, which answers for a name content cannot carry instead of throwing.
                if (message.Content.Headers.NonValidated.Contains(name))
                {
                    message.Content.Headers.Remove(name);
                }

                message.Content.Headers.TryAddWithoutValidation(name, value);
            }
        }

        var stopwatch = Stopwatch.StartNew();
        using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        stopwatch.Stop();

        var result = new ApiResponse(
            response.StatusCode,
            body,
            response.Headers.Concat(response.Content.Headers).ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase),
            stopwatch.Elapsed,
            message.RequestUri!,
            _method,
            XmlNamespaces());

        LogExchange(test, message.RequestUri!, result);
        return result;
    }

    private void LogExchange(PreceptTestContext? test, Uri uri, ApiResponse response)
    {
        // The bodies go with the line rather than on their own: a body logged under no request
        // would not say which call it was the answer to.
        if (test is null || !_settings.LogRequests)
        {
            return;
        }

        test.Log($"{_method} {uri} -> {(int)response.StatusCode} in {response.Duration.TotalMilliseconds:F0} ms");

        if (!_settings.LogPayloads)
        {
            return;
        }

        if (!string.IsNullOrEmpty(_bodyForLog))
        {
            test.Log($"  request body: {Truncate(_bodyForLog)}");
        }

        if (!string.IsNullOrEmpty(response.Body))
        {
            test.Log($"  response body: {Truncate(response.Body)}");
        }
    }

    private XmlNamespaceManager XmlNamespaces()
    {
        var namespaces = new XmlNamespaceManager(new NameTable());

        foreach (var (prefix, uri) in _settings.XmlNamespaces)
        {
            namespaces.AddNamespace(prefix, uri);
        }

        return namespaces;
    }

    private static string Truncate(string value, int max = 4000) =>
        value.Length <= max ? value : value[..max] + $"... ({value.Length - max} more characters)";

    private Uri BuildUri()
    {
        var path = _path;

        if (_query.Count > 0)
        {
            var query = string.Join("&", _query.Select(p =>
                $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
            path += path.Contains('?') ? "&" + query : "?" + query;
        }

        // A rooted path like "/users/1" parses as an absolute file:// URI on Unix, so an absolute
        // URI only counts when it actually carries an HTTP scheme.
        if (Uri.TryCreate(path, UriKind.Absolute, out var absolute) &&
            (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps))
        {
            return absolute;
        }

        if (_client.BaseAddress is null)
        {
            throw new InvalidOperationException(
                $"'{path}' is a relative path but no base URL is configured. Set Api.BaseUrl in precept.json.");
        }

        // Trim the leading slash so the path resolves under the base address's path rather than
        // replacing it: base "http://host/v1/" + "users" -> "http://host/v1/users".
        return new Uri(_client.BaseAddress, path.TrimStart('/'));
    }
}

/// <summary>Shared JSON settings, matching the conventions most web APIs use.</summary>
internal static class ApiJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };
}
