using Precept.Sample.Tests.Pages;
using Precept.Web;
using Reqnroll;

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
    public async Task ThenTheHeadingShouldSay(string expected) =>
        await Assert.That(await signIn.HeadingAsync(), "the heading").ToHaveTextAsync(expected);

    /// <summary>
    /// The result is written by a click handler, so it is not there the moment the step runs. No
    /// wait is needed: a web-first assertion retries against the page until it is.
    /// </summary>
    [Then("the page should say {string}")]
    public async Task ThenThePageShouldSay(string expected) =>
        await Assert.That(await signIn.ResultAsync(), "the page").ToHaveTextAsync(expected);
}
