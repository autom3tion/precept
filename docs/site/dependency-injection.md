# Dependency injection

Registrations go in one place, the `IServiceCollection` in [startup](startup.md), and they reach
both plain C# tests and Reqnroll step definitions.

Each test runs in its own DI scope, so the lifetimes mean what you would expect:

| Lifetime | Scope |
| --- | --- |
| `AddSingleton` | One for the whole run. Shared by every scenario, including parallel ones. |
| `AddScoped` | One per test, and per retry attempt. Disposed with the test. |
| `AddTransient` | One per resolution. |

A scoped service that throws while it is disposed does not fail the test. The exception is written to
the test's [log](artifacts-and-logging.md), and the test keeps the result it already had.

Step definitions take their dependencies through the constructor. Precept builds `[Binding]`
classes from its own container, so a step class can take a page object from `ConfigureServices` and
a `ScenarioContext` from Reqnroll in the same constructor:

```csharp
[Binding]
public class WebSteps(SignInPage signIn, ScenarioContext scenario)
{
    [When("I sign in as {string}")]
    public Task WhenISignIn(string user) => signIn.SignInAsync(user, "secret");
}
```

One instance of a binding class serves the whole scenario, as under Reqnroll's own container, so
field state survives from step to step. A binding class that is `IDisposable` is disposed with the
test. A type registered with Reqnroll directly, from your own plugin or a `[BeforeScenario]` hook,
still wins for that type.

## Page objects

A page object takes an `IPageContext` and reads `Page` from it wherever it uses it. `AddPreceptWeb()`
registers `IPageContext` and the `PageContext` class behind it as scoped, so both resolve to one
instance per test. Locators are then plain properties, and no method on a page object has to be
`async` just to reach the browser:

```csharp
public sealed class SignInPage(IPageContext context)
{
    public ILocator Heading => context.Page.Locator("#heading");
    public ILocator Result  => context.Page.GetByTestId("result");

    public Task OpenAsync() => context.Page.GotoAsync("/");

    public async Task SignInAsync(string username, string password)
    {
        await context.Page.FillAsync("#username", username);
        await context.Page.ClickAsync("#submit");
    }
}
```

```csharp
[Then("the page should say {string}")]
public Task ThenThePageShouldSay(string expected) =>
    Assert.That(signIn.Result, "the page").ToHaveTextAsync(expected);
```

Reading `Page` on every use is what makes moving between tabs work. Assign `Page` and every page
object holding that context follows, because each one re-reads the property:

```csharp
var popup = await context.Page.RunAndWaitForPopupAsync(() => context.Page.ClickAsync("#invoice"));
context.Page = popup;                      // or: await context.NewPageAsync();
```

Do not copy `context.Page` into a field in the constructor. A stored page keeps pointing at the tab
it was, which is exactly the staleness this type exists to avoid.

The same assignment is how a scenario with two signed-in users works. Each user is a
[session](browser-sessions.md#more-than-one-user-in-a-scenario) of its own, and pointing the context at one
of them points every page object at that user:

```csharp
context.Page = (await Browser.StartAsync("bob")).Page;
await signIn.SignInAsync("bob", password);
```

One context per test means the page objects move together and point at one user at a time. Two
users acting at the same moment, rather than in turn, is a case for their `IPage`s directly.

## Starting a browser

Precept never opens a browser on its own. A session belongs to the test that started it, so the
suite decides which tests pay for one. Normally that is a tagged hook:

```csharp
[Binding]
public class BrowserHooks
{
    [BeforeScenario("@web")]
    public Task StartBrowser() => Browser.StartAsync();
}
```

`[BeforeTest]` does the same for a plain C# suite. A step that calls `Browser.PageAsync()` or
`Browser.GoToAsync(...)` starts one implicitly. A test that reaches `context.Page` without having
started a session fails saying so. `Browser.Current` answers whether this test has a session,
without starting one.
