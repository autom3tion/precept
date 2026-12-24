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
| `dotnet test` says *"Zero tests ran"* with exit code 10 | The new version refuses the suite. `dotnet run --project <dir> -- --list-tests` prints the reason, usually [an `async void` test](#async-void-tests-and-hooks) or [a second hook](#private-hooks-and-tests-in-a-base-class). |
| `.feature` files produce no tests | Delete every `*.feature.cs` and build again. Reqnroll reuses the generated code until the feature file changes, so a new generator does not regenerate anything by itself. |
| A coding agent's advice does not fit the project | Its MCP server is another version. |

## Async void tests and hooks

Up to 0.16.0, an `async void` test or hook ran, but nothing waited for it, so a failure after its first
`await` was missed. From 1.0.0 the suite does not start, and the error names the method. Change it to
`async Task`. A test that then fails was already failing without telling you.

To find them before you upgrade, search the test projects for `async void`.

## Assertions without await

From 1.0.0 the build reports an assertion that is not awaited as warning
[`PRECEPT001`](assertions.md#a-missing-await). Such an assertion could never fail its test.

**With `TreatWarningsAsErrors` the build fails.** Write `await` in front of each one and make its method
`async Task`. If there are too many to fix at once, keep them as warnings for now, in the project file:

```xml
<WarningsNotAsErrors>$(WarningsNotAsErrors);PRECEPT001</WarningsNotAsErrors>
```

## Private hooks and tests in a base class

This section matters to a suite whose test classes share a base class.

Up to 0.16.0, a hook or a test in a base class was ignored without a message when it was `private`.
From 1.0.0 it counts like any other, so two things can change:

- **The suite does not start**, and the error says that a type has more than one hook of a kind. The
  base class and the derived class each have one, for example a `[BeforeTest]`, and the base class's
  never ran. Remove its attribute to keep what the suite did before. To run both, make the base
  class's method `protected`, remove its attribute, and call it from the derived class's hook.
- **A hook or a test runs that did not before.** Remove its attribute if it should not.

## Runs that used to pass

From 1.0.0 these fail. Each used to be reported as a success:

| What | Now |
| --- | --- |
| An `[AfterSuite]` that throws, or a Reqnroll `[AfterFeature]` | The run exits with code 10. The tests keep their verdicts. |
| An ID in `--precept-tests-file` that no test has | The other tests run, and the run exits with code 10. Write an ID that contains a line break [as a JSON string](filtering.md#test-ids-in-a-file). |
| A test or a hook that returns `null` instead of a `Task` | The test fails, because there was nothing to wait for. |

Two more things change that a script or a slow suite may notice:

- **Every artifact directory has a hash at the end of its name.** Only long names had one. A script that
  builds the name from the test's has to read the path from the TRX or the result instead.
- **A rerun waits for the attempt a timeout abandoned.** If that attempt does not end within 5 seconds, the test
  is [not rerun](execution-model.md#retries). `[NonParallelizable]` tests wait as well.

## Playwright 1.66

This section matters to a suite that uses `Precept.Web`.

`Precept.Web` ships Playwright 1.66. A test works with Playwright's own `IPage` and `ILocator`, so
what a Playwright release adds is there to use without waiting for Precept to wrap it. Since 1.65:

| What | How to use it |
| --- | --- |
| A tab opened without bringing it to the front | `context.NewPageAsync(new() { Background = true })`. |
| An MP4 recording, in Chromium only | `page.Screencast.StartAsync(new() { Path = "video.mp4" })`. The [`Video`](browser-recordings.md#what-a-test-records) setting still records WebM. |

Playwright also adds `Expect(…).ToPassAsync()`, which retries a block of steps. Use Precept's own
[`ToPassAsync`](assertions.md#retrying-several-steps-together) instead. Playwright's does not retry
inside `Assert.MultipleAsync`, where a failing `Assert.That` is collected instead of thrown.

Check these before you move:

- **A `Microsoft.Playwright` version of your own.** If a project or `Directory.Packages.props` names an
  older one, restore reports a package downgrade, `NU1605`. Remove it, or raise it to the version
  `Precept.Web` uses.
- **`IPlaywrightAssertions`.** Playwright removed this interface. Use the static methods of
  `Microsoft.Playwright.Assertions` instead.
- **A Playwright server behind `Web:WsEndpoint`.** Its Playwright has to have the same major and minor
  version as the suite's, so move the server to 1.66 at the same time.

Moving to this version changes these things a suite may notice:

- Playwright now runs event handlers, route handlers and wait predicates on a thread of its own.
  `PreceptTestContext.Current` and `Browser.Current` are `null` there. Before, they could be those of
  the test that opened the run's first browser, which was the wrong test for every other one. Read
  what the handler needs before you register it:

  ```csharp
  var test = PreceptTestContext.Current!;
  page.Request += (_, request) => test.Log(request.Url);
  ```

- Do not block in such a handler, with `.Result`, `.Wait()` or `GetAwaiter().GetResult()` on a
  Playwright call. Use `await`. All tests share the browser's connection, so a blocked handler stops
  every one of them.
- With `Web:WsEndpoint`, `Headless`, `Channel`, `Proxy` and `Args` are now sent to the server. They
  used to be ignored, so a value left in `precept.json` can start to matter. See
  [A browser somewhere else](browser-settings.md#a-browser-somewhere-else).
- An aria snapshot now marks a required control with `[required]`, and an `<option>` or `<optgroup>`
  with a `label` attribute is named by it. A `ToMatchAriaSnapshotAsync` or a `GetByRole` with a `Name`
  can match differently.
- `ILocator.WaitForFunctionAsync` waits for the promise an async predicate returns. A predicate that
  resolves to `false` now keeps waiting instead of succeeding at once.
- A cookie added with a `Url` gets that URL's path without the final slash, `/api` instead of
  `/api/`. Set `Domain` and `Path` when the scope matters.
- The browsers are newer: Chromium 161, Firefox 162 and WebKit 27.2. With `InstallBrowsers` set to
  `Never`, install them again before the first run.

Coming from a version before Playwright 1.65, note as well that Playwright runs on Node.js 26, which
on Linux needs the `libatomic1` library. A slim image may not have it, and then Playwright fails
before any browser is launched. Add `apt-get install -y libatomic1` to the image.

Playwright's [release notes](https://playwright.dev/dotnet/docs/release-notes) have the full list.
