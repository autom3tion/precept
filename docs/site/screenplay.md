# Screenplay

A screenplay suite is written as people doing things rather than as pages being driven. An **actor**
holds the **abilities** they were granted, performs **interactions** against **targets**, and is
asked **questions** about what they can see:

```csharp
using Precept;
using Precept.Web;
using Precept.Web.Screenplay;

var alice = await Actor.Named("alice").WhoCanBrowseTheWebAsync();

await alice.AttemptsToAsync(
    Navigate.To("/login"),
    Enter.The("ada@example.com").Into(SignInPage.Email),
    Enter.TheSecret(password).Into(SignInPage.Password),
    Click.On(SignInPage.Submit));

await Assert.That(alice.Sees(Dashboard.Greeting)).ToHaveTextAsync("Hello, Ada");
```

It is entirely optional and it replaces nothing. [Page objects](browsers.md) remain the shorter way
to write a suite with one user, and the two can share a project. Reach for screenplay when a scenario
has more than one person in it, or when the same steps are recombined often enough that naming them
is worth more than inlining them.

The actor types live in the root `Precept` namespace; the browser ones in `Precept.Web.Screenplay`,
which a suite that does not write screenplay never imports.

## An actor

`Actor.Named("alice")` brings an actor on, and asking again in the same test gives the same one — so
a hook can equip them and a step can simply use them:

```csharp
[BeforeScenario("@web")]
public Task CastTheScenario() => Actor.Named("alice").WhoCanBrowseTheWebAsync();
```

An actor belongs to the test that asked for them, and to the *attempt*: a
[retry](execution-model.md#retries-timeouts-and-reporting) runs in a new test context and therefore starts with an empty
cast. That is deliberate. An actor carried into the second attempt would still be holding the page
the first one failed on, which is the same staleness a page object avoids by reading its page where
it uses it.

Outside a test there is nowhere to file an actor that does not outlive the run, so `Actor.Named`
says so rather than inventing one. A run-level hook that needs a browser opens a session directly
instead — see [signing in once for the whole run](browsers.md#signing-in-once).

## Abilities

An ability is the only place an interaction touches the outside world, which is what keeps the
interactions themselves free of any module: `Click.On(…)` is a sentence about intent, and
`actor.Using<BrowseTheWeb>()` is where it becomes Playwright.

`BrowseTheWeb` is backed by a [browser session](browsers.md) named after the actor, so `alice` and
`bob` are two isolated identities — their own cookies, their own storage — without the scenario
arranging anything. It also means an actor starts from whatever was last saved under their name, so a
suite that signs its users in once gets that for free.

```csharp
Actor.Named("alice").WhoCanBrowseTheWeb();          // the session is opened when something needs it
await Actor.Named("bob").WhoCanBrowseTheWebAsync(); // opened now
Actor.Named("auditor").WhoCan(BrowseTheWeb.In("admin"));  // an identity that is not their name
```

Asking an actor for an ability they were never granted names the actor, what they could not do, and
what they *can* do — because the usual cause is a hook that equipped somebody else.

## Targets

A target is a named element, described once and resolved against whichever actor is looking:

```csharp
public static class SignInPage
{
    public static readonly Target Email = Target.The("the email box", page => page.GetByLabel("Email"));

    public static readonly Target Submit = Target.The(
        "the sign-in button",
        page => page.GetByRole(AriaRole.Button, new() { Name = "Sign in" }));
}
```

It holds a recipe, not a locator, so one declared `static readonly` is safe to share across tests,
actors and retries. The name is what a log line and a failure message say — "clicks the sign-in
button" rather than a selector.

## Interactions

Each interaction is an immutable class with its factory on itself: `Click.On(target)` returns a
`Click`. Because an interaction carries no page of its own, a step a suite repeats can be built once
and kept:

```csharp
private static readonly IInteraction OpenSignIn = Navigate.To("/login");
```

One that takes no parameters has nothing to tell two instances apart, so it is exposed as the single
one there is ever a reason to have — `Reload.ThePage`.

The web module ships `Navigate.To`, `Click.On`, `Enter.The(…).Into`, `Enter.TheSecret(…).Into` and
`Reload.ThePage`. Anything else is a few lines in the suite; see [Tasks](#tasks).

`Enter.TheSecret` types the value unchanged and writes `••••••` to the log. Worth reaching for by
default on a credential: a test's log is published as standard output and forwarded to every
[reporter](reporting.md), so a password typed with `Enter.The` ends up in the TRX file and in
ReportPortal.

### What the log says

Every step is written to the test's log before it runs, under the name of whoever performed it:

```
alice signs in as ada@example.com
  alice opens /login
  alice enters 'ada@example.com' into the email box
  alice enters '••••••' into the password box
  alice clicks the sign-in button
```

Before, not after, so a failed run's log ends *on* the step that failed rather than the one before
it. The name in front of every line is what keeps two actors readable when they are acting at the
same moment.

## Tasks

A task is an interaction made of interactions. There is no separate interface: implement
`IInteraction` and hand the steps back to the actor, which is also what indents them under it in the
log.

```csharp
public sealed class SignIn(string email, string password) : IInteraction
{
    public string Description => $"signs in as {email}";

    public Task PerformAsAsync(Actor actor) => actor.AttemptsToAsync(
        Navigate.To("/login"),
        Enter.The(email).Into(SignInPage.Email),
        Enter.TheSecret(password).Into(SignInPage.Password),
        Click.On(SignInPage.Submit));
}
```

A step that throws stops the ones after it — a task is a sequence, not a best effort.

## Questions and assertions

`actor.Sees(target)` hands back the element that actor is looking at, so an assertion begins at
`Assert.That` exactly as it does everywhere else and keeps Playwright's own waiting:

```csharp
await Assert.That(alice.Sees(Dashboard.Greeting)).ToHaveTextAsync("Hello, Ada");
await Assert.That(bob.Sees(Dashboard.AdminMenu)).Not.ToBeVisibleAsync();
```

Every [web assertion](assertions.md#on-a-page) therefore applies unchanged, and screenplay adds no
assertion vocabulary of its own. Nothing here polls: a Precept poll wrapped around a web-first
assertion would multiply the two timeouts together.

A **question** is for a value the test wants to carry somewhere else. `Text.Of` and `Value.Of` are
the two the module ships; anything else is an `IQuestion<T>` in the suite. Questions are asserted
about through the assertion engine's own entry points:

```csharp
await Assert.That(await alice.AsksForAsync(Text.Of(Basket.Total))).ToBeEqualAsync("£42.00");

await Assert.Eventually(() => alice.AsksForAsync(Text.Of(Basket.Total)), "the order total")
            .ToBeEqualAsync("£42.00");
```

The second re-reads until it holds, which is what a value the application is still working towards
needs. A question is called again on every pass, so it must read and never act.

## Two users at once

This is what an actor buys that a page object cannot. Each actor drives their own session, so the
two can act at the same moment rather than a scenario switching between them:

```csharp
var alice = await Actor.Named("alice").WhoCanBrowseTheWebAsync();
var bob = await Actor.Named("bob").WhoCanBrowseTheWebAsync();

await alice.AttemptsToAsync(new ShareTheDocument(with: "bob"));
await Assert.That(bob.Sees(Notifications.Latest)).ToHaveTextAsync("Alice shared a document");
```

The sessions are the same ones [named sessions](browsers.md) already provide — screenplay reaches
them by a different door rather than adding a second mechanism.

## With Gherkin

Step definitions hold no state of their own; the actor is looked up by name, which is usually the
name the scenario already uses:

```gherkin
Scenario: A shared document reaches the other user
  Given alice has signed in
  When alice shares the document with bob
  Then bob sees a notification
```

```csharp
[Binding]
public class SharingSteps
{
    [Given("(.*) has signed in")]
    public Task SignedIn(string who) =>
        Actor.Named(who).WhoCanBrowseTheWeb().AttemptsToAsync(new SignIn(Users.For(who)));

    [Then("(.*) sees a notification")]
    public Task Notified(string who) =>
        Assert.That(Actor.Named(who).Sees(Notifications.Latest)).ToBeVisibleAsync();
}
```

Because the cast is per test, two scenarios running in parallel each have their own `alice` — see
[the execution model](execution-model.md).
