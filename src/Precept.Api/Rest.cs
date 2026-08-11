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
    public ApiClientFactory(PreceptSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Settings = settings.Api;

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

    /// <summary>The API section of the run's settings.</summary>
    public PreceptApiSettings Settings { get; }

    /// <inheritdoc />
    public void Dispose() => Client.Dispose();
}

/// <summary>Registers the API module.</summary>
public static class PreceptApiServiceCollectionExtensions
{
    /// <summary>
    /// Adds HTTP API testing. Call this from your <see cref="IPreceptStartup"/>.
    /// </summary>
    public static IServiceCollection AddPreceptApi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<ApiClientFactory>();
        return services;
    }
}
