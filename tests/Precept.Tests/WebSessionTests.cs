using Precept.Web;

namespace Precept.Tests;

/// <summary>
/// Covers what a browser session is besides a page: the identity it starts from, the names its
/// artifacts are filed under, and the failure it raises for errors the page reported.
/// </summary>
/// <remarks>
/// No browser is launched here. Everything under test is what the session decides before it opens a
/// context or after it has closed one, which is where the rules that are hard to see from a passing
/// suite live — a second session quietly overwriting the first one's screenshot, or a storage state
/// that silently seeded nothing and left every test signed out.
/// </remarks>
[TestSuite("Web session")]
[TestCategory("unit")]
public class WebSessionTests
{
    [Test("The default session's files keep their names")]
    public void DefaultArtifactNames()
    {
        Check.Equal("failure.png", Decorate("failure.png"), "a screenshot");
        Check.Equal("trace.zip", Decorate("trace.zip"), "a trace");
        Check.Equal("statement.pdf", Decorate("statement.pdf"), "and a download the page produced");
    }

    [Test("A named session's files carry the name")]
    public void NamedArtifactNames()
    {
        // Two users in one scenario both fail, both take a screenshot, and without this the second
        // writes over the first — leaving a report that shows one browser and explains neither.
        Check.Equal("failure-alice.png", Decorate("failure.png", "alice"), "before the extension, so it is still a PNG");
        Check.Equal("network-bob.har", Decorate("network.har", "bob"), "whatever the file is");
        Check.Equal("export-alice", Decorate("export", "alice"), "including one with no extension at all");
    }

    [Test("An identity starts from the state last saved under its name")]
    public void StorageStateIsFiledByIdentity()
    {
        var factory = new BrowserFactory(new PreceptWebSettings());

        factory.SaveStorageState("admin", """{"cookies":["admin"]}""");

        Check.Equal("""{"cookies":["admin"]}""", factory.StorageStateFor("admin")!, "the identity that signed in");
        Check.True(factory.StorageStateFor("customer") is null, "not one that did not");
        Check.True(factory.StorageStateFor(string.Empty) is null, "and not the default identity either");
    }

    [Test("A configured storage state file seeds the default identity")]
    public async Task StorageStateFileIsRead()
    {
        var path = Path.Combine(Path.GetTempPath(), $"precept-storage-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, """{"cookies":[]}""");

        try
        {
            var factory = new BrowserFactory(new PreceptWebSettings { StorageState = path });
            factory.SeedStorageState();

            Check.Equal("""{"cookies":[]}""", factory.StorageStateFor(string.Empty)!, "every unnamed session starts from it");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test("A storage state file that is not there is reported against the settings key")]
    public void MissingStorageStateFileThrows()
    {
        // Seeding from nothing would leave every test signed out, and every failure worded as though
        // the application had rejected perfectly good credentials.
        var factory = new BrowserFactory(new PreceptWebSettings { StorageState = "nowhere/auth.json" });

        var error = Check.Throws<InvalidOperationException>(
            factory.SeedStorageState,
            "a signed-in suite must not quietly start signed out");

        Check.Contains("Web:StorageState", error.Message, "the key names where the fix goes");
        Check.Contains("nowhere/auth.json", error.Message, "and the path it looked for");
    }

    [Test("No storage state configured seeds nothing")]
    public void NoStorageStateIsNoState()
    {
        var factory = new BrowserFactory(new PreceptWebSettings());
        factory.SeedStorageState();

        Check.True(factory.StorageStateFor(string.Empty) is null, "a suite that signs in per test is left alone");
    }

    [Test("The errors a page reported are named in the failure")]
    public void ErrorFailureReadsAsASentence()
    {
        var one = new PreceptWebErrorException("logged", "error", "to the browser console", ["Failed to fetch /orders"]);

        Check.Contains("The page logged one error to the browser console", one.Message, "singular where there was one");
        Check.Contains("Failed to fetch /orders", one.Message, "and the error itself");

        var two = new PreceptWebErrorException("threw", "exception", "nothing caught", ["TypeError: x is not a function", "second"]);

        Check.Contains("The page threw 2 exceptions nothing caught", two.Message, "counted, and pluralised, where there were several");
    }

    [Test("A page broken enough to flood the console does not flood the report")]
    public void ErrorFailureIsCapped()
    {
        // A hundred errors are one thing going wrong a hundred times, and a failure message long
        // enough to scroll is one nobody reads to the end of.
        var errors = Enumerable.Range(1, 12).Select(index => $"error {index}").ToArray();
        var failure = new PreceptWebErrorException("logged", "error", "to the browser console", errors);

        Check.Contains("error 5", failure.Message, "the first few are listed");
        Check.False(failure.Message.Contains("error 6", StringComparison.Ordinal), "the rest are not");
        Check.Contains("and 7 more", failure.Message, "but are counted");
        Check.Equal(12, failure.Errors.Count, "and all of them are on the exception for anything that wants them");
    }

    [Test("The settings that decide what a session watches for have safe defaults")]
    public void WatchDefaults()
    {
        var settings = new PreceptWebSettings();

        Check.True(settings.SaveDownloads, "a download is kept, since Playwright deletes it with the context");
        Check.Equal(PreceptConsoleLogging.Errors, settings.ConsoleLogging, "an error is an account of what went wrong; the page's own logging is noise");
        Check.False(settings.FailOnConsoleErrors, "an application with a noisy console is not failed by default");
        Check.False(settings.FailOnPageErrors, "nor one that throws where nobody looks");
    }

    [Test("A recording is made for the failure it explains")]
    public void CaptureDefaults()
    {
        var settings = new PreceptWebSettings();

        Check.Equal(PreceptCapture.OnFailure, settings.Screenshot, "a failure is read by what it left behind");
        Check.Equal(PreceptCapture.OnFailure, settings.Trace, "and by the steps that led to it");
        Check.Equal(PreceptCapture.Never, settings.Video, "a video is the bulkiest recording and the least searchable");
        Check.Equal(PreceptCapture.Never, settings.Har, "and the trace already carries the requests");
    }

    [Test("What a recording mode keeps")]
    public void CaptureModes()
    {
        // The whole point of the middle mode: recording runs for every test, because a failure
        // cannot be recorded from the moment it happens, and only the failures keep their file.
        Check.True(BrowserSession.Keeps(PreceptCapture.OnFailure, failed: true), "the failure keeps it");
        Check.False(BrowserSession.Keeps(PreceptCapture.OnFailure, failed: false), "the test beside it does not");

        Check.True(BrowserSession.Keeps(PreceptCapture.Always, failed: false), "a run kept as evidence keeps every file");
        Check.True(BrowserSession.Keeps(PreceptCapture.Always, failed: true), "failure or not");

        Check.False(BrowserSession.Keeps(PreceptCapture.Never, failed: true), "and Never means never, even for a failure");
    }

    [Test("A screenshot is named after what it is evidence of")]
    public void ScreenshotName()
    {
        // A report is read by the file name: failure.png is the state something broke in, and a
        // passing test's screenshot.png is a record of what was exercised.
        Check.Equal("failure.png", BrowserSession.ScreenshotFileName(failed: true), "the failure's");
        Check.Equal("screenshot.png", BrowserSession.ScreenshotFileName(failed: false), "and the record's");
    }

    private static string Decorate(string fileName, string session = "") =>
        BrowserSession.Decorate(fileName, session);
}
