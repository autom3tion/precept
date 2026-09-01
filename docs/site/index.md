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

The same suite written in Gherkin compiles to the same thing, and lands in the test explorer at the
`Scenario:` line of the `.feature` file rather than in generated code — see
[writing tests](writing-tests.md) and [test explorer navigation](writing-tests.md#test-explorer-navigation).

## What comes with it

| Module | What it adds |
| --- | --- |
| [`Precept.Api`](Precept.Api.md) | A fluent HTTP client and response assertions, logged into the test's report. |
| [`Precept.Web`](Precept.Web.md) | Playwright, isolated per scenario, capturing screenshots, traces and video on failure. |
| [`Precept.Screenplay`](Precept.Screenplay.md) | The [screenplay pattern](screenplay.md) over those modules: actors, abilities, interactions and questions. |
| [`Precept.Data`](Precept.Data.md) | Provider-agnostic ADO.NET for seeding and asserting against a database. |
| [`Precept.TestData`](Precept.TestData.md) | Environment-specific data sets, generated values, factories, and pooled records. |
| [`Precept.Grpc`](Precept.Grpc.md) | Pooled channels, typed clients, and assertions over status codes and streaming. |
| [`Precept.Containers`](Precept.Containers.md) | Docker dependencies for a run, overridable by configuration. |
| [Reporting](reporting.md) | ReportPortal, Teams and Azure DevOps test cases, off the test's thread. |

Every module depends only on `Precept.Core` and is registered from one
[startup class](startup.md); nothing is on unless a suite asks for it. `Precept.Screenplay` is the
one that sits on top of the others rather than beside them, and is a way of writing tests rather
than something to register.

## How a run is put together

- [Configuration](configuration.md) — `precept.json`, overlays, and settings of your own.
- [Environments](environments.md) — how one is chosen, and how to switch from an IDE without editing a file.
- [Execution model](execution-model.md) — what runs in parallel, and why a high `MaxParallelism` can look ignored.
- [Filtering](filtering.md) — selecting a subset, and removing tests from an environment entirely.
- [Artifacts and logging](artifacts-and-logging.md) — what reaches a TRX, a test explorer and a report.
- [Running a suite on CI](azure-devops.md) — a complete Azure Pipelines example.
