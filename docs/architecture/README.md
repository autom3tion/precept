# Architecture

Notes for people and agents changing Precept itself. They record why things are the way they are, usually a constraint that cost debugging time and that no single file shows. They are not part of the documentation site.

**Read the file for the area before changing it**, and update it in the same change.

## Which file to read

| File | Covers | Read it before changing |
| --- | --- | --- |
| [runner.md](runner.md) | Container, filters, scheduling, retries, timeouts, source locations | `src/Precept.TestPlatform`, `src/Precept.Core` |
| [reporting.md](reporting.md) | The report pipeline and the CI gate | `src/Precept.Reporting.*`, `src/Precept.TestPlatform/Reporting` |
| [dashboard.md](dashboard.md) | The run record, the pipe, history, the feed, the page's key | `src/Precept.Dashboard*`, `src/Precept.Core/Dashboard` |
| [reqnroll.md](reqnroll.md) | The two plugins, their packaging and settings, the step trace | `src/Precept.Reqnroll.*`, any `build/*.targets` |
| [settings.md](settings.md) | Environment selection, variables files, the generated schema | Any settings class, `eng/schema.sh` |
| [assertions.md](assertions.md) | The assertion engine, and the analyzer for a missing `await` | `src/Precept.Core/Assertions`, `src/Precept.Analyzers`, a module's assertions |
| [mcp-server.md](mcp-server.md) | Why the server references every module, and how it matches failures, results, filters and steps | `src/Precept.Mcp`, or adding a module |
| [conventions.md](conventions.md) | Where types and settings live, usings, packages, documentation, comments | Anything |
| [building-and-testing.md](building-and-testing.md) | Traps in building, and how the framework tests itself | `tests`, `samples`, `eng/package-tests` |
| [releasing.md](releasing.md) | Versions, publishing, release candidates | `.github`, `eng/*.sh` |
| [documentation-site.md](documentation-site.md) | How the site is built and published | `eng/DocsBuilder`, `docs` |

## From a feature file to a result

```
.feature → Precept.Reqnroll.Generator (IUnitTestGeneratorProvider, netstandard2.0, runs in MSBuild)
         → [TestSuite] class with [Test] methods
         → Precept.TestPlatform (ITestFramework) → MTP → dotnet test / IDE / TRX
```

A test class written in C# enters at the second line.

## The projects

```mermaid
flowchart TD
    mcp["<b>Precept.Mcp</b><br/>references every module"]
    dashboard["<b>Precept.Dashboard</b>"]
    screenplay["<b>Precept.Screenplay</b>"]
    tooling["<b>Precept.Tooling</b>"]
    web["<b>Precept.Web</b>"]
    others["<b>The other modules</b><br/>Precept.Reporting.*<br/>Precept.Reqnroll"]
    runner["<b>Precept.TestPlatform</b>"]
    core["<b>Precept.Core</b>"]

    mcp --> tooling
    dashboard --> tooling
    screenplay --> web
    tooling --> core
    web --> core
    others --> core
    runner --> core
```

An arrow is a project reference, and points at what is referenced. Two things are left out to keep it readable: `Precept.Mcp` also references the runner and every module, and the projects in the top row also reference `Core` directly. The runner and the modules do not know each other: they meet in `Core`.

| Project | What it is |
| --- | --- |
| `Precept.Core` | Everything a test project sees: attributes, `PreceptTestContext`, `PreceptSettings`, outcome exceptions, assertions |
| `Precept.TestPlatform` | The runner |
| `Precept.Api`, `Web`, `Data`, `Files`, `TestData`, `Grpc`, `Containers` | The modules |
| `Precept.Reporting.ReportPortal`, `Teams`, `AzureDevOps` | The reporters |
| `Precept.Reqnroll.*` | The two Reqnroll plugins, in one package: `Precept.Reqnroll` |
| `Precept.Screenplay` | The screenplay pattern, on top of the modules |
| `Precept.Mcp`, `Precept.Dashboard` | The two tools |
| `Precept.Tooling` | The project-reading code the two tools share. It is not packed. |
| `Precept.Analyzers` | The analyzer for a missing `await`, packed inside `Precept.Core` |
| `Precept.Templates` | The `dotnet new` templates |

### What a module looks like

- **It depends only on `Core`.**
- **It has an `AddPrecept*` extension** on the service collection, which also declares and binds the module's own settings, if it has any.
- **It has a static entry point:** `Rest`, `Browser`, `Db`, `TestData`, `Rpc`, and in `Precept.Files` one for each format. `Precept.Containers` has none: a suite injects a `ContainerHost`.
- **A reporter is the same shape**, but it implements `IPreceptReporter` and binds its settings from a subsection of `Reporting`.

### Why screenplay is a package of its own

`Precept.Screenplay` sits *on top of* the modules rather than beside them. That way `Precept.Web` ships page objects and nothing else: screenplay is a way of writing a suite, not a capability, and there is nothing in it to register.

- **`Precept.Screenplay`** is the namespace of the pattern: `Actor`, and the `IAbility`, `IInteraction` and `IQuestion<T>` interfaces.
- **`Precept.Screenplay.Web`** is the namespace of the Playwright bindings.
- **It references `Core` and `Web`.** `Api` and `Data` follow as they grow bindings.
