using Precept;
using Precept.Web;
using Reqnroll;

namespace Precept.Web.Reqnroll.Tests.Steps;

[Binding]
public sealed class WebSteps
{
    [Given("I open an inline page")]
    public async Task GivenIOpenAnInlinePage()
    {
        var page = await Browser.PageAsync();
        await page.SetContentAsync("<h1 id='title'>Precept + Reqnroll + Web is ready</h1>");
    }

    [Then("the heading should be {string}")]
    public async Task ThenTheHeadingShouldBe(string expected)
    {
        var page = await Browser.PageAsync();

        // A web-first assertion: it retries against the live page, so no wait is needed here.
        await Assert.That(page.Locator("#title"), "the heading").ToHaveTextAsync(expected);
    }
}
