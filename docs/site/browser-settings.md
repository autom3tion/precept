# Browser settings

Precept opens a browser context for each test, so test code cannot pass it options. Whatever the
browser has to know before the first page loads, such as its size, its language or a proxy, is a setting
in the `Web` section of `precept.json`. This page explains each one. For the bare list, see
[Every setting](settings-reference.md).

## Installing the browsers

The package carries Playwright's driver but not the browsers themselves, so they have to be on the
machine. `InstallBrowsers` says what happens when one is missing:

```json
{
  "Web": { "InstallBrowsers": "Auto" }
}
```

| Value | What it does |
| --- | --- |
| `Auto` (default) | Installs the browser after a launch has failed, once per run. A new machine and a fresh agent image both run a web test without a separate step. It costs nothing on a machine that already has the browser. The download is logged to the test rather than the console. |
| `Never` | Fails the launch, in Playwright's own words. Use it on an air-gapped agent, or in an image that was supposed to bake the browsers in, so a missing browser is reported rather than fixed. |
| `Always` | Installs before launching, every time. It costs a driver round trip per run to confirm what is usually already there. |

To install by hand, under `Never` or to warm an image before the suite runs:

```bash
pwsh Checkout.Web.Tests/bin/Debug/net10.0/playwright.ps1 install chromium
```

Without PowerShell, invoke the bundled driver directly:

```bash
Checkout.Web.Tests/bin/Debug/net10.0/.playwright/node/darwin-arm64/node Checkout.Web.Tests/bin/Debug/net10.0/.playwright/package/cli.js install chromium
```

### Chrome and Edge

`InstallBrowsers` covers the engines only. Installing an engine fills Playwright's own cache, but
installing a channel runs the vendor's installer against the machine, which is more than an
unattended recovery should do. A missing Chrome or Edge therefore fails with the path Playwright
looked in. Install it with `Always`, or with a line in the image build.

## Emulating a device

```json
{
  "Web": { "Device": "iPhone 15" }
}
```

The names are Playwright's own (`iPhone 15`, `Pixel 7`, `iPad Mini landscape`, `Desktop Safari`)
and are matched however they were typed. One name sets the viewport, the user agent, the device
scale factor and the touch and mobile flags together. That combination is what makes a page serve
its mobile layout rather than a narrow desktop one.

Emulation decides what the page is told about itself, not which engine renders it. A device
Playwright associates with WebKit is still driven by whatever `Browser` says. Name `webkit` as well
when the engine is the point. A device that is not in the registry fails the run with a message
about `Web:Device`.

## Viewport size

Every test gets its own browser context, and each one is opened at a fixed viewport. The viewport
is the size the page believes it has, which is what a media query, a layout and a screenshot go by.
It is not an operating-system window, so it means the same headless as headed.

Name it as a resolution:

```json
{
  "Web": { "Resolution": "1080p" }
}
```

`720p`, `900p`, `1080p`, `1440p` and `2160p` are understood, as are the aliases `hd`, `fhd`, `qhd`,
`uhd` and `4k`. Names are matched however they were typed. Anything else is written as a pair,
`1366x768`, which is how to reach a size no name covers:

```json
{
  "Web": { "Resolution": "1366x768" }
}
```

A value that is neither fails the run with a message about `Web:Resolution`. Otherwise the suite would
quietly run at some other size, and you would only notice in a screenshot after the run.

`Resolution` is unset by default. Then `ViewportWidth` and `ViewportHeight` decide the viewport,
1280 by 800 unless a project says otherwise:

```json
{
  "Web": { "ViewportWidth": 1440, "ViewportHeight": 900 }
}
```

When a resolution *is* named it decides both, and those two are ignored. That lets a pipeline set
`PRECEPT_WEB__RESOLUTION` without knowing what the settings file already says. An overlay or an
environment variable cannot clear numbers it cannot see, and a run should not end up with a width
from one file and a height from another.

A `Device` outranks the two numbers for the same reason: they have defaults, and a default cannot be
told apart from a deliberate 1280 by 800. A named `Resolution` outranks the device. The most specific
statement of a size wins.

## Timeouts

```json
{
  "Web": { "TimeoutMilliseconds": 30000, "NavigationTimeoutMilliseconds": 60000 }
}
```

- `TimeoutMilliseconds` is how long an action, such as a click or a fill, waits for its element.
- `NavigationTimeoutMilliseconds` is how long `GotoAsync`, `ReloadAsync` and `WaitForURLAsync` wait for
  the page. Leave it out and a navigation waits as long as an action does.

`0` in either one waits without a limit.

The two are separate because they wait for different things. An element still missing after thirty
seconds is usually not coming. The first page load on a cold test environment can take longer and
still arrive.

A web assertion has a timeout of its own, `AssertionTimeoutMilliseconds`, described under
[checks on a page](assertions.md#on-a-page).

## Locale and time

```json
{
  "Web": { "Locale": "en-GB", "TimezoneId": "Europe/London", "ColorScheme": "dark" }
}
```

- `Locale` is a BCP 47 tag. It decides the `Accept-Language` header and how the page formats dates and
  numbers.
- `TimezoneId` is an IANA name.
- `ColorScheme` is `light`, `dark` or `no-preference`, and is what the page's `prefers-color-scheme`
  media queries see.

Set the first two even when the application has one language and one region. Unset, they are the
machine's. An assertion about a formatted date can then pass on a laptop and fail on an agent
elsewhere, and the failure reads like a bug in the page.

## Position and permissions

```json
{
  "Web": { "Geolocation": "51.5074,-0.1278", "Permissions": "clipboard-read notifications" }
}
```

`Geolocation` is one value, `LATITUDE,LONGITUDE`, for the same reason `Resolution` is one: a
coordinate is a pair or it is nothing, and a variable that could set only the latitude would put a
run somewhere neither file meant. Setting it also grants the `geolocation` permission. Without that
the page would be refused the position rather than given it, and the setting would look ignored.

`Permissions` are separated by spaces or commas and granted to every context up front, which is
what stops a permission prompt no test can click. The names are the browser's own and are passed
through untouched, so one the browser does not recognise fails the context rather than being
ignored.

## Reaching a protected environment

```json
{
  "Web": {
    "IgnoreHttpsErrors": true,
    "HttpCredentials": { "Username": "qa", "Origin": "https://staging.example.com" },
    "Headers": { "X-Test-Run": "nightly" }
  }
}
```

`IgnoreHttpsErrors` makes an environment behind a self-signed or internally issued certificate
reachable. Leave it off where the certificate is real. `HttpCredentials` answers HTTP basic
authentication, and its `Origin` keeps the credentials from being offered to a third-party host the
page loads an asset from. `Headers` are added to every request the context makes: an API gateway
key, a feature-flag override, the header a test environment identifies its callers by.

The password belongs in `PRECEPT_WEB__HTTPCREDENTIALS__PASSWORD` rather than in a file the repository
carries. See [Environment variables](environment-variables.md#environment-variables) for how a
setting maps onto a variable name.

When more than one host asks for credentials, list them in `HttpCredentialsList`, each with its
`Origin`:

```json
{
  "Web": {
    "HttpCredentialsList": [
      { "Username": "qa", "Origin": "https://staging.example.com" },
      { "Username": "reports", "Origin": "https://reports.example.com" }
    ]
  }
}
```

The first entry whose origin matches a request is used, and an entry with no `Origin` matches every
request. `HttpCredentials` can be set as well. It is tried after the list, so it answers for any
host the list does not name. The first entry's password is `PRECEPT_WEB__HTTPCREDENTIALSLIST__0__PASSWORD`,
the second's ends `__1__PASSWORD`.

`Headers` is a JSON object rather than the one-string form `Args` uses, because configuration keys
an object by name. An overlay adding a header keeps the ones underneath it and replaces only the
header it names. That is the merge [an array cannot give](configuration.md#configuration).

## Through a proxy

```json
{
  "Web": { "Proxy": { "Server": "http://proxy.internal:8080", "Bypass": "localhost,*.internal" } }
}
```

The proxy is applied when the browser is launched, once for the run, so it cannot vary per test.

`Username` and `Password` go alongside `Server` where the proxy authenticates. They are sent to the proxy and
never to a website, so a site behind a password needs
[`HttpCredentials`](#reaching-a-protected-environment) as well.

`Bypass` is normally where a
container or a local stub goes, since a proxy cannot route to the agent's own loopback.

## Browser switches

Anything with no setting of its own, and only for Chromium, goes to the browser process as a
command line:

```json
{
  "Web": { "Args": "--disable-dev-shm-usage --lang=de-DE" }
}
```

These reach the *process*, so they are run-wide. Precept launches one browser and gives each test
its own context, and a process argument cannot vary per context. They are the engine's own flags,
passed through untouched. Playwright neither validates them nor translates them between engines,
and Chromium ignores a switch it does not recognise rather than failing. A typo therefore costs a
run that quietly did not do what the flag asked, so prefer a real setting where one exists.

Quoting groups a value carrying spaces, and either quote character works:
`--user-agent='Mozilla/5.0 (X11; Linux)'` arrives as one argument. Single quotes are easier, since a
double quote has to be escaped to survive JSON. A backslash is a path separator rather than an
escape, so `--disk-cache-dir=C:\cache` means what it says. A quote that is never closed fails the run
with a message about `Web:Args` rather than reaching a browser as a mangled flag list.

## A browser somewhere else

```json
{
  "Web": { "WsEndpoint": "ws://grid.internal:3000/" }
}
```

A browser grid, or a vendor's cloud, is connected to rather than launched. `CdpEndpoint` connects
to a running Chromium over the DevTools protocol instead, for example `http://localhost:9222` to
drive a browser that is already open. Prefer `WsEndpoint` where both would work, because the
DevTools protocol is the browser's own rather than Playwright's and supports less of it.
`WsEndpoint` wins when both are set.

What a context is opened with applies to a connected browser as to a launched one. The settings that
describe the browser process depend on what is at the other end:

| Setting | With `WsEndpoint` | With `CdpEndpoint` |
| --- | --- | --- |
| `Headless`, `Channel`, `Proxy` | Sent to the server. | Not used. |
| `Args` | Sent to the server, but Playwright's own server ignores it unless it was started with `--unsafe`. | Not used. |
| `InstallBrowsers` | Not used. | Not used. |

A server uses them only when it launches a browser for each connection, as `playwright run-server`
does. One that shares a browser it already started ignores them. A server also drops any setting it
does not allow, without an error, so check that the setting took effect.

A `Channel` the server does not have fails the connection, and `"Browser": "chrome"` or `"edge"`
names a channel too. The `Proxy` is reached from the server's
machine, not from this one, and its `Username` and `Password` are sent to the server. Use `wss://`
outside a trusted network. When a value is meant only for browsers launched locally, clear it in
[the overlay](environments.md#environments) that sets `WsEndpoint`, for example with
`"Channel": ""`.
