using System.Buffers.Binary;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Tests;

/// <summary>
/// What a session leaves behind when the test opened more than one tab. These run a real Chromium:
/// the bug they pin down was a session that screenshotted only the tab it opened while the failure
/// was in a popup, which nothing short of a real popup reproduces.
/// </summary>
/// <remarks>
/// The tabs are told apart by height. The popup's page is taller than the viewport, and the
/// screenshot is of the full page, so the image says which tab it was taken of.
/// </remarks>
[TestSuite("Web tab capture")]
[TestCategory("unit")]
public class WebTabCaptureTests
{
    private const string Tall = "<div style='height:2000px'>popup</div>";

    [Test("A failure has a screenshot of every open tab")]
    public async Task EveryTabIsCaptured()
    {
        var test = TestIn(Folder());

        await using (var factory = Factory(screenshot: PreceptCapture.OnFailure))
        {
            await using var session = await StartAsync(factory, test);
            await OpenPopupAsync(session.Page);
            test.Outcome = PreceptOutcome.Failed;
        }

        Check.True(Height(Artifact(test, "failure.png")) < 2000, "the first tab keeps the plain name");
        Check.True(Height(Artifact(test, "failure-tab-2.png")) >= 2000, "and the popup is numbered after it");
        Check.Equal(2, test.Artifacts.Count, "one screenshot per open tab, nothing more");
    }

    [Test("A test that closed the tab its session opened still gets a screenshot")]
    public async Task FirstTabClosed()
    {
        var test = TestIn(Folder());

        await using (var factory = Factory(screenshot: PreceptCapture.OnFailure))
        {
            await using var session = await StartAsync(factory, test);
            await OpenPopupAsync(session.Page);
            await session.Page.CloseAsync();
            test.Outcome = PreceptOutcome.Failed;
        }

        Check.True(Height(Artifact(test, "failure.png")) >= 2000, "the tab that is left");
        Check.Equal(1, test.Artifacts.Count, "and nothing for the closed one");
        Check.False(test.Messages.Any(m => m.Contains("failed", StringComparison.Ordinal)), "and no capture failure logged for it");
    }

    [Test("Every tab's video is attached to a failure")]
    public async Task EveryVideoIsKept()
    {
        var test = TestIn(Folder());

        await using (var factory = Factory(video: PreceptCapture.OnFailure))
        {
            await using var session = await StartAsync(factory, test);
            await OpenPopupAsync(session.Page);
            test.Outcome = PreceptOutcome.Failed;
        }

        var videos = test.Artifacts.Where(a => a.Path.EndsWith(".webm", StringComparison.Ordinal)).ToList();

        Check.Equal(2, videos.Count, "one per tab, the popup included");
        Check.True(videos.All(v => File.Exists(v.Path)), "and both are on disk");
        Check.Equal("Video (tab 2)", videos.Single(v => v.Description != "Video").Description, "the popup's is labelled by its tab");
    }

    [Test("A passing test leaves no video of any tab behind, closed ones included")]
    public async Task EveryVideoIsDeleted()
    {
        // Only the first tab's video used to be deleted, so a popup's recording stayed in the
        // artifact folder of every passing test, attached to nothing.
        var folder = Folder();
        var test = TestIn(folder);

        await using (var factory = Factory(video: PreceptCapture.OnFailure))
        {
            await using var session = await StartAsync(factory, test);
            var popup = await OpenPopupAsync(session.Page);
            await popup.CloseAsync();
        }

        Check.Equal(0, Directory.GetFiles(folder, "*.webm", SearchOption.AllDirectories).Length, "no recording is left on disk");
        Check.Equal(0, test.Artifacts.Count, "and none is attached");
    }

    [Test("A tab's file is numbered after the first")]
    public void TabNames()
    {
        Check.Equal("failure.png", BrowserSession.TabFileName("failure.png", 1), "the first keeps the name it always had");
        Check.Equal("failure-tab-2.png", BrowserSession.TabFileName("failure.png", 2), "the second is numbered");
        Check.Equal("failure-tab-2-alice.png", BrowserSession.Decorate(BrowserSession.TabFileName("failure.png", 2), "alice"), "and a named session's name comes after it");
    }

    private static async Task<IPage> OpenPopupAsync(IPage page)
    {
        await page.SetContentAsync("<p>opener</p>");
        var popup = await page.RunAndWaitForPopupAsync(() => page.EvaluateAsync("window.open('about:blank')"));
        await popup.SetContentAsync(Tall);
        return popup;
    }

    private static int Height(string png) =>
        BinaryPrimitives.ReadInt32BigEndian(File.ReadAllBytes(png).AsSpan(20, 4));

    private static string Artifact(PreceptTestContext test, string fileName) =>
        test.Artifacts.Single(a => Path.GetFileName(a.Path) == fileName).Path;

    private static string Folder() => Directory.CreateTempSubdirectory("precept-tabs").FullName;

    private static BrowserFactory Factory(PreceptCapture screenshot = PreceptCapture.Never, PreceptCapture video = PreceptCapture.Never) =>
        new(new PreceptWebSettings
        {
            Headless = true,
            InstallBrowsers = PreceptBrowserInstall.Never,
            Trace = PreceptCapture.Never,
            Screenshot = screenshot,
            Video = video,
        });

    private static PreceptTestContext TestIn(string folder) => new(
        "test-1",
        "A test",
        "Precept.Tests.WebTabCaptureTests",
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
