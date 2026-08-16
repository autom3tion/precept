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

    /// <summary>Attach full request and response bodies to the test log.</summary>
    public bool LogPayloads { get; set; } = true;
}
