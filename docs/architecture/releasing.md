# Releasing

How a merge becomes a version, and why the workflows are shaped the way they are. The steps for a person are in [the README](../../README.md#releasing).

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

### Where the version is written

It is in more places than `Directory.Build.props`. The two `dotnet new` templates under `src/Precept.Templates/templates` carry literal `PackageReference` versions, and a stale one there scaffolds consumers against an old Precept with no visible error.

The release job rewrites all of them together, and `eng/set-version.sh --check` runs in CI for exactly that.

## A merge to `main`

`release-on-merge.yml` works out the version, writes the changelog, stamps the version, commits, tags, and runs `publish-packages`.

**It publishes in its own job rather than relying on the tag it pushed**, because a tag pushed with `GITHUB_TOKEN` does not trigger workflows. It republishes the documentation site for the same reason; see [documentation-site.md](documentation-site.md).

## Publishing to NuGet.org

Publishing is **Trusted Publishing** (OIDC), not an API key. `NuGet/login@v1` exchanges a GitHub OIDC token for a key valid one hour.

- **The job needs `id-token: write`**, and the login step must sit immediately before the push.
- **nuget.org needs a policy per publishing workflow file**: `release-on-merge.yml`, `release.yml` and `prerelease.yml`. Policies are owner-scoped, so packages that do not exist yet are covered.
- **`publish-packages` is a composite action, and must stay one.** `workflow_call` makes the OIDC workflow claim ambiguous, and Trusted Publishing rejects it (NuGet/login#6). A composite action runs in the caller's job. Do not "simplify" it into a reusable workflow.

## A release candidate

`prerelease.yml` is run by hand, from any branch, and publishes `<next>-rc.<n>`:

- `<next>` is the version the branch would release if it merged.
- `<n>` is one more than the highest `v<next>-rc.N` tag.

`eng/next-version.sh --prerelease rc` works both out.

- **It commits nothing**, so `VersionPrefix`, the changelog and the site keep naming the last real release.
- **It pushes its tag before publishing**, because `gh release create` given a missing tag makes one on the default branch. A failed run therefore burns a number, deliberately.
- **A forced bump level is not remembered.** The next run needs it again, or the commits decide.
- **Hand-tagging `vX.Y.Z-suffix` still works**, through `release.yml`.

### Why a prerelease tag is never the baseline

`next-version.sh` and `changelog.sh` both run `git describe` with `--exclude 'v*-*'`.

With `v0.13.0-rc.1` as the baseline, only the commits after it were read. The release it was a candidate for came out as 0.13.1, or not at all, and its changelog lost everything the candidate contained.

## The logo in the README

The banner at the top of `README.md` uses a repository-relative path, which is what GitHub resolves. It can stay that way: the root README is not packed, so nuget.org never has to resolve it.

A package page wanting the logo should point at the documentation site's copy, so that the picture and the page come from one place. `eng/DocsBuilder` copies `assets/` into the output.
