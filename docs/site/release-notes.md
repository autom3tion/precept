# Release notes

Every release of Precept, newest first. An entry lists what reaches a suite — features, fixes,
performance and anything that breaks. Documentation, build and test changes are left out.

The version number says how much a release moves. A fix bumps the patch, a feature bumps the minor, and
only a new major version removes or renames something a suite uses. The 0.x releases did not follow that
last rule: a minor release there could rename things too.

Before moving a suite, read every entry between the version it references and the version you are
moving to, then work through [Upgrading](upgrading.md). The entries say which areas
moved. The build, [the schema](precept.schema.json) and the
[settings reference](settings-reference.md) say exactly what.

This page is generated from the repository's
[changelog](https://github.com/autom3tion/precept/blob/main/CHANGELOG.md). Most entries are the titles of
the pull requests that went into the release, and link to them.

<!-- generated: releases -->

## 1.0.0 {#v1-0-0}

Released 2027-01-01. [All changes](https://github.com/autom3tion/precept/compare/v0.16.0...v1.0.0)

The public API is now stable. No public type, member or setting is removed or renamed before 2.0.0.

No public type, member, setting or default of Precept was removed or renamed since 0.16.0. A suite that
uses `Precept.Web` also moves to Playwright 1.66, and a few of those suites need a small change. See
[Playwright 1.66](https://autom3tion.github.io/precept-docs/upgrading.html#playwright-1.66).

Some mistakes that used to pass without a message can now stop a suite or fail its run. Check for them before you upgrade:

- An `async void` test or hook [stops the run from starting](https://autom3tion.github.io/precept-docs/upgrading.html#async-void-tests-and-hooks). Its failure used to be missed.
- A `private` hook or test in a base class used to be ignored, and [now counts](https://autom3tion.github.io/precept-docs/upgrading.html#private-hooks-and-tests-in-a-base-class). A base class and a derived class that each have a `[BeforeTest]` are refused.
- A failed `[AfterSuite]` or Reqnroll `[AfterFeature]`, an unknown ID in `--precept-tests-file`, and a test that returns `null` for its `Task` [now fail](https://autom3tion.github.io/precept-docs/upgrading.html#runs-that-used-to-pass).
- An assertion without `await` is reported as warning `PRECEPT001`. With `TreatWarningsAsErrors` [the build fails](https://autom3tion.github.io/precept-docs/upgrading.html#assertions-without-await).

### Highlights

- Precept is open source, and its [repository](https://github.com/autom3tion/precept) is public.
- Every library package is checked against an earlier release when it is built. The build fails when a public type or member was removed or changed.
- `Assert.That(async () => { … }).ToPassAsync()` [runs a block of steps again until it passes](https://autom3tion.github.io/precept-docs/assertions.html#retrying-several-steps-together). It works in every suite, with or without a browser.
- `--report-html` writes a run as [one HTML file you can open in a browser](https://autom3tion.github.io/precept-docs/running.html#html-and-trx-reports), with each test's log and failure. There is nothing to install for it.
- With `Web:WsEndpoint`, the `Headless`, `Channel`, `Proxy` and `Args` settings are [sent to the remote server](https://autom3tion.github.io/precept-docs/browser-settings.html#a-browser-somewhere-else). They used to be ignored, so check the values you have.
- The documentation is easier to read. The dashboard, browser and reporting pages are short guides with detail pages, and there are new pages on [why Precept exists](https://autom3tion.github.io/precept-docs/why-precept.html), [migrating to it](https://autom3tion.github.io/precept-docs/migrating.html) and [upgrading](https://autom3tion.github.io/precept-docs/upgrading.html).
- Coding agents can read every documentation page as Markdown, listed in [`llms.txt`](https://autom3tion.github.io/precept-docs/llms.txt). The separate agent skills are retired.
- The [MCP server](https://autom3tion.github.io/precept-docs/Precept.Mcp.html) explains the errors that stop a suite from starting, and says how to [read the Playwright trace](https://autom3tion.github.io/precept-docs/coding-agents.html#browser-tests) of a failed test as text.

### Fixes to hooks and runs

- The [run's time limit](https://autom3tion.github.io/precept-docs/execution-model.html#timeouts) covers `[BeforeSuite]`, `[AfterTest]` and `[AfterSuite]`. A hook that never returned used to hold the run open. After the run ends, whether by its limit or because it was stopped, all teardown hooks share 30 seconds.
- The same limit covers verifications and the disposal of a test's resources, its class and its scoped services. A browser or a connection that never closed used to hold the run open.
- A rerun no longer starts while the attempt that timed out is still running, and a `[NonParallelizable]` test [waits for one](https://autom3tion.github.io/precept-docs/execution-model.html#timeouts) too.
- A filter that matches no test no longer runs `BeforeRunAsync`, and starts no reporter.
- Two tests no longer share an artifact directory when their names differ only in a character a path cannot hold, or in case. Every directory name now ends in a hash.
- An ID that contains a line break can be used in `--precept-tests-file`, [as a JSON string](https://autom3tion.github.io/precept-docs/filtering.html#test-ids-in-a-file). The dashboard does this by itself.
- A test body no longer starts after its `[BeforeTest]` ran past the limit.
- A `[BeforeSuite]` that has not started when the run ends does not start.
- An ignored test stays skipped when `BeforeRunAsync` or its `[BeforeSuite]` fails. A class whose selected tests are all ignored does not run its suite hooks.
- A failing `[AfterTest]` keeps the browser's screenshot and trace, and the report names the exception the hook threw.
- A run that ends while a test waits for its retry reports that test's failure instead of crashing.
- A scoped service that throws when it is disposed is logged instead of ending the run.
- When `BeforeRunAsync` fails, later runs in the same session fail too, instead of testing an environment that was never prepared.
- A project with its own `Main` finds its tests without naming its assembly.
- A run that fails outside its tests, for example in `AfterRunAsync`, is shown as failed in the [dashboard](https://autom3tion.github.io/precept-docs/dashboard-runs.html#history) and by `precept_read_results`, with the reason. Both used to call it passed.

### Other fixes

- `Assert.Eventually` retries a request that timed out.
- An `ApiRequest` with a body can be sent more than once, and a `Content-Type` set with `WithHeader` replaces the body's own.
- An Azure DevOps test run is completed even when its last results are refused.
- The command that `precept_read_results` gives to run a test again selects that test when its name has brackets or quotes in it. It used to select the whole class.

## 0.16.0 {#v0-16-0}

Released 2026-12-22. [All changes](https://github.com/autom3tion/precept/compare/v0.15.2...v0.16.0)

### Features

- run variables from a file or the dashboard, and precept_explain_secrets ([#39](https://github.com/autom3tion/precept/pull/39)) ([`90637b7`](https://github.com/autom3tion/precept/commit/90637b7))

## 0.15.2 {#v0-15-2}

Released 2026-12-17. [All changes](https://github.com/autom3tion/precept/compare/v0.15.1...v0.15.2)

### Fixes

- screenshot every tab on failure, Api:LogRequests, and .NET 10.0.16 ([#38](https://github.com/autom3tion/precept/pull/38)) ([`9cc912a`](https://github.com/autom3tion/precept/commit/9cc912a))

## 0.15.1 {#v0-15-1}

Released 2026-11-24. [All changes](https://github.com/autom3tion/precept/compare/v0.15.0...v0.15.1)

### Fixes

- dashboard opens a trace in the viewer of the Playwright that recorded it ([#37](https://github.com/autom3tion/precept/pull/37)) ([`25432a5`](https://github.com/autom3tion/precept/commit/25432a5))

## 0.15.0 {#v0-15-0}

Released 2026-11-19. [All changes](https://github.com/autom3tion/precept/compare/v0.14.0...v0.15.0)

### Features

- Playwright 1.65 and Web:NavigationTimeoutMilliseconds ([#36](https://github.com/autom3tion/precept/pull/36)) ([`79d2c46`](https://github.com/autom3tion/precept/commit/79d2c46))

## 0.14.0 {#v0-14-0}

Released 2026-11-11. [All changes](https://github.com/autom3tion/precept/compare/v0.13.0...v0.14.0)

### Features

- Playwright 1.64 and the settings it adds to Precept.Web ([#35](https://github.com/autom3tion/precept/pull/35)) ([`0441c9d`](https://github.com/autom3tion/precept/commit/0441c9d))

## 0.13.0 {#v0-13-0}

Released 2026-10-26. [All changes](https://github.com/autom3tion/precept/compare/v0.12.1...v0.13.0)

### Features

- precept-dashboard, a local page that finds, runs and keeps your test runs ([#33](https://github.com/autom3tion/precept/pull/33)) ([`b3624fb`](https://github.com/autom3tion/precept/commit/b3624fb))

## 0.12.1 {#v0-12-1}

Released 2026-10-21. [All changes](https://github.com/autom3tion/precept/compare/v0.12.0...v0.12.1)

### Fixes

- a planned Azure DevOps run files the suites below the one it names ([#34](https://github.com/autom3tion/precept/pull/34)) ([`33435ee`](https://github.com/autom3tion/precept/commit/33435ee))

## 0.12.0 {#v0-12-0}

Released 2026-09-19. [All changes](https://github.com/autom3tion/precept/compare/v0.11.1...v0.12.0)

### Features

- recording modes for screenshots, traces, video and HAR ([#30](https://github.com/autom3tion/precept/pull/30)) ([`32ad59e`](https://github.com/autom3tion/precept/commit/32ad59e))

## 0.11.1 {#v0-11-1}

Released 2026-09-16. [All changes](https://github.com/autom3tion/precept/compare/v0.11.0...v0.11.1)

### Fixes

- keep retried attempts' logs readable in order ([#27](https://github.com/autom3tion/precept/pull/27)) ([`b308dd7`](https://github.com/autom3tion/precept/commit/b308dd7))

## 0.11.0 {#v0-11-0}

Released 2026-09-15. [All changes](https://github.com/autom3tion/precept/compare/v0.10.0...v0.11.0)

### Features

- enhance test data, docs, doc-site ([#26](https://github.com/autom3tion/precept/pull/26)) ([`ddd9eca`](https://github.com/autom3tion/precept/commit/ddd9eca))

## 0.10.0 {#v0-10-0}

Released 2026-09-10. [All changes](https://github.com/autom3tion/precept/compare/v0.9.0...v0.10.0)

### Features

- XML bodies and data contracts in Precept.Api ([#24](https://github.com/autom3tion/precept/pull/24)) ([`4994dfb`](https://github.com/autom3tion/precept/commit/4994dfb))

## 0.9.0 {#v0-9-0}

Released 2026-09-10. [All changes](https://github.com/autom3tion/precept/compare/v0.8.0...v0.9.0)

No changes. The version number was consumed by a push that reached `main` by mistake and was
reverted; the packages published as 0.9.0 are the 0.8.0 code and are unlisted on NuGet.org.

## 0.8.0 {#v0-8-0}

Released 2026-09-10. [All changes](https://github.com/autom3tion/precept/compare/v0.7.0...v0.8.0)

### Features

- Introduce run timeout configuration and enhance timeout handling ([#23](https://github.com/autom3tion/precept/pull/23)) ([`8049a21`](https://github.com/autom3tion/precept/commit/8049a21))

## 0.7.0 {#v0-7-0}

Released 2026-09-09. [All changes](https://github.com/autom3tion/precept/compare/v0.6.0...v0.7.0)

### Features

- new package - Precept.Files with XML, JSON, CSV handling and various improvements / fixes ([#22](https://github.com/autom3tion/precept/pull/22)) ([`2316d86`](https://github.com/autom3tion/precept/commit/2316d86))

## 0.6.0 {#v0-6-0}

Released 2026-09-02. [All changes](https://github.com/autom3tion/precept/compare/v0.5.1...v0.6.0)

### Features

- publish a JSON schema and a full settings reference for precept.json ([#20](https://github.com/autom3tion/precept/pull/20)) ([`fd5ca6c`](https://github.com/autom3tion/precept/commit/fd5ca6c))

## 0.5.1 {#v0-5-1}

Released 2026-09-02. [All changes](https://github.com/autom3tion/precept/compare/v0.5.0...v0.5.1)

### Fixes

- update console logging settings to improve error tracking and reduce noise ([#19](https://github.com/autom3tion/precept/pull/19)) ([`cf8f57c`](https://github.com/autom3tion/precept/commit/cf8f57c))

## 0.5.0 {#v0-5-0}

Released 2026-09-01. [All changes](https://github.com/autom3tion/precept/compare/v0.4.1...v0.5.0)

### Features

- add Precept.Screenplay, broaden the browser module, and build TRX reporting in ([#18](https://github.com/autom3tion/precept/pull/18)) ([`98e9458`](https://github.com/autom3tion/precept/commit/98e9458))

## 0.4.1 {#v0-4-1}

Released 2026-08-16. [All changes](https://github.com/autom3tion/precept/compare/v0.4.0...v0.4.1)

### Fixes

- point the package project url at the documentation site ([#16](https://github.com/autom3tion/precept/pull/16)) ([`4dd8b15`](https://github.com/autom3tion/precept/commit/4dd8b15))

## 0.4.0 {#v0-4-0}

Released 2026-08-16. [All changes](https://github.com/autom3tion/precept/compare/v0.3.0...v0.4.0)

### Features

- module owned settings ([#15](https://github.com/autom3tion/precept/pull/15)) ([`e210566`](https://github.com/autom3tion/precept/commit/e210566))

## 0.3.0 {#v0-3-0}

Released 2026-08-15. [All changes](https://github.com/autom3tion/precept/compare/v0.2.0...v0.3.0)

### Features

- precept mcp server ([#13](https://github.com/autom3tion/precept/pull/13)) ([`708c4c1`](https://github.com/autom3tion/precept/commit/708c4c1))

## 0.2.0 {#v0-2-0}

Released 2026-08-15. [All changes](https://github.com/autom3tion/precept/compare/v0.1.3...v0.2.0)

### Features

- reporting api and few integrations and fix various issues ([#12](https://github.com/autom3tion/precept/pull/12)) ([`c361430`](https://github.com/autom3tion/precept/commit/c361430))

## 0.1.3 {#v0-1-3}

Released 2026-08-13. [All changes](https://github.com/autom3tion/precept/compare/v0.1.2...v0.1.3)

### Fixes

- leave build configurations to the project, stop scaffolding metadata onto every file in a consumer project ([`6082111`](https://github.com/autom3tion/precept/commit/6082111))

## 0.1.2 {#v0-1-2}

Released 2026-08-13. [All changes](https://github.com/autom3tion/precept/compare/v0.1.1...v0.1.2)

### Fixes

- **templates**: enable implicit usings so scaffolded projects compile ([#10](https://github.com/autom3tion/precept/pull/10)) ([`cae8c19`](https://github.com/autom3tion/precept/commit/cae8c19))

## 0.1.1 {#v0-1-1}

Released 2026-08-13. [All changes](https://github.com/autom3tion/precept/compare/v0.1.0...v0.1.1)

### Fixes

- **containers**: resolve the patched SSH.NET to clear NU1903 ([#9](https://github.com/autom3tion/precept/pull/9)) ([`22ef66b`](https://github.com/autom3tion/precept/commit/22ef66b))

## 0.1.0 {#v0-1-0}

The first release. Written by hand, because there is no earlier release to describe the difference
from; every entry after this one is generated.

Precept is a .NET 10 test automation framework built directly on Microsoft.Testing.Platform, with
Gherkin authoring through a Reqnroll generator plugin.

### Packages

- **`Precept.TestPlatform`** — the runner. Discovery, parallel scheduling by declaring class, retry,
  timeouts, per-test DI scopes, TRX and Azure DevOps reporting. A test project starts here and needs
  no `Main` and no `OutputType`.
- **`Precept.Core`** — attributes, `PreceptTestContext`, settings and environment overlays, outcome
  exceptions, and the assertion engine: `await Assert.That(x).ToBeSomethingAsync(y)`, with `.Not`,
  `.Within`, `.Because`, `Assert.Eventually` and `Assert.MultipleAsync` supplied once by the runner
  so a new assertion is a single extension method.
- **`Precept.Reqnroll`** — `.feature` files compile to Precept test classes, with "Go to test"
  landing in the feature file rather than the code-behind.
- **`Precept.Api`** — a fluent HTTP client and response assertions, logged into the test report.
- **`Precept.Web`** — Playwright browser automation isolated per scenario, with screenshot, trace and
  video capture on failure.
- **`Precept.Data`** — provider-agnostic ADO.NET access for seeding and asserting.
- **`Precept.TestData`** — environment-specific data sets, dynamic values, factories that clean up
  after themselves, and pooled records leased to one test at a time.
- **`Precept.Grpc`** — pooled channels, typed clients, and assertions over status codes, deadlines
  and streaming.
- **`Precept.Containers`** — Docker-backed dependencies for a run, via Testcontainers.
- **`Precept.Templates`** — `dotnet new precept-web` and `dotnet new precept-web-reqnroll`.

Every package carries Source Link and ships `.snupkg` symbols.

<!-- /generated -->
