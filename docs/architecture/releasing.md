# Releasing

How a merge becomes a version, and why the workflows are shaped the way they are.

## The shape of it

```mermaid
flowchart TD
    merge["<b>A merge to main</b><br/>the usual way"]
    button["<b>The Run workflow button</b><br/>a release candidate"]
    tag["<b>A tag pushed by hand</b><br/>any version"]

    onmerge["<b>release-on-merge.yml</b><br/>version, changelog, tag"]
    prerelease["<b>prerelease.yml</b><br/>tag only"]
    release["<b>release.yml</b>"]

    publish["<b>publish-packages</b><br/>test, pack, verify, push"]
    docs["<b>publish-docs</b><br/>the documentation site"]
    nuget["<b>NuGet.org</b><br/>and the GitHub release"]

    merge --> onmerge
    button --> prerelease
    tag --> release
    onmerge --> publish
    prerelease --> publish
    release --> publish
    onmerge --> docs
    publish --> nuget
```

Four rules to keep:

1. **Nothing about versioning is done by hand.** Do not bump `VersionPrefix` in a normal change.
2. **The pull request title is the versioning input.** `major:` and `release:` publish the next major to NuGet.org, so never use them for anything else. Cleanup is `chore:`.
3. **The publish steps stay a composite action**, never a reusable workflow.
4. **A prerelease tag is never the baseline** for a version or a changelog.

The workflows are in `.github/workflows`, and `publish-packages` and `publish-docs` in `.github/actions`.

| Script | What it does |
| --- | --- |
| `eng/next-version.sh` | Reads the commits since the last `v*` tag, and works out the version |
| `eng/changelog.sh` | Writes the changelog entry |
| `eng/release-notes.sh` | Renders the changelog into the site's release notes |
| `eng/set-version.sh` | Stamps the version everywhere |
| `eng/verify-packages.sh` | Packs, and installs the packages into an external consumer |

## How the version is decided

| Commit | Release |
| --- | --- |
| `major`, `release` | The next major |
| `!` before the colon, or a `BREAKING CHANGE:` footer | Major |
| `feat` | Minor |
| `fix`, `perf` | Patch |
| Everything else, `refactor` included | None |

- **Merges are squashed, so the title is what gets read.** `pr-title.yml` is the enforcement. It asks `eng/next-version.sh --title` rather than keeping rules of its own.
- **`eng/test-versioning.sh` tests the rules**, and runs in CI.
- **On 0.x a breaking change is held to a minor.** `eng/next-version.sh` still does this, and it stopped mattering with 1.0.0.
- **A forced `major` in the Run workflow form is not held**, because somebody asked for it by name. From 0.x it gives 1.0.0, in `prerelease.yml` and `release-on-merge.yml` alike.

To see what the branch would release, or what a title would, without releasing anything:

```bash
eng/next-version.sh --explain
eng/next-version.sh --title "fix(web): wait for the trace to flush" --explain
```

### Where the version is written

It is in more places than `Directory.Build.props`. The two `dotnet new` templates under `src/Precept.Templates/templates` carry literal `PackageReference` versions, and a stale one there scaffolds consumers against an old Precept with no visible error.

The release job rewrites all of them together, and `eng/set-version.sh --check` runs in CI for exactly that.

## A merge to `main`

`release-on-merge.yml` works out the version, writes the changelog, stamps the version, commits, tags, and runs `publish-packages`.

**It publishes in its own job rather than relying on the tag it pushed**, because a tag pushed with `GITHUB_TOKEN` does not trigger workflows. It republishes the documentation site for the same reason; see [documentation-site.md](documentation-site.md).

When the commits understate what changed, run `Release on merge` from the Actions tab with a forced bump level.

## A tag pushed by hand

A tag ships whatever it names, for a version the workflows would not have chosen. `release.yml` picks it up, as a prerelease if the version has a suffix:

```bash
git tag v0.4.0-beta.1 && git push origin v0.4.0-beta.1
```

## Publishing to NuGet.org

Publishing is **Trusted Publishing** (OIDC), not an API key. `NuGet/login@v1` exchanges a GitHub OIDC token for a key valid one hour.

- **The job needs `id-token: write`**, and the login step must sit immediately before the push.
- **nuget.org needs a policy per publishing workflow file**: `release-on-merge.yml`, `release.yml` and `prerelease.yml`. Policies are owner-scoped, so packages that do not exist yet are covered.
- **`publish-packages` is a composite action, and must stay one.** `workflow_call` makes the OIDC workflow claim ambiguous, and Trusted Publishing rejects it (NuGet/login#6). A composite action runs in the caller's job. Do not "simplify" it into a reusable workflow.

## A release candidate

`prerelease.yml` is run by hand, from any branch, and publishes `<next>-rc.<n>`:

- `<next>` is the version the branch would release if it merged.
- `<n>` is one more than the highest `v<next>-rc.N` tag.

`eng/next-version.sh --prerelease rc` works both out. Add `--explain` to see the reasons.

- **It commits nothing**, so `VersionPrefix`, the changelog and the site keep naming the last real release.
- **It pushes its tag before publishing**, because `gh release create` given a missing tag makes one on the default branch. A failed run therefore burns a number, deliberately.
- **A forced bump level is not remembered.** The next run needs it again, or the commits decide.

### Why a prerelease tag is never the baseline

`next-version.sh` and `changelog.sh` both run `git describe` with `--exclude 'v*-*'`.

With `v0.13.0-rc.1` as the baseline, only the commits after it were read. The release it was a candidate for came out as 0.13.1, or not at all, and its changelog lost everything the candidate contained.

## Breaking changes to the public API

Packing compares every library package with the version named in
[`Directory.Build.targets`](../../Directory.Build.targets), as it was published on nuget.org, and fails when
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

## What a maintainer has to set up once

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

## The logo in the README

The banner at the top of `README.md` uses a repository-relative path, which is what GitHub resolves. It can stay that way: the root README is not packed, so nuget.org never has to resolve it.

A package page wanting the logo should point at the documentation site's copy, so that the picture and the page come from one place. `eng/DocsBuilder` copies `assets/` into the output.
