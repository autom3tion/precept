# Release Rules and API Guard Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `major:` and `release:` pull request titles release the next major version, and a breaking change to a package's public API fails the build.

**Architecture:** `eng/next-version.sh` becomes the only place that knows the commit types; the pull request title check asks it instead of keeping a second copy of the rules. The API guard is .NET's own package validation, switched on for every library package from one new `Directory.Build.targets`, and it runs wherever the packages are already packed.

**Tech Stack:** Bash (3.2-compatible, because macOS ships it), GitHub Actions, MSBuild, .NET SDK package validation.

**Spec:** `docs/superpowers/specs/2026-12-22-road-to-1.0-design.md`, part 1

## Global Constraints

- `major:` and `release:` take 0.16.0 to 1.0.0, and 1.4.2 to 2.0.0.
- `refactor:` releases nothing, like `chore:`.
- `!` before the colon and a `BREAKING CHANGE:` footer mean major after 1.0.0 and a minor bump on 0.x.
- `chore(release):` is a `chore`.
- The API baseline is 0.16.0. Tool packages and the template package are not validated.
- Nothing in a consumer's project changes.
- The pull request for this plan is titled `chore: major and release commit types, and an API compatibility check`.
- `--bump major` keeps its present behaviour on 0.x (a minor bump).

## Review Focus

- `major:` followed or preceded by other commits since the last tag: still the next major, in either order.
- A title that nearly parses (`Release: 1.0`, `release 1.0.0`): rejected, never released as something else.
- A title holding shell syntax (`` fix: `touch pwned` $(touch pwned) ``): treated as text, runs nothing.
- `refactor!:`: still a breaking change, although `refactor:` alone releases nothing.
- A new package with no published baseline: can opt out in its own project file instead of failing restore.

---

### Task 1: The new commit types

**Files:**
- Create: `eng/test-versioning.sh`
- Modify: `eng/next-version.sh` (header comment, argument parsing, the `case "$type"` block, the 0.x cap)
- Modify: `eng/changelog.sh` (the `case "$type"` block, the section output)
- Modify: `.github/workflows/ci.yml` (one step after "Check every version in the repository agrees")

**Interfaces:**
- Produces: `eng/next-version.sh --title "<title>"` prints the version that one title would release on its own, or nothing when it releases nothing; exits 2 with a message on stderr when the title is not a Conventional Commit of a known type. Works with `--explain`; an error (exit 1) together with `--bump` or `--prerelease`.
- Produces: `eng/test-versioning.sh`, no arguments, exits non-zero if any case fails and names each failure.

- [ ] **Step 1: Write the test script**

For each case it makes a temporary git repository holding copies of `eng/next-version.sh`, `eng/changelog.sh` and a `Directory.Build.props` with the base version, commits, tags the base, then adds one empty commit per listed message. Both scripts find their repository from their own path, so the copies act on the temporary one. Set `user.name`, `user.email` and `commit.gpgsign=false` locally in it, and remove it on exit.

| Base tag | Commits, oldest first | `next-version.sh` prints |
| --- | --- | --- |
| v0.16.0 | `major: x` | `1.0.0` |
| v0.16.0 | `release: x` | `1.0.0` |
| v0.16.0 | `major(api): x (#40)` | `1.0.0` |
| v0.16.0 | `major!: x` | `1.0.0` |
| v0.16.0 | `major: x`, `fix: y` | `1.0.0` |
| v0.16.0 | `feat!: x`, `release: y` | `1.0.0` |
| v0.16.0 | `feat: x` | `0.17.0` |
| v0.16.0 | `fix: x` | `0.16.1` |
| v0.16.0 | `perf: x` | `0.16.1` |
| v0.16.0 | `feat!: x` | `0.17.0` |
| v0.16.0 | `refactor!: x` | `0.17.0` |
| v0.16.0 | `fix: x` with body `BREAKING CHANGE: y` | `0.17.0` |
| v0.16.0 | `refactor: x`, `chore: y`, `docs: z` | nothing |
| v0.16.0 | `chore(release): v0.16.0 [skip ci]` | nothing |
| v1.4.2 | `major: x` | `2.0.0` |
| v1.4.2 | `feat!: x` | `2.0.0` |
| v1.4.2 | `feat: x` | `1.5.0` |
| v1.4.2 | `refactor: x` | nothing |

Further cases on v0.16.0:

- `release: x` with `--prerelease rc` prints `1.0.0-rc.1`.
- `chore: x` with `--bump major` prints `0.17.0`.
- `--title "release: Precept 1.0"` prints `1.0.0`; `--title "refactor: x"` prints nothing and exits 0.
- `--title` exits 2 for each of `Release: 1.0`, `release 1.0.0`, `wip: x`, and the empty string.
- ``--title 'fix: `touch pwned` $(touch pwned)'`` prints `0.16.1`, and no file named `pwned` exists afterwards.
- `changelog.sh 1.0.0` after `major: new api`, `release: Precept 1.0`, `refactor: tidy`: the output has one `### Major changes` heading with both of the first two under it, and does not contain `tidy` or `### Refactoring`.
- `changelog.sh 0.17.0` after `refactor: tidy` alone prints `No user-facing changes.`

- [ ] **Step 2: Run it and see it fail**

Run: `eng/test-versioning.sh`
Expected: non-zero exit; failures include `major: x`, `release: x`, `refactor: x` and every `--title` case. The `feat`, `fix` and `perf` cases pass.

- [ ] **Step 3: Teach `eng/next-version.sh` the types**

- One variable at the top, `types='major|release|feat|fix|perf|refactor|docs|test|build|ci|chore|style|revert'`, with the pattern the title check uses today: `^($types)(\([a-z0-9._-]+\))?!?: .+`.
- `major` and `release` raise the level to major and set `explicit_major=true`. This is tested before the breaking-change branch, which `continue`s, so that `major!:` is covered.
- The 0.x cap applies only when `explicit_major` is not `true`.
- `refactor` falls through to the case that releases nothing.
- `--title` validates against the pattern, then feeds the one title through the same loop as the commits.
- Rewrite the header comment to say this. It currently says that 1.0.0 is cut by editing `VersionPrefix` and tagging by hand. Adjust the `sed` line range behind `--help` to match.

- [ ] **Step 4: Update `eng/changelog.sh`**

`major` and `release` entries go under `### Major changes`, printed after `### Breaking changes` and before `### Features`. Drop the refactoring section, since a refactor no longer earns a release. Include the new section in the "No user-facing changes." test.

- [ ] **Step 5: Run the tests and see them pass**

Run: `eng/test-versioning.sh && eng/release-notes.sh --check && eng/next-version.sh --explain`
Expected: all cases pass, the release notes page still matches the changelog, and the last command prints no version on a branch holding only `chore:` commits.

- [ ] **Step 6: Run it in CI**

Add a step to `ci.yml` named `Test the versioning rules` that runs `./eng/test-versioning.sh`.

- [ ] **Step 7: Commit**

```bash
git add eng/test-versioning.sh eng/next-version.sh eng/changelog.sh .github/workflows/ci.yml
git commit -m "chore: add the major and release commit types"
```

### Task 2: The title check and the written rules

**Files:**
- Modify: `.github/workflows/pr-title.yml` (the `run` script)
- Modify: `.github/workflows/release-on-merge.yml:3-5` (comment)
- Modify: `CONTRIBUTING.md` (type table), `README.md` ("The commit convention"), `.claude/CLAUDE.md` ("Releasing")

**Interfaces:**
- Consumes: `eng/next-version.sh --title "<title>"` from Task 1: version or nothing on stdout, exit 2 for a bad title.

- [ ] **Step 1: Replace the workflow's own copy of the rules**

The script calls `./eng/next-version.sh --title "$TITLE"`. `TITLE` keeps coming through `env`, never through `${{ }}` in the script. Exit 2 writes the existing "not a Conventional Commit" summary and fails the job; any other non-zero exit fails it too. Otherwise the summary says `Merging this releases **1.0.0**. The current version is 0.16.0.` with the real numbers, or `Merging this on its own releases nothing.` The job name `Conventional Commit title` does not change.

- [ ] **Step 2: Write the same table in all four places**

The summary in `pr-title.yml`, `CONTRIBUTING.md`, `README.md`, and as prose in `CLAUDE.md`:

| Type | Version |
| --- | --- |
| `major`, `release` | the next major, from 0.x too: `0.16.0` → `1.0.0` |
| `feat` | minor |
| `fix`, `perf` | patch |
| any type with `!` before the colon, or a `BREAKING CHANGE:` footer | major; a minor bump while on 0.x |
| `refactor`, `docs`, `test`, `build`, `ci`, `chore`, `style`, `revert` | no release |

Replace the README and `CLAUDE.md` passages about cutting 1.0.0 by hand: it is released by merging a pull request titled `release:` or `major:`, which publishes to NuGet.org straight away.

- [ ] **Step 3: Check nothing states the old rule**

Run: `git grep -nE "refactor" -- eng .github README.md CONTRIBUTING.md .claude`
Expected: `refactor` appears only as a type that releases nothing, in the test cases, and in the unrelated line of the upgrading skill.

- [ ] **Step 4: Commit**

```bash
git add .github/workflows/pr-title.yml .github/workflows/release-on-merge.yml CONTRIBUTING.md README.md .claude/CLAUDE.md
git commit -m "chore: check pull request titles with the release script"
```

### Task 3: The API compatibility check

**Files:**
- Create: `Directory.Build.targets`
- Modify: `README.md` (a short section beside the packaging notes), `CONTRIBUTING.md` (one paragraph)

**Interfaces:**
- Produces: `EnablePackageValidation` and `PackageValidationBaselineVersion` on every packable project that is neither a tool nor a template.

- [ ] **Step 1: Confirm the baseline is published**

Version 0.16.0 of all 14 library packages has to be on nuget.org. When this plan was written `Precept.Core` was there, and `Precept.Api`, `Precept.Screenplay` and two of the reporters were not yet.

Run: `for p in core testplatform reqnroll api web screenplay data testdata files grpc containers reporting.reportportal reporting.teams reporting.azuredevops; do curl -s "https://api.nuget.org/v3-flatcontainer/precept.$p/index.json" | grep -q '"0.16.0"' && echo "ok $p" || echo "MISSING $p"; done`
Expected: 14 lines starting `ok`. If any is missing a day after the release, stop: the release was incomplete, and that comes first.

- [ ] **Step 2: Add `Directory.Build.targets`**

Verified against this repository: the properties have to be set here and not in `Directory.Build.props`, which is read before a project says it is packable.

```xml
<Project>

  <PropertyGroup Condition="'$(IsPackable)' == 'true' And '$(PackAsTool)' != 'true' And '$(PackageType)' != 'Template' And '$(EnablePackageValidation)' != 'false'">
    <EnablePackageValidation>true</EnablePackageValidation>
    <PackageValidationBaselineVersion>0.16.0</PackageValidationBaselineVersion>
  </PropertyGroup>

</Project>
```

Add a comment above the group giving the reasons: why it is in this file, that a package with nothing published yet sets `EnablePackageValidation` to `false` in its own project until its first release, and that the baseline is moved by hand after a major release.

- [ ] **Step 3: Check which projects it covers**

Run: `for p in src/*/*.csproj; do echo "$(basename "$p" .csproj) $(dotnet msbuild "$p" -getProperty:PackageValidationBaselineVersion)"; done`
Expected: `0.16.0` for the 14 library packages. Blank for `Precept.Dashboard`, `Precept.Dashboard.Client`, `Precept.Dashboard.Shared`, `Precept.Mcp`, `Precept.Reqnroll.Generator`, `Precept.Templates` and `Precept.Tooling`.

- [ ] **Step 4: Check that it catches a break and allows an addition**

Make each edit, run the command, then undo the edit.

Run: `dotnet pack src/Precept.Core -c Release -o artifacts/api-check`

- `public class PreceptPendingException` made `sealed` in `src/Precept.Core/Execution/Outcomes.cs`. Expected: fails with `CP0009`.
- A new public static class added to `Precept.Core`. Expected: succeeds.
- `<EnablePackageValidation>false</EnablePackageValidation>` in `Precept.Core.csproj`, with the `sealed` edit still in place. Expected: succeeds.

Then remove `artifacts/api-check` and confirm `git status` shows only this task's files.

- [ ] **Step 5: Document it**

In the README: what the check compares, that it runs in `eng/pack.sh` and therefore on every pull request, and what to do about a break that is meant. That is to title the pull request with `!`, run `dotnet pack <project> -p:ApiCompatGenerateSuppressionFile=true`, and commit the suppression file it writes so that a reviewer sees exactly what broke. In `CONTRIBUTING.md`: one paragraph linking there.

- [ ] **Step 6: Run everything**

Run: `dotnet build Precept.slnx && dotnet test --project tests/Precept.Tests/Precept.Tests.csproj && eng/verify-packages.sh && dotnet run --project eng/DocsBuilder`
Expected: all succeed, with no `CP` errors.

- [ ] **Step 7: Commit**

```bash
git add Directory.Build.targets README.md CONTRIBUTING.md
git commit -m "chore: fail the pack on a breaking API change"
```
