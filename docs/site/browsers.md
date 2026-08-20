# Browsers

The web module needs Playwright's browsers on the machine. After the first build:

```bash
pwsh samples/Precept.Sample.Tests/bin/Debug/net10.0/playwright.ps1 install chromium
```

Without PowerShell, invoke the bundled driver directly:

```bash
samples/Precept.Sample.Tests/bin/Debug/net10.0/.playwright/node/darwin-arm64/node samples/Precept.Sample.Tests/bin/Debug/net10.0/.playwright/package/cli.js install chromium
```

## Viewport size

Every test gets its own browser context, and each one is opened at a fixed viewport — the size the
page believes it has, which is what a media query, a layout and a screenshot go by. It is not an
operating-system window, so it means the same headless as headed, where the window around it is
larger.

Name it as a resolution:

```json
{
  "Web": { "Resolution": "1080p" }
}
```

`720p`, `900p`, `1080p`, `1440p` and `2160p` are understood, as are the aliases a machine is
normally described by — `hd`, `fhd`, `qhd`, `uhd` and `4k`. Names are matched however they were
typed. Anything else is written as a pair, `1366x768`, which is how to reach a size no name covers:

```json
{
  "Web": { "Resolution": "1366x768" }
}
```

A value that is neither fails the run and says so against `Web:Resolution`. The alternative would be
a suite that quietly ran at some other size, and a viewport is a setting whose effect is only
visible in a screenshot taken after the run.

`Resolution` is unset by default, in which case `ViewportWidth` and `ViewportHeight` decide the
viewport — 1280 by 800 unless a project says otherwise:

```json
{
  "Web": { "ViewportWidth": 1440, "ViewportHeight": 900 }
}
```

When a resolution *is* named it decides both, and those two are ignored. That is what lets a
pipeline set `PRECEPT_WEB__RESOLUTION` without knowing what the settings file already says: an
overlay or an environment variable cannot clear numbers it cannot see, and a run should not end up
a width from one file tall by a height from another.
