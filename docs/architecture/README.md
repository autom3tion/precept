# Architecture

Notes for people and agents changing Precept itself. They record why things are the way they are, usually a constraint that cost debugging time and that no single file shows. They are not part of the documentation site.

Read the file for the area before changing it, and update it in the same change.

| File | Covers | Read it before changing |
| --- | --- | --- |
| [runner.md](runner.md) | Container, filters, scheduling, retries, timeouts, source locations | `src/Precept.TestPlatform`, `src/Precept.Core` |
| [reporting.md](reporting.md) | The report pipeline and the CI gate | `src/Precept.Reporting.*`, `src/Precept.TestPlatform/Reporting` |
| [dashboard.md](dashboard.md) | The run record, the pipe, history, the feed, the page's key | `src/Precept.Dashboard*`, `src/Precept.Core/Dashboard` |
| [reqnroll.md](reqnroll.md) | The two plugins, their packaging and settings, the step trace | `src/Precept.Reqnroll.*`, any `build/*.targets` |
| [settings.md](settings.md) | Environment selection, variables files, the generated schema | Any settings class, `eng/schema.sh` |
| [assertions.md](assertions.md) | The assertion engine, and the analyzer for a missing `await` | `src/Precept.Core/Assertions`, `src/Precept.Analyzers`, a module's assertions |
| [mcp-server.md](mcp-server.md) | Why the server references every module, how a failure is matched to a cause, where results are read from, and how filters and steps are matched without running the project | `src/Precept.Mcp`, or adding a module |
| [conventions.md](conventions.md) | Where types and settings live, usings, packages, documentation, comments | Anything |
| [building-and-testing.md](building-and-testing.md) | Traps in building, and how the framework tests itself | `tests`, `samples`, `eng/package-tests` |
| [releasing.md](releasing.md) | Versions, publishing, release candidates | `.github`, `eng/*.sh` |
| [documentation-site.md](documentation-site.md) | How the site is built and published | `eng/DocsBuilder`, `docs` |

## The pipeline

```
.feature → Precept.Reqnroll.Generator (IUnitTestGeneratorProvider, netstandard2.0, runs in MSBuild)
         → [TestSuite] class with [Test] methods
         → Precept.TestPlatform (ITestFramework) → MTP → dotnet test / IDE / TRX
```

`src/Precept.Core` holds everything a test project sees: attributes, `PreceptTestContext`, `PreceptSettings`, outcome exceptions. `src/Precept.TestPlatform` is the runner. The modules (`Api`, `Web`, `Data`, `Files`, `TestData`, `Grpc`, `Containers`) each depend only on `Core` and expose a static entry point (`Rest`, `Browser`, `Db`, `TestData`, `Rpc`) plus an `AddPrecept*` service-collection extension — which also declares and binds the module's own settings class, if it has one. The reporting integrations (`Reporting.ReportPortal`, `Reporting.Teams`, `Reporting.AzureDevOps`) are the same shape but implement `IPreceptReporter` and bind their settings from a subsection of `Reporting`. `Precept.Screenplay` is the one project that sits *on top of* the modules rather than beside them: it holds the screenplay pattern — `Actor` and the `IAbility`/`IInteraction`/`IQuestion<T>` interfaces under `Precept.Screenplay`, the Playwright bindings under `Precept.Screenplay.Web` — and references `Core` and `Web`, with `Api` and `Data` to follow as they grow bindings. It is a package of its own so that `Precept.Web` ships page objects and nothing else: screenplay is a way of writing a suite, not a capability, and there is nothing in it to register. `Precept.Tooling` is the unpacked library of project-reading code shared by the two tools, `Precept.Mcp` and `Precept.Dashboard`.
