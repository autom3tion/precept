# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

Precept is a .NET 10 test automation framework that implements `ITestFramework` on Microsoft.Testing.Platform (MTP), with Gherkin authoring through a custom Reqnroll generator plugin. `README.md` is the user-facing documentation and is unusually complete — read the relevant section there before changing behaviour it describes, and update it when behaviour changes.

## Commands

```bash
dotnet build Precept.slnx                                          # whole solution
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj     # the framework's own suite
tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests                # same suite, run directly
eng/pack.sh                                                        # packages into artifacts/packages
eng/verify-packages.sh                                             # pack + install into an external consumer
eng/render-logo.sh                                                 # re-renders assets/*.png from the SVG sources
```

Running a subset — Precept's own expression filter, or the platform's tree filter:

```bash
dotnet run --project tests/Precept.Tests -- --precept-filter "name:*uid*"
dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DiscoveryTests/*"
dotnet run --project samples/Precept.Sample.Tests -- --list-tests
```

Things that bite:

- `dotnet test` takes `--project <csproj>`, not a positional path — MTP's `dotnet test` is not VSTest's.
- Root `global.json` sets `"test": { "runner": "Microsoft.Testing.Platform" }`. Without it `dotnet test` fails outright on the .NET 10 SDK. `dotnet run` works either way.
- A `--precept-filter` value must not *start* with `@` — MTP reads a leading `@` as a response file.
- `samples/Precept.Sample.Tests` is a demonstration of the outcome surface: it deliberately contains skipped, pending and retried tests, so **a non-zero exit is expected**. CI builds it but never runs it. Its web scenarios also need Playwright browsers (`pwsh samples/Precept.Sample.Tests/bin/Debug/net10.0/playwright.ps1 install chromium`).
- `*.feature.cs` is gitignored. Reqnroll's code-behind cache keys on the feature file, so changing the generator plugin does not regenerate anything — delete `**/*.feature.cs` to force it.

## Architecture

```
.feature → Precept.Reqnroll.Generator (IUnitTestGeneratorProvider, netstandard2.0, runs in MSBuild)
         → [TestSuite] class with [Test] methods
         → Precept.TestPlatform (ITestFramework) → MTP → dotnet test / IDE / TRX
```

`src/Precept.Core` holds everything a test project sees: attributes, `PreceptTestContext`, `PreceptSettings`, outcome exceptions. `src/Precept.TestPlatform` is the runner. The modules (`Api`, `Web`, `Data`, `TestData`, `Grpc`, `Containers`) each depend only on `Core` and expose a static entry point (`Rest`, `Browser`, `Db`, `TestData`, `Rpc`) plus an `AddPrecept*` service-collection extension. The reporting integrations (`Reporting.ReportPortal`, `Reporting.Teams`, `Reporting.AzureDevOps`) are the same shape but implement `IPreceptReporter` and bind their settings from a subsection of `Reporting`.

Load-bearing details that are not obvious from a single file:

- **Where the container is built.** `AddPrecept` (`PreceptTestApplication.cs`) does *not* build settings or services at registration time — it does so inside `RegisterTestFramework`'s factory, because `--precept-environment` decides which `precept.{env}.json` overlay is loaded and the command line has not been parsed at registration. The root provider is disposed in `CloseTestSessionAsync`, after the project's `AfterRunAsync`.
- **Two filters, applied at different stages.** The `Filter` section of `precept.json` is applied in `PreceptTestFramework.Discover()`, so excluded tests are never published as nodes and cannot be resurrected by uid from a stale explorer tree — including their `[BeforeSuite]`/`[AfterSuite]` hooks. `--precept-filter` and MTP's own filter only select among what discovery kept. Both use the same expression language (`TestFilterExpression` in Core).
- **Scheduling.** `PreceptTestSchedule` owns it, kept out of `PreceptTestFramework` so the rules are testable without platform types. Tests are grouped by declaring class; `MaxParallelism` bounds units in flight and `ParallelScope` says whether a unit is a class (default, tests inside run sequentially) or a single test. Anything `[NonParallelizable]` runs afterwards alone. The default matters more than it looks: Reqnroll emits one class per `.feature`, so a two-feature suite has two units however high the limit — which is why the runner reports the effective width at startup. Each test gets its own DI scope, and so does each retry attempt — and its own `PreceptTestContext`, which is why `PreceptTestExecutor` merges the attempts' logs at the end under `[Attempt n of m]` headers: without that only the last attempt's messages reach the result, and a scenario that failed twice and passed on the third reported one clean green run. `[Retry(n)]` and `DefaultRetries` count reruns, not runs — 0 means no rerun — and the discoverer turns them into `PreceptTestCase.MaxAttempts` by adding the one run every test makes. Attempts, not retries, is what the executor, the banner and `PreceptTestReport.Attempts` speak in, because a report of how many times a test ran should not need arithmetic to read.
- **Reqnroll's step trace belongs to the test, not the console.** `PreceptTraceListener` routes `ITraceListener` into `PreceptTestContext.Log`, and the runner publishes those lines as MTP's `StandardOutputProperty`. Reqnroll's default listener writes them with `Console.WriteLine`, which belongs to no test — invisible under `dotnet test` and in test explorers, interleaved between parallel scenarios, and absent from every report. It can only be registered on the **test-thread** container: Reqnroll resolves a listener out of the global container while still building it (that is what writes the "Loading plugin" lines), and BoDi throws `ObjectContainerException` on re-registering an interface it has already resolved. Seeing a passing scenario's steps on the console needs `--output Detailed --show-stdout All`, and under `dotnet test` the SDK's logger never lists passing tests at all.
- **Reporting never touches the execution path.** `PreceptReportDispatcher` gives each `IPreceptReporter` a bounded channel and a pump task of its own; publishing is one record and a `TryWrite` per reporter, so a hung destination delays no test and no other reporter, and a reporter is called one event at a time and therefore needs no locking. The channel is `FullMode.Wait` *with* `TryWrite` rather than `DropWrite` — both refuse to block the writer, but that pair reports which it did, and a report missing results has to be able to say so. The pump keeps reading after a reporter is quarantined, because a reader that walks away lets the channel fill and turns every later write into a phantom "dropped event". The pipeline is built in `RunAsync`, not in the constructor, so `--list-tests` and a discovery request open no launch and post to no channel.
- **The CI gate is applied before a reporter is started, not inside it.** The three shipped reporters default to `CiOnly`, and `PreceptReportDispatcher.CreateAsync` drops them from a run where `PreceptSettings.IsContinuousIntegration` is false — so a reporter meant for the pipeline never reaches `OnRunStartingAsync` on a laptop, and therefore never throws about the API key that machine was never given. That throw is the right behaviour once a run *has* established it should report, which is why the check stayed a throw and moved nowhere. `IsContinuousIntegration` is an ordinary bound setting whose default is detected from the agents' own variables, so `PRECEPT_ISCONTINUOUSINTEGRATION` and an overlay both override it, and the framework's own tests state it rather than inheriting whatever the machine looks like.
- **Assertions.** `Assert.That(x)` returns a `Subject<T>`; assertions are extension methods on it that hand an `Expectation<T>` to `AssertionRunner`. Everything cross-cutting lives in the runner — `.Not`, `.Within`, `.Because`, polling for `Assert.Eventually`, and collection into an `Assert.MultipleAsync` scope — so a new assertion is one method and gets all of it. An expectation built with `Expectation.For` has negation applied for it; one built with the `Expectation<T>` constructor sees `AssertionContext.IsNegated` and handles it, which is how `Precept.Web` pushes `.Not` and the timeout into Playwright's `Expect()` instead of retrying on top of it. The engine only polls a subject created by `Eventually`, never a fixed value.
- **Source location.** `PreceptSourceLocator` reads the portable PDB and follows async/iterator state machines; `[TestSource(file, line)]` (namespace `Precept.Generated`) emitted by the Reqnroll generator takes precedence, which is what makes "Go to test" land in the `.feature` file rather than the code-behind.
- **Packaging of the Reqnroll integration.** `Precept.Reqnroll.Generator` is never referenced at runtime — it is packed *into* the `Precept.Reqnroll` package under `build/netstandard2.0/`, and `_PreceptVerifyGeneratorIsPacked` fails the pack if it is missing. The `Precept.Reqnroll.ReqnrollPlugin` assembly name is load-bearing (Reqnroll finds runtime plugins by the `*.ReqnrollPlugin.dll` convention), as is `IncludeAssets="all"` on `Reqnroll.Tools.MsBuild.Generation` — without it a consumer's feature files compile to nothing, silently and greenly. Reqnroll globs `**\*.feature` with no exclude, so a feature file under `bin` is generated a second time into a class named after the path and every scenario is discovered twice; `build/Precept.Reqnroll.targets` drops those from the item, and it is a *targets* file because a package's props are imported before Reqnroll's, where the glob is made.
- **`Update` on an item is honoured only outside a target.** Inside one MSBuild ignores the attribute and puts the metadata on every item of the type; a metadata condition (`<CopyToOutputDirectory Condition="'%(CopyToOutputDirectory)' == ''">`) is legal at evaluation scope and is how `Precept.TestPlatform.targets` copies `precept*.json` without overriding what a project asked for. The in-target form copied a consumer's whole loose project tree into `bin`, feature files included, which is what fed the duplicate discovery above.
- **Environment selection.** Resolved once per run, in order: `--precept-environment`, `PRECEPT_ENVIRONMENT`, `DOTNET_ENVIRONMENT`, the `PreceptEnvironment` MSBuild property (carried into `runtimeconfig.json` by `build/Precept.TestPlatform.targets`), `"Environment"` in `precept.json`, then `local`. `.runsettings` does not work here at all — it is VSTest-only; the replacement is `testconfig.json`.

## Conventions

- Consumer-facing types live in the root `Precept` namespace (Core's attributes and context, and all of `Precept.TestData`), so a step definition needs no extra `using`. Runner internals live under `Precept.TestPlatform.*`; module internals under `Precept.Web`, `Precept.Api`, etc.
- Central package management: versions go in `Directory.Packages.props`, never in a `.csproj`. `TreatWarningsAsErrors`, `Nullable`, `EnforceCodeStyleInBuild` and `GenerateDocumentationFile` are on repo-wide; packable projects opt in with `<IsPackable>true</IsPackable>` plus a `PackageId` and `Description`.
- **Each package ships its own README**, `docs/packages/<PackageId>.md`, packed as `README.md` — a package page gets what that package is, how to install it, one real example, and links into the full docs. `README.md` at the root stays the complete reference and is *not* packed (it is 50 KB, larger than most of the assemblies, and its "Releasing" and Reqnroll-internals sections are for contributors). Keep behaviour out of the stubs so they cannot drift: document it in `README.md` and link to the anchor. A package with no stub falls back to the root README, so a new packable project still ships something.
- Comments in this repo explain *why* a thing is the way it is, usually a platform or Reqnroll constraint that cost debugging time. Match that: a comment that restates the code is noise here.
- **Assertions are `await Assert.That(x).ToBeSomethingAsync(y)`** — never a `.Should()` extension on the value, and never a synchronous overload "for convenience": the awaited shape is what lets a waiting assertion and an immediate one read the same. Module assertions are extension methods on `Subject<T>` in that module's namespace.
- **The framework's own tests do not use Precept's assertions.** They use the small `Check` helper in `tests/Precept.Tests/Assert.cs`, so a broken assertion engine cannot report itself as green.

## Testing the framework

`tests/Precept.Tests` runs *on Precept* — it is a Precept test project using `[TestSuite]`/`[Test]`, with `InternalsVisibleTo` from Core and TestPlatform. Its subjects live in `tests/Precept.Tests.Fixtures`, a plain library with `<IsTestingPlatformApplication>false</IsTestingPlatformApplication>` because those fixtures carry real attributes and fail on purpose — they must never be discovered as tests themselves.

**The MCP server's checks are tested against real directories, never a real MSBuild.** `McpProject` (in `tests/Precept.Tests`) writes a throwaway consumer project — feature files, settings, a stray `.feature` under `bin` — and supplies the evaluated properties directly, because `ProjectContext.LoadAsync` takes its `ProjectEvaluator` as a parameter. Running `dotnet msbuild` per case would be seconds apiece and would need every fixture to be restorable. For the same reason `ProjectDiagnostics.Run` takes the environment-variable lookup: two checks read the machine — which environment wins, and whether this is CI — and the machine running the suite is an agent half the time. Every check is asserted in both directions; the silent case is the one that matters, since a false positive is acted on by an agent that edits the project.

`eng/package-tests/Precept.PackageTests` is a separate consumer project, deliberately outside `Precept.slnx` with no `ProjectReference` into `src/`, restored from `artifacts/packages` against a cold cache (`NUGET_PACKAGES=artifacts/package-cache`). Its empty `Directory.Build.props`/`Directory.Packages.props` and its `NuGet.config` source mapping exist to stop repo-root settings leaking in — do not "tidy" them away. It verifies installability only; behaviour is `tests/`' job. See `eng/package-tests/README.md`.

## Releasing

**Versioning is automatic and nothing about it should be done by hand.** A merge to `main` triggers `.github/workflows/release-on-merge.yml`, which reads the Conventional Commits since the last `v*` tag (`eng/next-version.sh`), writes the changelog (`eng/changelog.sh`), stamps the version everywhere (`eng/set-version.sh`), commits, tags, and calls `release.yml` to test, pack, verify and push to NuGet.org. Do not bump `VersionPrefix` in a normal change — CI checks it against the templates and docs and the release job rewrites all of them together.

- `feat` → minor, `fix`/`perf` → patch, `refactor` or breaking → major, everything else → no release. **While the major is 0 a major-level change bumps the minor**, so a `refactor:` cannot take the project to 1.0.0 by accident; cutting 1.0.0 means editing `VersionPrefix` and tagging `v1.0.0` deliberately.
- Merges are squashed, so the PR title *is* the versioning input. `pr-title.yml` is the enforcement.
- Publishing is **Trusted Publishing** (OIDC), not an API key: `NuGet/login@v1` exchanges a GitHub OIDC token for a key valid one hour, so the job needs `id-token: write` and the login step must sit immediately before the push. nuget.org needs a policy per publishing workflow file — `release-on-merge.yml` and `release.yml` — and policies are owner-scoped, so packages that do not exist yet are covered.
- The publish steps are a **composite action** (`.github/actions/publish-packages`), not a reusable workflow. `workflow_call` makes the OIDC workflow claim ambiguous and Trusted Publishing rejects it (NuGet/login#6); a composite action runs in the caller's job. Do not "simplify" this into a reusable workflow.
- `release-on-merge.yml` publishes in its own job rather than relying on the tag it pushed, because a tag pushed with `GITHUB_TOKEN` does not trigger workflows.
- The version is written in more places than `Directory.Build.props` — the two `dotnet new` templates under `src/Precept.Templates/templates` carry literal `PackageReference` versions, and a stale one there scaffolds consumers against an old Precept with no visible error. `eng/set-version.sh --check` runs in CI for exactly that.
- Hand-tagging `vX.Y.Z-rc.1` still works and is the only way to ship a prerelease.

The banner at the top of `README.md` uses a repository-relative path, which is what GitHub resolves. It can stay that way: the root README is not packed, so nuget.org never has to resolve it. Should a package page ever want the logo, the stub would need an absolute `https://raw.githubusercontent.com/autom3tion/precept/main/assets/…` URL *and* a public repository — `raw.githubusercontent.com` serves private content only to a token, never to a browser session.
