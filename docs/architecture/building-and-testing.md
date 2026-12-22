# Building and testing

The traps in building and running this repository, and how the framework tests itself. The commands are in [AGENTS.md](../../AGENTS.md).

## Things that bite

- `dotnet test` takes `--project <csproj>`, not a positional path — MTP's `dotnet test` is not VSTest's.
- Root `global.json` sets `"test": { "runner": "Microsoft.Testing.Platform" }`. Without it `dotnet test` fails outright on the .NET 10 SDK. `dotnet run` works either way. The SDK reads `global.json` from the *working directory* upward, never from the project, so a copy beside a nested project does nothing for a `dotnet test --project` run from the root (verified: MSB1001 "Unknown switch --project"). `TestingPlatformDotnetTestSupport` is not an alternative on this SDK — MTP's targets fail the VSTest path before reading it — which is why the props no longer set it and `PMCP003` no longer accepts it.
- A `--precept-filter` value must not *start* with `@` — MTP reads a leading `@` as a response file.
- `samples/Precept.Sample.Tests` is a demonstration of the outcome surface: it deliberately contains skipped, pending and retried tests, so **a non-zero exit is expected**. CI builds it but never runs it. Its web scenarios need a Playwright browser, which the first launch installs for itself unless `Web:InstallBrowsers` says `Never` (`pwsh samples/Precept.Sample.Tests/bin/Debug/net10.0/playwright.ps1 install chromium` does it up front).
- `.mcp.json` runs the MCP server with `-c Mcp`, a configuration of its own, so it builds into and runs from `bin/Mcp`. Under Debug it ran out of the folder every solution build copies into, and on Windows a running server's locked DLLs failed every build (MSB3021 on `Precept.Tooling.dll`). A change to the server's code reaches it when the session restarts.
- `*.feature.cs` is gitignored. Reqnroll's code-behind cache keys on the feature file, so changing the generator plugin does not regenerate anything — delete `**/*.feature.cs` to force it.

## Testing the framework

`tests/Precept.Tests` runs *on Precept* — it is a Precept test project using `[TestSuite]`/`[Test]`, with `InternalsVisibleTo` from Core and TestPlatform. Its subjects live in `tests/Precept.Tests.Fixtures`, a plain library with `<IsTestingPlatformApplication>false</IsTestingPlatformApplication>` because those fixtures carry real attributes and fail on purpose — they must never be discovered as tests themselves.

**The MCP server's checks are tested against real directories, never a real MSBuild.** `McpProject` (in `tests/Precept.Tests`) writes a throwaway consumer project — feature files, settings, a stray `.feature` under `bin` — and supplies the evaluated properties directly, because `ProjectContext.LoadAsync` takes its `ProjectEvaluator` as a parameter. Running `dotnet msbuild` per case would be seconds apiece and would need every fixture to be restorable. For the same reason `ProjectDiagnostics.Run` takes the environment-variable lookup: two checks read the machine — which environment wins, and whether this is CI — and the machine running the suite is an agent half the time. Every check is asserted in both directions; the silent case is the one that matters, since a false positive is acted on by an agent that edits the project.

`eng/package-tests/Precept.PackageTests` is a separate consumer project, deliberately outside `Precept.slnx` with no `ProjectReference` into `src/`, restored from `artifacts/packages` against a cold cache (`NUGET_PACKAGES=artifacts/package-cache`). Its empty `Directory.Build.props`/`Directory.Packages.props` and its `NuGet.config` source mapping exist to stop repo-root settings leaking in — do not "tidy" them away. It verifies installability only; behaviour is `tests/`' job. It also scaffolds both `dotnet new` templates from the packed `Precept.Templates` (into a private template hive, never the machine's) and builds and lists them — the templates are the one package nothing else compiles. See `eng/package-tests/README.md`.
