# Contributing

Open an issue before you start on a large change, so that nobody spends a week on something that does not
fit. A small fix can go straight to a pull request. A security problem goes neither way: see
[SECURITY.md](SECURITY.md).

A pull request from a fork runs the same checks as any other: the build, the test suite, the docs and the
packages. A maintainer has to approve the run first.

## The one rule that matters

**Title your pull request as a [Conventional Commit](https://www.conventionalcommits.org).** Merges
are squashed, so that title becomes the commit on `main`, and that commit decides the next version
and its changelog entry. Nothing else about releasing is manual.

```
type(optional scope): summary
```

| Type | Version |
| --- | --- |
| `major`, `release` | the next major: `1.4.0` → `2.0.0` |
| `feat` | minor |
| `fix`, `perf` | patch |
| any type with a `!` before the colon, or a `BREAKING CHANGE:` footer | major |
| `refactor`, `docs`, `test`, `build`, `ci`, `chore`, `style`, `revert` | no release |

A check on every pull request fails when a title does not parse, and tells you which way the version
will move. To see it locally, before opening anything:

```bash
eng/next-version.sh --title "fix(web): wait for the trace to flush" --explain
```

The full picture is in [Releasing](README.md#releasing).

## Building and testing

Install a stable .NET 10 SDK. The repository's `global.json` selects the newest installed 10.0
feature band and patch from 10.0.100 onwards. Run `dotnet --version` from the root to check it.

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj
```

`tests/Precept.Tests` runs *on Precept* — it is a Precept test project testing the framework it runs
on. Its subjects live in `tests/Precept.Tests.Fixtures`, a plain library, because those fixtures
carry real attributes and fail on purpose and must never be discovered as tests themselves.

Before you open a pull request, run everything CI checks. It takes about a minute, and `--quick`
leaves out the packages:

```bash
eng/check.sh
```

Before touching anything to do with packaging:

```bash
eng/verify-packages.sh
```

This installs the built packages into a consumer project outside the solution. Packaging breaks in
ways an ordinary build cannot see — a dependency whose build assets stop flowing leaves feature files
uncompiled, with a green build and missing tests.

It also fails on a breaking change to a package's public API. If the break is intended, see
[Breaking changes to the public API](README.md#breaking-changes-to-the-public-api).

`samples/Precept.Sample.Tests` deliberately contains skipped, pending and retried tests, so **a
non-zero exit from it is expected**. CI builds it and never runs it.

## Conventions

[`docs/site`](docs/site) is the complete documentation. Read the relevant page before changing
behaviour it describes, and update it in the same pull request when behaviour changes. Comments in
this repository explain *why* something is the way it is, usually a platform or Reqnroll constraint
that cost somebody an afternoon; a comment that restates the code is noise here.

The rest — namespaces, package layout, how assertions are written, where the DI container is built —
is in [`docs/architecture`](docs/architecture/README.md), one file per area. Read the one for the
area you are changing. [`AGENTS.md`](AGENTS.md) is the short version for coding agents.
