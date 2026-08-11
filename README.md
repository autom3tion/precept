# Precept

A .NET 10 test automation framework with its own test runner and Gherkin authoring.

Precept implements `ITestFramework` on [Microsoft.Testing.Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro), so it owns discovery, scheduling, lifecycle and reporting — while still working with `dotnet test`, `dotnet run`, IDE test explorers and TRX reporting. Feature files are compiled by [Reqnroll](https://reqnroll.net) through a custom generator plugin that emits Precept-attributed classes.

```
.feature file
    │  Reqnroll parser + generator
    │  Precept.Reqnroll.Generator  (IUnitTestGeneratorProvider)
    ▼
[PreceptFeature] class with [PreceptScenario] methods
    │  Precept.TestPlatform  (ITestFramework)
    ▼
Microsoft.Testing.Platform → dotnet test / IDE / TRX
```

## Layout

| Project | What it is |
| --- | --- |
| `Precept.Core` | Attributes, ambient test context, settings, outcome exceptions. Referenced by test projects. |
| `Precept.TestPlatform` | The runner: discovery, parallel scheduling, retry, timeouts, result reporting. |
| `Precept.Reqnroll.Generator` | Reqnroll **generator** plugin (netstandard2.0, loaded by MSBuild). Turns `.feature` files into Precept test classes. Not a package of its own — it ships inside `Precept.Reqnroll`. |
| `Precept.Reqnroll.ReqnrollPlugin` | Reqnroll **runtime** plugin. Maps pending/ignored steps onto Precept outcomes. Packaged as `Precept.Reqnroll`. |
| `Precept.Web` | Playwright browser automation, isolated per scenario, with screenshot/trace/video capture on failure. |
| `Precept.Api` | Fluent HTTP client and response assertions, with request/response logging into the test report. |
| `Precept.Data` | Provider-agnostic ADO.NET access for seeding and asserting against a database. |
| `Precept.Grpc` | Pooled channels, typed clients, and assertions over status codes, deadlines and streaming. |
| `Precept.Containers` | Docker-backed dependencies for a run, via Testcontainers, overridable by configuration. |
| `Precept.Sample.Tests` | Working sample: plain C# tests plus Gherkin scenarios driving the API and web modules. |
| `Precept.Tests` | The framework's own test suite — 64 tests covering discovery, execution, source location and tag parsing, run on Precept itself. |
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
| `Precept.Grpc` | Call gRPC services. |
| `Precept.Containers` | Start Docker dependencies for the run. |

`Precept.Core` is published too, but referencing it directly is only useful for a library of shared
step definitions or helpers that must not drag in the runner.

A complete test project:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Precept.TestPlatform" Version="0.1.0" />
    <PackageReference Include="Precept.Reqnroll" Version="0.1.0" />
    <PackageReference Include="Precept.Api" Version="0.1.0" />
  </ItemGroup>

</Project>
```

That is the whole file. `Precept.TestPlatform` makes the project an executable and generates the
entry point, so there is no `Main` and no `OutputType` to write; `Precept.Reqnroll` brings the
code-behind generator, so `.feature` files compile on their own.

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

## Running

```bash
dotnet test --project samples/Precept.Sample.Tests/Precept.Sample.Tests.csproj
```

Or run the test binary directly for the platform's own CLI:

```bash
dotnet run --project samples/Precept.Sample.Tests -- --list-tests
```

`global.json` opts `dotnet test` into the Microsoft.Testing.Platform runner, which the .NET 10 SDK requires for MTP-based projects.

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
[PreceptFeature("Checkout")]
[PreceptCategory("smoke")]
public class CheckoutTests
{
    [PreceptScenario("A customer can check out")]
    [PreceptRetry(3, DelayMilliseconds = 200)]
    public async Task Checkout()
    {
        var response = await Rest.Post("/orders")
            .WithJsonBody(new { sku = "ABC", quantity = 2 })
            .SendAsync();

        response.ShouldHaveStatus(HttpStatusCode.Created)
                .ShouldHaveJsonValue("status", "created");
    }
}
```

### Attributes

| Attribute | Effect |
| --- | --- |
| `[PreceptFeature]` | Marks a class as a test container. |
| `[PreceptScenario]` | Marks a method as a test. |
| `[PreceptRow(...)]` | One test case per row; values are coerced to the parameter types. |
| `[PreceptCategory]` | Tag for filtering and reporting. |
| `[PreceptIgnore]` | Report as skipped without running. |
| `[PreceptRetry(n)]` | Rerun on failure up to `n` attempts. |
| `[PreceptTimeout(ms)]` | Fail if the test overruns. |
| `[PreceptNonParallelizable]` | Run alone, with nothing else in flight. |
| `[PreceptSource(file, line)]` | Where the test was written, for test explorer navigation. Emitted by the Reqnroll generator. |
| `[PreceptBeforeFeature]` / `[PreceptAfterFeature]` | Static, once per class. |
| `[PreceptBeforeScenario]` / `[PreceptAfterScenario]` | Per test; the after-hook runs even on failure. |

### Outcomes

Throw `PreceptIgnoreException` to skip at runtime, `PreceptPendingException` for unimplemented work, `PreceptInconclusiveException` when the environment cannot produce a verdict, and `PreceptAssertionException` for assertion failures.

## Test explorer navigation

Every discovered test reports the file and line it was written at, so "Go to test" in Visual Studio, Rider or the VS Code Testing pane opens the source — and for a Gherkin test that source is the `.feature` file, at the `Scenario:` line, not the generated code-behind. An `Examples` row navigates to its own line in the table.

Nothing needs to be configured for this. Precept reads the test assembly's portable PDB and takes the first sequence point of each test method; Reqnroll's code-behind carries `#line` directives back into the feature file, so that sequence point already names the Gherkin. Async and iterator methods are followed onto their state machine, where the compiler actually put the body.

The generated classes also carry `[PreceptSource("Features/Checkout.feature", 12)]`, which takes precedence and keeps navigation working for a build without symbols. The path is project-relative so generated code stays free of machine-specific directories; the runner puts the directory back from the PDB, or by searching upwards from the test binary.

Two things turn navigation off:

- `<DebugType>none</DebugType>`, or any build that does not put a `.pdb` beside the test binary. Embedded PDBs (`<DebugType>embedded</DebugType>`) are read too. Plain C# tests then have no location at all; Gherkin tests fall back to the attribute.
- A deterministic build (`ContinuousIntegrationBuild=true`) rewrites source paths to a placeholder root. Precept checks that a path from the PDB exists before believing it, so Gherkin tests still resolve through the attribute — but plain C# tests will not resolve on the build agent. This does not affect a developer machine.

Apply `[PreceptSource]` by hand when a test is generated by something other than Reqnroll and should point at whatever produced it.

## Configuration

`precept.json` beside the test binary, overlaid by `precept.{environment}.json` and then `PRECEPT_*` environment variables:

```json
{
  "MaxParallelism": 8,
  "DefaultTimeoutMilliseconds": 60000,
  "Web": { "BaseUrl": "https://staging.example.com", "Browser": "chromium", "Headless": true },
  "Api": { "BaseUrl": "https://api.staging.example.com" },
  "ConnectionStrings": { "Default": "Host=localhost;Database=app" }
}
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

Per-test services like the browser session are *not* injectable, because creating them is asynchronous: `BrowserSession` is created on first use and lives on `PreceptTestContext`. Reach it from a page object rather than a constructor:

```csharp
public interface IPageContext
{
    Task<IPage> PageAsync();
}

// Stateless, so a singleton is fine; the session it hands back is per test.
internal sealed class PageContext : IPageContext
{
    public Task<IPage> PageAsync() => Browser.PageAsync();
}
```

`samples/Precept.Sample.Tests` wires exactly this up.

## Artifacts and logging

`PreceptTestContext.Current` is ambient for the running test and flows across `await`. `Log(...)` lines are attached to the test report on failure; `AttachAsync(...)` records files. `RegisterForDisposal(...)` ties a resource to the test — disposed after the after-scenario hook, so hooks can still capture diagnostics from it.

Recorded files are reported to the platform as file artifacts of the test that produced them. With `--report-trx` they are copied next to the `.trx` and listed as `<ResultFile>` entries of that test's result, which is what Azure DevOps' `PublishTestResults` task uploads as attachments:

```yaml
- task: PublishTestResults@2
  inputs:
    testResultsFormat: VSTest
    testResultsFiles: '**/*.trx'
    publishRunAttachments: true
```

## Execution model

Tests are grouped by declaring class. Classes run in parallel up to `MaxParallelism`; tests within one class run sequentially, so feature-level state is predictable. Anything marked `[PreceptNonParallelizable]` runs afterwards, one class at a time.

## Parallelism, retries and reporting

Retry only reruns hard failures — a skip or an inconclusive verdict will not change on a rerun. Timeouts are enforced with a linked cancellation token and reported as `TimeoutException`. Each result carries timing information, category metadata and artifact paths through to the platform's reporters.

## Filtering

```bash
dotnet run --project samples/Precept.Sample.Tests -- --precept-filter "smoke and not slow"
dotnet run --project samples/Precept.Sample.Tests -- --precept-filter "(@api or @web) and not @wip"
```

The expression supports `and`, `or`, `not`, parentheses and the `&&`/`||`/`!` spellings. The leading `@` on a tag is optional.

> The value must not **start** with `@`: Microsoft.Testing.Platform reads a leading `@` as a response-file reference and will look for a file by that name. Write `"smoke and not @slow"` or wrap the whole thing in parentheses.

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

## Not yet built

- **Broker transports.** `Precept.Grpc` covers gRPC; Kafka, RabbitMQ and Azure Service Bus would land as a `Precept.Messaging` package over the same `Precept.Containers` foundation.
- **Assertion library.** Precept ships `PreceptAssertionException` and module-specific assertions, but no general-purpose assertion API — bring your own, or let the modules cover it.

## Releasing

The version lives in `VersionPrefix` in `Directory.Build.props`, and every package shares it.

Build the packages locally:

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

To publish, bump `VersionPrefix`, commit, then tag:

```bash
git tag v0.2.0 && git push origin v0.2.0
```

The release workflow runs the tests, packs at the tag's version, verifies the packages install, and
only then pushes to NuGet.org. It needs a `NUGET_API_KEY` secret on the repository's `nuget`
environment. A prerelease tag such as `v0.2.0-rc.1` publishes a prerelease.

Packages carry Source Link and ship `.snupkg` symbols, so consumers can step into Precept source from
their debugger.

## Notes for anyone extending the Reqnroll integration

Three things cost real debugging time and are not documented upstream:

1. Both plugins must register in `RegisterDependencies` / `RegisterGlobalDependencies`, **not** the `Customize*` events. Reqnroll resolves the unit test provider while building the container, before customization runs.
2. Reqnroll already emits its generated methods as `async`. Calling `CodeDomHelper.MarkCodeMemberMethodAsAsync` on them produces `async async Task`.
3. Scenario outline methods carry a hidden `__pickleIndex` parameter and a trailing `string[] exampleTags`. The tags array is not part of `SetRow`'s `arguments` and must be supplied positionally on every row, `null` included.

4. `TestClassGenerationContext.CurrentScenarioDefinition` is the only way to reach the Gherkin AST — and therefore the line numbers — from a provider callback. `SetRow` is not told which `Examples` row it is on, so rows are matched by their cell values against the flattened example tables.

Changing the generator plugin does not invalidate Reqnroll's code-behind cache, which keys on the feature file. Delete `**/*.feature.cs` to force regeneration. Stale code-behind still navigates to the right scenario, because that path runs off the PDB; only the per-row `Examples` lines need the regenerated attributes.
