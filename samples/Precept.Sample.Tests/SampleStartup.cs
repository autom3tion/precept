using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Precept.Api;
using Precept.Sample.Tests.Pages;
using Precept.Web;

namespace Precept.Sample.Tests;

/// <summary>
/// Wires up the sample project. A real suite would point <c>Api.BaseUrl</c> at a deployed service;
/// this one hosts a tiny stub so the sample runs anywhere with no external dependencies.
/// </summary>
public sealed class SampleStartup : IPreceptStartup
{
    private StubApi? _stub;

    public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    {
        // Started here rather than in BeforeRunAsync because the API client reads BaseUrl from
        // settings when it is first resolved, which can happen as soon as the first test runs.
        _stub = StubApi.Start();
        settings.Api.BaseUrl = _stub.BaseUrl;
        settings.Web.BaseUrl = _stub.BaseUrl;

        services.AddPreceptApi();
        services.AddPreceptWeb();
        services.AddSingleton(_stub);

        // Page objects. Registered here, they reach step definitions by constructor injection.
        // Scoped means one per scenario, so a page object may hold state for the scenario it serves.
        services.AddSingleton<IPageContext, PageContext>();
        services.AddScoped<SignInPage>();
    }

    public Task AfterRunAsync(IServiceProvider services)
    {
        _stub?.Dispose();
        return Task.CompletedTask;
    }
}

/// <summary>A minimal in-process HTTP service, enough to exercise the API module for real.</summary>
public sealed class StubApi : IDisposable
{
    private readonly HttpListener _listener;
    private readonly CancellationTokenSource _shutdown = new();

    private StubApi(HttpListener listener, string baseUrl)
    {
        _listener = listener;
        BaseUrl = baseUrl;
        _ = Task.Run(AcceptLoopAsync);
    }

    public string BaseUrl { get; }

    public static StubApi Start()
    {
        // Port 0 is not available through HttpListener, so probe upward for a free one.
        for (var port = 8181; port < 8281; port++)
        {
            var listener = new HttpListener();
            var prefix = $"http://localhost:{port}/";
            listener.Prefixes.Add(prefix);

            try
            {
                listener.Start();
                return new StubApi(listener, prefix);
            }
            catch (HttpListenerException)
            {
                listener.Close();
            }
        }

        throw new InvalidOperationException("Could not find a free port for the stub API between 8181 and 8280.");
    }

    private async Task AcceptLoopAsync()
    {
        while (!_shutdown.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception) when (_shutdown.IsCancellationRequested)
            {
                return;
            }
            catch (HttpListenerException)
            {
                return;
            }

            _ = Task.Run(() => RespondAsync(context));
        }
    }

    private static async Task RespondAsync(HttpListenerContext context)
    {
        var path = context.Request.Url?.AbsolutePath ?? "/";
        var (status, body, contentType) = Route(path, context.Request.HttpMethod);

        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;

        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        context.Response.Close();
    }

    private static (int Status, string Body, string ContentType) Route(string path, string method) => (path, method) switch
    {
        ("/health", "GET") => (200, """{"status":"healthy"}""", Json),
        ("/users/1", "GET") => (200, """{"id":1,"name":"Ada Lovelace","email":"ada@example.com"}""", Json),
        ("/users/999", "GET") => (404, """{"error":"User not found"}""", Json),
        ("/orders", "POST") => (201, """{"id":"ord-7","status":"created"}""", Json),
        ("/", "GET") => (200, LoginPage, Html),
        _ => (404, """{"error":"No such route"}""", Json),
    };

    private const string Json = "application/json";
    private const string Html = "text/html; charset=utf-8";

    /// <summary>
    /// A self-contained page with a form, so the web scenarios exercise real navigation, input and
    /// DOM assertions without needing anything on the network.
    /// </summary>
    private const string LoginPage = """
        <!doctype html>
        <html>
        <head><title>Precept Demo</title></head>
        <body>
          <h1 id="heading">Sign in</h1>
          <form id="login">
            <input id="username" name="username" placeholder="Username" />
            <input id="password" name="password" type="password" placeholder="Password" />
            <button id="submit" type="button">Sign in</button>
          </form>
          <p id="result"></p>
          <script>
            document.getElementById('submit').addEventListener('click', function () {
              var user = document.getElementById('username').value;
              var pass = document.getElementById('password').value;
              var result = document.getElementById('result');
              result.textContent = (user === 'ada' && pass === 'analytical')
                ? 'Welcome, ada!'
                : 'Invalid credentials';
            });
          </script>
        </body>
        </html>
        """;

    public void Dispose()
    {
        _shutdown.Cancel();
        try
        {
            _listener.Stop();
            _listener.Close();
        }
        catch (ObjectDisposedException)
        {
            // Already torn down.
        }

        _shutdown.Dispose();
    }
}
