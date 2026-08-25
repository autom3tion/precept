using Precept.Sample.Tests.Screenplay;
using Precept.Web;
using Precept.Web.Screenplay;
using Reqnroll;

namespace Precept.Sample.Tests.Steps;

/// <summary>
/// Step definitions for <c>Screenplay.feature</c>. Unlike <see cref="WebSteps"/> these hold nothing:
/// the actor is looked up by the name the scenario already uses, so the same three steps serve
/// however many users a scenario has.
/// </summary>
/// <remarks>
/// The cast belongs to the test, so the two scenarios here each have their own <c>ada</c>, and so
/// does every other scenario running beside them.
/// </remarks>
[Binding]
public class ScreenplaySteps
{
    [Given("{word} has opened the sign-in page")]
    public Task HasOpenedTheSignInPage(string who) =>
        Actor.Named(who).WhoCanBrowseTheWeb().AttemptsToAsync(Navigate.To("/"));

    [When("{word} signs in with the password {string}")]
    public Task SignsIn(string who, string password) =>
        Actor.Named(who).AttemptsToAsync(new SignIn(who, password));

    /// <summary>
    /// Both at once, rather than the scenario acting as one and then the other. Each actor has a
    /// session of its own — its own cookies, its own page — so there is nothing to switch between
    /// and nothing to restore afterwards.
    /// </summary>
    [When("{word} signs in with the password {string} while {word} signs in with the password {string}")]
    public Task BothSignIn(string first, string firstPassword, string second, string secondPassword) =>
        Task.WhenAll(
            Actor.Named(first).AttemptsToAsync(new SignIn(first, firstPassword)),
            Actor.Named(second).AttemptsToAsync(new SignIn(second, secondPassword)));

    /// <summary>
    /// <c>Sees</c> hands back the element that actor is looking at, so the assertion is the module's
    /// own web-first one and does the waiting the result element needs — it is written by a click
    /// handler and is not there the moment the step runs.
    /// </summary>
    [Then("{word} should see {string}")]
    public Task ShouldSee(string who, string expected) =>
        Assert.That(Actor.Named(who).Sees(SignInScreen.Result)).ToHaveTextAsync(expected);
}
