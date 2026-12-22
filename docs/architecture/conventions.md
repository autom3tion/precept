# Conventions

The rules the code and the documentation follow.

## Where things go

| What | Where | Never |
| --- | --- | --- |
| A module's settings class | In the module | In `PreceptSettings` |
| A consumer-facing type of Core or `Precept.TestData` | The root `Precept` namespace | |
| A runner internal | `Precept.TestPlatform.*` | |
| A module's types | The module's namespace: `Precept.Web`, `Precept.Api` and so on | |
| A module's assertions | Extension methods on `Subject<T>`, in the module's namespace | A `.Should()` extension on the value |
| A `using` | The project's `GlobalUsings.cs` | A file, unless the namespace clashes |
| A package version | `Directory.Packages.props` | A `.csproj` |
| How something behaves, for a user | The page in `docs/site` that owns it | The root `README.md`, or a package's README |

The reasons, and the exceptions, are below.

## Code

### Settings

**A module's settings class lives in the module.** `PreceptWebSettings` ships with `Precept.Web` and `PreceptApiSettings` with `Precept.Api`. Core declares only what the runner itself reads.

- **Why:** a knob is versioned with the code that reads it, and a project that installed one module is not offered the settings of another.
- **How:** the module's `AddPrecept*` calls `services.AddPreceptSettings<T>(configure: configure)`. It binds by the `SectionNameFor` convention, so the `precept.json` section keeps the name it always had. `Precept.TestData` binds its section by the same convention, in its own builder.
- **The exception is `ConnectionStrings`.** Only `Precept.Data` reads it, but it stays at the root, because that is where the .NET convention puts it and moving it would change a real consumer's file.

### Namespaces

**Core's attributes and context, and all of `Precept.TestData`, are in the root `Precept` namespace**, so a step definition needs no extra `using`.

**`Precept.Screenplay` is deliberately not.** Its types are namespaced with the package, because screenplay is a way of writing a suite rather than something every suite has. A root-namespace `Actor` would be offered by completion to every project that never asked for one.

### Usings

**A project names its namespaces once, in its `GlobalUsings.cs`.** Under `src` the build fails on a `using` that repeats a global one or that nothing needs.

- **A plain `using` in a file means that the namespace clashes** with another one in that project. An alias is the only thing that wins over a global using.
- **The templates, the sample and `eng/package-tests` keep theirs**, because they show what a consumer writes. So does `eng/dashboard-benchmark`, which is throwaway projects of a file or two.

### Projects and packages

- **Versions are managed centrally**, in `Directory.Packages.props`.
- **On repo-wide:** `TreatWarningsAsErrors`, `Nullable`, `EnforceCodeStyleInBuild` and `GenerateDocumentationFile`.
- **A packable project opts in** with `<IsPackable>true</IsPackable>`, a `PackageId` and a `Description`.

`ArchitectureTests` checks direct dependencies between libraries. Core stands alone. The runner, modules and reporters can reference Core. Screenplay also uses Web. The analyzer and Reqnroll generator are build dependencies with `ReferenceOutputAssembly="false"`.

### Assertions

**An assertion is `await Assert.That(x).ToBeSomethingAsync(y)`.** There is no synchronous overload "for convenience": the awaited shape is what lets a waiting assertion and an immediate one read the same.

**The framework's own tests do not use Precept's assertions.** They use the small `Check` helper in `tests/Precept.Tests/Assert.cs`, so a broken assertion engine cannot report itself as green.

### Comments

**A comment explains *why* a thing is the way it is**, usually a platform or Reqnroll constraint that cost debugging time. One that restates the code is noise.

## Documentation

| Where | What it holds |
| --- | --- |
| `docs/site` | The documentation: one page per topic |
| `README.md` | The quick start and the contributor sections, with links to the site for everything else |
| `docs/packages/<PackageId>.md` | What a package page on nuget.org shows |
| `docs/architecture` | Why the code is the way it is, for people and agents changing it |

### The site

Pages are listed in `docs/site/nav.json`, rendered by `eng/DocsBuilder` and published to the public `autom3tion.github.io/precept-docs`.

- **Document behaviour on the page that owns it**, and link to it from everywhere else.
- **A page missing from `nav.json` fails the build**, and so does a link that lands on no page or no heading. That is the check that stops a split document rotting.

### A package's README

Each package ships its own, packed as `README.md`: what the package is, how to install it, one real example, and links into the full docs.

- **Keep behaviour out of it, so it cannot drift.** Document it on a site page and link to the anchor.
- **Link to the site by its full address.** These files are packed and rendered into the site as well. nuget.org cannot resolve a relative link, and the builder folds an absolute one back into a relative link and validates it like any other.
- **A package without one falls back to the root README**, so a new packable project still ships something.
