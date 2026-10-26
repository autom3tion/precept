using System.Net;
using System.Net.WebSockets;
using System.Text.RegularExpressions;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard page key")]
[TestCategory("unit")]
public class DashboardPageKeyTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-key").FullName, "dashboard.json");

    private static ClientWebSocket PageSocket(DashboardServer server)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Address.Port}");
        socket.Options.CollectHttpResponseDetails = true;
        return socket;
    }

    [Test("The page shell is public, and neither the bare link nor the keyed one sets a cookie")]
    public async Task ShellIsPublicAndCookieFree()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        foreach (var url in new[] { server.Address.PageUrl, server.Address.PageUrlWithKey })
        {
            var response = await http.GetAsync(url);

            Check.Equal(HttpStatusCode.OK, response.StatusCode, $"{url} is served, not redirected");
            Check.False(response.Headers.Contains("Set-Cookie"), "no cookie: one would reach every other port on 127.0.0.1");
            var body = await response.Content.ReadAsStringAsync();
            Check.Contains("_framework/blazor.webassembly.js", body, "the page's runtime is served, and the page reads the key itself");
            Check.False(body.Contains(server.Address.Key, StringComparison.Ordinal), "the key is never written into the page");
        }
    }

    // A file the shell names but the tool does not serve leaves the page half-built with nothing but
    // a console error, and a .wasm file served as anything but application/wasm stops the runtime.
    [Test("Every file the page loads is served without the key, under the page's policy")]
    public async Task PageAssetsArePublic()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();

        var page = await http.GetStringAsync(server.Address.PageUrl);
        var assets = Regex.Matches(page, "(?:src|href)=\"/?([^\"/][^\"]*)\"").Select(m => m.Groups[1].Value).ToArray();

        Check.Contains("_framework/blazor.webassembly.js", string.Join(" ", assets), "the runtime's loader is among them");
        foreach (var asset in assets)
        {
            var response = await http.GetAsync($"{server.Address.PageUrl}{asset}");
            Check.Equal(HttpStatusCode.OK, response.StatusCode, $"/{asset} is public and embedded");
            Check.Contains("'wasm-unsafe-eval'", string.Join(" ", response.Headers.GetValues("Content-Security-Policy")), $"/{asset} carries the policy .NET can run under");
        }

        // The runtime's own files are named by dotnet.js, not by the shell; one of them stands for the rest.
        var loader = await http.GetStringAsync($"{server.Address.PageUrl}_framework/dotnet.js");
        var wasm = Regex.Match(loader, "dotnet\\.native\\.[a-z0-9]+\\.wasm").Value;
        Check.True(wasm.Length > 0, "dotnet.js names the runtime's WebAssembly");
        var runtime = await http.GetAsync($"{server.Address.PageUrl}_framework/{wasm}");
        Check.Equal(HttpStatusCode.OK, runtime.StatusCode, "which is served without the key");
        Check.Equal("application/wasm", runtime.Content.Headers.ContentType?.MediaType, "as WebAssembly, the only type the browser compiles");

        Check.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync($"{server.Address.PageUrl}_framework/nothing.wasm")).StatusCode, "a path that is no file needs the key like any other");
    }

    // Asserted whole, not by fragment: MudBlazor needs inline styles, and the day that was allowed is
    // the day a second relaxation could ride along unnoticed. script-src is the line that matters.
    [Test("The page's policy allows inline styles and no script but its own")]
    public async Task PagePolicyIsExact()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();

        var response = await http.GetAsync(server.Address.PageUrl);

        Check.Equal(
            "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'",
            string.Join(";", response.Headers.GetValues("Content-Security-Policy")),
            "the page's policy, whole");
    }

    [Test("Without the key, the page socket and the api are refused with 401")]
    public async Task NoKeyNoAccess()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var socket = PageSocket(server);

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Address.Port}/ui"), CancellationToken.None),
            "another user on this machine cannot start anything");
        Check.Equal(HttpStatusCode.Unauthorized, socket.HttpStatusCode, "refused before the upgrade");

        using var http = new HttpClient();
        Check.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync($"{server.Address.PageUrl}api/sessions")).StatusCode, "nor read the runs");
        Check.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync($"{server.Address.PageUrl}api/key")).StatusCode, "nor pass the page's key check");
    }

    [Test("A key that is not this dashboard's is refused on the socket, and the page's check says so")]
    public async Task WrongKeyIsRefused()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var socket = PageSocket(server);

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(DashboardTestPage.UiUri(server, key: "an-older-dashboards-key"), CancellationToken.None),
            "a page holding a restarted dashboard's old key is not let in");
        Check.Equal(HttpStatusCode.Unauthorized, socket.HttpStatusCode, "and is refused with 401");

        // The page cannot see a handshake's status, so this is what it asks to tell a refusal from a
        // dashboard that is down: 401 here, and it shows the locked message instead of retrying.
        using var wrong = new HttpClient();
        wrong.DefaultRequestHeaders.Add(PageKey.Header, "an-older-dashboards-key");
        Check.Equal(HttpStatusCode.Unauthorized, (await wrong.GetAsync($"{server.Address.PageUrl}api/key")).StatusCode, "the old key is refused");

        using var right = DashboardTestPage.Http(server);
        Check.Equal(HttpStatusCode.NoContent, (await right.GetAsync($"{server.Address.PageUrl}api/key")).StatusCode, "the current key is not");
    }

    [Test("With the key in its address, the page socket opens")]
    public async Task KeyOpensSocket()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);

        using var page = await DashboardTestPage.OpenAsync(server);

        Check.Equal(WebSocketState.Open, page.State, "the page is in");
    }

    [Test("The key in an address counts only on the page socket")]
    public async Task QueryKeyOnlyOnTheSocket()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();

        var response = await http.GetAsync($"{server.Address.PageUrl}api/sessions?key={server.Address.Key}");

        Check.Equal(HttpStatusCode.Unauthorized, response.StatusCode, "an api request presents it in a header, where history never keeps it");
    }

    [Test("Keys are compared whole, and an empty one never matches")]
    public void KeyComparison()
    {
        Check.True(PageKey.Matches("abc", "abc"), "the same key");
        Check.False(PageKey.Matches("abd", "abc"), "one character off");
        Check.False(PageKey.Matches("ab", "abc"), "a prefix");
        Check.False(PageKey.Matches("", ""), "an empty key presented to a dashboard with none");
        Check.False(PageKey.Matches(null, "abc"), "nothing presented");
    }

    [Test("The address file carries the key so a second start can print the full link")]
    public async Task AddressFileHasKey()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);

        Check.Equal(server.Address.Key, DashboardAddressFile.TryRead(file)!.Key, "the key is in the owner-only file");
        Check.True(server.Address.Key.Length >= 40, "and it is long enough not to be guessed");
    }

    [Test("A trailing slash on /ui does not skip the key check")]
    public async Task TrailingSlashOnUiIsRefused()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var socket = PageSocket(server);

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Address.Port}/ui/"), CancellationToken.None),
            "routing folding /ui/ onto /ui must not fold away the key check too");
    }

    [Test("An unlisted path is refused without the key, whatever it is called")]
    public async Task UnlistedPathIsRefused()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();

        var madeUp = await http.GetAsync($"{server.Address.PageUrl}anything");
        Check.Equal(HttpStatusCode.Unauthorized, madeUp.StatusCode, "a route nobody declared public is still private");

        var almostApi = await http.GetAsync($"{server.Address.PageUrl}api2");
        Check.Equal(HttpStatusCode.Unauthorized, almostApi.StatusCode, "a near miss on a real route is not the real route");
    }

    [Test("The page carries the same protective headers as every other asset, and sends no referrer")]
    public async Task PageCarriesHeaders()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();

        var response = await http.GetAsync(server.Address.PageUrlWithKey);

        Check.True(response.Headers.TryGetValues("Content-Security-Policy", out _), "CSP applies");
        Check.True(response.Headers.TryGetValues("X-Content-Type-Options", out var sniff), "nosniff too");
        Check.Contains("nosniff", string.Join(",", sniff!), "specifically nosniff");
        Check.True(response.Headers.TryGetValues("Referrer-Policy", out var referrer), "a referrer policy");
        Check.Equal("no-referrer", string.Join(",", referrer!), "the keyed address never leaves in a Referer");
    }

    [Test("The file the browser is opened on is owner-only, forwards to the keyed link, and goes with the dashboard")]
    public async Task OpenFileIsOwnerOnlyAndRemoved()
    {
        var file = TempFile();
        var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var open = server.OpenFile;

        Check.Equal(Path.Combine(Path.GetDirectoryName(file)!, "dashboard-open.html"), open, "beside the address file");
        var html = await File.ReadAllTextAsync(open);
        Check.Contains($"location.replace(\"{server.Address.PageUrlWithKey}\")", html, "it sends the browser on to the keyed link");
        if (!OperatingSystem.IsWindows())
        {
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(open), "readable by its owner only");
        }

        await server.DisposeAsync();

        Check.False(File.Exists(open), "deleted on shutdown");
    }

    [Test("A dashboard that stops leaves a newer dashboard's open file alone")]
    public async Task OpenFileOfANewerDashboardIsKept()
    {
        var file = TempFile();
        var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);

        // What a second dashboard, started with the same file, leaves behind it.
        var newer = new DashboardAddress(1, DashboardProtocol.Version, System.Environment.ProcessId + 1, "v", "newer-key");
        DashboardAddressFile.Write(file, newer);
        BrowserOpenFile.Write(server.OpenFile, newer);

        await server.DisposeAsync();

        Check.True(File.Exists(server.OpenFile), "the file is the newer dashboard's now");
        Check.Contains("newer-key", await File.ReadAllTextAsync(server.OpenFile), "and still says so");
    }
}
