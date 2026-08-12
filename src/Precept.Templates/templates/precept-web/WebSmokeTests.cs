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

        var title = await page.InnerTextAsync("#title");
        if (title != "Precept + Web is ready")
        {
            throw new PreceptAssertionException($"Expected heading 'Precept + Web is ready', got '{title}'.");
        }
    }
}
