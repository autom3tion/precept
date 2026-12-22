# Upgrading

All `Precept.*` packages are released together. Move every one of them to the new version at once,
in the whole solution, including a library of shared steps that references only `Precept.Core`. A mixed set is not supported, and it fails in ways that look like bugs.

A minor or patch release does not remove or rename a public type, a member or a setting, so it is a
version bump and a test run. A major release may, and its [release notes](release-notes.md) say what
changed. The 0.x releases did not follow this rule. Coming from one, plan for a short pass over the
suite.

## See what you have and what is out

```bash
dotnet list package
dotnet package search Precept.TestPlatform --exact-match
```

Then read the [release notes](release-notes.md) from the version you have to the one you want. They
tell you which areas changed, and that is where to look hardest. An entry names a change, not every
line it touched, so the checks below still matter.

## Change the version

With central package management the versions are in `Directory.Packages.props`. Without it they are
in each `.csproj`. Update the tools in the same change, so that they describe the version you now
use:

```bash
dotnet tool update --global Precept.Mcp
dotnet tool update --global Precept.Dashboard
```

## Three things to check

A build that succeeds proves only the first one.

| Check | Finds |
| --- | --- |
| Build the solution | Types and members that were renamed or removed. |
| Compare every settings file with [the schema](precept.schema.json) | Keys the new version no longer knows. |
| Compare the values you rely on with the [settings reference](settings-reference.md) | Defaults that moved. |

**Build errors.** A missing type or member was usually renamed, not removed. Look for its
replacement on the page that covers the area before you rewrite the code around it. Do not hold one
package back to make the build pass.

**Settings keys.** Take the most care here. A key that no longer exists in `precept.json`, or in a
`precept.{environment}.json`, is not an error, and an editor does not underline it: the file may hold
[your own sections](configuration.md#your-own-settings), and the schema cannot tell those from a
mistake. The key stops doing anything, and the suite keeps passing without it.

**Defaults.** If the suite depends on a default, write the value into `precept.json`.

**`testconfig.json`.** If you keep [one](environments.md#switching-environments-from-an-ide), check it by
hand. It holds options of the runner, not settings, so the schema does not cover it.

Then run `precept_diagnose_project` from the [MCP server](Precept.Mcp.md), if you use it, and run the
suite. The server reports `PMCP008` when its own version could disagree with the project's.

## When something is different afterwards

| Symptom | Cause |
| --- | --- |
| A Precept type, member or namespace is not found | It was renamed. See the release notes and the page that covers it. |
| A setting has no effect | Its key was renamed, so nothing reads it any more. |
| The suite passes but behaves differently | A default changed, or a setting now takes other values, for example a name instead of `true`. |
| `.feature` files produce no tests | Delete every `*.feature.cs` and build again. Reqnroll reuses the generated code until the feature file changes, so a new generator does not regenerate anything by itself. |
| A coding agent's advice does not fit the project | Its MCP server is another version. |

## Playwright 1.65

This section matters to a suite that uses `Precept.Web`.

`Precept.Web` ships Playwright 1.65. A test works with Playwright's own `IPage` and `ILocator`, so
what a Playwright release adds is there to use without waiting for Precept to wrap it. Since 1.64:

| What | How to use it |
| --- | --- |
| A locator written out as C# | `(await page.GetByRef("e2").NormalizeAsync()).ToString()` gives `GetByRole(AriaRole.Button, new() { Name = "Submit" })`, ready to paste into a page object. |
| A time limit on a CDP command | `cdp.SendAsync(method, args, new() { Timeout = 5000 })`. |

1.65 also fixes a hang in the debugger. Hovering a locator, or adding it to Watch, used to time out
with "Function evaluation timed out", and the IDE could stop showing values for the rest of the
session. The debugger now shows the locator's selector straight away.

Moving to this version changes these things a suite may notice:

- An action such as a click, a fill or a check now waits for its element to be not
  [inert](https://playwright.dev/dotnet/docs/actionability#not-inert). An action on an element
  inside an `inert` region, such as the page behind an open modal dialog, now times out instead of
  going through.
- Text the browser does not show, such as the content of a closed `<details>`, is no longer part of
  an element's accessible name. A `GetByRole` with a `Name`, and an aria snapshot, can match
  differently.
- Cookies are matched by the rules of RFC 6265. Reading the cookies for a URL no longer returns a
  host-only cookie for a subdomain, or a `Path=/api` cookie for `/apiv2`.
- `Web:Proxy`'s `Username` and `Password` now answer only the proxy. Playwright used to send them to
  websites too. A site that asks for a password needs
  [`HttpCredentials`](browser-settings.md#reaching-a-protected-environment).
- A failed web assertion is a `PlaywrightAssertionException`. Precept reports it as an assertion
  failure, as before. Any other error from Playwright during a check now fails the test with that
  error, instead of being reported as the value the assertion found.
- Playwright runs on Node.js 26, which on Linux needs the `libatomic1` library. A full Ubuntu or
  Debian image normally has it, and Playwright's own 1.65 Docker image does. A slim image may not,
  and then Playwright fails before any browser is launched. Add `apt-get install -y libatomic1` to
  the image.
- The browsers are newer: Chromium 159, Firefox 159 and WebKit 27.2. With `InstallBrowsers` set to
  `Never`, install them again before the first run.

Playwright's [release notes](https://playwright.dev/dotnet/docs/release-notes) have the full list.
