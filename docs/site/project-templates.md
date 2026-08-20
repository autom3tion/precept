# Project templates

Precept also ships `dotnet new` templates so a suite starts with environment switching, `precept.json`
overlays and a first test already wired.

Install locally from this repository:

```bash
dotnet new install src/Precept.Templates/templates
```

Create a project:

```bash
# Plain C# tests + Precept.Web
dotnet new precept-web -n Checkout.Web.Tests

# Reqnroll feature tests + Precept.Web
dotnet new precept-web-reqnroll -n Checkout.Web.Reqnroll.Tests
```

Each template includes:

- `global.json` set to `Microsoft.Testing.Platform` for `dotnet test` on .NET 10.
- `precept.json` with `Environment: local` and web defaults: headless Chromium at a
  [1080p viewport](browsers.md#viewport-size).
- `precept.staging.json` as an overlay for `staging`, reached with `--precept-environment staging`.
- A starter test (plain or `.feature` + steps).

The templates leave build configurations alone — `Debug` and `Release` as the SDK defines them, and
nothing bound to `PreceptEnvironment`. How an environment is chosen is yours to decide; see
[Environments](environments.md#environments) for the ways, including [a configuration per
environment](environments.md#switching-environments-from-an-ide).

When working from this repository before packages are published, restore/build generated projects
with the local package source:

```bash
dotnet build --source artifacts/packages --source https://api.nuget.org/v3/index.json
```

`Precept.Web` uses Playwright, and installs the browser it is configured for the first time a launch
finds nothing to drive — see [Browsers](browsers.md#browsers). To install it up front instead:

```bash
pwsh bin/Debug/net10.0/playwright.ps1 install chromium
```
