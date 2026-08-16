using Microsoft.Extensions.DependencyInjection;

namespace Precept.Api;

/// <summary>
/// Starting point for HTTP calls in a test. Requests are built fluently and sent through a shared,
/// pooled <see cref="HttpClient"/>.
/// </summary>
public static class Rest
{
    /// <summary>Starts a GET request.</summary>
    public static ApiRequest Get(string path) => Create(HttpMethod.Get, path);

    /// <summary>Starts a POST request.</summary>
    public static ApiRequest Post(string path) => Create(HttpMethod.Post, path);

    /// <summary>Starts a PUT request.</summary>
    public static ApiRequest Put(string path) => Create(HttpMethod.Put, path);

    /// <summary>Starts a PATCH request.</summary>
    public static ApiRequest Patch(string path) => Create(HttpMethod.Patch, path);

    /// <summary>Starts a DELETE request.</summary>
    public static ApiRequest Delete(string path) => Create(HttpMethod.Delete, path);

    /// <summary>Starts a request with any method.</summary>
    public static ApiRequest Create(HttpMethod method, string path)
    {
        var test = PreceptTestContext.Current
            ?? throw new InvalidOperationException(
                "No test is running. Precept.Api can only be used from inside a test, step or scenario hook.");

        var factory = test.Services.GetService(typeof(ApiClientFactory)) as ApiClientFactory
            ?? throw new InvalidOperationException(
                "Precept.Api is not registered. Call services.AddPreceptApi() from your IPreceptStartup.");

        return new ApiRequest(factory.Client, factory.Settings, method, path);
    }
}

/// <summary>
/// Holds the run's single <see cref="HttpClient"/>. One client for the whole run is what keeps
/// connections pooled instead of exhausting sockets under load.
/// </summary>
public sealed class ApiClientFactory : IDisposable
{
    public ApiClientFactory(PreceptApiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Settings = settings;

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };

        Client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMilliseconds(Settings.TimeoutMilliseconds),
        };

        if (!string.IsNullOrWhiteSpace(Settings.BaseUrl))
        {
            // A trailing slash makes relative paths resolve under the base path rather than
            // replacing its last segment.
            var baseUrl = Settings.BaseUrl.EndsWith('/') ? Settings.BaseUrl : Settings.BaseUrl + "/";
            Client.BaseAddress = new Uri(baseUrl);
        }

        foreach (var (name, value) in Settings.DefaultHeaders)
        {
            Client.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
        }
    }

    /// <summary>The shared client.</summary>
    public HttpClient Client { get; }

    /// <summary>The settings this client was built with.</summary>
    public PreceptApiSettings Settings { get; }

    /// <inheritdoc />
    public void Dispose() => Client.Dispose();
}

/// <summary>Registers the API module.</summary>
public static class PreceptApiServiceCollectionExtensions
{
    /// <summary>
    /// Adds HTTP API testing, binding <see cref="PreceptApiSettings"/> from the <c>Api</c> section.
    /// Call this from your <see cref="IPreceptStartup"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">
    /// Optional overrides applied after the section is bound — a base address a startup only learns
    /// at run time, or a token read from a vault rather than committed to <c>precept.json</c>.
    /// </param>
    /// <example>
    /// <code>
    /// public void ConfigureServices(IServiceCollection services, PreceptSettings settings) =>
    ///     services.AddPreceptApi(api => api.DefaultHeaders["Authorization"] = Vault.Read("token"));
    /// </code>
    /// </example>
    public static IServiceCollection AddPreceptApi(
        this IServiceCollection services,
        Action<PreceptApiSettings>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddPreceptSettings<PreceptApiSettings>(configure: configure);
        services.AddSingleton<ApiClientFactory>();
        return services;
    }
}
