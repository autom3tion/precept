using Precept.Sample.Tests.Screenplay;
using Precept.Screenplay;
using Precept.Screenplay.Web;
using Precept.Web;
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
    /// The plain BDD shape: the scenario names the person once, and every step after it says "the
    /// user". <see cref="Actor.Current"/> is whoever was last brought on, which is what
    /// <see cref="Actor.Named"/> in the step above did.
    /// </summary>
    [Given("the {string} user has opened the sign-in page")]
    public Task TheUserHasOpenedTheSignInPage(string who) =>
        Actor.Named(who).WhoCanBrowseTheWeb().AttemptsToAsync(Navigate.To("/"));

    [When("the user signs in with the password {string}")]
    public Task TheUserSignsIn(string password) =>
        Actor.Current.AttemptsToAsync(new SignIn(Actor.Current.Name, password));

    [Then("the user should see {string}")]
    public Task TheUserShouldSee(string expected) =>
        Assert.That(Actor.Current.Sees(SignInScreen.Result)).ToHaveTextAsync(expected);

    /// <summary>
    /// Two interactions the module ships and a suite would otherwise write itself. Every one of them
    /// takes Playwright's own options through <c>.With(...)</c> where a step needs them.
    /// </summary>
    [When("{word} chooses the {string} role and asks to be remembered")]
    public Task ChoosesPreferences(string who, string role) =>
        Actor.Named(who).AttemptsToAsync(
            Select.TheOption(role).In(SignInScreen.Role),
            Check.The(SignInScreen.Remember));

    /// <summary>
    /// The same sign-in through the keyboard, which is how a person with no mouse does it — and
    /// therefore worth a scenario of its own.
    /// </summary>
    [When("{word} signs in with the password {string} using the keyboard")]
    public Task SignsInWithTheKeyboard(string who, string password) =>
        Actor.Named(who).AttemptsToAsync(
            Enter.The(who).Into(SignInScreen.Username),
            Enter.TheSecret(password).Into(SignInScreen.Password),
            Press.The("Enter").On(SignInScreen.Password));

    /// <summary>
    /// A question, for a value the step wants in its own hands rather than on the page. Asserting
    /// that something is displayed is <c>Sees</c> below; this is for carrying the value somewhere.
    /// </summary>
    [Then("{word} should have the preferences {string}")]
    public async Task ShouldHavePreferences(string who, string expected) =>
        await Assert.That(await Actor.Named(who).AsksForAsync(Text.Of(SignInScreen.Preferences)))
                    .ToBeEqualAsync(expected);

    /// <summary>
    /// <c>Sees</c> hands back the element that actor is looking at, so the assertion is the module's
    /// own web-first one and does the waiting the result element needs — it is written by a click
    /// handler and is not there the moment the step runs.
    /// </summary>
    [Then("{word} should see {string}")]
    public Task ShouldSee(string who, string expected) =>
        Assert.That(Actor.Named(who).Sees(SignInScreen.Result)).ToHaveTextAsync(expected);
}
