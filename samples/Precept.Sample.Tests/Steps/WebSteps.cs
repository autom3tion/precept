using Reqnroll;
using Precept.Sample.Tests.Pages;

namespace Precept.Sample.Tests.Steps;

/// <summary>
/// Step definitions for <c>SignIn.feature</c>. <see cref="SignInPage"/> arrives by constructor
/// injection from the registrations in <c>SampleStartup</c>: Precept builds binding classes out of
/// its own container, so step definitions get the same services as the rest of the suite.
/// </summary>
[Binding]
public class WebSteps(SignInPage signIn)
{
    [Given("I am on the sign-in page")]
    [When("I open the sign-in page")]
    public async Task OpenSignInPage() => await signIn.OpenAsync();

    [When("I sign in as {string} with password {string}")]
    public async Task WhenISignIn(string username, string password) => await signIn.SignInAsync(username, password);

    [Then("the heading should say {string}")]
    public async Task ThenTheHeadingShouldSay(string expected)
    {
        var actual = await signIn.HeadingAsync();

        if (actual != expected)
        {
            throw new PreceptAssertionException($"Expected the heading to read '{expected}' but it read '{actual}'.");
        }
    }

    [Then("the page should say {string}")]
    public async Task ThenThePageShouldSay(string expected)
    {
        var actual = await signIn.ResultAsync();

        if (actual != expected)
        {
            throw new PreceptAssertionException($"Expected the page to say '{expected}' but it said '{actual}'.");
        }
    }
}
