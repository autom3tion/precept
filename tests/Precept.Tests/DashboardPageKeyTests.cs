using System.Net;
using System.Net.WebSockets;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard page key")]
[TestCategory("unit")]
public class DashboardPageKeyTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-key").FullName, "dashboard.json");

    [Test("The link with the key sets the cookie and comes back without the key in the address")]
    public async Task KeyBecomesCookie()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        var response = await http.GetAsync(server.Address.PageUrlWithKey);

        Check.Equal(HttpStatusCode.Redirect, response.StatusCode, "redirected");
        Check.Equal("/", response.Headers.Location!.OriginalString, "to the page without the key");
        var cookie = string.Join(";", response.Headers.GetValues("Set-Cookie"));
        Check.Contains("precept_dashboard=", cookie, "the cookie is set");
        Check.Contains("httponly", cookie.ToLowerInvariant(), "out of scripts' reach");
        Check.Contains("samesite=strict", cookie.ToLowerInvariant(), "and never sent by another site");
    }

    [Test("Without the key, the page socket and the api are refused")]
    public async Task NoKeyNoAccess()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Address.Port}");

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Address.Port}/ui"), CancellationToken.None),
            "another user on this machine cannot start anything");

        using var http = new HttpClient();
        var api = await http.GetAsync($"{server.Address.PageUrl}api/sessions");
        Check.Equal(HttpStatusCode.Unauthorized, api.StatusCode, "nor read the runs");

        var page = await http.GetStringAsync(server.Address.PageUrl);
        Check.Contains("Open the link", page, "the page says how to get in");
    }

    [Test("With the cookie, the page socket opens")]
    public async Task CookieOpensSocket()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);

        using var page = await DashboardTestPage.OpenAsync(server);

        Check.Equal(WebSocketState.Open, page.State, "the page is in");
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
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Address.Port}");

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Address.Port}/ui/"), CancellationToken.None),
            "routing folding /ui/ onto /ui must not fold away the cookie check too");
    }

    [Test("An unlisted path is refused without the cookie, whatever it is called")]
    public async Task UnlistedPathIsRefused()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();

        var madeUp = await http.GetAsync($"{server.Address.PageUrl}anything");
        Check.Equal(HttpStatusCode.Unauthorized, madeUp.StatusCode, "a route nobody declared public is still private");

        var almostApi = await http.GetAsync($"{server.Address.PageUrl}api2");
        Check.Equal(HttpStatusCode.Unauthorized, almostApi.StatusCode, "a near miss on a real route is not the real route");
    }

    [Test("A wrong key is not exchanged for a cookie")]
    public async Task WrongKeyIsNotExchanged()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

        var response = await http.GetAsync($"http://127.0.0.1:{server.Address.Port}/?key=guessed");

        Check.Equal(HttpStatusCode.OK, response.StatusCode, "no redirect for a key that does not match");
        Check.False(response.Headers.Contains("Set-Cookie"), "and no cookie is set for it");
        var body = await response.Content.ReadAsStringAsync();
        Check.Contains("Open the link", body, "the locked page is served instead");
    }

    [Test("The locked page carries the same protective headers as every other asset")]
    public async Task LockedPageCarriesHeaders()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();

        var response = await http.GetAsync(server.Address.PageUrl);

        Check.True(response.Headers.TryGetValues("Content-Security-Policy", out _), "CSP applies before the cookie exists too");
        Check.True(response.Headers.TryGetValues("X-Content-Type-Options", out var sniff), "nosniff too");
        Check.Contains("nosniff", string.Join(",", sniff!), "specifically nosniff");
    }
}
