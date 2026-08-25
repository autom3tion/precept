namespace Precept.Screenplay;

/// <summary>
/// Something an actor can do, granted once and used by every task they attempt afterwards — a
/// browser session, an HTTP client, a database connection.
/// </summary>
/// <remarks>
/// An ability is the only place a screenplay task is allowed to reach the outside world, which is
/// what keeps the tasks themselves free of any module: <c>Click.On(…)</c> is a sentence about
/// intent, and <see cref="Actor.Using{TAbility}"/> is where it turns into Playwright.
/// </remarks>
public interface IAbility;

/// <summary>Something an actor does: a single interaction, or a task built out of several.</summary>
/// <remarks>
/// A task and an interaction are the same type here. What Serenity separates into two — an
/// interaction that acts on the page, a task composed of interactions — is in practice one
/// interface implemented twice: a composite is simply one whose <see cref="PerformAsAsync"/> hands
/// its steps back to <see cref="Actor.AttemptsToAsync"/>, which is what indents them under it in
/// the log. A second marker interface would name that distinction without enforcing anything.
/// </remarks>
/// <example>
/// <code>
/// public sealed class SignIn(string email, string password) : IInteraction
/// {
///     public string Description => $"signs in as {email}";
///
///     public Task PerformAsAsync(Actor actor) => actor.AttemptsToAsync(
///         Navigate.To("/login"),
///         Enter.The(email).Into(SignInPage.Email),
///         Enter.TheSecret(password).Into(SignInPage.Password),
///         Click.On(SignInPage.Submit));
/// }
/// </code>
/// </example>
public interface IInteraction
{
    /// <summary>
    /// What the actor is doing, in the third person and without their name — "clicks the sign-in
    /// button". <see cref="Actor.AttemptsToAsync"/> writes the name in front of it, so the same
    /// task reads correctly whoever performs it.
    /// </summary>
    string Description { get; }

    /// <summary>Carries the action out as <paramref name="actor"/>.</summary>
    /// <param name="actor">Who is performing it, and whose abilities it uses.</param>
    Task PerformAsAsync(Actor actor);
}

/// <summary>Something an actor can find out. Answered on demand, and answered again while an
/// assertion waits for it.</summary>
/// <typeparam name="T">What the answer is.</typeparam>
public interface IQuestion<T>
{
    /// <summary>What is being asked, as a noun phrase — "the order total".</summary>
    string Description { get; }

    /// <summary>Reads the current answer as <paramref name="actor"/>.</summary>
    /// <param name="actor">Who is asking, and whose abilities the answer is read through.</param>
    /// <remarks>
    /// Called again on every pass of an <c>Assert.Eventually</c> that is waiting for the answer to
    /// settle, so it must be free of side effects: it reads, it never acts.
    /// </remarks>
    Task<T> AnsweredByAsync(Actor actor);
}
