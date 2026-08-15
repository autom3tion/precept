![Precept — a .NET test automation framework](assets/precept-logo.png)

# Precept

A .NET 10 test automation framework with its own test runner and Gherkin authoring.

Precept implements `ITestFramework` on [Microsoft.Testing.Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro), so it owns discovery, scheduling, lifecycle and reporting — while still working with `dotnet test`, `dotnet run`, IDE test explorers and TRX reporting. Feature files are compiled by [Reqnroll](https://reqnroll.net) through a custom generator plugin that emits Precept-attributed classes.

```
.feature file
    │  Reqnroll parser + generator
    │  Precept.Reqnroll.Generator  (IUnitTestGeneratorProvider)
    ▼
[TestSuite] class with [Test] methods
    │  Precept.TestPlatform  (ITestFramework)
    ▼
Microsoft.Testing.Platform → dotnet test / IDE / TRX
```

## Contents

**Getting started**

- [Layout](#layout) — the projects, and what each one is
- [Installing](#installing) — which package to reference, a complete test project, `global.json`
- [Project templates](#project-templates) — `dotnet new precept-web`
- [Running](#running) — `dotnet test`, or the platform's own CLI

**Writing tests**

- [Writing tests](#writing-tests) — [Gherkin](#gherkin), [plain C#](#plain-c), [attributes](#attributes), [outcomes](#outcomes)
- [Test explorer navigation](#test-explorer-navigation) — why "Go to test" lands in the `.feature` file
- [Assertions](#assertions) — [what ships](#what-ships), [waiting for something to become true](#waiting-for-something-to-become-true), [on a page](#on-a-page), [on a response](#on-a-response), [writing your own](#writing-your-own)

**Configuring a suite**

- [Configuration](#configuration) — `precept.json`, and [settings of your own](#your-own-settings)
- [Environment variables](docs/environment-variables.md) — every `PRECEPT_*` variable, with its default
- [Environments](#environments) — overlays, resolution order, [switching environments from an IDE](#switching-environments-from-an-ide)
- [Startup](#startup) — `IPreceptStartup`, run-wide setup and teardown
- [Dependency injection](#dependency-injection) — lifetimes, step definitions, [page objects](#page-objects)

**Test data and modules**

- [Test data](#test-data) — [per environment](#environment-specific-data), [dynamic values](#dynamic-values), [factories](#data-the-tests-have-to-create), [pools](#pooled-data), [from Gherkin](#from-gherkin)
- [Browsers](#browsers) — installing Playwright's browsers
- [Containers](#containers) — Docker dependencies for a run

**Execution and results**

- [Execution model](#execution-model) — grouping and parallelism, [why a high `MaxParallelism` can look ignored](#why-a-high-maxparallelism-can-look-ignored), [retries, timeouts and reporting](#retries-timeouts-and-reporting)
- [Filtering](#filtering) — [from the command line](#selecting-from-the-command-line), [per environment](#removing-tests-from-an-environment), [the expression language](#the-expression-language)
- [Artifacts and logging](#artifacts-and-logging) — log lines, attachments, TRX and Azure DevOps, [seeing the Gherkin steps a scenario ran](#seeing-the-gherkin-steps-a-scenario-ran)
- [Reporting](#reporting) — ReportPortal, Teams, Azure DevOps test cases, [what the Teams card looks like](#what-the-teams-card-looks-like), [linking a run's reports to each other](#linking-a-runs-reports-to-each-other), [CI and local runs](#ci-and-local-runs), [writing a reporter](#writing-a-reporter), [what it costs a run](#what-reporting-costs-a-run)
- [Running a suite on CI](docs/ci/azure-devops.md) — an Azure Pipelines example with the whole run configuration in its **Run pipeline** dialog

**The project itself**

- [Not yet built](#not-yet-built)
- [Releasing](#releasing) — [the commit convention](#the-commit-convention) that sets the version, [what happens on merge](#what-happens-on-merge), [what a maintainer sets up once](#what-a-maintainer-has-to-set-up-once)
- [Notes for anyone extending the Reqnroll integration](#notes-for-anyone-extending-the-reqnroll-integration)

## Layout

| Project | What it is |
| --- | --- |
| `Precept.Core` | Attributes, ambient test context, settings, outcome exceptions, and the assertion engine. Referenced by test projects. |
| `Precept.TestPlatform` | The runner: discovery, parallel scheduling, retry, timeouts, result reporting. |
| `Precept.Reqnroll.Generator` | Reqnroll **generator** plugin (netstandard2.0, loaded by MSBuild). Turns `.feature` files into Precept test classes. Not a package of its own — it ships inside `Precept.Reqnroll`. |
| `Precept.Reqnroll.ReqnrollPlugin` | Reqnroll **runtime** plugin. Maps pending/ignored steps onto Precept outcomes. Packaged as `Precept.Reqnroll`. |
| `Precept.Web` | Playwright browser automation, isolated per scenario, with screenshot/trace/video capture on failure. |
| `Precept.Api` | Fluent HTTP client and response assertions, with request/response logging into the test report. |
| `Precept.Data` | Provider-agnostic ADO.NET access for seeding and asserting against a database. |
| `Precept.TestData` | Environment-specific data sets, dynamic value generation, factories that create and clean up data, and pooled records leased to one test at a time. |
| `Precept.Grpc` | Pooled channels, typed clients, and assertions over status codes, deadlines and streaming. |
| `Precept.Containers` | Docker-backed dependencies for a run, via Testcontainers, overridable by configuration. |
| `Precept.Reporting.ReportPortal` | Reports a run to ReportPortal as a launch, with logs and captured files on each test item. |
| `Precept.Reporting.Teams` | Posts a summary Adaptive Card to a Teams channel at the end of a run, in one of four layouts. |
| `Precept.Reporting.AzureDevOps` | Files the results as an Azure DevOps test run, linked to the Test Case work items scenarios name. |
| `Precept.Mcp` | An MCP server that lets a coding agent diagnose a Precept project — the silent failure modes, environment resolution, effective parallelism, filter expressions, test data, and what every module offers. Packaged as a `dotnet tool`, not a library. |
| `Precept.Sample.Tests` | Working sample: plain C# tests plus Gherkin scenarios driving the API and web modules. |
| `Precept.Tests` | The framework's own test suite — 361 tests covering discovery, execution, source location, tag parsing, assertions, test data and reporting, run on Precept itself. |
| `Precept.PackageTests` | Consumes the built packages the way an outside project would, to prove they install and work. Lives in `eng/package-tests`, outside the solution. |

## Installing

Precept ships as a set of NuGet packages. Pick the one for what you are testing; each brings in
`Precept.Core` and everything else it needs.

| Package | Install it to |
| --- | --- |
| `Precept.TestPlatform` | Run Precept tests. This is the runner — a test project starts here. |
| `Precept.Reqnroll` | Write scenarios in `.feature` files. Carries both Reqnroll plugins, so nothing else is needed for Gherkin. |
| `Precept.Api` | Call HTTP APIs. |
| `Precept.Web` | Drive a browser through Playwright. |
| `Precept.Data` | Talk to a database over ADO.NET. |
| `Precept.TestData` | Manage the users, clients, vehicles and other records the tests need. |
| `Precept.Grpc` | Call gRPC services. |
| `Precept.Containers` | Start Docker dependencies for the run. |
| `Precept.Reporting.ReportPortal` | Report runs to ReportPortal. |
| `Precept.Reporting.Teams` | Post a run summary to a Teams channel. |
| `Precept.Reporting.AzureDevOps` | File results against Azure DevOps test cases. |

`Precept.Core` is published too, but referencing it directly is only useful for a library of shared
step definitions or helpers that must not drag in the runner — or for a
[reporter of your own](#writing-a-reporter), which needs nothing else.

`Precept.Mcp` is published as a **`dotnet tool`**, not a library — it is a server a coding agent
talks to, so nothing in a test project references it:

```bash
dotnet tool install --global Precept.Mcp
```

Point an MCP client at the `precept-mcp` command, or at `dnx Precept.Mcp` to run it without
installing anything. See [`docs/packages/Precept.Mcp.md`](docs/packages/Precept.Mcp.md).

The tool package bundles its own `Precept.Core`, so the server answers out of *its* version rather
than the project's — which is why a global install, being one version for the whole machine, can
answer a second repository with the first one's rules. It reports the difference rather than hiding
it: every answer names the version behind it, and `precept_diagnose_project` raises `PMCP008` when
the two could disagree. `dnx Precept.Mcp@<version>` pins it per project.

A complete test project:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Precept.TestPlatform" Version="0.3.0" />
    <PackageReference Include="Precept.Reqnroll" Version="0.3.0" />
    <PackageReference Include="Precept.Api" Version="0.3.0" />
  </ItemGroup>

</Project>
```

That is the whole file. `Precept.TestPlatform` makes the project an executable and generates the
entry point, so there is no `Main` and no `OutputType` to write; `Precept.Reqnroll` brings the
code-behind generator, so `.feature` files compile on their own. The first build leaves a commented
`precept.json` in the project — see [Configuration](#configuration).

One thing a NuGet package cannot do for you: `dotnet test` on the .NET 10 SDK has to be told to use
Microsoft.Testing.Platform, and that setting lives in `global.json` beside the project or anywhere
above it.

```json
{
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

Without it `dotnet test` fails with *"Testing with VSTest target is no longer supported"*. Running
the test binary directly — `dotnet run -- --list-tests` — works either way.

## Project templates

Precept also ships `dotnet new` templates so a suite starts with environment switching, `precept.json`
overlays and a first test already wired.

Install locally from this repository:

```bash
dotnet new install src/Precept.Templates/templates
```

Create a project:

```bash
# Plain C# tests + Precept.Web
dotnet new precept-web -n Checkout.Web.Tests

# Reqnroll feature tests + Precept.Web
dotnet new precept-web-reqnroll -n Checkout.Web.Reqnroll.Tests
```

Each template includes:

- `global.json` set to `Microsoft.Testing.Platform` for `dotnet test` on .NET 10.
- `precept.json` with `Environment: local` and web defaults.
- `precept.staging.json` as an overlay for `staging`, reached with `--precept-environment staging`.
- A starter test (plain or `.feature` + steps).

The templates leave build configurations alone — `Debug` and `Release` as the SDK defines them, and
nothing bound to `PreceptEnvironment`. How an environment is chosen is yours to decide; see
[Environments](#environments) for the ways, including [a configuration per
environment](#switching-environments-from-an-ide).

When working from this repository before packages are published, restore/build generated projects
with the local package source:

```bash
dotnet build --source artifacts/packages --source https://api.nuget.org/v3/index.json
```

`Precept.Web` uses Playwright; install the browser once in a new project:

```bash
pwsh bin/Debug/net10.0/playwright.ps1 install chromium
```

## Running

```bash
dotnet test --project samples/Precept.Sample.Tests/Precept.Sample.Tests.csproj
```

Or run the test binary directly for the platform's own CLI:

```bash
dotnet run --project samples/Precept.Sample.Tests -- --list-tests
```

`global.json` opts `dotnet test` into the Microsoft.Testing.Platform runner, which the .NET 10 SDK requires for MTP-based projects.

On a build agent, [`docs/ci/azure-devops.md`](docs/ci/azure-devops.md) is a complete Azure Pipelines example — environment, filters, parallelism, retries and each reporter chosen from the **Run pipeline** dialog — with the two YAML files to copy into a suite's repository.

## Writing tests

### Gherkin

```gherkin
@smoke
Scenario Outline: Adding many pairs of numbers
	Given I have entered <left> into the calculator
	When I press add
	Then the result should be <total> on the screen

	Examples:
		| left | right | total |
		| 1    | 2     | 3     |
```

Step definitions are ordinary Reqnroll `[Binding]` classes. Everything Reqnroll supports — data tables, `ScenarioContext`, constructor injection, hooks — works unchanged.

### Plain C#

```csharp
[TestSuite("Checkout")]
[TestCategory("smoke")]
public class CheckoutTests
{
    [Test("A customer can check out")]
    [Retry(2, DelayMilliseconds = 200)]
    public async Task Checkout()
    {
        var response = await Rest.Post("/orders")
            .WithJsonBody(new { sku = "ABC", quantity = 2 })
            .SendAsync();

        await Assert.That(response).ToHaveStatusAsync(HttpStatusCode.Created);
        await Assert.That(response).ToHaveJsonValueAsync("status", "created");
    }
}
```

### Attributes

| Attribute | Effect |
| --- | --- |
| `[TestSuite]` | Marks a class as holding tests. Discovery skips a class without it. |
| `[Test]` | Marks a method as a test. Optional when `[TestCase]` is present. |
| `[TestCase(...)]` | One test case per row; values are coerced to the parameter types. Implies `[Test]`. |
| `[TestCategory]` | Tag for filtering and reporting. |
| `[Ignore]` | Report as skipped without running. |
| `[Retry(n)]` | Rerun on failure `n` further times, so `[Retry(1)]` gives a failing test one more go. |
| `[Timeout(ms)]` | Fail if the test overruns. |
| `[NonParallelizable]` | Run alone, with nothing else in flight. |
| `[TestSource(file, line)]` | Where the test was written, for test explorer navigation. Emitted by the Reqnroll generator; lives in `Precept.Generated` and is rarely written by hand. |
| `[BeforeSuite]` / `[AfterSuite]` | Static, once per class. |
| `[BeforeTest]` / `[AfterTest]` | Per test; the after-hook runs even on failure. |

### Outcomes

Throw `PreceptIgnoreException` to skip at runtime, `PreceptPendingException` for unimplemented work, `PreceptInconclusiveException` when the environment cannot produce a verdict, and `PreceptAssertionException` for assertion failures — which is what [assertions](#assertions) throw.

### Test explorer navigation

Every discovered test reports the file and line it was written at, so "Go to test" in Visual Studio, Rider or the VS Code Testing pane opens the source — and for a Gherkin test that source is the `.feature` file, at the `Scenario:` line, not the generated code-behind. An `Examples` row navigates to its own line in the table.

Nothing needs to be configured for this. Precept reads the test assembly's portable PDB and takes the first sequence point of each test method; Reqnroll's code-behind carries `#line` directives back into the feature file, so that sequence point already names the Gherkin. Async and iterator methods are followed onto their state machine, where the compiler actually put the body.

The generated classes also carry `[TestSource("Features/Checkout.feature", 12)]`, which takes precedence and keeps navigation working for a build without symbols. The path is project-relative so generated code stays free of machine-specific directories; the runner puts the directory back from the PDB, or by searching upwards from the test binary.

Two things turn navigation off:

- `<DebugType>none</DebugType>`, or any build that does not put a `.pdb` beside the test binary. Embedded PDBs (`<DebugType>embedded</DebugType>`) are read too. Plain C# tests then have no location at all; Gherkin tests fall back to the attribute.
- A deterministic build (`ContinuousIntegrationBuild=true`) rewrites source paths to a placeholder root. Precept checks that a path from the PDB exists before believing it, so Gherkin tests still resolve through the attribute — but plain C# tests will not resolve on the build agent. This does not affect a developer machine.

Apply `Precept.Generated.TestSourceAttribute` by hand when a test is generated by something other than Reqnroll and should point at whatever produced it. It is public for that reason and no other: it sits in its own namespace, out of IntelliSense, so it does not crowd the attributes tests are written with.

## Assertions

```csharp
await Assert.That(order.Total).ToBeEqualAsync(42.00m);
```

Every assertion is awaited, and reads as the sentence its failure prints:

```
Expected order.Total to be equal to 42.00, but found 41.50.
```

The subject names itself from the expression the test wrote, so nothing has to be repeated in a message. Pass a name when the expression is not the point: `Assert.That(total, "the basket total")`.

The `await` is the design. An assertion over a value in hand completes synchronously, but the same sentence also has to cover an element that is not on the page *yet* and a job that finishes *eventually* — so waiting lives inside the assertion instead of in a sleep in front of it, and the caller does not have to know which kind it just wrote.

### What ships

| | |
| --- | --- |
| Any value | `ToBeEqualAsync(x)`, `ToBeSameAsAsync(x)`, `ToBeNullAsync()`, `ToBeOneOfAsync(a, b)`, `ToSatisfyAsync(predicate, "be …")` |
| `bool` | `ToBeTrueAsync()`, `ToBeFalseAsync()` |
| `IComparable` | `ToBeGreaterThanAsync(x)`, `ToBeGreaterThanOrEqualAsync(x)`, `ToBeLessThanAsync(x)`, `ToBeLessThanOrEqualAsync(x)`, `ToBeInRangeAsync(a, b)` |
| `string` | `ToContainAsync(s)`, `ToStartWithAsync(s)`, `ToEndWithAsync(s)`, `ToMatchAsync(pattern)`, `ToBeEmptyAsync()` |
| Collections | `ToContainAsync(item)`, `ToHaveCountAsync(n)`, `ToBeEmptyAsync()`, `ToOnlyContainAsync(predicate, "be …")` |
| Actions | `ToThrowAsync<TException>()` (returns the exception), `ToCompleteAsync()` |

Each takes the modifiers in front of it:

```csharp
await Assert.That(basket.Items).Not.ToBeEmptyAsync();
await Assert.That(total).Because("the promo code is 10% off").ToBeEqualAsync(90m);
```

`Assert.MultipleAsync` collects failures instead of stopping at the first, so one run reports every field that is wrong:

```csharp
await Assert.MultipleAsync(async () =>
{
    await Assert.That(summary.Name).ToBeEqualAsync("Ada Lovelace");
    await Assert.That(summary.Email).ToBeEqualAsync("ada@example.com");
    await Assert.That(summary.Orders).ToHaveCountAsync(3);
});
```

### Waiting for something to become true

`Assert.Eventually` takes a way to *get* the value rather than the value, and re-reads it until the expectation holds or the timeout passes:

```csharp
await Assert.Eventually(() => Rest.Get($"/jobs/{id}").SendAsync())
            .Within(TimeSpan.FromMinutes(2))
            .ToHaveJsonValueAsync("state", "Completed");

await Assert.Eventually(() => Db.ScalarAsync<long>("select count(*) from outbox where sent = 0"))
            .ToBeEqualAsync(0L);
```

Every assertion works this way — the waiting belongs to the subject, not to the expectation. A provider that throws counts as "not there yet" and is retried; if the deadline passes it becomes the failure's cause. Defaults are in `precept.json`:

```json
{
  "Assertions": {
    "TimeoutMilliseconds": 5000,
    "PollIntervalMilliseconds": 100
  }
}
```

### On a page

`Precept.Web` maps Playwright's web-first assertions onto the same sentence. The retrying is Playwright's — Precept never polls on top of it — so these need no wait in front of them:

```csharp
var page = await Browser.PageAsync();

await Assert.That(page).ToHaveTitleAsync(new Regex("Checkout"));
await Assert.That(page.GetByRole(AriaRole.Alert)).Not.ToBeVisibleAsync();
await Assert.That(page.GetByTestId("total"), "the basket total")
            .Within(TimeSpan.FromSeconds(10))
            .ToHaveTextAsync("£42.00");
```

`ToBeVisibleAsync`, `ToBeHiddenAsync`, `ToBeAttachedAsync`, `ToBeEnabledAsync`, `ToBeDisabledAsync`, `ToBeEditableAsync`, `ToBeCheckedAsync`, `ToBeFocusedAsync`, `ToBeEmptyAsync`, `ToBeInViewportAsync`, `ToHaveTextAsync`, `ToContainTextAsync`, `ToHaveValueAsync`, `ToHaveAttributeAsync`, `ToHaveClassAsync`, `ToContainClassAsync`, `ToHaveIdAsync`, `ToHaveCssAsync`, `ToHaveCountAsync` and `ToHaveAccessibleNameAsync` cover locators; `ToHaveUrlAsync` and `ToHaveTitleAsync` cover the page. Anything not mirrored — and anything Playwright adds later — goes through `ToSatisfyAsync`:

```csharp
await Assert.That(page.Locator("main")).ToSatisfyAsync(
    "match the aria snapshot",
    expect => expect.ToMatchAriaSnapshotAsync(snapshot));
```

A failed web assertion keeps Playwright's call log, which is the part that says what the page actually looked like on each retry:

```
Expected the heading to have the text "Sign out", but found 'Sign in'.
Because the page has loaded.
Call log:
  - Expect "ToHaveTextAsync" with timeout 700ms
  - waiting for Locator("#heading")
    8 × locator resolved to <h1 id="heading">Sign in</h1>
      - unexpected value "Sign in"
```

The wait is `Web.AssertionTimeoutMilliseconds` (5 s), separate from `Web.TimeoutMilliseconds` — how long an *action* waits for an element is usually far longer than a check should hang around for. `.Within(…)` overrides it per assertion.

### On a response

`Precept.Api` adds `ToHaveStatusAsync`, `ToBeSuccessfulAsync`, `ToHaveHeaderAsync`, `ToContainAsync`, `ToHaveJsonValueAsync` and `ToRespondWithinAsync`, plus narrowing helpers that hand the rest of the response to the general assertions:

```csharp
var response = await Rest.Get("/orders/42").SendAsync();

await Assert.That(response).ToBeSuccessfulAsync();
await Assert.That(response).JsonAt("customer.email").ToEndWithAsync("@example.com");
await Assert.That(response).Json<Order>().ToSatisfyAsync(o => o.Lines.Count == 2, "have two lines");
```

Every failure carries the request line and the body, because that is always the next question.

### Writing your own

An assertion is an extension method on `Subject<T>` that hands an `Expectation<T>` to the engine. There is no registration, no base class, and no difference between one you write and one Precept ships:

```csharp
using Precept.Assertions;

public static class InvoiceAssertions
{
    public static Task ToBeOverdueAsync(this Subject<Invoice> subject) =>
        subject.ExpectAsync(Expectation.For<Invoice>(
            "be overdue",                                                  // completes "Expected … to …"
            invoice => !invoice.Paid && invoice.DueDate < DateTime.UtcNow,
            invoice => $"an invoice due {invoice.DueDate:d} that was {(invoice.Paid ? "paid" : "unpaid")}"));
}
```

```
Expected invoice to be overdue, but found an invoice due 12/08/2026 that was unpaid.
```

That one method now supports everything the built-in assertions do — `.Not` inverts it, `Assert.Eventually` retries it, `.Because` and `.Within` reach it, and `Assert.MultipleAsync` collects it — because those live in the engine rather than in the assertion.

Two more pieces are there when a module needs them:

- **`subject.Map(selector, name)`** narrows a subject to a part of itself, keeping every modifier and the re-reading. `Assert.That(response).Status()` is one line of `Map`, and it composes: `Assert.Eventually(…).JsonAt("state").ToBeEqualAsync("Done")` re-reads the whole response and re-selects the field on every attempt.
- **`new Expectation<T>(description, evaluate)`** is the raw form, for a check that waits on its own or writes its own failure text. It sees `AssertionContext.IsNegated` and `.Timeout` and answers with `AssertionOutcome.Satisfied` or `AssertionOutcome.Failed(actual, detail)` — which is exactly how `Precept.Web` hands negation and the timeout down to Playwright's `Expect()` and keeps its call log.

For a one-off, `ToSatisfyAsync(predicate, "be …")` needs no method at all.

## Configuration

`precept.json` beside the test binary, overlaid in turn by `precept.{environment}.json` and `PRECEPT_*` environment variables — each one winning over the last:

```json
{
  "MaxParallelism": 8,
  "ParallelScope": "Class",
  "DefaultTimeoutMilliseconds": 60000,
  "Web": { "BaseUrl": "https://staging.example.com", "Browser": "chromium", "Headless": true },
  "Api": { "BaseUrl": "https://api.staging.example.com" },
  "ConnectionStrings": { "Default": "Host=localhost;Database=app" }
}
```

Comments and trailing commas are allowed in these files; .NET's JSON configuration provider skips them.

Every setting in these files can also be set from the environment — `Web:Headless` is
`PRECEPT_WEB__HEADLESS` — which is how a pipeline overrides a run and how a credential stays out of
source control. [`docs/environment-variables.md`](docs/environment-variables.md) is the complete
list, with each default.

`Precept.TestPlatform` copies `precept.json` and every `precept.*.json` beside it to the output directory, so adding one of these files is all there is to it — no `<None Update>` to write. Set `<EnablePreceptSettingsCopy>false</EnablePreceptSettingsCopy>` to take that over yourself; a file the project already gives `CopyToOutputDirectory` is left alone either way.

You do not have to write the first one. A project that builds with no `precept*.json` in it gets a commented `precept.json` from the package — created and copied to the output directory in that same build, then yours to edit and commit. The file is only ever written when the project has none at all, so an existing one is never touched and a suite that keeps nothing but an overlay is left alone. Deleting the file, though, is not remembered: the next build writes it again unless the project says otherwise.

```xml
<PropertyGroup>
  <EnablePreceptSettingsScaffold>false</EnablePreceptSettingsScaffold>
</PropertyGroup>
```

### Your own settings

Precept does not try to model everything a suite might need to configure — auth, tenants, feature flags, a service address. Put those in the same file under a section of your own, and bind them onto a class you write:

```json
{
  "Api": { "BaseUrl": "https://api.staging.example.com" },
  "Auth": { "TokenEndpoint": "https://id.example.com/token", "ClientId": "test-runner" }
}
```

```csharp
public sealed class AuthSettings
{
    public string? TokenEndpoint { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public int TimeoutMilliseconds { get; set; } = 10_000;
}

public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    {
        services.AddPreceptSettings<AuthSettings>();
        services.AddSingleton<ITokenProvider, TokenProvider>();
    }
}
```

`AuthSettings` is then a singleton like any other, injected into step definitions, page objects and fixtures:

```csharp
[Binding]
public class AuthSteps(AuthSettings auth, ITokenProvider tokens) { }
```

The section name defaults to the type's name without a `Precept` prefix or a `Settings`/`Options` suffix — `AuthSettings` reads `"Auth"`. Pass one explicitly for anything else, including nested sections:

```csharp
services.AddPreceptSettings<AuthSettings>("Tenants:Primary");
services.AddPreceptSettings<AuthSettings>(configure: a => a.ClientSecret = Vault.Read("client-secret"));
```

Custom sections get the same treatment as the built-in ones: overlaid by `precept.{environment}.json`, then overridden by environment variables — `PRECEPT_AUTH__CLIENTSECRET` sets `Auth:ClientSecret`, which is how a secret stays out of source control. Properties absent from configuration keep their defaults, so a section is optional. A `configure` callback runs after binding and wins.

To read a section without registering it — to branch on it while wiring services, say — use `settings.GetSection<T>()`. The raw `IConfiguration` is on `settings.Configuration` if you need it.

## Environments

The environment names the overlay: `staging` loads `precept.staging.json`, and `Precept.TestData` loads `testdata.staging.json` beside every data file. It is resolved once per run, first of these to say anything:

| | Source | For |
| --- | --- | --- |
| 1 | `--precept-environment staging` | CI, and anything driven from a shell |
| 2 | `PRECEPT_ENVIRONMENT` | a build agent, a container |
| 3 | `DOTNET_ENVIRONMENT` | a suite that already sets it |
| 4 | the build configuration | **switching environments in an IDE** |
| 5 | `"Environment"` in `precept.json` | the team's default |
| 6 | — | `local` |

An `"Environment"` key in an overlay does nothing: the overlay is chosen before it is read.

```bash
dotnet run --project samples/Precept.Sample.Tests -- --precept-environment staging
dotnet test --project samples/Precept.Sample.Tests/Precept.Sample.Tests.csproj -- --precept-environment staging
```

Every run says which environment it used, and complains when the overlay for it is not there — the case where a typo quietly runs the suite against the defaults:

```
[Precept] Environment 'staging'. Filter excluded 5 of 33 tests.
[Precept] There is no 'precept.nope.json' beside the test binary, so the run is using 'precept.json' alone.
```

### Switching environments from an IDE

Neither Visual Studio's Test Explorer nor VS Code's testing pane has anywhere to type a runner argument, and editing a committed file to switch leaves you with a modified working tree to remember not to push. **Make each environment a build configuration instead** — the IDE already has a picker for those.

Declare them once, in the test project or in `Directory.Build.props`:

```xml
<PropertyGroup>
  <Configurations>Debug;Release;Dev;Stage</Configurations>
</PropertyGroup>

<PropertyGroup Condition="'$(Configuration)' == 'Dev'">
  <PreceptEnvironment>dev</PreceptEnvironment>
</PropertyGroup>

<PropertyGroup Condition="'$(Configuration)' == 'Stage'">
  <PreceptEnvironment>stage</PreceptEnvironment>
</PropertyGroup>
```

That is the whole consumer side. `Precept.TestPlatform` carries `PreceptEnvironment` into `runtimeconfig.json` as a `Precept.Environment` property, and Precept reads it back at startup. Pick **Stage** from the configuration list and Test Explorer runs against Stage; pick **Dev** and it runs against Dev. Nothing to edit, nothing to leave modified, nothing to push by accident — the selected configuration is IDE state, not a file in your repository. From a shell it is `dotnet test -c Stage`.

Each configuration builds to its own `bin/Stage/`, so switching costs a rebuild, and the two never overwrite each other's output. Add the configurations to the solution too (Visual Studio: Build → Configuration Manager) so the picker offers them.

An environment variable or `--precept-environment` still overrides the build, which is what keeps CI in charge of its own runs.

> `.runsettings` does **not** work here. It is a VSTest concept, and Precept is a Microsoft.Testing.Platform framework with no VSTest bridge: `dotnet test --settings …` runs zero tests and exits 5. The platform has no `--settings` option at all. Its replacement is `testconfig.json` in the project directory, which sets any runner option and is copied to the output as `{AssemblyName}.testconfig.json` by `Microsoft.Testing.Platform.MSBuild`:
>
> ```json
> { "commandLineOptions": { "precept-environment": "stage" } }
> ```
>
> Reach for it over a build configuration only when you want one machine's override without touching the project file — it outranks `precept.json`, so gitignore it if that is what you are using it for.

To run against two environments at once — a smoke pack against staging while a regression pack runs locally — use two shells rather than one IDE:

```bash
dotnet run --project samples/Precept.Sample.Tests -- --precept-environment staging --precept-filter "smoke" &
dotnet run --project samples/Precept.Sample.Tests -- --precept-environment local --precept-filter "not smoke"
```

## Startup

A project may declare one `IPreceptStartup` to register services and run assembly-wide setup:

```csharp
public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    {
        services.AddPreceptApi();
        services.AddPreceptWeb();
        services.AddPreceptData(cs => new NpgsqlConnection(cs));
    }

    public Task BeforeRunAsync(IServiceProvider services) => SeedReferenceDataAsync();
}
```

`ConfigureServices` is required — write it with an empty body if the suite registers nothing, since an explicit declaration is what stops a mistyped signature from compiling. `BeforeRunAsync` and `AfterRunAsync` are optional.

Anything registered here is resolvable from `PreceptTestContext.Current.Services`.

The run's container is disposed once `AfterRunAsync` has returned, so a singleton that implements
`IDisposable` or `IAsyncDisposable` — a container host, test data created for the whole run, a
client holding connections — gets its teardown without the project having to arrange it.

## Dependency injection

Registrations go in one place — the `IServiceCollection` above — and reach both plain C# tests and Reqnroll step definitions.

Each test runs in its own DI scope, so the lifetimes mean what you would expect:

| Lifetime | Scope |
| --- | --- |
| `AddSingleton` | One for the whole run. Shared by every scenario, including parallel ones. |
| `AddScoped` | One per test, and per retry attempt. Disposed with the test. |
| `AddTransient` | One per resolution. |

Step definitions take their dependencies through the constructor. Precept builds `[Binding]` classes out of its own container, so a step class can mix both sides — a page object from `ConfigureServices`, a `ScenarioContext` from Reqnroll:

```csharp
[Binding]
public class WebSteps(SignInPage signIn, ScenarioContext scenario)
{
    [When("I sign in as {string}")]
    public Task WhenISignIn(string user) => signIn.SignInAsync(user, "secret");
}
```

One instance of a binding class serves the whole scenario, as it does under Reqnroll's own container, so field state survives from step to step. A binding class that is `IDisposable` is disposed with the test. Registering a type with Reqnroll directly — from your own plugin or a `[BeforeScenario]` hook — still wins for that type.

### Page objects

A page object takes an `IPageContext` — registered scoped by `AddPreceptWeb()`, as is the `PageContext` class behind it, both resolving to one instance per test — and reads `Page` from it where it uses it. Locators are then plain properties, and no method on a page object has to be `async` just to reach the browser:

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

The indirection is what makes moving between tabs work. Assign `Page` and every page object holding that context follows, because each one re-reads the property — including one that took the class where another took the interface:

```csharp
var popup = await context.Page.RunAndWaitForPopupAsync(() => context.Page.ClickAsync("#invoice"));
context.Page = popup;                      // or: await context.NewPageAsync();
```

Read `context.Page` per use rather than copying it into a field in the constructor — a stored page keeps pointing at the tab it was, which is the staleness this type exists to avoid.

Precept never opens a browser on its own. A session belongs to the test that started it, so the suite decides which tests pay for one — normally a tagged hook:

```csharp
[Binding]
public class BrowserHooks
{
    [BeforeScenario("@web")]
    public Task StartBrowser() => Browser.StartAsync();
}
```

`[BeforeTest]` does the same for a plain C# suite, and a step that calls `Browser.PageAsync()` or `Browser.GoToAsync(...)` starts one implicitly. A test that reaches `context.Page` having started nothing fails saying so. `Browser.Current` answers whether this test has a session without starting one.

`samples/Precept.Sample.Tests` wires exactly this up.

## Test data

Almost every suite needs records to exist before a scenario can start: a user to sign in as, a
client to place an order for, a vehicle to book in. `Precept.TestData` is where those live, so they
stop being string literals scattered through step definitions.

```csharp
public void ConfigureServices(IServiceCollection services, PreceptSettings settings) =>
    services.AddPreceptTestData();
```

```json
// testdata.json, beside the test binary
{
  "users": {
    "admin": { "username": "admin@acme.test", "password": "{{env:ADMIN_PASSWORD}}" }
  },
  "clients": {
    "new": { "name": "Acme {{unique}}", "email": "acme-{{unique}}@acme.test" }
  }
}
```

```csharp
var admin = TestData.Get<TestUser>("admin");        // users:admin
var van = TestData.Get<Vehicle>("vehicles:van");    // or by full path
var password = TestData.Value("users:admin:password");
```

`TestUser` reads `users`, `Vehicle` reads `vehicles`, `Company` reads `companies`: the set is the
plural of the type name, with a `Test` prefix and a `Data`/`Dto`/`Model` suffix dropped. Name it
yourself with `[TestDataSet("people")]` on the type, or `data.Map<Person>("users")` at registration.
Lookups are case-insensitive, so a file written in lower case matches.

The module's own types live in the `Precept` namespace, so a step definition that already uses
Precept needs no further `using`.

Data files must reach the output directory:

```xml
<ItemGroup>
  <None Update="testdata*.json" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

### Environment-specific data

`testdata.json` is overlaid by `testdata.{environment}.json` and then by `PRECEPT_TESTDATA__*`
environment variables, the same order Precept uses for settings, and against the same environment —
see [Environments](#environments) for how that is chosen. An overlay only has to carry what differs:

```json
// testdata.staging.json
{ "users": { "admin": { "username": "admin@staging.acme" } } }
```

The password is a different matter, and this is why the environment variables exist:

```bash
PRECEPT_TESTDATA__USERS__ADMIN__PASSWORD='...'
```

That sets `users:admin:password` without it ever being written down in the repository. `__` becomes
the `:` separator, exactly as `PRECEPT_WEB__BASEURL` works for settings.

Load more files — one per domain area, say — with `data.AddJsonFile("vehicles.json")`, which brings
its own `vehicles.{environment}.json` overlay along. `TestData:Files` and `TestData:Directory` in
`precept.json` do the same from configuration; `TestData:LeaseTimeoutMilliseconds` is there too.

### Dynamic values

Anything in a data file may carry `{{token}}` placeholders, expanded when the value is read rather
than when the file is loaded. A suite that inserts the same email address on every run fails on the
second one; this is the answer to that.

| Token | Gives |
| --- | --- |
| `{{unique}}` | A short id, the same everywhere in one scenario and different in the next. |
| `{{unique:buyer}}` | A second, independent one, for when a scenario needs two. |
| `{{guid}}`, `{{guid:N}}` | A GUID, optionally in a .NET format. |
| `{{now}}`, `{{now:yyyy-MM-dd}}`, `{{now:+2d:HH:mm}}`, `{{today}}` | A UTC timestamp, optionally shifted by `d`, `h`, `m`, `s` or `y`, and formatted. |
| `{{random}}`, `{{random:1000-9999}}` | A number, optionally in an inclusive range. |
| `{{digits:6}}`, `{{letters:8}}`, `{{alphanumeric:10}}` | Random text of that length. |
| `{{env:BUILD_ID}}`, `{{env:BUILD_ID\|local}}` | An environment variable, with an optional fallback. |
| `{{setting:Api:BaseUrl}}` | A value from `precept.json`. |
| `{{ref:users:admin:username}}` | Another test data value, so two records agree. |

Add your own for whatever the domain needs — a VIN with a valid check digit, a national insurance
number, an IBAN:

```csharp
services.AddPreceptTestData(data => data.AddToken("vin", c => Vin.Generate(c.Argument)));
```

Stability is what makes these usable. Within one scenario, `Get<Client>("new")` returns the same
client every time it is asked, so the `{{unique}}` in the name and the one in the email agree and
every step sees what the first one created. `New<Client>("new")` deliberately breaks that: it reads
another one, with its own generated values, which is how a scenario gets two different customers.
A retry generates fresh values, because a test that failed on a duplicate key needs a rerun to stop
colliding with what it already inserted.

### Data the tests have to create

Reading a template only goes so far — most data has to exist in the system under test. A factory
says how to put it there and how to take it away:

```csharp
services.AddPreceptTestData(data => data.Factory<Client>(
    create: async (_, client) =>
    {
        var created = await Rest.Post("/clients").WithJsonBody(client).SendAsync();
        await Assert.That(created).ToHaveStatusAsync(HttpStatusCode.Created);
        return created.Json<Client>();
    },
    delete: async (_, client) => await Rest.Delete($"/clients/{client.Id}").SendAsync()));
```

```csharp
var client = await TestData.CreateAsync<Client>("new");
```

The template comes from `clients:new`, the factory creates it through whatever the suite already
uses — an API call, a database insert, a gRPC request — and the delete runs when the test ends,
after the `[AfterTest]` hook and whatever the verdict was.

| Call | Lifetime |
| --- | --- |
| `CreateAsync<T>(key)` | One per call, removed when the test ends. |
| `GetOrCreateAsync<T>(key)` | One per test, however many steps ask for it. |
| `SharedAsync<T>(key)` | One per run, removed when the run ends. Treat it as read-only: parallel tests share it. |

### Pooled data

Some data cannot be generated and cannot be shared: three pre-provisioned accounts on a partner
system, a handful of licensed test vehicles. Declare that set as a pool and a scenario takes one
for its own:

```json
{ "drivers": [ { "username": "driver-one" }, { "username": "driver-two" } ] }
```

```csharp
var driver = await TestData.LeaseAsync<TestUser>("drivers");
await signIn.SignInAsync(driver.Value.Username, driver.Value.Password);
```

Nothing else in the run holds that item until the lease is released, which happens when the test
ends — a scenario that throws does not take an account down with it. Dispose the lease to give it
back sooner. When every item is in use, the next test waits, and gives up after
`TestData:LeaseTimeoutMilliseconds` with an inconclusive verdict rather than a failure: running out
of accounts is an environment problem, not a defect in the code under test.

### From Gherkin

Steps refer to data by name, so the feature file says what the scenario means rather than what the
credentials are:

```gherkin
Given I am signed in as the "admin" user
When I create a client
Then the client should appear on the dashboard
```

```csharp
[Binding]
public class ClientSteps(SignInPage signIn)
{
    [Given("I am signed in as the {string} user")]
    public Task SignIn(string key)
    {
        var user = TestData.Get<TestUser>(key);
        return signIn.SignInAsync(user.Username, user.Password);
    }

    [When("I create a client")]
    public Task CreateClient() => TestData.GetOrCreateAsync<Client>("new");
}
```

`TestData.Resolve("buyer-{{unique}}@acme.test")` expands tokens in a string that came from the
feature file itself, for the cases where the value belongs in the scenario rather than in a data
file. `samples/Precept.Sample.Tests` runs all of this against its in-process stub.

## Browsers

The web module needs Playwright's browsers on the machine. After the first build:

```bash
pwsh samples/Precept.Sample.Tests/bin/Debug/net10.0/playwright.ps1 install chromium
```

Without PowerShell, invoke the bundled driver directly:

```bash
samples/Precept.Sample.Tests/bin/Debug/net10.0/.playwright/node/darwin-arm64/node samples/Precept.Sample.Tests/bin/Debug/net10.0/.playwright/package/cli.js install chromium
```

## Containers

`Precept.Containers` starts a dependency once per run and hands tests its address, falling back to a configured address so the same suite runs against a throwaway container locally and a deployed environment in CI:

```csharp
services.AddPreceptContainers(host => host.Register(
    "greeter",
    "my/greeter:latest",
    c => c.WithPortBinding(5000, true)
          .WithWaitStrategy(Wait.ForUnixContainer().UntilPortIsAvailable(5000)),
    addressOverride: settings.Api.BaseUrl));
```

## Execution model

Tests are grouped by declaring class, and `MaxParallelism` bounds how many units of work are in flight at once. `ParallelScope` decides what a unit is:

| `ParallelScope` | One unit is | Tests of one class |
| --- | --- | --- |
| `"Class"` (default) | a whole class | run one after another |
| `"Test"` | a single test | may run at the same time |

Anything marked `[NonParallelizable]` runs afterwards, one class at a time, whichever scope is set — a single non-parallelizable test takes its whole class into that phase, so its `[BeforeSuite]`/`[AfterSuite]` pair stays in one piece.

### Why a high `MaxParallelism` can look ignored

Because the default unit is a class, and the Reqnroll generator emits **one class per `.feature` file**, a suite of two feature files never puts more than two units in flight — `"MaxParallelism": 8` leaves six slots empty and the run is as slow as its longest feature. Precept says so at the start of a run when the gap is large enough to matter.

Setting `"ParallelScope": "Test"` schedules every scenario individually, so few-but-long feature files can use the whole limit. What you give up is ordering *within* a feature:

- Scenarios of one feature no longer see each other's leftovers in a fixed order — a static field, a row a previous scenario inserted, a value stashed in a step-definition field.
- Reqnroll takes a pooled runner per scenario, so its own `[BeforeFeature]`/`[AfterFeature]` hooks run once per runner rather than once per feature. This is how Reqnroll behaves under every parallel-capable provider.
- Precept's own `[BeforeSuite]` still completes before the class's first test starts, and `[AfterSuite]` still runs after its last one finishes.

Put `[NonParallelizable]` on the few classes that genuinely need the old ordering and leave the rest test-scoped, rather than holding the whole run back for them.

### Retries, timeouts and reporting

`[Retry(n)]` counts **reruns, not runs**: a test always runs once, and `n` is how many further goes it gets while it keeps failing. `[Retry(1)]` runs a failing test twice, `[Retry(0)]` is the same as no attribute at all. `"DefaultRetries"` in `precept.json` says the same for tests carrying no attribute, and defaults to `0`.

Retry only reruns hard failures — a skip or an inconclusive verdict will not change on a rerun. Timeouts are enforced with a linked cancellation token and reported as `TimeoutException`. Each result carries timing information, category metadata and artifact paths through to the platform's reporters.

A test that was actually rerun keeps every attempt in its output, each block headed by the attempt it belongs to and how that attempt ended:

```
[Attempt 1 of 3] Failed: Expected status 200 but received 503.
Given the catalogue service is reachable
When the client requests the catalogue
[Attempt 2 of 3] Passed
Given the catalogue service is reachable
When the client requests the catalogue
```

Without it a scenario that failed twice and passed on the third reported one clean green run, with nothing to say what had gone wrong. The header appears only when a rerun actually happened, so a test that passes first time reads as it always did. A test's duration covers every attempt it made, including the `DelayMilliseconds` between them.

## Filtering

Two filters, one expression language. `--precept-filter` **selects** among the tests a run has; the `Filter` section of `precept.json` decides **which tests the run has at all**.

### Selecting from the command line

```bash
dotnet run --project samples/Precept.Sample.Tests -- --precept-filter "smoke and not slow"
dotnet run --project samples/Precept.Sample.Tests -- --precept-filter "(@api or @web) and not @wip"
dotnet run --project samples/Precept.Sample.Tests -- --precept-filter "name:*checkout*"
```

> The value must not **start** with `@`: Microsoft.Testing.Platform reads a leading `@` as a response-file reference and will look for a file by that name. Write `"smoke and not @slow"` or wrap the whole thing in parentheses.

### Removing tests from an environment

Some tests have no business running somewhere: a suite that creates and deletes records, a pack that needs a payment sandbox, browser tests on an agent with no browsers. `[Ignore]` is the wrong tool — it reports them as skipped, they still clutter the report, and they still sit in the test explorer waiting for someone to click Run.

```json
{
  "Filter": {
    "Include": "smoke or regression",
    "Exclude": "wip or name:*PayPal* or class:*.LegacyTests"
  }
}
```

A test survives when `Include` is empty or matches it, and `Exclude` is empty or does not. Anything else is gone before discovery reports a thing: not published to the test explorer, not reachable by `--precept-filter`, not reachable by uid from a stale explorer tree, and — when a class loses every test it had — its `[BeforeSuite]` and `[AfterSuite]` hooks never run either.

Both are single expressions rather than lists of tags, which is what makes them overridable. `precept.prod.json` replaces the base filter outright, an empty string clears it, and `PRECEPT_FILTER__EXCLUDE` overrides both from CI:

```json
{ "Filter": { "Exclude": "wip" } }
```

A JSON array could do neither: `IConfiguration` merges arrays element by element across overlays, and an empty one clears nothing.

### The expression language

| Form | Matches |
| --- | --- |
| `smoke`, `@smoke`, `tag:smoke` | a test category |
| `name:Checkout` | the test's display name |
| `class:LegacyTests` | the declaring class, by name or full name |

Operands combine with `and`, `or`, `not`, parentheses and the `&&`/`||`/`!` spellings; `not` binds tightest, then `and`, then `or`. Matching is case-insensitive throughout and the leading `@` on a tag is optional.

Every operand is a glob — `*` for any run of characters, `?` for one — so a substring match is `name:*checkout*`, and a pattern with no wildcard is an exact match. Wrap anything with spaces in double quotes, which also protects parentheses and operator words:

```
name:"A customer checks out (with a card)"
```

## Artifacts and logging

`PreceptTestContext.Current` is ambient for the running test and flows across `await`. `Log(...)` lines become that test's standard output; `AttachAsync(...)` records files. `RegisterForDisposal(...)` ties a resource to the test — disposed after the after-scenario hook, so hooks can still capture diagnostics from it.

What a test logged is reported as the platform's `StandardOutputProperty`, so it reaches a TRX as `<StdOut>`, a test explorer's output pane, and every [reporter](#reporting) — whether the test passed or failed. A failure additionally repeats the log under its message, so a failed test explains itself even where output is suppressed.

### Seeing the Gherkin steps a scenario ran

Reqnroll traces each step as it executes, and Precept routes that trace into the running test rather than to the process console. That is what puts the steps in the TRX, in a test explorer, and on a ReportPortal test item — and it is why two scenarios running in parallel no longer interleave their steps.

The console is the platform's decision, not Precept's, and it takes two flags — `Normal` output does not list passing tests at all, so there is nowhere to hang their output:

```bash
dotnet run --project tests/Acme.Tests -- --output Detailed --show-stdout All
```

```
пройдено Adding two numbers (105ms)
  Standard output
    Given a clean calculator
    -> done: CalculatorSteps.GivenACleanCalculator() (0,0s)
    When I press add
    add(50 + 70) = 120
    -> done: CalculatorSteps.WhenIPressAdd() (0,0s)
```

Anything a step logs itself lands in the right place in that sequence. Under `dotnet test` the same flags work for failing and skipped tests, but the SDK's own logger never lists passing ones, so a passing scenario's steps are only in the TRX and the reporters. Whether successful steps are traced at all stays Reqnroll's call, through `trace.traceSuccessfulSteps` in `reqnroll.json`.

Each test writes into its own directory under `ArtifactDirectory`. The directory is named after the test but deliberately kept short — Windows caps a full path at 260 characters, and past that an artifact is still written while the TRX writer's copy of it fails with "attachment not found".

Recorded files are reported to the platform as file artifacts of the test that produced them. With `--report-trx` they are copied next to the `.trx` and listed as `<ResultFile>` entries of that test's result, which is what Azure DevOps' `PublishTestResults` task uploads as attachments:

```yaml
- task: PublishTestResults@2
  inputs:
    testResultsFormat: VSTest
    testResultsFiles: '**/*.trx'
    publishRunAttachments: true
```

Precept implements the platform's `ITrxReportCapability`, so a TRX also carries the declaring class name, the test's categories as `<TestCategory>` entries, the lines it logged as `<StdOut>`, and its failure split into `<ErrorInfo><Message>` and `<StackTrace>`.

## Reporting

A TRX is a file on the agent. Reporting is the other direction: the run's results going out to somewhere people already look — a ReportPortal dashboard, a Teams channel, the Test Case work items in Azure DevOps — or somewhere only your team has.

Three integrations ship, and the interface behind them is the same one you would implement yourself.

| Package | Sends |
| --- | --- |
| `Precept.Reporting.ReportPortal` | A launch per run, a suite per feature, a test item per scenario, with logs and captured files attached. |
| `Precept.Reporting.Teams` | One Adaptive Card at the end of a run: the verdict, the counts, the pass rate, and a link to the build. |
| `Precept.Reporting.AzureDevOps` | A test run whose results are filed against the Test Case work items your scenarios name, in their titles or in a tag. |

Reference the package and register it in your [startup](#startup); everything else is configuration:

```csharp
public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    {
        services.AddPreceptReportPortalReporting();
        services.AddPreceptTeamsReporting();
        services.AddPreceptAzureDevOpsReporting();
    }
}
```

```json
{
  "Reporting": {
    "ReportPortal": { "Endpoint": "https://rp.example.com", "Project": "acme_regression" },
    "Teams": { "Variant": "Pipeline", "NotifyOn": "Failure" },
    "AzureDevOps": { "OrganizationUrl": "https://dev.azure.com/acme", "Project": "Web", "TestPlanId": 412 }
  }
}
```

Endpoints belong in `precept.json`; keys and webhook URLs do not. They are credentials, and the environment-variable override is what keeps them out of source control — `PRECEPT_REPORTING__REPORTPORTAL__APIKEY`, `PRECEPT_REPORTING__TEAMS__WEBHOOKURL`, `PRECEPT_REPORTING__AZUREDEVOPS__PERSONALACCESSTOKEN`.

Each package's page documents its own settings: [ReportPortal](docs/packages/Precept.Reporting.ReportPortal.md), [Teams](docs/packages/Precept.Reporting.Teams.md), [Azure DevOps](docs/packages/Precept.Reporting.AzureDevOps.md). What a pipeline has to pass them, and where the credentials come from, is [`docs/ci/azure-devops.md`](docs/ci/azure-devops.md).

### What the Teams card looks like

A channel is where a run is *noticed*. It is not where it is diagnosed — a stack trace pasted into one buries the next suite's card and is unreadable where it lands. So the card answers the questions a channel actually asks, and links to the place that answers the rest:

```
┌──────────────────────────────────────────────┐
│ ❌  Checkout regression                       │   ← tinted green or red, edge to edge
│     4 of 133 failed · 7 m 24 s                │
├──────────────────────────────────────────────┤
│    126        4         3         2           │
│  Passed    Failed   Skipped    Flaky          │
│                                               │
│  Pass rate                  97% · 126 of 130  │
│  ▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓░░░░  │
│                                               │
│  Environment   staging                        │
│  [ Open build 20260814.3 ]                    │
└──────────────────────────────────────────────┘
```

Four layouts ship, and `Variant` picks one — in code, in `precept.json`, or as `PRECEPT_REPORTING__TEAMS__VARIANT` for a single run:

| Variant | Card |
| --- | --- |
| `Summary` *(default)* | The above: verdict, counts, pass rate, environment. No failure messages. |
| `Compact` | One line — verdict, pass rate, duration, button. For a channel that hears from a dozen suites a day. |
| `Detailed` | `Summary`, then the failed tests and their messages. This is the old card's content, capped by `MaxFailuresListed` and `MaxFailureMessageLength`. |
| `Pipeline` | `Summary`, then the build: pipeline, build number, branch, commit, who queued it. |

```csharp
services.AddPreceptTeamsReporting(teams => teams.Variant = PreceptTeamsCardVariant.Pipeline);
```

**The build the card points at is the agent's, not a setting.** `BUILD_BUILDID` and the collection and project variables address an Azure DevOps build; `GITHUB_RUN_ID` and the repository address a workflow run. Both are things the agent already knows and a test project cannot, so `RunUrl` is only for pointing somewhere else — a dashboard of your own — and the `Pipeline` variant's facts come from the same place. Off an agent there is no build to describe, and that variant renders the summary it is built on rather than a table of blanks.

Flaky and inconclusive tiles appear only when the run had any, a count of zero is stated in grey rather than shouted in red, and the pass rate leaves skipped tests out of both sides — a suite that skips half its scenarios against an environment is not 50% broken.

An image is optional and yours: a pipeline's status badge, a team logo, a shield for the environment.

```json
{
  "Reporting": {
    "Teams": {
      "ImageUrl": "https://dev.azure.com/acme/Web/_apis/build/status/nightly",
      "ImagePlacement": "Banner"
    }
  }
}
```

`ImagePlacement` takes `Thumbnail` (the default, beside the heading), `Banner` (full width, under it) or `None` — which is how an overlay drops the image for one environment without deleting the URL from the shared file. The address has to be one every reader's Teams client can fetch without signing in: the card is rendered in their client, not on the agent, so a link into a private artifact store renders as a broken image for the whole channel.

### Linking a run's reports to each other

A run that reports to ReportPortal *and* to Teams should say so on the card:

```
[ Open Azure DevOps ]  [ Open ReportPortal ]
```

Those buttons need no configuration, and could not have any: a launch id is assigned by ReportPortal when the launch is opened, and a test run id by Azure DevOps when the run is created. So each reporter posts what it opened to `PreceptRunLinks` — a noticeboard registered for every run — and the Teams card renders whatever is on it. Register the reporters and the buttons appear; `"LinkToOtherReports": false` turns them off.

**One button per service, not one per URL.** The agent's build and the test run filed against it are two ways into the same Azure DevOps, so the detected build gives way when a reporter has posted a link into the same host — the test run holds the results, the messages and the screenshots this card leaves out, and its build is one click further on. Without the Azure DevOps reporter registered there is nothing to give way to, and the card links the build as before. A `RunUrl` you configured by hand is never the one dropped: you asked for it.

It is a noticeboard rather than a protocol, and the distinction is visible in one place. Reporters run on pumps of their own, so nothing orders ReportPortal opening its launch against Teams building its card; each destination posts its address as soon as it has one — at the *start* of the run, not the end — and the card renders whatever is there when it is written. A run long enough to be worth a card has always had both. The alternative was a reporter that waits on another reporter's web service before the first test runs, and that is a worse trade than a button that is very occasionally one short.

A reporter of your own can post to the same board, and is then linked from the card exactly like the shipped ones — see [writing a reporter](#writing-a-reporter).

### CI and local runs

**The three shipped reporters only report from a build agent.** A launch, a test run and a channel message all belong to a pipeline; a developer's machine has neither the credentials for them nor a reason to add its runs to the project's statistics. So the registration above is the whole story on CI, and on a laptop the same suite reports nothing and asks for nothing — the reporters are never started, which is why a missing API key is not an error there either. One line says what happened, and it is not a warning:

```
[Precept] ReportPortal, Teams, AzureDevOps reporting is CI-only and this run is not on a build agent, so nothing is sent.
```

A run counts as CI when the agent's own variable is set — `TF_BUILD`, `GITHUB_ACTIONS`, `GITLAB_CI`, `JENKINS_URL`, `TEAMCITY_VERSION`, `BUILDKITE` and the rest, or a `CI` that does not say `false`. Nothing to configure on the pipeline: the agent has already said so.

To report from your own machine — checking a card's layout, or filling a dashboard while writing the integration — one key in `precept.local.json` brings them all in:

```json
{ "Reporting": { "CiOnly": false } }
```

`PRECEPT_REPORTING__CIONLY=false` does the same for a single run, and `Reporting:<Reporter>:CiOnly` for a single reporter. From there the settings are ordinary settings again: a missing key *is* an error, because you have just asked this machine to report.

The detection itself is a setting as well, at the top level rather than under `Reporting`: `PRECEPT_ISCONTINUOUSINTEGRATION=true` makes a local run behave as a CI one throughout, and `"IsContinuousIntegration": false` in an overlay takes an agent back out of it.

This is a different axis from the [environment](#configuration), which says *what* is under test. A pipeline running against staging and a developer running against staging want the same `precept.staging.json` and different reporting, which is exactly what the two separate switches give.

A reporter you write yourself is not CI-only unless it says so — a CSV file or a local dashboard keeps working everywhere. Return `true` from `CiOnly`, or bind a setting to it, when it needs a credential. `Reporting:CiOnly` overrides every reporter either way, in both directions.

Each reporter also keeps an `Enabled` flag of its own, for switching one off outright:

```json
{ "Reporting": { "ReportPortal": { "Enabled": false } } }
```

### Linking scenarios to Azure DevOps test cases

The mapping lives beside the scenario rather than in a spreadsheet, and a scenario can carry it either in its title or in a tag:

```gherkin
Scenario: [41207] A customer checks out with a stored card
```

```gherkin
@smoke @tc:41207
Scenario: A customer checks out with a stored card
```

Either way that result is filed against Test Case 41207, which is what makes the work item show its own latest automated outcome and a test plan report coverage from the run. A scenario covering two test cases names both — `[41207][41208]`, or two tags — and is reported against each; naming one work item in both places still files one result.

The title is read with `TestCaseTitlePattern`, a regular expression with a group named `id`, so the convention is yours:

```json
{
  "Reporting": {
    "AzureDevOps": {
      "TestCaseTitlePattern": "^\\s*(?<id>\\d+)\\s*[:-]\\s*",
      "TestCaseTagPrefix": ""
    }
  }
}
```

The default, `^\s*(?:\[(?<id>\d+)\]\s*)+`, is anchored at the start of the title deliberately: an unanchored pattern also finds ids nobody wrote — `Scenario: The cart shows [3] items` — and Azure DevOps rejects a whole batch of results when one of them names a work item that is not a Test Case. Set either setting to `""` to switch that source off; a test that names no work item at all is still part of the run unless `OnlyMappedTests` says otherwise.

#### Who a run belongs to

Azure DevOps shows a run's *Run by* as `Unassigned` unless it is told who ran it — it does not take that from the token that posted the results. Precept asks the organization who the token is and files the run and every result under that identity: your own account from a laptop, the build service from a pipeline. It is one call at the start of the run, and a token not allowed to make it leaves the field empty rather than failing the run.

`RunBy` attributes a run to somebody else — an identity GUID, or a unique name for Azure DevOps to resolve:

```json
{ "Reporting": { "AzureDevOps": { "RunBy": "qa@acme.com" } } }
```

This is unrelated to `BuildId`, which associates the run with a build so it appears on that build's **Tests** tab and nothing more.

#### Running against a test plan

`TestPlanId` turns the run into a *planned* one, and Azure DevOps then accepts a result only when it names the **test point** it fills — a test case in a suite, under a configuration — rather than just the Test Case work item. Precept resolves those points from the ids the scenarios already carry, so the mapping stays in the feature files:

```json
{
  "Reporting": {
    "AzureDevOps": { "TestPlanId": 412, "TestSuiteId": 413 }
  }
}
```

`TestSuiteId` is optional and narrows the run. Without it, a test case the plan holds in two suites — or under two configurations — is two planned slots, and the scenario covering it is reported into each; naming a suite files only that suite's point. Reading the plan's points is a test API, so `Test Management (read & write)` is still the whole requirement.

A planned result also has to carry the test case's revision, and *that* is a work item read — a scope a token filing test results does not otherwise need. Precept asks for it, takes a refusal as the answer, and files revision 1 rather than failing the run; Azure DevOps records the number it is given without checking it. Add `Work Items (read)` to the token for the real one. Either way the run says which it did.

What a planned run cannot hold is a result that fills no slot: a test naming no work item, or naming one that is not in the plan, is left out of it. That is not silent — the count and the reason are written into the run's comment when it completes:

```
Precept run 3f2a…, 240 tests against 'staging'. 12 test(s) named no Test Case work item and were
left out of this planned run. 3 result(s) named a Test Case with no test point in plan 412.
```

Leave `TestPlanId` unset if that is not what you want. The link to the work item comes from the result's test case, not from the plan, so an unplanned run still updates each Test Case's latest automated outcome — and it keeps the unmapped tests.

### Writing a reporter

`IPreceptReporter` has four events and a default implementation for each, so a reporter overrides only what it needs:

```csharp
public sealed class SlowTestReporter : IPreceptReporter
{
    private readonly List<PreceptTestReport> _slow = [];

    public string Name => "SlowTests";

    public Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken)
    {
        if (test.Duration > TimeSpan.FromSeconds(30))
        {
            _slow.Add(test);
        }

        return Task.CompletedTask;
    }

    public async Task OnRunFinishedAsync(PreceptRunSummary run, CancellationToken cancellationToken) =>
        await File.WriteAllLinesAsync("slow-tests.txt", _slow.Select(t => $"{t.Duration:mm\\:ss} {t.DisplayName}"), cancellationToken);
}
```

```csharp
services.AddPreceptReporter<SlowTestReporter>();
```

A reporter is resolved from the container, so it can take dependencies — including settings of its own, bound from a subsection of `Reporting` by the overload that takes them:

```csharp
services.AddPreceptReporter<SlowTestReporter, SlowTestSettings>();   // binds Reporting:SlowTest
```

`PreceptTestReport` carries the verdict, the timings, the attempt count, the categories, the lines the test logged, the files it captured and the exception itself. It names the test twice over: `ClassName` and `MethodName` are the code behind it, while `SuiteName` and `DisplayName` are what it is called — the Gherkin feature and scenario titles for a generated test, so a dashboard groups by "Checkout" rather than by `Acme.Tests.CheckoutFeature`. `SuiteName` falls back to `ClassName` for a class whose `[TestSuite]` was given no title, and `SuiteDescription` carries the feature narrative — the lines under the `Feature:` heading, dedented so a destination that renders markdown does not read them as a code block — or `null` when there is none. `PreceptRunSummary` carries the counts, the wall-clock duration, and the failures — up to `MaxTrackedFailures` of them — because accumulating those is otherwise the first thing every summary notifier has to write.

A reporter that opens something with an address of its own — a launch, a test run, a dashboard page — can post it to `PreceptRunLinks`, which is registered for every run and injectable like any other dependency. That is how the Teams card carries a button to the ReportPortal launch without either package knowing about the other; see [linking a run's reports to each other](#linking-a-runs-reports-to-each-other).

```csharp
public sealed class DashboardReporter(PreceptRunLinks links) : IPreceptReporter
{
    public string Name => "Dashboard";

    public async Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken) =>
        links.Add("Dashboard", await OpenPageAsync(run, cancellationToken));
}
```

Return `IsEnabled => false` when a reporter has nothing to do; it is then never given a queue at all. Return `CiOnly => true` when it belongs to a pipeline rather than to a machine — see [CI and local runs](#ci-and-local-runs) — and it is left out of a developer's run before it is ever started. Throw from `OnRunStartingAsync` when it is switched on but has no endpoint or credential to talk to: that is the moment somebody is still watching the console, and by then the run has already established that this reporter was meant to report from here.

### What reporting costs a run

Nothing on the test's thread, by construction.

Each reporter gets a bounded queue and a pump task of its own. Publishing a result is one small record and a non-blocking write per reporter, so a destination that takes two seconds to answer, or has stopped answering altogether, delays no test and no other reporter. A reporter is called one event at a time and in order, which is also why it needs no locking of its own.

The consequences of never blocking are worth knowing about:

- **A queue that fills drops events.** Backpressure here would mean a test thread waiting on somebody's web service. Drops are counted and reported at the end of the run, so a short report says it is short instead of looking complete. Raise `QueueCapacity`, or batch inside the reporter, as `Precept.Reporting.AzureDevOps` does.
- **A reporter that throws is contained.** The first failure is a warning; after `MaxFailures` of them the reporter is dropped for the rest of the run, so an endpoint that is down costs one message rather than one per test.
- **The run waits at the end, but not forever.** After the last test the queues are drained under `ShutdownTimeoutSeconds`, shared across all reporters. Whatever has not gone out by then is abandoned and said to be abandoned.

| Setting | Default | |
| --- | --- | --- |
| `Reporting:Enabled` | `true` | `false` builds no pipeline at all |
| `Reporting:CiOnly` | unset | overrides every reporter: `false` reports from anywhere, `true` from a build agent only |
| `Reporting:<Reporter>:CiOnly` | `true` for the shipped three | where that one reporter runs |
| `Reporting:QueueCapacity` | `4096` | events one reporter may have waiting |
| `Reporting:ShutdownTimeoutSeconds` | `60` | how long the run waits for reporters to flush |
| `Reporting:MaxFailures` | `10` | throws before a reporter is dropped |
| `Reporting:MaxTrackedFailures` | `100` | failures kept on `PreceptRunSummary.Failures` |

A run with no reporters registered, or with `Reporting:Enabled` set to `false`, constructs nothing and starts no queue — and neither does a discovery request or `--list-tests`, so listing the tests in an IDE never opens a launch or posts to a channel.

## Not yet built

- **Broker transports.** `Precept.Grpc` covers gRPC; Kafka, RabbitMQ and Azure Service Bus would land as a `Precept.Messaging` package over the same `Precept.Containers` foundation.
- **Assertions over gRPC and the database.** [Assertions](#assertions) cover values, the page and HTTP responses. `Precept.Grpc` and `Precept.Data` still carry the older helpers that throw on their own — `Rpc.ShouldFailAsync`, `Status.ShouldHaveDetailContaining`, `Db.ShouldReturnRowCountAsync` — and are the next two modules to move onto `Subject<T>`.

## Releasing

**Releases are automatic.** Nobody bumps a version, writes a changelog entry or pushes a tag: what
lands on `main` decides the next version, and every merge that deserves one ships to NuGet.org on
its own. The only thing a contributor has to get right is the title of their pull request.

### The commit convention

Pull requests are squashed, so the PR title becomes the commit on `main` — and that commit is what
sets the version. Titles are [Conventional Commits](https://www.conventionalcommits.org):

```
type(optional scope): summary
```

| Type | What it does to the version |
| --- | --- |
| `feat` | minor — `0.3.1` → `0.4.0` |
| `fix`, `perf` | patch — `0.3.1` → `0.3.2` |
| `refactor`, or any type with a `!` before the colon, or a `BREAKING CHANGE:` footer | major |
| `docs`, `test`, `build`, `ci`, `chore`, `style`, `revert` | nothing is released |

`feat(web): capture a trace on the first retry` is a minor bump; `fix(core)!: drop the synchronous
Assert overloads` is a major one. A run of merges between releases takes the highest of them.

**While the version is 0.x, a major-level change bumps the minor instead** — `0.3.1` becomes `0.4.0`,
not `1.0.0`. The API is declared unstable until somebody says otherwise, and 1.0.0 is a deliberate
act rather than something a `refactor:` can trigger by accident. Cutting it is a one-line change:
set `VersionPrefix` in `Directory.Build.props` to `1.0.0`, tag `v1.0.0` by hand, and from that point
majors bump normally.

The [Check the PR title](.github/workflows/pr-title.yml) workflow fails a pull request whose title
does not parse, and its summary tells you which way the version will move before you merge. It can
be made a [binding required check](#optional-make-the-title-check-binding) where the plan allows it;
otherwise it is a loud warning rather than a gate.

### What happens on merge

[`Release on merge`](.github/workflows/release-on-merge.yml) runs on every push to `main` and:

1. reads the commits since the last `v*` tag and works out the next version — [`eng/next-version.sh`](eng/next-version.sh);
2. stops right there if nothing releasable landed, so a docs-only merge costs nothing;
3. writes the `CHANGELOG.md` entry from those commits — [`eng/changelog.sh`](eng/changelog.sh);
4. writes the version into `Directory.Build.props`, the `dotnet new` templates and the install
   snippets in these docs — [`eng/set-version.sh`](eng/set-version.sh);
5. commits that as `chore(release): vX.Y.Z [skip ci]` and tags it;
6. runs [`publish-packages`](.github/actions/publish-packages/action.yml) against that tag, which
   tests, packs at that version, verifies the packages install into an external consumer, pushes to
   NuGet.org, and publishes the GitHub release with the changelog entry as its notes.

The publishing steps are a **composite action** shared with [`Release`](.github/workflows/release.yml),
rather than a reusable workflow, and that is not a stylistic choice. Trusted Publishing matches the
OIDC token's workflow claims against the policy on nuget.org, and `workflow_call` makes it ambiguous
which of the two workflow files that is — an [open and unresolved
problem](https://github.com/NuGet/login/issues/6) whose only symptom is `No matching trust policy
owned by user was found` at the push step. A composite action runs inside the calling job, so the
token always names the workflow GitHub actually started.

To see what the current branch would release, without releasing anything:

```bash
eng/next-version.sh --explain
```

### Releasing by hand

Automatic versioning never produces a prerelease, so that is what tags are still for:

```bash
git tag v0.4.0-rc.1 && git push origin v0.4.0-rc.1
```

`Release` picks that up and ships it as a prerelease. `Release on merge` also takes a
**Run workflow** button with a forced bump level, for the case where the commits understate what
actually changed.

### Building the packages locally

```bash
eng/pack.sh
```

They land in `artifacts/packages`. Pass `--suffix local.1` for a `0.1.0-local.1` prerelease, or
`--version 1.2.3` to override the version outright.

Before shipping anything, check the packages are installable:

```bash
eng/verify-packages.sh
```

This packs, then restores those packages into `eng/package-tests` — a consumer project that is
deliberately outside `Precept.slnx` and has no `ProjectReference` into `src/` — and runs its tests
against a cold package cache. It exists because packaging breaks in ways an ordinary build never
sees: a dependency whose build assets stop flowing leaves feature files silently uncompiled, with a
green build and missing tests. See [`eng/package-tests/README.md`](eng/package-tests/README.md).

Packages carry Source Link and ship `.snupkg` symbols, so consumers can step into Precept source from
their debugger.

### What a maintainer has to set up once

None of this can be done from the repository, and until it is, publishing fails at the push step.

**On nuget.org.** Publishing uses [Trusted
Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing), not an API key:
the workflow asks GitHub for a short-lived OIDC token, nuget.org verifies it against a policy you
registered and hands back a key that is valid for one hour. There is no long-lived secret to store
or rotate.

1. Sign in, click your username, choose **Trusted Publishing**, and add **two** policies — one per
   workflow that publishes:

   | | Policy A | Policy B |
   | --- | --- | --- |
   | Package Owner | your nuget.org account | the same |
   | Repository Owner | `autom3tion` | `autom3tion` |
   | Repository | `precept` | `precept` |
   | Workflow File | `release-on-merge.yml` | `release.yml` |
   | Environment | `nuget` | `nuget` |

   Policy A is the automatic path, B the hand-tagged prerelease one. A policy applies to **every
   package the owner owns**, so packages that do not exist yet are covered and no per-package setup
   is needed — which is what makes the first release of all ten work.

2. **The repository is private, so the policies start "pending full activation"** — temporarily
   active for 7 days, then automatically inactive if nothing has published. NuGet needs the GitHub
   repository and owner IDs, which only arrive with a real publish, to pin the policy against
   someone deleting the repo and recreating it under the same name. Register the policies and merge
   something releasable within the week, or restart the window from the UI. This stops being a
   consideration the moment the repository is public or the first release lands.

3. **`Precept.` reserved as an ID prefix**, once the first package is up. It stops anyone else
   publishing `Precept.Whatever` and puts the verified-owner tick on the package pages.

**On GitHub.**

4. **A `nuget` environment** on the repository, with a secret `NUGET_USER` holding your nuget.org
   **profile name** — not your email address, and not a Microsoft account address. Both publishing
   jobs name that environment; if you would rather not scope the policies to one, clear the
   Environment field in both policies. The environment is also where a required-reviewer gate would
   go if releases should ever pause for approval.
5. **Squash merging only** — Settings → General → Pull Requests: allow squash merges, disallow merge
   commits and rebase merges, and set the squash commit message to *Pull request title*. The whole
   scheme rests on one commit per pull request, with the title as its message.
6. **Let GitHub Actions write to the repository** — Settings → Actions → General → Workflow
   permissions → *Read and write*. `Release on merge` pushes the version bump and the tag.

### Optional: make the title check binding

The `Conventional Commit title` check runs on every pull request and fails loudly, but nothing stops
you merging past it — and a merge whose title does not parse releases nothing, silently. Making it a
required status check on `main` closes that gap.

It is not available on every plan: **rulesets and classic branch protection both need a paid plan on
a private repository**, and GitHub says so plainly when you try. They are free on public ones. So
this is worth doing when the repository goes public or the account moves to Team, and worth skipping
until then rather than working around.

Two things to know if you do turn it on:

- Required status checks apply to **direct pushes**, not only merges, and `Release on merge` pushes
  the `chore(release)` commit straight to `main` with no checks against it. Add `github-actions[bot]`
  to the rule's bypass list, or the first release after enabling the rule publishes its packages and
  then fails to record the bump.
- Nothing is lost by leaving it off. A badly titled merge is recoverable: run `Release on merge` from
  the Actions tab with a forced bump level, which skips reading the commits entirely.

## Notes for anyone extending the Reqnroll integration

Four things cost real debugging time and are not documented upstream:

1. Both plugins must register in `RegisterDependencies` / `RegisterGlobalDependencies`, **not** the `Customize*` events. Reqnroll resolves the unit test provider while building the container, before customization runs.
2. Reqnroll already emits its generated methods as `async`. Calling `CodeDomHelper.MarkCodeMemberMethodAsAsync` on them produces `async async Task`.
3. Scenario outline methods carry a hidden `__pickleIndex` parameter and a trailing `string[] exampleTags`. The tags array is not part of `SetRow`'s `arguments` and must be supplied positionally on every row, `null` included.
4. `TestClassGenerationContext.CurrentScenarioDefinition` is the only way to reach the Gherkin AST — and therefore the line numbers — from a provider callback. `SetRow` is not told which `Examples` row it is on, so rows are matched by their cell values against the flattened example tables.

Changing the generator plugin does not invalidate Reqnroll's code-behind cache, which keys on the feature file. Delete `**/*.feature.cs` to force regeneration. Stale code-behind still navigates to the right scenario, because that path runs off the PDB; only the per-row `Examples` lines need the regenerated attributes.
