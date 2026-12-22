# Browsers

`Precept.Web` runs your tests in a real browser, through [Playwright](https://playwright.dev/dotnet/).
Every test gets a session of its own, with its own cookies and storage, so tests can run in parallel
without seeing each other. When a test fails, a screenshot and a trace are kept with its result.

Add the package to your test project:

```bash
dotnet add package Precept.Web
```

Register the module in your [startup](startup.md):

```csharp
services.AddPreceptWeb();
```

Tell it where the application is, in `precept.json`:

```json
{
  "Web": { "BaseUrl": "https://staging.example.com" }
}
```

Then write a test:

```csharp
using Microsoft.Playwright;
using Precept;
using Precept.Web;

[TestSuite("Search")]
public class SearchTests
{
    [Test("A search says what it looked for")]
    public async Task Search()
    {
        var page = await Browser.GoToAsync("/products");

        await page.GetByLabel("Search").FillAsync("desk lamp");
        await page.GetByRole(AriaRole.Button, new() { Name = "Find" }).ClickAsync();

        await Assert.That(page.GetByRole(AriaRole.Heading)).ToHaveTextAsync("Results for desk lamp");
    }
}
```

`Browser.GoToAsync` opens the test's session the first time it is used, and the session is closed when
the test ends. `page` is Playwright's own `IPage`, so everything Playwright can do is there. The
assertion waits for the text to appear, so it needs no wait in front of it. See
[checks on a page](assertions.md#on-a-page).

A test that signs in needs a password, which does not belong in the code. [Test data](test-data.md) says
where to keep it.

You do not have to install a browser first. A launch that finds none installs the one it needs, once,
and tries again. For an agent without internet access, or an image that has the browsers baked in, see
[Installing the browsers](browser-settings.md#installing-the-browsers).

## Which browser

```json
{
  "Web": { "Browser": "chromium" }
}
```

`chromium`, `firefox` and `webkit` are Playwright's own builds, downloaded into its cache. `chrome`
and `edge` are the browsers *the machine* has installed, driven through Chromium. That is what
"does it work in real Edge" asks, and Playwright's bundled Chromium cannot answer it. Their
pre-release channels are named the way the vendors name them: `chrome-beta`, `chrome-dev`,
`chrome-canary`, `edge-beta`, `edge-dev`, `edge-canary`. `safari` is accepted as a name for WebKit.

A channel can also be set on its own, which is how a pipeline moves an otherwise unchanged suite
onto the agent's browser:

```json
{
  "Web": { "Browser": "chromium", "Channel": "msedge" }
}
```

`Channel` wins when both are given. A value that is neither an engine nor a channel fails the run
with a message about `Web:Browser`.

A missing Chrome or Edge is not installed for you unless you ask for it. See
[Chrome and Edge](browser-settings.md#chrome-and-edge).

Other settings cover the [viewport size](browser-settings.md#viewport-size),
[emulating a phone](browser-settings.md#emulating-a-device), timeouts, language, proxies and
[a browser on another machine](browser-settings.md#a-browser-somewhere-else). They are all in
[Browser settings](browser-settings.md).

## More than one user in a scenario

Give a session a name to open another one beside the first, with its own cookies and storage:

```csharp
var alice = await Browser.StartAsync("alice");
var bob = await Browser.StartAsync("bob");
```

See [Several users and signing in](browser-sessions.md#more-than-one-user-in-a-scenario) for two users
in one test, and for page objects that switch between them.

## Signing in once

A suite that signs in for every test spends most of its run signing in. You can sign in once, before
the first test, save that sign-in, and have every session start from it. See
[Signing in once](browser-sessions.md#signing-in-once).

## What a test records

By default a failed test keeps a screenshot and a Playwright trace, which replays the test step by step.
Video and network recording are off. Each one is a setting with the values `Never`, `OnFailure` and
`Always`:

```json
{
  "Web": { "Video": "OnFailure" }
}
```

[Screenshots, traces and logs](browser-recordings.md) covers all of them, and the console errors a page
writes, which can fail a test too.

### Traces and HARs hold credentials

A trace or a HAR holds everything the test did: the password it typed, and the session cookie it was given. Anyone
who can open the file can sign in as that user until the session expires. Use test accounts only, and
read [what to do about it](browser-recordings.md#traces-and-hars-hold-credentials) before you send
traces to a report that many people can open.
