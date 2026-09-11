---
applyTo: "src/**,tests/**,eng/**,docs/**,samples/**"
description: "Conventions for contributing to the Precept framework repository itself. Not part of the consumer-facing Precept skills."
---

# Working in the Precept repository

- Read `.claude/CLAUDE.md` before changing runner or module behaviour; it records the platform and Reqnroll constraints behind the current shape.
- `docs/site` is the documentation. Change the page that owns a behaviour in the same commit that changes the behaviour, and keep `docs/site/nav.json` current — an unlisted page or a dead link fails the docs build.
- Package versions go in `Directory.Packages.props`, never in a `.csproj`. Never bump `VersionPrefix` by hand: release-on-merge stamps it from Conventional Commit PR titles (`feat` → minor, `fix` → patch).
- The framework's own tests (`tests/Precept.Tests`) run on Precept but assert with the `Check` helper in `tests/Precept.Tests/Assert.cs`, so a broken assertion engine cannot report itself green.
- Comments explain why, usually a constraint that cost debugging time. A comment that restates the code is noise.
