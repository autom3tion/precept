# Precept

Precept is a test framework for .NET 10, built on [Microsoft.Testing.Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro) (MTP). It comes with its own test runner and with the modules an end-to-end suite needs.

Precept implements MTP's `ITestFramework` interface. That means Precept controls how tests are discovered, scheduled, retried and reported, while the platform makes them run under `dotnet test`, `dotnet run`, IDE test explorers and TRX reporting. On top of the runner, Precept ships the pieces an end-to-end suite normally has to assemble by hand: HTTP clients, browsers, databases, gRPC, containers, test data, per-environment configuration, and reporting to ReportPortal, Teams and Azure DevOps.

A test is a C# class with attributes. Gherkin is optional: add [`Precept.Reqnroll`](Precept.Reqnroll.md) and [Reqnroll](https://reqnroll.net) compiles your `.feature` files into the same attributed classes.

```
C# classes with [TestSuite] / [Test]      .feature files  ── optional, via Precept.Reqnroll
                    │                            │  Reqnroll parser + Precept.Reqnroll.Generator
                    │                            │  emit the same attributed classes
                    └──────────────┬─────────────┘
                                   │  Precept.TestPlatform  (ITestFramework)
                                   ▼
          Microsoft.Testing.Platform → dotnet test / IDE / TRX
```

## Start here

<ul class="cards">
<li><a href="installing.html"><strong>Installing</strong><span>Which package to reference, a complete test project, and the one line <code>global.json</code> needs.</span></a></li>
<li><a href="project-templates.html"><strong>Project templates</strong><span><code>dotnet new precept-web</code> — a suite that already has environments and a first test.</span></a></li>
<li><a href="writing-tests.html"><strong>Writing tests</strong><span>Gherkin scenarios, plain C# tests, the attributes, and the outcomes a test can report.</span></a></li>
<li><a href="assertions.html"><strong>Assertions</strong><span>One awaited shape for a value in hand, an element not on the page yet, and a job that finishes eventually.</span></a></li>
</ul>

## What a test looks like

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

With `Precept.Reqnroll` referenced, the same suite written in Gherkin compiles to the same class. In
the test explorer, "Go to test" opens the `Scenario:` line of the `.feature` file rather than the
generated code. See [writing tests](writing-tests.md) and
[test explorer navigation](writing-tests.md#test-explorer-navigation).

## What comes with it

| Module | What it adds |
| --- | --- |
| [`Precept.Reqnroll`](Precept.Reqnroll.md) | Gherkin: `.feature` files compiled into Precept test classes. |
| [`Precept.Api`](Precept.Api.md) | A fluent HTTP client and response assertions, logged into the test's report. |
| [`Precept.Web`](Precept.Web.md) | Playwright, isolated per scenario, capturing screenshots, traces and video on failure. |
| [`Precept.Screenplay`](Precept.Screenplay.md) | The [screenplay pattern](screenplay.md) over those modules: actors, abilities, interactions and questions. |
| [`Precept.Data`](Precept.Data.md) | Provider-agnostic ADO.NET for seeding and asserting against a database. |
| [`Precept.TestData`](Precept.TestData.md) | Environment-specific data sets, generated values, factories, and pooled records. |
| [`Precept.Files`](Precept.Files.md) | Excel, CSV, JSON and XML files written from a data table, read back as rows, and asserted on. |
| [`Precept.Grpc`](Precept.Grpc.md) | Pooled channels, typed clients, and assertions over status codes and streaming. |
| [`Precept.Containers`](Precept.Containers.md) | Docker dependencies for a run, overridable by configuration. |
| [Reporting](reporting.md) | ReportPortal, Teams and Azure DevOps test cases, off the test's thread. |

Every module depends only on `Precept.Core` and is registered from one
[startup class](startup.md). Nothing is on unless a suite asks for it. Two modules are shaped
differently: `Precept.Reqnroll` adds MSBuild targets rather than services, and `Precept.Screenplay`
sits on top of the other modules rather than beside them. Both are ways of writing a suite, not
things to register.

## How a run is put together

- [Configuration](configuration.md) — `precept.json`, overlays, and settings of your own.
- [Environments](environments.md) — how one is chosen, and how to switch from an IDE without editing a file.
- [Execution model](execution-model.md) — what runs in parallel, and why a high `MaxParallelism` can look ignored.
- [Filtering](filtering.md) — selecting a subset, and removing tests from an environment entirely.
- [Artifacts and logging](artifacts-and-logging.md) — what reaches a TRX, a test explorer and a report.
- [Running a suite on CI](azure-devops.md) — a complete Azure Pipelines example.
