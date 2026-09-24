# Dashboard attachments you can open

Status: Built; the trace viewer revised 2026-09-24 (see "The trace viewer"). Date: 2026-09-23.
Builds on: `2026-09-23-dashboard-ux-design.md` (the detail panel) and `2026-09-22-live-dashboard-design.md` (the run protocol).
Branch: `feat/live-dashboard`.

## Why

A finished test lists its artifacts in the dashboard: screenshots, videos, Playwright traces, HAR
files, downloads. Today each one is a file path with **Copy path**, because a web page cannot link to
a local file. To look at a screenshot or a trace you copy the path and open it somewhere else.

The goal: open an artifact from the dashboard itself. A trace opens in the Playwright trace viewer,
an image or a video in a modal, a text file as text. Anything else downloads.

## Decisions made while designing

| Question | Decision |
|---|---|
| How the page gets a local file | The dashboard serves it, under `/api`, behind the page key it already uses |
| Which files it serves | Only paths a run reported as artifacts, for a run the dashboard still remembers |
| Where the trace viewer comes from | The dashboard serves Playwright's own viewer from a second loopback port, and the viewer loads the trace from there by a one-time token |
| Offline | Everything works offline. Nothing is loaded from the internet |
| Which panels | Both: the Live runs detail and the Projects detail panel's **Last run** tab |

Facts this rests on, checked while designing:

- A run already sends each finished test's artifacts as absolute paths
  (`DashboardArtifact` in `TestFinishedMessage`).
- Playwright's trace viewer is a static web app shipped in every Playwright package, under
  `.playwright/package/lib/vite/traceViewer` (1.6 MB in 1.62). `playwright show-trace --port`
  serves exactly these files from a small Node server.
- The viewer runs a service worker (`sw.bundle.js`, registered from its own folder) and waits for
  it to control the page before it renders. It loads a trace from `index.html?trace=<url>`,
  fetched by the service worker, or from a posted blob.
- The viewer renders the tested application's page snapshots in frames on its own origin, with no
  sandbox. It relies on stripping their scripts.
- 127.0.0.1 is a potentially trustworthy origin, so a service worker registers there over plain
  http. Two ports on 127.0.0.1 are two origins (storage is per origin) but one site, so a browser
  does not treat a frame from the other port as third-party.
- The page is served with a CSP (`StaticAssets.ContentSecurityPolicy`) whose `default-src 'self'`
  blocks both a frame from another origin and a video from a blob. It gains
  `media-src 'self' blob:` and a `frame-src` naming the viewer's origin, and nothing else.

**Why not trace.playwright.dev (the first version).** The hosted viewer was framed and handed the
trace with `postMessage`. A probe showed the page cannot tell when the viewer is listening, and a
second post resets what the user selected. The fix, one post 750 ms after `load` plus a
**Load trace again** button, still never showed a trace in the user's own browser. Serving the
viewer from the dashboard removes the timing, the internet dependency and the third-party frame.

## Server

### Remembering what a run reported

`RunEndpoint` already reads every message a run sends. When a message is a `TestFinishedMessage`,
it adds each artifact's full path to a new set on the session, `DashboardSession.ArtifactPaths`
(ordinal comparison on Linux, ordinal-ignore-case on Windows and macOS, matching the file system).
It does this under `store.Gate`, where the endpoint already updates the session, and whether or not
the store kept the message itself.

The set lives and dies with the session. When the store forgets a run, its files can no longer be
fetched.

### The route

`GET /api/artifact?run={runId}&path={path}`

- Not in `PublicPaths`, so the existing middleware asks for `X-Precept-Key` and answers 401 without it.
- 404 when the run is unknown, when `path` is not in that run's `ArtifactPaths`, or when the file no
  longer exists. The three cases return the same 404, so the endpoint does not tell anyone which
  files exist.
- 200 streams the file (`Results.File` with range support, so a long video seeks).
- The content type comes from the extension through `FileExtensionContentTypeProvider`, with
  `application/octet-stream` for anything it does not know.
- Every response carries:
  - `X-Content-Type-Options: nosniff`;
  - `Cache-Control: no-store`, because the file can change on the next run;
  - `Content-Security-Policy: sandbox`, so an HTML or SVG artifact cannot run script under the
    dashboard's origin, however it is opened.

The route reads a path only after it matches a reported one, so a holder of the key still cannot
read an arbitrary file through it.

### The trace viewer

The dashboard listens on a **second loopback port**, the viewer port, chosen free at startup. It
serves only two things there:

- Playwright's trace viewer files, embedded in the dashboard at build time from the
  Microsoft.Playwright package that `Directory.Packages.props` pins (the version Precept.Web uses);
- `GET /t/{token}`: the trace file a token was issued for.

The viewer gets its own origin because it renders the tested application's snapshots on that
origin. On the dashboard's origin, a script that slipped through Playwright's stripping could read
the page key from `localStorage`. On the viewer's origin there is nothing to read.

`POST /api/trace?run={runId}&path={path}` on the dashboard port issues a token:

- keyed like every `/api` route, and checked against the same allow-list as `/api/artifact` (the
  same 404 for an unknown run, an unreported path and a missing file);
- the token is 32 random bytes, base64url. It names that one file for one hour;
- the answer is `{ "url": "http://127.0.0.1:{viewerPort}/index.html?trace=/t/{token}" }`.

On the viewer port:

- the Host check applies as on the dashboard port (`127.0.0.1:{viewerPort}` or `localhost:…`);
- no route of the dashboard port answers there, and no viewer route answers on the dashboard port;
- every response carries `Content-Security-Policy: frame-ancestors` naming the dashboard's origin
  (both host spellings), `X-Content-Type-Options: nosniff` and `Referrer-Policy: no-referrer`. No
  other CSP: the viewer needs inline styles, blobs and its own frames;
- `/t/{token}` answers 404 for an unknown or expired token, or a file that is gone, and
  `Cache-Control: no-store`;
- `/ping`, which the viewer fetches every 10 seconds, answers 204.

## Page

A new script, `attachments.js`, owns opening an artifact. Both detail panels call it, so they
behave the same.

### The artifacts section (revised 2026-09-24)

`attachments.list` renders the section, the same in both panels. The local path is not shown, and
nothing is downloaded: the file is already on the machine.

- Every file that opens is a **tile** in a grid: a thumbnail area, the name, and a line saying what
  a click does ("PNG · opens here", "opens in a new tab ↗", "HAR · opens as text"). The whole tile
  is the open button. A screenshot's thumbnail is the image itself, fetched quietly and cached per
  page; the other kinds show an icon.
- A file that cannot be shown is a slim **row** below the grid, with **Copy path**.
- Every tile has a copy icon in its corner. It copies the path and shows a check for 1.5 s.
- A retried test's `[Attempt n of m]` prefix becomes "Attempt n of m" in the tile's line.

### Fetching

`fetchArtifact(runId, path)` calls the route with `X-Precept-Key` and returns a `Blob`. On 404 it
shows a toast: "This file is gone, or the dashboard no longer remembers this run." On a network
error it shows a toast: "The dashboard could not be reached."

### Opening, by kind

The kind comes from the file extension, lowercased:

| Kind | Extensions | What opens |
|---|---|---|
| Trace | `.zip` whose file name contains `trace`, or whose description is `Playwright trace` | The trace viewer overlay |
| Image | `.png` `.jpg` `.jpeg` `.gif` `.webp` `.svg` | An image modal: the image fits the window; clicking it toggles actual size |
| Video | `.webm` `.mp4` | A video modal with `<video controls>` |
| Text | `.txt` `.log` `.json` `.xml` `.har` `.csv` `.md` `.html` `.htm` | A text modal: the content in a `<pre>`, set through `textContent` |
| Other | anything else | A row with **Copy path** only |

- Images and videos are shown from a blob URL made with `URL.createObjectURL`. The modal revokes
  it when it closes. An SVG shown through `<img>` cannot run script.
- A text file over 1 MB shows its first 1 MB, with a line saying so. HTML is shown as source, never rendered.
- Every modal uses the dialog from `ui.js`: Esc and the close button close it, and focus returns to
  the button that opened it. Its title is the artifact's description and file name, and it has
  **Close** at the bottom, like every other dialog.

### The trace in a tab (revised 2026-09-24)

A click on a trace tile opens a new tab inside the click, cuts its `opener`, asks
`POST /api/trace` for the viewer URL, and navigates the tab there. A tab opened after an await is
no longer the user's doing, and browsers block it as a pop-up. A 404 closes the tab and shows the
usual toast. There is no dialog: WebKit gives the viewer's service worker no client for a framed
page ("Sub-resource without a client", 500), so the viewer only works as a page of its own. The
viewer port therefore sends `frame-ancestors 'none'`, and the page CSP has no `frame-src`.

## Documentation

`docs/site/dashboard.md`:

- the Live runs detail (the line saying artifacts come "with a button to copy each one") and the
  **Last run** row of the detail panel table say that artifacts open from the dashboard;
- a short section under the detail panel, **Artifacts**, with the table of kinds from this spec in
  reader form, and the note that the trace viewer is Playwright's own, served by the dashboard, and
  works offline;
- the page says that only files a run reported can be opened, and only while the dashboard
  remembers that run.

## Testing

Server tests, each asserted both ways, in `tests/Precept.Tests` beside the other dashboard server
tests:

- a reported path is served, with the right content type and the three headers;
- a path the run did not report gets 404, even when the file exists;
- an unknown run gets 404;
- a reported path whose file was deleted gets 404;
- a request without the key gets 401;
- a range request gets 206;
- a token is issued only for a reported trace, only with the key, and its URL serves the file on the
  viewer port;
- an unknown token gets 404; a token's file is not served on the dashboard port;
- the viewer port serves the viewer's files with `frame-ancestors` naming the dashboard, refuses a
  foreign Host, and answers none of the dashboard's routes;
- the page CSP's `frame-src` names the viewer's origin.

The page has no JavaScript test setup. It is checked by hand against a real run of a web scenario
with tracing, video, screenshots and HAR switched on: each kind opens, **Copy path** copies the path,
a 404 shows its toast, and the trace viewer shows the trace, also in a browser that blocks
third-party cookies. The check covers both detail
panels and both themes.

## Out of scope

- Using the viewer from the project's own Playwright copy instead of the dashboard's. Precept pins
  one Playwright version for a release, so the two are the same.
- Artifacts of a run the dashboard has forgotten, or from a TRX file.
- Previewing a file in place in the row, before it is opened.
