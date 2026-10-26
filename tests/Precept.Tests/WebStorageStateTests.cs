using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Tests;

/// <summary>
/// A saved storage state is a signed-in user's cookies and tokens. These run a real Chromium,
/// because what is checked is what Playwright itself writes into a trace and a HAR.
/// </summary>
[TestSuite("Web storage state")]
[TestCategory("unit")]
public class WebStorageStateTests
{
    private const string Cookie = "SECRET-COOKIE-4f1c";
    private const string Token = "SECRET-TOKEN-9b2e";

    private static readonly string State =
        $$"""
        {"cookies":[{"name":"session","value":"{{Cookie}}","domain":"example.com","path":"/","expires":-1,"httpOnly":true,"secure":false,"sameSite":"Lax"}],
         "origins":[{"origin":"https://example.com","localStorage":[{"name":"token","value":"{{Token}}"}]}]}
        """;

    [Test("A session seeded from a saved state keeps that state out of its trace and its HAR")]
    public async Task StateIsNotRecorded()
    {
        var folder = Directory.CreateTempSubdirectory("precept-state").FullName;
        var test = TestIn(folder);

        await using (var factory = Factory(PreceptCapture.Always))
        {
            factory.SaveStorageState(string.Empty, State);
            await using var session = await StartAsync(factory, test);
            await session.Page.SetContentAsync("<p>signed in</p>");
        }

        var trace = Directory.GetFiles(folder, "trace.zip", SearchOption.AllDirectories).Single();
        var har = Directory.GetFiles(folder, "network.har", SearchOption.AllDirectories).Single();

        using (var zip = ZipFile.OpenRead(trace))
        {
            foreach (var entry in zip.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                var text = await reader.ReadToEndAsync();
                Check.False(text.Contains(Cookie, StringComparison.Ordinal), $"no cookie from the saved state in the trace's {entry.FullName}");
                Check.False(text.Contains(Token, StringComparison.Ordinal), $"and no local storage in {entry.FullName}");
            }
        }

        var harText = await File.ReadAllTextAsync(har);
        Check.False(harText.Contains(Cookie, StringComparison.Ordinal) || harText.Contains(Token, StringComparison.Ordinal), "nor in the HAR");
    }

    [Test("A session seeded from a saved state starts signed in")]
    public async Task StateIsApplied()
    {
        var test = TestIn(Directory.CreateTempSubdirectory("precept-state").FullName);

        await using var factory = Factory(PreceptCapture.Never);
        factory.SaveStorageState(string.Empty, State);
        await using var session = await StartAsync(factory, test);

        await session.Page.RouteAsync("https://example.com/**", route => route.FulfillAsync(new() { Body = "<p>home</p>", ContentType = "text/html" }));
        await session.Page.GotoAsync("https://example.com/");

        Check.Equal(Cookie, (await session.Context.CookiesAsync()).Single(c => c.Name == "session").Value, "the cookie");
        Check.Equal(Token, await session.Page.EvaluateAsync<string>("localStorage.getItem('token')"), "and the local storage");
    }

    private static BrowserFactory Factory(PreceptCapture capture) => new(new PreceptWebSettings
    {
        Headless = true,
        InstallBrowsers = PreceptBrowserInstall.Never,
        Trace = capture,
        Har = capture,
        Screenshot = PreceptCapture.Never,
    });

    private static PreceptTestContext TestIn(string folder) => new(
        "test-1",
        "A test",
        "Precept.Tests.WebStorageStateTests",
        "Scenario",
        [],
        new ServiceCollection().AddSingleton(new PreceptRunPaths(folder)).BuildServiceProvider(),
        CancellationToken.None);

    private static async Task<BrowserSession> StartAsync(BrowserFactory factory, PreceptTestContext test)
    {
        try
        {
            return await BrowserSession.CreateAsync(factory, test, string.Empty);
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
        {
            throw new PreceptIgnoreException("Chromium is not installed on this machine. `pwsh tests/Precept.Tests/bin/Debug/net10.0/playwright.ps1 install chromium` installs it.");
        }
    }
}
