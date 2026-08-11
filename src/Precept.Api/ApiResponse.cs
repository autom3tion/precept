using System.Net;
using System.Text.Json;

namespace Precept.Api;

/// <summary>
/// A completed HTTP exchange. The body is already read, so it can be inspected repeatedly without
/// worrying about a consumed stream.
/// </summary>
public sealed class ApiResponse
{
    internal ApiResponse(
        HttpStatusCode statusCode,
        string body,
        IReadOnlyDictionary<string, string> headers,
        TimeSpan duration,
        Uri requestUri,
        HttpMethod requestMethod)
    {
        StatusCode = statusCode;
        Body = body;
        Headers = headers;
        Duration = duration;
        RequestUri = requestUri;
        RequestMethod = requestMethod;
    }

    /// <summary>The response status code.</summary>
    public HttpStatusCode StatusCode { get; }

    /// <summary>The response body as text. Empty when the response had no body.</summary>
    public string Body { get; }

    /// <summary>Response and content headers, merged and matched case-insensitively.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>How long the request took, measured around the send.</summary>
    public TimeSpan Duration { get; }

    /// <summary>The absolute URI that was requested.</summary>
    public Uri RequestUri { get; }

    /// <summary>The HTTP method used.</summary>
    public HttpMethod RequestMethod { get; }

    /// <summary>True for any 2xx status.</summary>
    public bool IsSuccess => (int)StatusCode is >= 200 and < 300;

    /// <summary>Deserializes the body as JSON.</summary>
    /// <exception cref="PreceptAssertionException">The body is not valid JSON for <typeparamref name="T"/>.</exception>
    public T Json<T>(JsonSerializerOptions? options = null)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(Body, options ?? ApiJson.Options)
                ?? throw new PreceptAssertionException($"{Describe()} returned a JSON null where a {typeof(T).Name} was expected.");
        }
        catch (JsonException ex)
        {
            throw new PreceptAssertionException(
                $"{Describe()} did not return valid JSON for {typeof(T).Name}: {ex.Message}{Environment.NewLine}Body: {Body}", ex);
        }
    }

    /// <summary>Reads a single value out of the body by JSON path-like property navigation.</summary>
    /// <param name="path">Dotted property path, for example <c>data.customer.id</c>.</param>
    public JsonElement? JsonAt(string path)
    {
        using var document = JsonDocument.Parse(Body);
        var current = document.RootElement.Clone();

        foreach (var segment in path.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(segment, out var index))
            {
                if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength())
                {
                    return null;
                }

                current = current[index];
                continue;
            }

            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out var next))
            {
                return null;
            }

            current = next;
        }

        return current;
    }

    /// <summary>Asserts an exact status code.</summary>
    public ApiResponse ShouldHaveStatus(HttpStatusCode expected) =>
        StatusCode == expected
            ? this
            : throw new PreceptAssertionException(
                $"{Describe()} returned {(int)StatusCode} {StatusCode}, expected {(int)expected} {expected}.{BodyHint()}");

    /// <summary>Asserts any 2xx status.</summary>
    public ApiResponse ShouldBeSuccessful() =>
        IsSuccess
            ? this
            : throw new PreceptAssertionException(
                $"{Describe()} returned {(int)StatusCode} {StatusCode}, expected a 2xx status.{BodyHint()}");

    /// <summary>Asserts that a header is present, optionally with an exact value.</summary>
    public ApiResponse ShouldHaveHeader(string name, string? expectedValue = null)
    {
        if (!Headers.TryGetValue(name, out var actual))
        {
            throw new PreceptAssertionException(
                $"{Describe()} has no '{name}' header. Present headers: {string.Join(", ", Headers.Keys)}.");
        }

        if (expectedValue is not null && !string.Equals(actual, expectedValue, StringComparison.Ordinal))
        {
            throw new PreceptAssertionException(
                $"{Describe()} returned header '{name}' as '{actual}', expected '{expectedValue}'.");
        }

        return this;
    }

    /// <summary>Asserts that the body contains <paramref name="expected"/>.</summary>
    public ApiResponse ShouldContain(string expected) =>
        Body.Contains(expected, StringComparison.Ordinal)
            ? this
            : throw new PreceptAssertionException($"{Describe()} body does not contain '{expected}'.{BodyHint()}");

    /// <summary>Asserts that the value at <paramref name="path"/> equals <paramref name="expected"/>.</summary>
    public ApiResponse ShouldHaveJsonValue(string path, string expected)
    {
        var element = JsonAt(path)
            ?? throw new PreceptAssertionException($"{Describe()} body has no value at '{path}'.{BodyHint()}");

        var actual = element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : element.GetRawText();

        return string.Equals(actual, expected, StringComparison.Ordinal)
            ? this
            : throw new PreceptAssertionException($"{Describe()} body has '{actual}' at '{path}', expected '{expected}'.");
    }

    /// <summary>Asserts the request completed within <paramref name="maximum"/>.</summary>
    public ApiResponse ShouldRespondWithin(TimeSpan maximum) =>
        Duration <= maximum
            ? this
            : throw new PreceptAssertionException(
                $"{Describe()} took {Duration.TotalMilliseconds:F0} ms, expected at most {maximum.TotalMilliseconds:F0} ms.");

    private string Describe() => $"{RequestMethod} {RequestUri}";

    private string BodyHint() =>
        string.IsNullOrWhiteSpace(Body)
            ? string.Empty
            : $"{Environment.NewLine}Body: {(Body.Length > 2000 ? Body[..2000] + "..." : Body)}";
}
