using System.Collections.Concurrent;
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
        var stub = _stub = StubApi.Start();

        // Each module binds its own section and takes overrides at registration. The callbacks run
        // when the settings are first resolved, not now, which is what lets them close over a port
        // this startup has only just learned. Captured through a local because the field is nullable
        // and a lambda carries none of the flow analysis that makes the field safe to read here.
        services.AddPreceptApi(api => api.BaseUrl = stub.BaseUrl);
        services.AddPreceptWeb(web => web.BaseUrl = stub.BaseUrl);
        services.AddSingleton(stub);

        // Test data: sets come from testdata.json, overlaid by testdata.{environment}.json. The
        // factory is what turns a template in that file into a record the service actually has —
        // and takes it away again when the scenario ends.
        services.AddPreceptTestData(data => data
            .AddToken("vin", context => $"{context.Argument ?? "VIN"}-{Random.Shared.Next(100_000, 999_999)}")
            .Pool<TestUser>("drivers", TimeSpan.FromSeconds(10))
            .Factory<Client>(
                create: async (_, client) =>
                {
                    var created = await Rest.Post("/clients").WithJsonBody(client).SendAsync();
                    await Assert.That(created).ToHaveStatusAsync(HttpStatusCode.Created);
                    return created.Json<Client>();
                },
                delete: async (_, client) =>
                {
                    var deleted = await Rest.Delete($"/clients/{client.Id}").SendAsync();
                    await Assert.That(deleted).ToHaveStatusAsync(HttpStatusCode.NoContent);
                }));

        // Page objects. Registered here, they reach step definitions by constructor injection.
        // Scoped means one per scenario, so a page object may hold state for the scenario it serves.
        // The PageContext they depend on comes from AddPreceptWeb, scoped the same way.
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
    private readonly ConcurrentDictionary<string, string> _clients = new(StringComparer.Ordinal);

    private int _nextClientId;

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

    private async Task RespondAsync(HttpListenerContext context)
    {
        var path = context.Request.Url?.AbsolutePath ?? "/";

        var requestBody = context.Request.HasEntityBody
            ? await new StreamReader(context.Request.InputStream, Encoding.UTF8).ReadToEndAsync().ConfigureAwait(false)
            : string.Empty;

        var (status, body, contentType) = Route(path, context.Request.HttpMethod, requestBody);

        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;

        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        context.Response.Close();
    }

    private (int Status, string Body, string ContentType) Route(string path, string method, string requestBody)
    {
        // Clients are a real little resource — created, read back and deleted — so the sample's test
        // data factory has something to create data in and clean up from.
        if (path == "/clients" && method == "POST")
        {
            var id = $"cl-{Interlocked.Increment(ref _nextClientId)}";
            var stored = requestBody.TrimEnd('}', ' ') + $",\"id\":\"{id}\"}}";

            _clients[id] = stored;
            return (201, stored, Json);
        }

        if (path.StartsWith("/clients/", StringComparison.Ordinal))
        {
            var id = path["/clients/".Length..];

            return (method, _clients.TryGetValue(id, out var stored)) switch
            {
                ("GET", true) => (200, stored!, Json),
                ("DELETE", true) => (204, _clients.TryRemove(id, out _) ? string.Empty : string.Empty, Json),
                _ => (404, """{"error":"No such client"}""", Json),
            };
        }

        return (path, method) switch
        {
            ("/health", "GET") => (200, """{"status":"healthy"}""", Json),
            ("/users/1", "GET") => (200, """{"id":1,"name":"Ada Lovelace","email":"ada@example.com"}""", Json),
            ("/users/999", "GET") => (404, """{"error":"User not found"}""", Json),
            ("/orders", "POST") => (201, """{"id":"ord-7","status":"created"}""", Json),
            ("/", "GET") => (200, LoginPage, Html),
            _ => (404, """{"error":"No such route"}""", Json),
        };
    }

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
            <label for="role">Role</label>
            <select id="role" name="role">
              <option value="viewer">Viewer</option>
              <option value="editor">Editor</option>
            </select>
            <label for="remember"><input id="remember" name="remember" type="checkbox" /> Remember me</label>
            <button id="submit" type="button">Sign in</button>
          </form>
          <p id="result"></p>
          <p id="preferences"></p>
          <script>
            function signIn() {
              var user = document.getElementById('username').value;
              var pass = document.getElementById('password').value;
              var result = document.getElementById('result');
              result.textContent = (user === 'ada' && pass === 'analytical')
                ? 'Welcome, ada!'
                : 'Invalid credentials';

              var role = document.getElementById('role').value;
              var remembered = document.getElementById('remember').checked;
              document.getElementById('preferences').textContent = remembered ? role + ', remembered' : role;
            }

            document.getElementById('submit').addEventListener('click', signIn);

            // Enter anywhere in the form submits it, which is what a keyboard-only sign-in relies on.
            document.getElementById('login').addEventListener('keydown', function (event) {
              if (event.key === 'Enter') {
                event.preventDefault();
                signIn();
              }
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
