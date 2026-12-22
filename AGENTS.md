# Precept

Precept is a .NET 10 test framework made for end-to-end testing. It implements `ITestFramework` on Microsoft.Testing.Platform (MTP), and writes Gherkin suites through its own Reqnroll generator plugin.

`docs/site` is the user-facing documentation. `README.md` is a landing page for this repository and holds only the contributor-facing sections.

## Commands

```bash
dotnet build Precept.slnx                                          # whole solution
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj     # the framework's own suite
tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests                # same suite, run directly
eng/pack.sh                                                        # packages into artifacts/packages
eng/verify-packages.sh                                             # pack + install into an external consumer
eng/schema.sh                                                      # regenerates the precept.json schema + reference page
eng/release-notes.sh                                               # regenerates docs/site/release-notes.md from CHANGELOG.md
eng/render-logo.sh                                                 # re-renders assets/*.png from the SVG sources
dotnet run --project eng/DocsBuilder                               # docs/site -> artifacts/site
python3 -m http.server -d artifacts/site 8099                      # preview it; search needs http, not file://
dotnet run --project src/Precept.Dashboard -- --no-browser        # the dashboard, from source
eng/dashboard-benchmark.sh                                         # the dashboard's performance acceptance check; not on CI
```

Running a subset, with Precept's own filter:

```bash
dotnet run --project tests/Precept.Tests -- --precept-filter "name:*uid*"
dotnet run --project tests/Precept.Tests -- --precept-filter "class:*DiscoveryTests"
dotnet run --project samples/Precept.Sample.Tests -- --list-tests
```

## Read before you change

The reasons behind the current shape are in [`docs/architecture`](docs/architecture/README.md), most of them constraints that cost debugging time and that the code alone does not show. **Read the file for an area before you change it**, and update it in the same change.

| Changing | Read |
| --- | --- |
| `src/Precept.TestPlatform`, `src/Precept.Core` | [runner.md](docs/architecture/runner.md) |
| `src/Precept.Reporting.*`, how results are published | [reporting.md](docs/architecture/reporting.md) |
| `src/Precept.Dashboard*`, the run record, the feed | [dashboard.md](docs/architecture/dashboard.md) |
| `src/Precept.Reqnroll.*`, any `build/*.targets` | [reqnroll.md](docs/architecture/reqnroll.md) |
| A setting, environment selection, the JSON schema | [settings.md](docs/architecture/settings.md) |
| An assertion | [assertions.md](docs/architecture/assertions.md) |
| `src/Precept.Mcp`, or adding a module | [mcp-server.md](docs/architecture/mcp-server.md) |
| `tests`, `samples`, `eng/package-tests` | [building-and-testing.md](docs/architecture/building-and-testing.md) |
| `.github`, versioning and publishing scripts | [releasing.md](docs/architecture/releasing.md) |
| `eng/DocsBuilder`, `docs` | [documentation-site.md](docs/architecture/documentation-site.md) |
| Anything, the modules (`Precept.Api`, `Precept.Web` and the rest) included | [conventions.md](docs/architecture/conventions.md) |

## Traps

Explained in [building-and-testing.md](docs/architecture/building-and-testing.md).

- `dotnet test` takes `--project <csproj>`, not a positional path.
- `dotnet test` needs the root `global.json`, read from the working directory upward. Do not copy it beside a project.
- A `--precept-filter` value must not start with `@`.
- `samples/Precept.Sample.Tests` exits with a non-zero code on purpose. CI builds it and never runs it.
- After changing the generator plugin, delete `**/*.feature.cs`, or nothing is regenerated.
- A change to `src/Precept.Mcp` reaches the running MCP server when the session restarts.

## The `precept` MCP server

`.mcp.json` starts it from source. When its tools are available, `precept_read_results` on `tests/Precept.Tests` says what the last run did, `precept_validate_filter` checks a filter before you use it, and `precept_explain_failure` knows the causes of the framework's own errors.

## Before you finish

A green build and suite are not all that CI checks. Run these too, and fix what they report:

```bash
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj
eng/schema.sh --check                  # after changing a setting; without --check it regenerates
eng/release-notes.sh --check           # after changing CHANGELOG.md; the same
eng/set-version.sh --check
eng/test-versioning.sh                 # after changing a versioning script
dotnet run --project eng/DocsBuilder   # fails on a broken link
eng/verify-packages.sh                 # after changing a public API, a package or a build/*.targets
```

## Rules for every change

- Read the page in `docs/site` that owns a behaviour before changing it, and update that page in the same change.
- Never edit a version by hand. The pull request title decides the release: `feat` and `fix` publish one, `chore`, `docs` and `refactor` do not. `major:` and `release:` publish the next major version to NuGet.org, so use them for nothing else.
- A public type or member that disappears breaks consumers, and `eng/verify-packages.sh` fails on it.
- Package versions go in `Directory.Packages.props`. Usings go in the project's `GlobalUsings.cs`. The templates and the sample keep their own, because they show what a consumer writes.
- The framework's own tests assert with `Check`, never with Precept's assertions. Consumer code always writes `await Assert.That(x).ToBeSomethingAsync(y)`.
- A comment says why something is the way it is. One that restates the code is noise.
