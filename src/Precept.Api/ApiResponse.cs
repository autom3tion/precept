using System.Globalization;
using System.Net;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;

namespace Precept.Api;

/// <summary>
/// A completed HTTP exchange. The body is already read, so it can be inspected repeatedly without
/// worrying about a consumed stream.
/// </summary>
public sealed class ApiResponse
{
    private readonly IXmlNamespaceResolver _xmlNamespaces;

    internal ApiResponse(
        HttpStatusCode statusCode,
        string body,
        IReadOnlyDictionary<string, string> headers,
        TimeSpan duration,
        Uri requestUri,
        HttpMethod requestMethod,
        IXmlNamespaceResolver? xmlNamespaces = null)
    {
        StatusCode = statusCode;
        Body = body;
        Headers = headers;
        Duration = duration;
        RequestUri = requestUri;
        RequestMethod = requestMethod;
        _xmlNamespaces = xmlNamespaces ?? new XmlNamespaceManager(new NameTable());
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

    /// <summary>
    /// Reads a single value out of the body by JSON path-like property navigation. A path that
    /// leads nowhere is <see langword="null"/>; a body that is not JSON at all is a failure, since
    /// that is a different mistake and one the path cannot be blamed for.
    /// </summary>
    /// <param name="path">Dotted property path, for example <c>data.customer.id</c>.</param>
    /// <exception cref="PreceptAssertionException">The body is not valid JSON.</exception>
    public JsonElement? JsonAt(string path)
    {
        using var document = Parse();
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

    /// <summary>Deserializes the body as XML with <typeparamref name="T"/>'s data contract.</summary>
    /// <param name="settings">The serializer's own settings, passed through untouched.</param>
    /// <exception cref="PreceptAssertionException">The body is not XML, or not the XML the contract describes.</exception>
    /// <remarks>
    /// The contract is read as strictly as it is written: the root must carry the contract's name
    /// and namespace, and members arrive in contract order — one out of order is skipped by the
    /// serializer and left at its default, with no error. The first is reported here; the second
    /// is the reason a contract's <c>Order</c> has to follow the service's schema.
    /// </remarks>
    public T Xml<T>(DataContractSerializerSettings? settings = null)
    {
        var serializer = settings is null
            ? new DataContractSerializer(typeof(T))
            : new DataContractSerializer(typeof(T), settings);

        try
        {
            using var reader = XmlReader.Create(new StringReader(Body));

            return (T)(serializer.ReadObject(reader)
                ?? throw new PreceptAssertionException($"{Describe()} returned a nil element where a {typeof(T).Name} was expected."));
        }
        catch (XmlException ex)
        {
            throw NotXml(ex);
        }
        catch (SerializationException ex) when (ex.InnerException is XmlException parse)
        {
            // The serializer reports a body that is not XML at all as its own failure, with the
            // parser's underneath. That is the same mistake XmlAt reports — a gateway's HTML page,
            // an empty 204 — and it should read the same and blame nothing about the contract.
            throw NotXml(parse);
        }
        catch (SerializationException ex)
        {
            throw new PreceptAssertionException(
                $"{Describe()} did not return valid XML for {typeof(T).Name}: {ex.Message}{Environment.NewLine}Body: {Body}", ex);
        }
    }

    /// <summary>
    /// Reads a single value out of an XML body by XPath: the text of the first element or
    /// attribute the path selects, or what an XPath function such as <c>count()</c> returns, as
    /// text. A path that selects nothing is <see langword="null"/>; a body that is not XML at all
    /// is a failure, since that is a different mistake and one the path cannot be blamed for.
    /// </summary>
    /// <param name="xpath">An XPath 1.0 expression, for example <c>/s:order/s:status</c> or
    /// <c>/s:order/@number</c>. Prefixes resolve through <c>Api:XmlNamespaces</c>.</param>
    /// <exception cref="PreceptAssertionException">The body is not valid XML, or the path could not be evaluated.</exception>
    public string? XmlAt(string xpath)
    {
        ArgumentNullException.ThrowIfNull(xpath);

        var document = ParseXml();
        object result;

        try
        {
            result = document.XPathEvaluate(xpath, _xmlNamespaces);
        }
        catch (XPathException ex)
        {
            throw new PreceptAssertionException(
                $"{Describe()}: the XPath '{xpath}' could not be evaluated: {ex.Message} " +
                "A namespace prefix must be declared in Api:XmlNamespaces before a path can use it.", ex);
        }

        return result switch
        {
            IEnumerable<object> nodes => nodes.FirstOrDefault() switch
            {
                null => null,
                XElement element => element.Value,
                XAttribute attribute => attribute.Value,
                XText text => text.Value,
                var node => node.ToString(),
            },
            double number => number.ToString(CultureInfo.InvariantCulture),
            bool truth => truth ? "true" : "false",
            _ => result.ToString(),
        };
    }

    /// <summary>
    /// Parsing, with the exchange attached to the failure. The same wrapping <see cref="Json{T}"/>
    /// does: a gateway's HTML error page or an empty 204 is the commonest reason a JSON read fails,
    /// and a raw <see cref="JsonException"/> says only that the input was not JSON — never which
    /// call produced it or what it actually said.
    /// </summary>
    private JsonDocument Parse()
    {
        try
        {
            return JsonDocument.Parse(Body);
        }
        catch (JsonException ex)
        {
            throw new PreceptAssertionException(
                $"{Describe()} did not return valid JSON: {ex.Message}{Environment.NewLine}Body: {Body}", ex);
        }
    }

    private XDocument ParseXml()
    {
        try
        {
            return XDocument.Parse(Body);
        }
        catch (XmlException ex)
        {
            throw NotXml(ex);
        }
    }

    private PreceptAssertionException NotXml(XmlException ex) =>
        new($"{Describe()} did not return valid XML: {ex.Message}{Environment.NewLine}Body: {Body}", ex);

    private string Describe() => $"{RequestMethod} {RequestUri}";
}
