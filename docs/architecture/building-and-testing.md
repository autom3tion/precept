# Building and testing

The traps in building and running this repository, and how the framework tests itself. The commands are in [AGENTS.md](../../AGENTS.md).

## The shape of it

```mermaid
flowchart TD
    src["<b>src</b>"]
    fixtures["<b>Precept.Tests.Fixtures</b><br/>tests that fail on purpose"]
    tests["<b>Precept.Tests</b><br/>behaviour"]
    sample["<b>Precept.Sample.Tests</b><br/>built, never run on CI"]
    packages[("<b>artifacts/packages</b>")]
    consumer["<b>Precept.PackageTests</b><br/>installability"]
    templates["<b>The dotnet new templates</b><br/>scaffolded and built"]

    src --> fixtures
    src --> tests
    fixtures -->|"subjects"| tests
    src --> sample
    src -->|"eng/pack.sh"| packages
    packages --> consumer
    packages --> templates
```

The tests, the fixtures and the sample reference `src` as projects. `Precept.PackageTests` and the templates use the packages, the way a consumer does.

| Project | What it is for |
| --- | --- |
| `tests/Precept.Tests` | The framework's behaviour. It runs *on Precept*. |
| `tests/Precept.Tests.Fixtures` | The subjects of those tests |
| `tests/Precept.Tests.CustomMain` | An app with a `Main` of its own, which `CustomMainTests` runs as a process |
| `samples/Precept.Sample.Tests` | A demonstration of the outcomes a test can have |
| `eng/package-tests/Precept.PackageTests` | Whether the packages can be installed and used |

## Traps

### Running tests

- **`dotnet test` takes `--project <csproj>`**, not a positional path. MTP's `dotnet test` is not VSTest's.
- **A `--precept-filter` value must not start with `@`.** MTP reads a leading `@` as a response file.
- **`dotnet test` needs the root `global.json`**, which sets `"test": { "runner": "Microsoft.Testing.Platform" }`. Without it `dotnet test` fails outright on the .NET 10 SDK. `dotnet run` works either way.
- **A copy of `global.json` beside a nested project does nothing** for a `dotnet test --project` run from the root (verified: MSB1001 "Unknown switch --project"). The SDK reads it from the *working directory* upward, never from the project.
- **`TestingPlatformDotnetTestSupport` is not an alternative on this SDK.** MTP's targets fail the VSTest path before reading it, which is why the props no longer set it and `PMCP003` no longer accepts it.

### Building

The root `global.json` sets 10.0.100 as the SDK floor. `latestFeature` selects the newest installed stable 10.0 SDK, matching CI's `10.0.x`. Installing a preview or a newer major SDK leaves this checkout on .NET 10. The templates keep the consumer's choice of SDK.

- **After changing the generator plugin, delete `**/*.feature.cs`.** Reqnroll's code-behind cache keys on the feature file, so a changed plugin regenerates nothing by itself. The files are gitignored.
- **The MCP server builds into `bin/Mcp`**, because `.mcp.json` runs it with `-c Mcp`, a configuration of its own. Under Debug it ran out of the folder every solution build copies into, and on Windows a running server's locked DLLs failed every build (MSB3021 on `Precept.Tooling.dll`). A change to the server's code reaches it when the session restarts.

### The sample

- **A non-zero exit from `samples/Precept.Sample.Tests` is expected.** It deliberately contains skipped, pending and retried tests. CI builds it but never runs it.
- **Its web scenarios need a Playwright browser.** The first launch installs one, unless `Web:InstallBrowsers` says `Never`. To install it up front:

  ```bash
  pwsh samples/Precept.Sample.Tests/bin/Debug/net10.0/playwright.ps1 install chromium
  ```

### Where test results go

`Directory.Build.targets` generates a `<assembly>.testconfig.json` into each test app's output that sends results to `artifacts/test-results`. `--results-directory` still wins.

It is there because MTP creates its results directory at startup, even for `--list-tests` and with no report requested. Under `dotnet test` the default is `TestResults` in the working directory, so every run left an empty folder in the repository root.

Two simpler ways do not work:

- MTP 2.5.2 ignores `TestingPlatformCommandLineOptionDefault` when it creates the directory.
- An option in `RunArguments` makes a second `--results-directory` on the command line an error.

## The framework's own tests

`tests/Precept.Tests` is a Precept test project using `[TestSuite]` and `[Test]`, with `InternalsVisibleTo` from Core and TestPlatform.

**Its subjects must never be discovered as tests themselves.** They carry real attributes and fail on purpose, so they live in `tests/Precept.Tests.Fixtures`, a plain library with `<IsTestingPlatformApplication>false</IsTestingPlatformApplication>`.

Invalid method signatures in `DiscoveryTests`, including `async void` tests and hooks, live in nested
classes without `[TestSuite]`. Calling `DiscoverType` directly lets the test inspect the discovery error
without preventing the framework's own suite from starting.

### The MCP server's checks

`ArchitectureTests` reads the direct project declarations under `src/*/*.csproj`. Packable libraries supply the expected MCP catalogue, including the runner and Core. Tools and templates have their own installation checks. If project references or packaging properties move into imports, update discovery too.

**They are tested against real directories, never a real MSBuild.** `McpProject` writes a throwaway consumer project: feature files, settings, a stray `.feature` under `bin`. Running `dotnet msbuild` per case would be seconds apiece, and would need every fixture to be restorable.

What would tie a check to the machine is passed in instead:

| Passed in | To | Why |
| --- | --- | --- |
| `ProjectEvaluator` | `ProjectContext.LoadAsync` | The test supplies the evaluated properties directly |
| The environment-variable lookup | `ProjectDiagnostics.Run` | Two checks read the machine: which environment wins, and whether this is CI. The machine running the suite is an agent half the time. |

**Every check is asserted in both directions.** The silent case is the one that matters, since a false positive is acted on by an agent that edits the project.

## The packages

`eng/package-tests/Precept.PackageTests` verifies installability only. Behaviour is the job of `tests/`. See `eng/package-tests/README.md`.

- **It is a separate consumer**, deliberately outside `Precept.slnx`, with no `ProjectReference` into `src/`. It is restored from `artifacts/packages` against a cold cache (`NUGET_PACKAGES=artifacts/package-cache`).
- **Do not tidy away its empty `Directory.Build.props` and `Directory.Packages.props`**, or the source mapping in its `NuGet.config`. They stop repo-root settings leaking in.

`eng/verify-packages.sh` requests HTML and TRX in the same consumer run and checks both files.
A build alone would miss a writer whose registration no longer reaches the generated entry point.

### The templates

The templates are the one package nothing else compiles. So `eng/verify-packages.sh` scaffolds both `dotnet new` templates from the packed `Precept.Templates`, into a private template hive and never the machine's, then builds and lists them.

To try a change to a template by hand, install the templates from the working tree, and build what they scaffold against local packages:

```bash
dotnet new install src/Precept.Templates/templates
dotnet new precept-web -n Scratch.Tests
eng/pack.sh
dotnet build Scratch.Tests --source artifacts/packages --source https://api.nuget.org/v3/index.json
dotnet new uninstall src/Precept.Templates/templates   # puts the released ones back
```

- **`AGENTS.md` and `.mcp.json` exist in several copies**: the templates scaffold the ones that `docs/site/coding-agents.md` shows. `TemplateAgentFilesTests` fails when the copies differ, so change all of them together.
- **`--agents false` exists** because `dotnet new` refuses to write anything at all when one of its files is already there, and the root of an existing repository often has an `AGENTS.md`.

## Checking everything at once

`eng/check.sh` runs CI's checks on one Debug build, side by side.

- **Two checks that build must not share a configuration**, or they write to the same `bin`. `eng/verify-packages.sh` can run beside the others only because it builds in Release.
- **The output is asked for in English**, since a failure is picked out of it by its wording.
