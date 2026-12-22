# Precept.Templates

`dotnet new` templates for Precept test projects, with and without Reqnroll. A new suite starts
with environment switching, `precept.json` overlays and a first test already in place.

```bash
dotnet new install Precept.Templates
```

```bash
# Plain C# tests + Precept.Web
dotnet new precept-web -n Checkout.Web.Tests

# Reqnroll feature tests + Precept.Web
dotnet new precept-web-reqnroll -n Checkout.Web.Reqnroll.Tests
```

Each template includes:

- `global.json` set to `Microsoft.Testing.Platform`, which `dotnet test` needs on the .NET 10 SDK.
  Inside a larger repository, move its `test` section to the root `global.json`, because the SDK
  reads the file from the directory you run `dotnet test` in, not from the project's.
- `precept.json` with `Environment: local` and web defaults.
- `precept.staging.json`, an overlay for `staging`, used with `--precept-environment staging`.
- A starter test, either plain C# or a `.feature` file with its step definitions.
- `AGENTS.md` and `.mcp.json` for coding agents, unless you pass `--agents false`. Inside a larger
  repository, move them to its root.

Build configurations are left as the SDK defines them, with nothing bound to `PreceptEnvironment`.
How an environment is chosen is up to you.

`Precept.Web` uses Playwright. It installs a browser on first use, or you can install one up front:

```bash
pwsh bin/Debug/net10.0/playwright.ps1 install chromium
```

---

Part of **[Precept](https://autom3tion.github.io/precept-docs/)**, a .NET 10 test framework built on Microsoft.Testing.Platform.
Full documentation: [project templates](https://autom3tion.github.io/precept-docs/project-templates.html#project-templates) ·
[environments](https://autom3tion.github.io/precept-docs/environments.html#environments) ·
[installing browsers](https://autom3tion.github.io/precept-docs/browsers.html#browsers)
