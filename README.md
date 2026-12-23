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

```bash
dotnet build Precept.slnx                                       # whole solution
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj  # the framework's own suite
eng/pack.sh                                                     # packages into artifacts/packages
eng/verify-packages.sh                                          # pack + install into an external consumer
eng/schema.sh                                                   # regenerates the precept.json schema + reference
eng/release-notes.sh                                            # regenerates the site's release notes from CHANGELOG.md
```

`samples/Precept.Sample.Tests` demonstrates the outcome surface and deliberately contains skipped,
pending and retried tests, so a non-zero exit from it is expected.

Why the code is shaped the way it is, area by area, is in [`docs/architecture`](docs/architecture/README.md).

### Working on the `dotnet new` templates

Consumers install `Precept.Templates` from NuGet, which is what
[the documentation](docs/site/project-templates.md) tells them to do. Testing a change to one means
installing the templates from the working tree instead, and building what they scaffold against
packages that are not published yet:

```bash
dotnet new install src/Precept.Templates/templates
dotnet new precept-web -n Scratch.Tests
eng/pack.sh
dotnet build Scratch.Tests --source artifacts/packages --source https://api.nuget.org/v3/index.json
```

`dotnet new uninstall src/Precept.Templates/templates` puts the released ones back. The templates
carry literal package versions, which [`eng/set-version.sh`](eng/set-version.sh) stamps and CI
checks — a stale one there scaffolds against an old Precept with nothing about the build looking
wrong.

### The documentation site

[`eng/DocsBuilder`](eng/DocsBuilder) renders [`docs/site`](docs/site) into a static site. It resolves
every internal link against the pages and their headings and fails on one that does not land, which
is what keeps a split document from rotting.

```bash
dotnet run --project eng/DocsBuilder            # → artifacts/site
python3 -m http.server -d artifacts/site 8099   # then open http://localhost:8099
```

Serve it rather than opening the files directly: search fetches its index, which `file://` blocks.

Two documents about `precept.json` are generated rather than written:
[`docs/site/precept.schema.json`](docs/site/precept.schema.json), which the `"$schema"` key in a
suite's settings file points at, and the block in
[`docs/site/settings-reference.md`](docs/site/settings-reference.md) showing every setting at its
default. [`eng/schema.sh`](eng/schema.sh) asks `Precept.Mcp` for both, because the MCP server is the
only project here that references every module and can therefore see every section of the file. The
reference page is spliced between two markers, so the prose around the block stays authored. Both are
committed, so a settings change shows up as a documentation change in the same pull request, and CI
runs `eng/schema.sh --check` to keep them in step. Adding a setting means running the script and
committing the result.

[`docs/site/nav.json`](docs/site/nav.json) is the sidebar, and a page missing from it fails the build
rather than going unreachable. The package pages under [`docs/packages`](docs/packages) are rendered
into the site as well as packed into their packages, which is why they link to the site by its full
address — that one form of link works from nuget.org and from the site alike.

## Releasing

**Releases are automatic.** Nobody has to bump a version, write a changelog entry or push a tag: what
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
| `major`, `release` | the next major — `1.4.0` → `2.0.0` |
| `feat` | minor — `0.3.1` → `0.4.0` |
| `fix`, `perf` | patch — `0.3.1` → `0.3.2` |
| any type with a `!` before the colon, or a `BREAKING CHANGE:` footer | major |
| `refactor`, `docs`, `test`, `build`, `ci`, `chore`, `style`, `revert` | nothing is released |

`feat(web): capture a trace on the first retry` is a minor bump; `fix(core)!: drop the synchronous
Assert overloads` is a breaking one. A run of merges between releases takes the highest of them.

**Merging a pull request titled `major:` or `release:` releases the next major version to NuGet.org
straight away**, whether or not anything in it breaks. Use them for nothing else. Nothing is tagged by
hand.

The rules live in [`eng/next-version.sh`](eng/next-version.sh), with the accepted types in
[`eng/commit-types.sh`](eng/commit-types.sh), and
[`eng/test-versioning.sh`](eng/test-versioning.sh) tests them.

The [Check the PR title](.github/workflows/pr-title.yml) workflow fails a pull request whose title
does not parse, and its summary tells you which way the version will move before you merge. It is a loud warning and not a gate, unless you make it a
[binding required check](#optional-make-the-title-check-binding).

### What happens on merge

[`Release on merge`](.github/workflows/release-on-merge.yml) runs on every push to `main` and:

1. reads the commits since the last `v*` tag and works out the next version — [`eng/next-version.sh`](eng/next-version.sh);
2. stops right there if nothing releasable landed, so a docs-only merge costs nothing;
3. writes the `CHANGELOG.md` entry from those commits — [`eng/changelog.sh`](eng/changelog.sh);
4. renders that changelog into the site's [release notes](docs/site/release-notes.md) —
   [`eng/release-notes.sh`](eng/release-notes.sh), which turns pull request numbers into links;
5. writes the version into `Directory.Build.props`, the `dotnet new` templates and the install
   snippets in these docs — [`eng/set-version.sh`](eng/set-version.sh);
6. commits that as `chore(release): vX.Y.Z [skip ci]` and tags it;
7. runs [`publish-packages`](.github/actions/publish-packages/action.yml) against that tag, which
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

### Shipping a release candidate

A merge never produces a prerelease. `Prerelease` does, from its **Run workflow** button: pick the
branch and it publishes `<next>-rc.<n>`, where `<next>` is the version that branch would release if
it merged now and `<n>` is one more than the highest `rc` tag that version already has — `0.13.0-rc.1`,
then `0.13.0-rc.2`, and back to `rc.1` for the version after. It takes the same forced bump level as
`Release on merge`, and needs one when the branch holds nothing releasable yet.

A forced bump counts from the last real release, never from a candidate, and it is not remembered.
From `0.16.0`, `major` gives `1.0.0-rc.1` and then `1.0.0-rc.2`, and a run on `auto` in between goes back
to what the commits say.

It tags the commit and publishes the packages, and commits nothing: `VersionPrefix`, the templates,
the changelog and the documentation site go on naming the last real release. So it runs just as well
from a branch that has not merged, which is the usual reason to want a candidate.

To see what it would publish:

```bash
eng/next-version.sh --prerelease rc --explain
```

### Releasing by hand

A tag still ships whatever it names, for a version the workflows would not have chosen:

```bash
git tag v0.4.0-beta.1 && git push origin v0.4.0-beta.1
```

`Release` picks that up, as a prerelease if the version has a suffix. `Release on merge` also takes
a **Run workflow** button with a forced bump level, for the case where the commits understate what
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

### Breaking changes to the public API

Packing compares every library package with the version named in
[`Directory.Build.targets`](Directory.Build.targets), as it was published on nuget.org, and fails when
a public type or member was removed or changed in a way that breaks code compiled against it. A renamed
parameter counts, because a caller may have named it.
Additions pass, except a new interface member without a default
implementation, which breaks whoever implements that interface. CI packs on every pull request, so a break is found there and not by whoever upgrades.

When the break is meant:

1. Mark the pull request's title with a `!`, such as `feat(web)!: drop the old session overload`.
2. Record the break, which writes a `CompatibilitySuppressions.xml` beside the project:

   ```bash
   dotnet pack src/Precept.Web -p:ApiCompatGenerateSuppressionFile=true
   ```

3. Commit that file. It lists exactly what broke, so a reviewer agrees to it by name.

A new package has no published version to be compared with. Set `EnablePackageValidation` to `false`
in its project until its first release. After a major release, move the baseline to that version and
delete the suppression files.

### What a maintainer has to set up once

None of this can be done from the repository, and until it is, publishing fails at the push step.

**On nuget.org.** Publishing uses [Trusted
Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing), not an API key:
the workflow asks GitHub for a short-lived OIDC token, nuget.org verifies it against a policy you
registered and hands back a key that is valid for one hour. There is no long-lived secret to store
or rotate.

1. Sign in, click your username, choose **Trusted Publishing**, and add **three** policies — one per
   workflow that publishes:

   | | Policy A | Policy B | Policy C |
   | --- | --- | --- | --- |
   | Package Owner | your nuget.org account | the same | the same |
   | Repository Owner | `autom3tion` | `autom3tion` | `autom3tion` |
   | Repository | `precept` | `precept` | `precept` |
   | Workflow File | `release-on-merge.yml` | `release.yml` | `prerelease.yml` |
   | Environment | `nuget` | `nuget` | `nuget` |

   Policy A is the automatic path, B the hand-tagged one, C the release candidates. A policy applies to **every
   package the owner owns**, so packages that do not exist yet are covered and no per-package setup
   is needed — which is what makes the first release of all ten work.

2. **Publish within a week if you set this up for a private repository.** Its policies are active for 7
   days, and then turn themselves off if nothing was published. NuGet needs the GitHub repository and
   owner IDs from a real publish, to pin the policy against someone deleting the repository and
   recreating it under the same name. The window can be restarted from the UI.

3. **`Precept.` reserved as an ID prefix**, once the first package is up. It stops anyone else
   publishing `Precept.Whatever` and puts the verified-owner tick on the package pages.

**On GitHub.**

4. **A `nuget` environment** on the repository, with a secret `NUGET_USER` holding your nuget.org
   **profile name** — not your email address, and not a Microsoft account address. All three
   publishing workflows name that environment; if you would rather not scope the policies to one, clear
   the Environment field in all three policies. The environment is also where a required-reviewer gate would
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

It is left off on purpose. `main` and the `v*` tags are only protected against force pushes and deletion,
because a required check also stops the push that a release starts with. Two things to know if you do turn it on:

- Required status checks apply to **direct pushes**, not only merges, and `Release on merge` pushes
  the `chore(release)` commit straight to `main` with no checks against it. Add `github-actions[bot]`
  to the rule's bypass list, or the first release after enabling the rule fails at that push. Nothing is tagged or
  published then.
- Nothing is lost by leaving it off. A badly titled merge is recoverable: run `Release on merge` from
  the Actions tab with a forced bump level, which skips reading the commits entirely.

## Notes for anyone extending the Reqnroll integration

Five things cost real debugging time and are not documented upstream:

1. Both plugins must register in `RegisterDependencies` / `RegisterGlobalDependencies`, **not** the `Customize*` events. Reqnroll resolves the unit test provider while building the container, before customization runs.
2. Reqnroll already emits its generated methods as `async`. Calling `CodeDomHelper.MarkCodeMemberMethodAsAsync` on them produces `async async Task`.
3. Scenario outline methods carry a hidden `__pickleIndex` parameter and a trailing `string[] exampleTags`. The tags array is not part of `SetRow`'s `arguments` and must be supplied positionally on every row, `null` included.
4. `TestClassGenerationContext.CurrentScenarioDefinition` is the only way to reach the Gherkin AST — and therefore the line numbers — from a provider callback. `SetRow` is not told which `Examples` row it is on, so rows are matched by their cell values against the flattened example tables.
5. The `ConfigurationDefaults` event, on both sides, fires *after* Reqnroll has loaded `reqnroll.json` and hands over the loaded object, so a value written there overrides the file rather than seeding it. That is what lets the `Reqnroll` section of `precept.json` win. The generator side reads the file itself (`PreceptSettingsFile`): it runs inside MSBuild on .NET Standard 2.0, where none of Precept's configuration exists, and the runtime side binds the section through `PreceptTestContext.Current.Services` — available because the generated `[BeforeTest]` hook is what first touches `TestRunnerManager`.

Changing the generator plugin does not invalidate Reqnroll's code-behind cache, which keys on the feature file. Delete `**/*.feature.cs` to force regeneration. Stale code-behind still navigates to the right scenario, because that path runs off the PDB; only the per-row `Examples` lines need the regenerated attributes.
