![Precept — a .NET test framework built on Microsoft.Testing.Platform](assets/precept-logo.png)

# Precept

Precept is a test framework built specifically for end-to-end testing on .NET. It is inspired by
[TUnit](https://tunit.dev)'s modern approach and by the SpecFlow and SpecRun workflow many teams grew up
with. [Why Precept](docs/site/why-precept.md) says what that means, and when another framework suits you better.

An end-to-end suite needs more than a way to run tests. Precept brings the rest with it:

- **HTTP**: a fluent client with response assertions, logged into the test's report.
- **Browsers**: Playwright, isolated per scenario, with screenshots, traces and video on failure.
- **Databases**: provider-agnostic ADO.NET for seeding and asserting.
- **gRPC**: pooled channels, typed clients, and assertions over status codes and streaming.
- **Containers**: Docker dependencies for a run, overridable by configuration.
- **Test data**: environment-specific data sets, generated values, factories and pooled records.
- **Files**: Excel, CSV, JSON and XML written from a data table, read back as rows, and asserted on.
- **Configuration**: `precept.json` with per-environment overlays and `PRECEPT_*` variables.
- **Reporting**: ReportPortal, Teams and Azure DevOps test cases, off the test's thread.

A test is a C# class with attributes. If your team writes Gherkin, add
[`Precept.Reqnroll`](docs/packages/Precept.Reqnroll.md) and [Reqnroll](https://reqnroll.net) turns your
`.feature` files into the same kind of class. Test projects target .NET 10.

## Quick start

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Precept.TestPlatform" Version="0.16.0" />
    <PackageReference Include="Precept.Api" Version="0.16.0" />
  </ItemGroup>

</Project>
```

That is the whole project file. `Precept.TestPlatform` makes the project an executable and
generates its entry point, so there is no `Main` to write.

One more file is needed. On the .NET 10 SDK, `dotnet test` has to be told to use
Microsoft.Testing.Platform. Put this `global.json` at the repository root, because the SDK reads it
from the directory you run `dotnet test` in and upward, not from the project's directory:

```json
{
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

A module is switched on in a [startup class](docs/site/startup.md), which Precept finds by itself:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Precept;
using Precept.Api;

public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings) =>
        services.AddPreceptApi();
}
```

The first build writes a `precept.json` into the project. Add the address of the service under test
to it:

```json
"Api": {
  "BaseUrl": "https://shop.example.com"
}
```

Then write the tests as C# classes, as Gherkin scenarios, or as both in one project.

### A test in C#

```csharp
using System.Net;
using System.Threading.Tasks;
using Precept;
using Precept.Api;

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

### The same test in Gherkin

Add one more package to the project file. It brings Reqnroll with it, and compiles `.feature` files
on its own:

```xml
<PackageReference Include="Precept.Reqnroll" Version="0.16.0" />
```

The scenario goes in a `.feature` file:

```gherkin
Feature: Checkout

@smoke
Scenario: A customer can check out
	When I order 2 of "ABC"
	Then the order should be created
```

Its steps are methods of an ordinary Reqnroll `[Binding]` class:

```csharp
using System.Net;
using System.Threading.Tasks;
using Precept;
using Precept.Api;
using Reqnroll;

[Binding]
public class CheckoutSteps
{
    private ApiResponse _response = null!;

    [When("I order {int} of {string}")]
    public async Task WhenIOrder(int quantity, string sku) =>
        _response = await Rest.Post("/orders")
            .WithJsonBody(new { sku, quantity })
            .SendAsync();

    [Then("the order should be created")]
    public async Task ThenTheOrderShouldBeCreated()
    {
        await Assert.That(_response).ToHaveStatusAsync(HttpStatusCode.Created);
        await Assert.That(_response).ToHaveJsonValueAsync("status", "created");
    }
}
```

### Next

[Installing](docs/site/installing.md) covers the rest, and `dotnet new precept-web` scaffolds a
suite with environments and a first test already in place; see
[project templates](docs/site/project-templates.md).

## How it works

Precept is built on
[Microsoft.Testing.Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro)
(MTP), and implements its `ITestFramework` interface. Precept decides how tests are found, scheduled,
retried and reported. The platform makes them run under `dotnet test`, `dotnet run`, IDE test explorers,
and write HTML and TRX reports.

```mermaid
flowchart TD
    feature["<b>.feature files</b><br/>optional"]
    modules["<b>Modules</b><br/>Api, Web, Screenplay<br/>Data, TestData, Files<br/>Grpc, Containers"]
    classes["<b>Test classes in C#</b><br/>[TestSuite] and [Test]"]
    runner["<b>Precept.TestPlatform</b><br/>finds, schedules, retries"]
    mtp["<b>Microsoft.Testing.Platform</b>"]
    reporters["<b>Precept.Reporting.*</b><br/>ReportPortal, Teams<br/>Azure DevOps"]
    outputs["dotnet test, dotnet run<br/>IDE test explorers<br/>HTML and TRX reports"]

    feature -->|"Precept.Reqnroll"| classes
    modules -.->|"used by"| classes
    classes --> runner
    runner --> mtp
    runner -.->|"optional"| reporters
    mtp --> outputs
```

You write the test classes yourself, or `Precept.Reqnroll` generates them from `.feature` files when the
project builds. The runner treats both alike. Every package builds on `Precept.Core`, which holds the
attributes, the settings and the assertions. [Layout](docs/site/layout.md) says what each package is.

## Documentation

The complete documentation is the site at **<https://autom3tion.github.io/precept-docs>**. Its source
is [`docs/site`](docs/site) in this repository, so every page below is also readable here.

**Getting started**

- [Why Precept](docs/site/why-precept.md) — who it is for, and when to use something else
- [Layout](docs/site/layout.md) — the packages, and what each one is
- [Installing](docs/site/installing.md) — which package to reference, a complete test project, `global.json`
- [Project templates](docs/site/project-templates.md) — `dotnet new precept-web`
- [Migrating to Precept](docs/site/migrating.md) — from NUnit, xUnit, MSTest, SpecFlow and others
- [Running](docs/site/running.md) — `dotnet test`, or the platform's own CLI
- [Working with a coding agent](docs/site/coding-agents.md) — the MCP server, `llms.txt` and an `AGENTS.md` to copy
- [Upgrading](docs/site/upgrading.md) — what to check after moving to a newer version

**Writing tests**

- [Writing tests](docs/site/writing-tests.md) — Gherkin, plain C#, the attributes, the outcomes
- [Assertions](docs/site/assertions.md) — what ships, waiting, pages, responses, writing your own
- [Screenplay](docs/site/screenplay.md) — actors, abilities, interactions and questions

**Configuring a suite**

- [Configuration](docs/site/configuration.md) — `precept.json`, overlays, and settings of your own
- [Every setting](docs/site/settings-reference.md) — one `precept.json` with every key at its default
- [Environment variables](docs/site/environment-variables.md) — every `PRECEPT_*` variable, with its default
- [Environments](docs/site/environments.md) — overlays, resolution order, switching from an IDE
- [Startup](docs/site/startup.md) — `IPreceptStartup`, run-wide setup and teardown
- [Dependency injection](docs/site/dependency-injection.md) — lifetimes, step definitions, page objects

**Test data and modules**

- [Test data](docs/site/test-data.md) — per environment, dynamic values, factories, pools
- [Files](docs/site/files.md) — Excel, CSV, JSON and XML
- [Browsers](docs/site/browsers.md) — a first browser test, choosing the browser, what a failure leaves behind
  - [Several users and signing in](docs/site/browser-sessions.md)
  - [Screenshots, traces and logs](docs/site/browser-recordings.md)
  - [Browser settings](docs/site/browser-settings.md)
- [Containers](docs/site/containers.md) — Docker dependencies for a run

**Execution and results**

- [Execution model](docs/site/execution-model.md) — grouping, parallelism, retries and timeouts
- [Filtering](docs/site/filtering.md) — the two filters, and the expression language
- [Artifacts and logging](docs/site/artifacts-and-logging.md) — log lines, attachments, TRX
- [Watching a run](docs/site/dashboard.md) — `precept-dashboard`: live runs, history, and running tests from it
  - [Runs and history](docs/site/dashboard-runs.md)
  - [Running tests](docs/site/dashboard-projects.md)
  - [Variables and settings](docs/site/dashboard-variables.md)
  - [Security and background use](docs/site/dashboard-security.md)
- [Reporting](docs/site/reporting.md) — ReportPortal, Teams, Azure DevOps
  - [Azure DevOps test cases](docs/site/test-cases.md)
  - [Writing a reporter](docs/site/writing-a-reporter.md)
- [Running a suite on CI](docs/site/azure-devops.md) — a complete Azure Pipelines example
- [Not yet built](docs/site/roadmap.md)

Each package also ships its own page, [`docs/packages`](docs/packages), which is what nuget.org shows.

## Working in this repository

`eng/check.sh` builds everything and runs what CI checks. [CONTRIBUTING.md](CONTRIBUTING.md) says how to
send a change, and [`docs/architecture`](docs/architecture/README.md) why the code is the way it is, area
by area. [AGENTS.md](AGENTS.md) is the short version for a coding agent.
