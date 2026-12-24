namespace Precept.Tests;

/// <summary>
/// What a failed web assertion says on its first line, which is the one a report and a build log show.
/// The value in it is read out of Playwright's own text, and Playwright rewords that text.
/// </summary>
[TestSuite("Web assertion messages")]
[TestCategory("unit")]
public class WebAssertionMessageTests
{
    [Test("The value found is read from every wording Playwright has used")]
    [TestCase("Expect(locator).ToHaveTextAsync(expected) failed\n\nLocator:  Locator(\"h1\")\nExpected: \"x\"\nReceived: \"real\"\nTimeout:  300ms\n\nCall log:\n  - waiting", "'real'")]
    [TestCase("Expect(locator).ToContainTextAsync(expected) failed\n\nExpected substring: \"x\"\nReceived string:    \"real\"\n\nCall log:\n  - waiting", "'real'")]
    [TestCase("Expect(locator).ToHaveCountAsync(expected) failed\n\nExpected: 5\nReceived: 2\n\nCall log:\n  - waiting", "'2'")]
    [TestCase("Expect(locator).ToHaveTextAsync(expected) failed\n\nReceived: \"\"\n\nCall log:\n  - waiting", "''")]
    [TestCase("Locator expected to have text 'x'\nBut was: 'real'\nCall log:\n  - waiting", "'real'")]
    [TestCase("Locator expected to have text 'x'\nActual value: real\nCall log:\n  - waiting", "real")]
    public void TheValueIsRead(string message, string expected)
    {
        var outcome = WebAssertions.Failure(message);

        Check.Equal(expected, outcome.Actual!, "what was found");
        Check.Contains("Call log:", outcome.Detail!, "the call log stays");
        Check.False(outcome.Detail!.Contains("Expect(", StringComparison.Ordinal), "Playwright's restatement does not");
    }

    [Test("A message with no value on one line keeps all it says")]
    public void NothingIsLost()
    {
        var missing = WebAssertions.Failure("Expect(locator).ToBeVisibleAsync() failed\n\nExpected: visible\nError: element(s) not found");
        Check.True(missing.Actual is null, "there was no element to have a value");
        Check.Contains("element(s) not found", missing.Detail!, "and the message says so");

        var multiline = WebAssertions.Failure("Expect(locator).ToHaveTextAsync(expected) failed\n\nReceived: \"one\ntwo\"\n\nCall log:");
        Check.True(multiline.Actual is null, "half a value is not put on the first line");
        Check.Contains("Received: \"one", multiline.Detail!, "it is left whole below");
    }

    [Test("A failed assertion on a real page names the value found")]
    public async Task ARealPageNamesTheValue()
    {
        using var playwright = await Playwright.CreateAsync();
        IBrowser browser;
        try
        {
            browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
        {
            throw new PreceptIgnoreException("Chromium is not installed on this machine. `pwsh tests/Precept.Tests/bin/Debug/net10.0/playwright.ps1 install chromium` installs it.");
        }

        await using (browser)
        {
            var page = await browser.NewPageAsync();
            await page.SetContentAsync("<title>Shop</title><h1>real</h1><input value='typed'><li>1</li><li>2</li>");
            var soon = TimeSpan.FromMilliseconds(100);

            await FindsAsync("'real'", () => Precept.Assert.That(page.Locator("h1")).Within(soon).ToHaveTextAsync("x"));
            await FindsAsync("'real'", () => Precept.Assert.That(page.Locator("h1")).Within(soon).ToContainTextAsync("x"));
            await FindsAsync("'typed'", () => Precept.Assert.That(page.Locator("input")).Within(soon).ToHaveValueAsync("x"));
            await FindsAsync("'2'", () => Precept.Assert.That(page.Locator("li")).Within(soon).ToHaveCountAsync(5));
            await FindsAsync("'Shop'", () => Precept.Assert.That(page).Within(soon).ToHaveTitleAsync("x"));
            await FindsAsync("'about:blank'", () => Precept.Assert.That(page).Within(soon).ToHaveUrlAsync("http://x/"));
        }
    }

    private static async Task FindsAsync(string found, Func<Task> assertion)
    {
        try
        {
            await assertion();
        }
        catch (PreceptAssertionException ex)
        {
            Check.Contains($", but found {found}", ex.Message.Split('\n')[0], "the first line, which is all a report shows");
            return;
        }

        Check.True(false, "the assertion had to fail");
    }
}
