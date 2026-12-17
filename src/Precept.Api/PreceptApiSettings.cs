namespace Precept.Api;

/// <summary>
/// HTTP API settings, bound from the <c>Api</c> section of <c>precept.json</c>.
/// </summary>
/// <remarks>
/// Registered by <see cref="PreceptApiServiceCollectionExtensions.AddPreceptApi"/>, so a project
/// that has not taken up the module has no API settings to configure and none to get wrong. Take it
/// by constructor injection to read the same values the module does.
/// </remarks>
/// <example>
/// <code>
/// {
///   "Api": { "BaseUrl": "https://api.staging.example.com", "TimeoutMilliseconds": 45000 }
/// }
/// </code>
/// </example>
public sealed class PreceptApiSettings
{
    /// <summary>Base address that relative request paths are resolved against.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Request timeout in milliseconds.</summary>
    public int TimeoutMilliseconds { get; set; } = 30_000;

    /// <summary>Headers sent with every request.</summary>
    public Dictionary<string, string> DefaultHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Write a line to the test log for every request: its method, address, status and duration.
    /// Off, nothing about a request is logged, its bodies included.
    /// </summary>
    public bool LogRequests { get; set; } = true;

    /// <summary>
    /// Attach full request and response bodies to the test log, under each request's line. Has no
    /// effect while <see cref="LogRequests"/> is off.
    /// </summary>
    public bool LogPayloads { get; set; } = true;

    /// <summary>
    /// Namespace prefixes an XPath may use when reading an XML response, prefix to namespace URI.
    /// </summary>
    /// <remarks>
    /// XPath has no default namespace and a data contract's XML is always in one, so until a prefix
    /// is declared here no path can select an element of it: <c>/order/sku</c> matches nothing in
    /// <c>&lt;order xmlns="urn:sales"&gt;</c>, and <c>/s:order/s:sku</c> does once <c>s</c> is
    /// declared. Prefixes are case-sensitive, as they are in the document.
    /// </remarks>
    /// <example>
    /// <code>
    /// { "Api": { "XmlNamespaces": { "s": "urn:sales" } } }
    /// </code>
    /// </example>
    public Dictionary<string, string> XmlNamespaces { get; set; } = new(StringComparer.Ordinal);
}
