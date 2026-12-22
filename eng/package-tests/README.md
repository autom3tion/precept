# Package verification

`Precept.PackageTests` is a consumer of the **published packages**, not of the source tree. It is
deliberately kept out of `Precept.slnx` and it has no `ProjectReference` to anything in `src/` — it
installs `Precept.*` from a local feed exactly as an external project installs them from NuGet.org.

Run it with:

```bash
eng/verify-packages.sh
```

which packs into `artifacts/packages`, then restores, builds and runs this project against that feed.

Several things here exist to keep the simulation honest, and should not be "tidied away":

| File | Why |
| --- | --- |
| `Directory.Build.props`, `Directory.Packages.props` | Empty, and they stop the repo-root versions from being inherited. Without them this project would pick up the framework's central package management and packaging defaults — things a real consumer does not have. |
| `NuGet.config` | Clears inherited sources and maps `Precept.*` to the local feed via `packageSourceMapping`, so a stale copy on NuGet.org can never satisfy the restore. |
| `global.json` | Opts `dotnet test` into Microsoft.Testing.Platform. This is an SDK-level setting that no NuGet package can supply, so every consumer needs it — which makes it part of what this project verifies. |
| Isolated package cache | `verify-packages.sh` points `NUGET_PACKAGES` at `artifacts/package-cache` so each run is a cold install. Reusing the global cache silently serves a previously extracted package of the same version and hides packaging regressions. |

`verify-packages.sh` also scaffolds each `dotnet new` template from the freshly packed
`Precept.Templates` into `Precept.TemplateCheck/` here, builds it against the same feed, and lists
its tests. The templates are the one package the build never compiles — `dotnet new` copies them —
so this is the only place a starter test that stopped compiling would be caught. The templates are
installed into a private hive under `artifacts/`, not into the machine's own.

It also builds a project of a few lines, `Precept.AnalyzerCheck/`, that references only
`Precept.TestPlatform` and holds one assertion nobody awaits, and fails unless the build reports it.
That is what proves the analyzer packed into `Precept.Core` reaches a consumer.

What the tests cover is *installability*, not framework behaviour — the framework's own suite in
`tests/` does that. Specifically: the runner entry point is generated, plain tests and lifecycle
hooks run, `.feature` files reach the Reqnroll generator plugin and produce Precept tests, data rows
expand, and the module packages resolve and load.
