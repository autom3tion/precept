# Precept.Web

Browser automation for Precept, built on [Playwright](https://playwright.dev/dotnet/). Each
scenario gets an isolated browser context, and a failing test captures a screenshot and a
Playwright trace automatically. Video and network recording are
[a setting away](https://autom3tion.github.io/precept-docs/browser-recordings.html#what-a-test-records).

```bash
dotnet add package Precept.Web
```

```csharp
services.AddPreceptWeb();
```

```csharp
var page = await Browser.PageAsync();

await Assert.That(page).ToHaveTitleAsync(new Regex("Checkout"));
await Assert.That(page.GetByRole(AriaRole.Alert)).Not.ToBeVisibleAsync();
await Assert.That(page.GetByTestId("total"), "the basket total")
            .Within(TimeSpan.FromSeconds(10))
            .ToHaveTextAsync("£42.00");
```

Playwright's web-first assertions are mapped onto Precept's assertion sentence. The retrying stays
Playwright's, so these need no wait in front of them, and a failure keeps Playwright's call log,
which shows what the page looked like on each attempt.

A test can hold more than one session. `Browser.StartAsync("alice")` and
`Browser.StartAsync("bob")` give two signed-in users in one scenario, sharing a browser and nothing
else. A suite can also sign in once for the whole run rather than once per test.

The module needs Playwright's browsers on the machine. The first time a launch finds no browser, it
installs the one it is configured for. To install by hand instead, after the first build:

```bash
pwsh bin/Debug/net10.0/playwright.ps1 install chromium
```

---

Part of **[Precept](https://autom3tion.github.io/precept-docs/)**, a .NET 10 test framework built on Microsoft.Testing.Platform.
Full documentation: [browsers](https://autom3tion.github.io/precept-docs/browsers.html#browsers) ·
[assertions on a page](https://autom3tion.github.io/precept-docs/assertions.html#on-a-page) ·
[page objects](https://autom3tion.github.io/precept-docs/dependency-injection.html#page-objects) ·
[more than one user](https://autom3tion.github.io/precept-docs/browser-sessions.html#more-than-one-user-in-a-scenario) ·
[signing in once](https://autom3tion.github.io/precept-docs/browser-sessions.html#signing-in-once) ·
[artifacts and logging](https://autom3tion.github.io/precept-docs/artifacts-and-logging.html#artifacts-and-logging)
