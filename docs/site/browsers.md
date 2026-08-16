# Browsers

The web module needs Playwright's browsers on the machine. After the first build:

```bash
pwsh samples/Precept.Sample.Tests/bin/Debug/net10.0/playwright.ps1 install chromium
```

Without PowerShell, invoke the bundled driver directly:

```bash
samples/Precept.Sample.Tests/bin/Debug/net10.0/.playwright/node/darwin-arm64/node samples/Precept.Sample.Tests/bin/Debug/net10.0/.playwright/package/cli.js install chromium
```
