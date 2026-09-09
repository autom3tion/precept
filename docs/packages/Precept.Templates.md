# Precept.Templates

`dotnet new` templates for Precept test projects, with and without Reqnroll — so a suite starts with
environment switching, `precept.json` overlays and a first test already wired.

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

- `global.json` set to `Microsoft.Testing.Platform`, which `dotnet test` requires on the .NET 10 SDK. Inside a larger repository, move its `test` section to the root `global.json` — the SDK reads the file from where `dotnet test` is run, not from the project.
- `precept.json` with `Environment: local` and web defaults.
- `precept.staging.json` as an overlay for `staging`, reached with `--precept-environment staging`.
- A starter test — plain C#, or a `.feature` file with its step definitions.

Build configurations are left as the SDK defines them, with nothing bound to `PreceptEnvironment` —
how an environment is chosen is yours to decide.

`Precept.Web` uses Playwright, so install a browser once in the new project:

```bash
pwsh bin/Debug/net10.0/playwright.ps1 install chromium
```

---

Part of **[Precept](https://autom3tion.github.io/precept-docs/)**, a .NET 10 test automation framework.
Full documentation: [project templates](https://autom3tion.github.io/precept-docs/project-templates.html#project-templates) ·
[environments](https://autom3tion.github.io/precept-docs/azure-devops.html#environments) ·
[installing browsers](https://autom3tion.github.io/precept-docs/browsers.html#browsers)
