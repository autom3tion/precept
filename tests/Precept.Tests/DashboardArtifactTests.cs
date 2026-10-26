using System.Net;
using System.Net.Http.Headers;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

/// <summary>The real tool, in process, serving files a real feed reported.</summary>
[TestSuite("Dashboard artifacts")]
[TestCategory("unit")]
public class DashboardArtifactTests
{
    private readonly List<DirectoryInfo> _dirs = [];

    private DirectoryInfo Dir()
    {
        var dir = Directory.CreateTempSubdirectory("precept-artifacts");
        _dirs.Add(dir);
        return dir;
    }

    [AfterTest]
    public void Cleanup()
    {
        foreach (var dir in _dirs)
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private string AddressFile() => Path.Combine(Dir().FullName, "dashboard.json");

    private string WriteFile(string name, byte[] content)
    {
        var path = Path.Combine(Dir().FullName, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>Streams one finished run whose only test reported <paramref name="artifacts"/>; returns its run id.</summary>
    private static async Task<string> RunAsync(DashboardServer server, params string[] artifacts)
    {
        var run = await TestRun.StartAsync(server);
        run.Feed.TestFinished(
            Report("a", PreceptOutcome.Failed) with { Artifacts = [.. artifacts.Select(p => new PreceptArtifact(p, "Screenshot"))] },
            1);
        await run.CompleteAsync();

        await Eventually.Until(
            () =>
            {
                lock (server.Store.Gate)
                {
                    return server.Store.Sessions.Any(s => s.Id == run.RunId && s.Status == SessionStatus.Finished);
                }
            },
            "the run finished");
        return run.RunId;
    }

    private static string Url(DashboardServer server, string run, string path) =>
        $"{server.Address.PageUrl}api/artifact?run={Uri.EscapeDataString(run)}&path={Uri.EscapeDataString(path)}";

    [Test("A file a run reported is served, typed by its extension and with headers that keep it inert")]
    public async Task ReportedFileIsServed()
    {
        byte[] content = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        var file = WriteFile("failure.png", content);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, file);
        using var http = DashboardTestPage.Http(server);

        var response = await http.GetAsync(Url(server, run, file));

        Check.Equal(HttpStatusCode.OK, response.StatusCode, "a reported file is served");
        Check.True((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(content), "byte for byte");
        Check.Equal("image/png", response.Content.Headers.ContentType?.MediaType, "typed by its extension");
        Check.Equal("nosniff", string.Join(",", response.Headers.GetValues("X-Content-Type-Options")), "the browser trusts that type");
        Check.Equal("sandbox", string.Join(",", response.Headers.GetValues("Content-Security-Policy")), "an HTML or SVG artifact runs no script here");
        Check.True(response.Headers.CacheControl?.NoStore == true, "never cached: the next run writes the same name");
    }

    [Test("A file the run did not report is refused, even beside one it did")]
    public async Task UnreportedFileIsRefused()
    {
        var reported = WriteFile("failure.png", [1]);
        var neighbour = Path.Combine(Path.GetDirectoryName(reported)!, "secret.txt");
        File.WriteAllText(neighbour, "not an artifact");
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, reported);
        using var http = DashboardTestPage.Http(server);

        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, run, neighbour))).StatusCode, "only reported paths are served");
    }

    [Test("A reported file spelled another way is refused: only the exact reported path opens")]
    public async Task OtherSpellingIsRefused()
    {
        var reported = WriteFile("failure.png", [1]);
        var dir = Path.GetDirectoryName(reported)!;
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        var detour = Path.Combine(dir, "sub", "..", "failure.png");
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, reported);
        using var http = DashboardTestPage.Http(server);

        Check.True(File.Exists(detour), "the detour does reach the file");
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, run, detour))).StatusCode, "a path is never normalized into a match");
        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url(server, run, reported))).StatusCode, "the reported spelling still works");
    }

    [Test("A file is served only under the run that reported it")]
    public async Task OtherRunIsRefused()
    {
        var file = WriteFile("failure.png", [1]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var reporter = await RunAsync(server, file);
        var other = await RunAsync(server);
        using var http = DashboardTestPage.Http(server);

        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, other, file))).StatusCode, "another run's allow-list does not count");
        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url(server, reporter, file))).StatusCode, "the reporting run's does");
    }

    [Test("An unknown run, and a reported file that was deleted, get 404")]
    public async Task UnknownRunAndDeletedFileAreNotFound()
    {
        var file = WriteFile("failure.png", [1]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, file);
        using var http = DashboardTestPage.Http(server);

        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, "no-such-run", file))).StatusCode, "an unknown run");
        File.Delete(file);
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, run, file))).StatusCode, "a deleted file");
    }

    [Test("A reported file that has since become a link is refused")]
    public async Task FileSwappedForALinkIsNotServed()
    {
        var file = WriteFile("failure.png", [1]);
        var secret = WriteFile("secret.txt", [2]);
        await using var server = await DashboardServer.StartAsync(0, AddressFile(), CancellationToken.None);
        var run = await RunAsync(server, file);
        using var http = DashboardTestPage.Http(server);

        File.Delete(file);
        File.CreateSymbolicLink(file, secret);

        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, run, file))).StatusCode, "the link is not followed to what it now names");
    }

    [Test("Without the key in its header the route is refused, and a key in the query does not count")]
    public async Task KeyIsRequired()
    {
        var file = WriteFile("failure.png", [1]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, file);
        using var bare = new HttpClient();

        Check.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync(Url(server, run, file))).StatusCode, "no key");
        var keyed = $"{Url(server, run, file)}&key={Uri.EscapeDataString(server.Address.Key)}";
        Check.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync(keyed)).StatusCode, "the query form is for the page socket only");
        using var http = DashboardTestPage.Http(server);
        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url(server, run, file))).StatusCode, "the header form works");
    }

    [Test("A range request gets only the range, so a long video can seek")]
    public async Task RangeIsHonoured()
    {
        var file = WriteFile("video.webm", [0, 1, 2, 3, 4, 5, 6, 7]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, file);
        using var http = DashboardTestPage.Http(server);
        using var request = new HttpRequestMessage(HttpMethod.Get, Url(server, run, file));
        request.Headers.Range = new RangeHeaderValue(2, 4);

        var response = await http.SendAsync(request);

        Check.Equal(HttpStatusCode.PartialContent, response.StatusCode, "206 for a range");
        Check.True((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(new byte[] { 2, 3, 4 }), "bytes 2 to 4 only");
    }

    [Test("A name with spaces, # and & and non-ASCII letters round-trips")]
    public async Task AwkwardNameRoundTrips()
    {
        var file = WriteFile("shot #1 & ü.png", [7]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, file);
        using var http = DashboardTestPage.Http(server);

        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url(server, run, file))).StatusCode, "escaped once by the page, matched as written");
    }

    private static async Task<Dictionary<string, string>> PagePolicyAsync(DashboardServer server)
    {
        using var http = new HttpClient();
        var response = await http.GetAsync(server.Address.PageUrl);
        var policy = string.Join(";", response.Headers.GetValues("Content-Security-Policy"));
        return policy.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(d => d.Split(' ')[0], d => d);
    }

    [Test("The page may play a video from a blob it made, and nothing else changes")]
    public async Task PagePolicyAllowsBlobMedia()
    {
        await using var server = await DashboardServer.StartAsync(0, AddressFile(), CancellationToken.None);

        var directives = await PagePolicyAsync(server);

        Check.Equal("media-src 'self' blob:", directives["media-src"], "a video plays from the blob the page fetched");
        Check.Equal("default-src 'self'", directives["default-src"], "everything else stays same-origin");
        Check.Equal("frame-ancestors 'none'", directives["frame-ancestors"], "and nothing frames the dashboard");
    }

    [Test("The page frames nothing: the trace viewer opens in a tab of its own")]
    public async Task PagePolicyFramesNothingElsewhere()
    {
        await using var server = await DashboardServer.StartAsync(0, AddressFile(), CancellationToken.None);

        var directives = await PagePolicyAsync(server);

        Check.False(directives.ContainsKey("frame-src"), "no frame-src widens default-src 'self'");
        Check.Equal("default-src 'self'", directives["default-src"], "frames fall back to same-origin");
    }

    private static string ViewerUrl(DashboardServer server, string pathAndQuery) =>
        $"http://127.0.0.1:{server.ViewerPort}{pathAndQuery}";

    private static async Task<HttpResponseMessage> IssueAsync(HttpClient http, DashboardServer server, string run, string path) =>
        await http.PostAsync($"{server.Address.PageUrl}api/trace?run={Uri.EscapeDataString(run)}&path={Uri.EscapeDataString(path)}", null);

    private static async Task<string> TraceUrlAsync(HttpClient http, DashboardServer server, string run, string path)
    {
        var response = await IssueAsync(http, server, run, path);
        Check.Equal(HttpStatusCode.OK, response.StatusCode, "a token is issued for a reported trace");
        using var json = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("url").GetString()!;
    }

    [Test("A reported trace gets a viewer URL on the viewer port, and that URL's trace is the file")]
    public async Task TraceTokenServesTheFile()
    {
        byte[] content = [0x50, 0x4B, 3, 4, 9, 9];
        var file = WriteFile("trace.zip", content);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, file);
        using var http = DashboardTestPage.Http(server);

        var url = new Uri(await TraceUrlAsync(http, server, run, file));

        Check.Equal(server.ViewerPort, url.Port, "the viewer has a port of its own");
        Check.True(server.ViewerPort != server.Address.Port, "not the dashboard's port");
        Check.Equal("/index.html", url.AbsolutePath, "the viewer's page");
        var trace = System.Web.HttpUtility.ParseQueryString(url.Query)["trace"]!;
        Check.True(trace.StartsWith("/t/", StringComparison.Ordinal), "the viewer fetches the trace from its own origin");
        using var bare = new HttpClient();
        var response = await bare.GetAsync(ViewerUrl(server, trace));
        Check.Equal(HttpStatusCode.OK, response.StatusCode, "the token needs no key: it is the key");
        Check.True((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(content), "byte for byte");
        Check.True(response.Headers.CacheControl?.NoStore == true, "never cached");
        Check.True((await bare.GetAsync($"{server.Address.PageUrl.TrimEnd('/')}{trace}")).StatusCode != HttpStatusCode.OK, "the dashboard port does not redeem tokens");
        Check.True((await http.GetAsync($"{server.Address.PageUrl.TrimEnd('/')}{trace}")).StatusCode != HttpStatusCode.OK, "not even with the key");
    }

    [Test("A token is issued only for a reported file, and only with the key")]
    public async Task TraceTokenNeedsAReportedFileAndTheKey()
    {
        var file = WriteFile("trace.zip", [1]);
        var neighbour = Path.Combine(Path.GetDirectoryName(file)!, "other.zip");
        File.WriteAllBytes(neighbour, [2]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, file);
        using var http = DashboardTestPage.Http(server);
        using var bare = new HttpClient();

        Check.Equal(HttpStatusCode.NotFound, (await IssueAsync(http, server, run, neighbour)).StatusCode, "an unreported file");
        Check.Equal(HttpStatusCode.NotFound, (await IssueAsync(http, server, "no-such-run", file)).StatusCode, "an unknown run");
        Check.Equal(HttpStatusCode.Unauthorized, (await IssueAsync(bare, server, run, file)).StatusCode, "no key");
        Check.Equal(HttpStatusCode.OK, (await IssueAsync(http, server, run, file)).StatusCode, "the reported file with the key");
        Check.Equal(HttpStatusCode.NotFound, (await bare.GetAsync(ViewerUrl(server, "/t/not-a-token"))).StatusCode, "an unknown token");
    }

    [Test("The viewer port serves Playwright's viewer, which nothing may frame")]
    public async Task ViewerPortServesTheViewer()
    {
        await using var server = await DashboardServer.StartAsync(0, AddressFile(), CancellationToken.None);
        using var bare = new HttpClient();

        foreach (var path in new[] { "/index.html", "/sw.bundle.js" })
        {
            var response = await bare.GetAsync(ViewerUrl(server, path));
            Check.Equal(HttpStatusCode.OK, response.StatusCode, $"{path} is embedded");
            var policy = string.Join(";", response.Headers.GetValues("Content-Security-Policy"));
            Check.Equal("frame-ancestors 'none'", policy, $"{path}: opened as a page of its own, never framed");
            Check.Equal("nosniff", string.Join(",", response.Headers.GetValues("X-Content-Type-Options")), $"{path}: nosniff");
            Check.Equal("no-referrer", string.Join(",", response.Headers.GetValues("Referrer-Policy")), $"{path}: no referrer");
        }

        Check.Equal("text/html", (await bare.GetAsync(ViewerUrl(server, "/index.html"))).Content.Headers.ContentType?.MediaType, "typed");
        Check.Equal(HttpStatusCode.NoContent, (await bare.GetAsync(ViewerUrl(server, "/ping"))).StatusCode, "the viewer's keep-alive");
        Check.Equal(HttpStatusCode.NotFound, (await bare.GetAsync(ViewerUrl(server, "/nothing.js"))).StatusCode, "nothing else");
    }

    [Test("The viewer port answers none of the dashboard's routes, and refuses a foreign Host")]
    public async Task ViewerPortIsSealed()
    {
        await using var server = await DashboardServer.StartAsync(0, AddressFile(), CancellationToken.None);
        using var http = DashboardTestPage.Http(server);

        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(ViewerUrl(server, "/api/sessions"))).StatusCode, "no dashboard API, key or not");
        Check.Equal(HttpStatusCode.OK, (await http.GetAsync($"{server.Address.PageUrl}api/sessions")).StatusCode, "which the dashboard port does answer");
        Check.True((await http.GetAsync(ViewerUrl(server, "/_framework/blazor.webassembly.js"))).StatusCode != HttpStatusCode.OK, "no dashboard page files");
        Check.True((await http.GetAsync($"{server.Address.PageUrl}sw.bundle.js")).StatusCode != HttpStatusCode.OK, "and no viewer files on the dashboard port");

        using var request = new HttpRequestMessage(HttpMethod.Get, ViewerUrl(server, "/index.html"));
        request.Headers.Host = $"attacker.example:{server.ViewerPort}";
        Check.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(request)).StatusCode, "a rebound hostname is refused");
    }
}
