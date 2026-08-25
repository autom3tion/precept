using Precept.Screenplay;
using Precept.Screenplay.Web;

namespace Precept.Sample.Tests.Screenplay;

/// <summary>
/// Signing in, as one thing an actor does rather than four steps a scenario repeats.
/// </summary>
/// <remarks>
/// A task is an <see cref="IInteraction"/> like any other — there is no separate interface for a
/// composite. Handing the steps back to the actor is what puts them in the test's log indented
/// underneath this one, so a report shows both the intent and what it took.
/// </remarks>
public sealed class SignIn(string username, string password) : IInteraction
{
    public string Description => $"signs in as {username}";

    public Task PerformAsAsync(Actor actor) => actor.AttemptsToAsync(
        Enter.The(username).Into(SignInScreen.Username),

        // The password is masked in the log. A test's log reaches the TRX file and every reporter,
        // so a credential typed with Enter.The would be published with the results.
        Enter.TheSecret(password).Into(SignInScreen.Password),

        Click.On(SignInScreen.Submit));
}
