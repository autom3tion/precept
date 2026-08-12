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

    private string Describe() => $"{RequestMethod} {RequestUri}";
}
