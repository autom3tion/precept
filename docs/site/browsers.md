# Browsers

The web module needs Playwright's browsers on the machine, and the package carries the driver rather
than the browsers themselves. A launch that finds nothing to drive installs what it needs and
launches again:

```json
{
  "Web": { "InstallBrowsers": "Auto" }
}
```

`Auto` is the default, so a new machine and a fresh agent image both run a web test without a
separate step. It costs nothing on a machine that already has the browser — the install only happens
off a launch that has already failed, once per run, under the same lock that launches the browser —
and the download is reported into the test's own log rather than the console.

`Never` fails instead, in Playwright's own words. That is what an air-gapped agent wants, and what an
image that was supposed to bake the browsers in should say when it did not. `Always` installs before
launching every time, which costs a driver round trip per run to confirm what is usually already
there.

To install by hand — under `Never`, or to warm an image before the suite runs:

```bash
pwsh samples/Precept.Sample.Tests/bin/Debug/net10.0/playwright.ps1 install chromium
```

Without PowerShell, invoke the bundled driver directly:

```bash
samples/Precept.Sample.Tests/bin/Debug/net10.0/.playwright/node/darwin-arm64/node samples/Precept.Sample.Tests/bin/Debug/net10.0/.playwright/package/cli.js install chromium
```

## Which browser

```json
{
  "Web": { "Browser": "chromium" }
}
```

`chromium`, `firefox` and `webkit` are Playwright's own builds, downloaded into its cache. `chrome`
and `edge` are the browsers *the machine* has installed, driven through Chromium — which is what
"does it work in real Edge" actually asks, and what Playwright's bundled Chromium cannot answer.
Their pre-release channels are named the way the vendors name them: `chrome-beta`, `chrome-dev`,
`chrome-canary`, `edge-beta`, `edge-dev`, `edge-canary`. `safari` is accepted as a name for WebKit.

A channel can also be set on its own, which is how a pipeline moves an otherwise unchanged suite onto
the agent's browser:

```json
{
  "Web": { "Browser": "chromium", "Channel": "msedge" }
}
```

`Channel` wins when both are given. Anything that is neither an engine nor a channel fails the run
against `Web:Browser` rather than reaching Playwright, whose failure would name a browser the
consumer will not find in their settings file.

`InstallBrowsers` covers the engines only. Installing one fills Playwright's own cache; installing a channel
runs the vendor's installer against the machine, which is more than an unattended recovery from a
failed launch should do by itself — so a missing Chrome or Edge fails with the path Playwright looked
in, and installing it takes either `Always` or a line in the image build.

## Emulating a device

```json
{
  "Web": { "Device": "iPhone 15" }
}
```

The names are Playwright's own — `iPhone 15`, `Pixel 7`, `iPad Mini landscape`, `Desktop Safari` —
and are matched however they were typed. One name sets the viewport, the user agent, the device scale
factor and the touch and mobile flags together, which is the combination that makes a page serve its
mobile layout rather than a narrow desktop one.

Emulation is what the page is told about itself, not which engine renders it: a device Playwright
associates with WebKit is still driven by whatever `Browser` says. One setting quietly deciding
another is how a run ends up in an engine nobody chose, and the mobile layout — the reason to emulate
a phone at all — does not depend on the engine. Name `webkit` as well when the engine is the point.

A device that is not in the registry fails the run against `Web:Device`.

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

A `Device` outranks the numbers for the same reason — they have defaults, and a default cannot be
told apart from a deliberate 1280 by 800 — while a named `Resolution` outranks the device. The most
specific statement of a size wins, and the one an overlay can set wins over the ones it cannot see.

## What else a context is opened with

The context is opened for the test rather than by it, so anything the browser needs to be told before
the first navigation is a setting rather than something test code can arrange.

### Locale and time

```json
{
  "Web": { "Locale": "en-GB", "TimezoneId": "Europe/London", "ColorScheme": "dark" }
}
```

`Locale` is a BCP 47 tag; it decides the `Accept-Language` header and how the page formats dates and
numbers. `TimezoneId` is an IANA name. Both are worth setting even where the application is
single-language and single-region: unset, they are the machine's, so an assertion about a formatted
date can pass on a laptop and fail on an agent elsewhere — with a failure that reads like a bug in
the page. `ColorScheme` is `light`, `dark` or `no-preference`, and is what the page's
`prefers-color-scheme` media queries see.

### Position and permissions

```json
{
  "Web": { "Geolocation": "51.5074,-0.1278", "Permissions": "clipboard-read notifications" }
}
```

`Geolocation` is one value, `LATITUDE,LONGITUDE`, for the reason `Resolution` is one: a coordinate is
a pair or it is nothing, and a variable that could set only the latitude would put a run somewhere
neither file meant. Setting it also grants the `geolocation` permission — without it the page is
refused the position rather than given it, and the setting looks ignored.

`Permissions` are separated by spaces or commas and granted to every context up front, which is what
stops a permission prompt no test can click. The names are the browser's own and are passed through
untouched, so one the browser does not recognise fails the context rather than being ignored.

### Reaching a protected environment

```json
{
  "Web": {
    "IgnoreHttpsErrors": true,
    "HttpCredentials": { "Username": "qa", "Origin": "https://staging.example.com" },
    "Headers": { "X-Test-Run": "nightly" }
  }
}
```

`IgnoreHttpsErrors` is what makes an environment behind a self-signed or internally-issued
certificate reachable at all; leave it off where the certificate is real. `HttpCredentials` answers
HTTP basic authentication, and its `Origin` is what keeps the credentials from being offered to a
third-party host the page loads an asset from. `Headers` are added to every request the context
makes — an API gateway key, a feature-flag override, the header a test environment identifies its
callers by.

The password belongs in `PRECEPT_WEB__HTTPCREDENTIALS__PASSWORD` rather than in a file the repository
carries. See [Environment variables](environment-variables.md#environment-variables) for how a
setting maps onto a variable name.

`Headers` is a JSON object rather than the one-string treatment `Args` gets, because configuration
keys an object by name: an overlay adding a header keeps the ones underneath it and replaces only the
header it names. That is the merge [an array cannot give](configuration.md#configuration).

### Through a proxy

```json
{
  "Web": { "Proxy": { "Server": "http://proxy.internal:8080", "Bypass": "localhost,*.internal" } }
}
```

Applied when the browser is launched rather than per context, because the browser is launched once
for the run and a process-wide connection setting cannot be varied per test. `Username` and
`Password` go alongside `Server` where the proxy authenticates. `Bypass` is normally where a
container or a local stub goes, since a proxy cannot route to the agent's own loopback.

### Browser switches

Anything with no setting of its own, and only for Chromium, goes to the browser process as a command
line:

```json
{
  "Web": { "Args": "--disable-dev-shm-usage --lang=de-DE" }
}
```

These reach the *process*, so they are run-wide — Precept launches one browser and gives each test
its own context, and a process argument cannot be varied per context. They are the engine's own
flags, passed through untouched: Playwright neither validates them nor translates them between
engines, and Chromium ignores a switch it does not recognise rather than failing. A typo therefore
costs a run that quietly did not do what the flag asked, which is worth knowing before reaching for
this over a real setting.

Quoting groups a value carrying spaces, and either quote character works —
`--user-agent='Mozilla/5.0 (X11; Linux)'` arrives as one argument. Single quotes are worth reaching
for first, since a double quote has to be escaped to survive JSON. A backslash is a path separator
rather than an escape, because `--disk-cache-dir=C:\cache` means what it says. A quote that is never
closed fails the run against `Web:Args` rather than reaching a browser as a mangled flag list.
