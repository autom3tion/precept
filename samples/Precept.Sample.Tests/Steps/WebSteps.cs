using Microsoft.Playwright;
using Reqnroll;
using Precept.Web;

namespace Precept.Sample.Tests.Steps;

/// <summary>
/// Step definitions for <c>SignIn.feature</c>. The page comes from
/// <see cref="Browser"/>, which creates one isolated browser context per scenario and closes it
/// automatically when the scenario ends.
/// </summary>
[Binding]
public class WebSteps
{
    [Given("I am on the sign-in page")]
    [When("I open the sign-in page")]
    public async Task OpenSignInPage() => await Browser.GoToAsync("/");

    [When("I sign in as {string} with password {string}")]
    public async Task WhenISignIn(string username, string password)
    {
        var page = await Browser.PageAsync();

        await page.FillAsync("#username", username);
        await page.FillAsync("#password", password);
        await page.ClickAsync("#submit");
    }

    [Then("the heading should say {string}")]
    public async Task ThenTheHeadingShouldSay(string expected)
    {
        var page = await Browser.PageAsync();
        var actual = await page.InnerTextAsync("#heading");

        if (actual != expected)
        {
            throw new PreceptAssertionException($"Expected the heading to read '{expected}' but it read '{actual}'.");
        }
    }

    [Then("the page should say {string}")]
    public async Task ThenThePageShouldSay(string expected)
    {
        var page = await Browser.PageAsync();

        // Wait rather than read immediately: the result is written by a click handler.
        await page.WaitForSelectorAsync("#result", new PageWaitForSelectorOptions { State = WaitForSelectorState.Attached });
        var actual = await page.InnerTextAsync("#result");

        if (actual != expected)
        {
            throw new PreceptAssertionException($"Expected the page to say '{expected}' but it said '{actual}'.");
        }
    }
}
