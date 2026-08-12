using Precept;
using Precept.Web;

namespace Precept.Web.Tests;

[TestSuite("Getting started")]
[TestCategory("smoke")]
[TestCategory("web")]
public sealed class WebSmokeTests
{
    [Test("An inline page can be opened and asserted")]
    public async Task InlinePageCanBeAsserted()
    {
        var page = await Browser.PageAsync();
        await page.SetContentAsync("<h1 id='title'>Precept + Web is ready</h1>");

        // A web-first assertion: it retries against the live page, so no wait is needed here.
        await Assert.That(page.Locator("#title")).ToHaveTextAsync("Precept + Web is ready");
    }
}
