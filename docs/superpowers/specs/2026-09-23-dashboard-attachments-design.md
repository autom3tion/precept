# Dashboard attachments you can open

Status: Designed, not built. Date: 2026-09-23.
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
| Where the trace viewer comes from | `https://trace.playwright.dev`, in an iframe. The trace is passed in with `postMessage`, never by URL |
| Offline | The trace viewer needs internet access. Every viewer has **Download**, which does not |
| Which panels | Both: the Live runs detail and the Projects detail panel's **Last run** tab |

Facts this rests on, checked while designing:

- A run already sends each finished test's artifacts as absolute paths
  (`DashboardArtifact` in `TestFinishedMessage`).
- Playwright's trace viewer (checked in 1.62, the version Precept's projects bundle) listens for
  `window.postMessage({ method: "load", params: { trace: Blob } })` and loads that blob as
  `trace.zip`. It does not check the sender's origin.
- `trace.playwright.dev` sends no `X-Frame-Options` and no CSP, so it can be framed.
- The trace viewer unpacks the trace in the browser. The trace is not uploaded anywhere.
- The dashboard sends no CSP of its own today, so framing needs no header change.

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

## Page

A new script, `attachments.js`, owns opening an artifact. Both detail panels call it, so they
behave the same.

### The artifact row

Each row keeps the description, the path and **Copy path**, and gains two buttons:

- **Open**: labelled **View trace** for a trace. It is shown for every kind except "other".
- **Download**: always shown.

Both use the existing busy-button state while the file is fetched.

### Fetching

`fetchArtifact(runId, path)` calls the route with `X-Precept-Key` and returns a `Blob`. On 404 it
shows a toast: "This file is gone, or the dashboard no longer remembers this run." On a network
error it shows the dashboard's usual connection message.

### Opening, by kind

The kind comes from the file extension, lowercased:

| Kind | Extensions | What opens |
|---|---|---|
| Trace | `.zip` whose file name contains `trace`, or whose description is `Playwright trace` | The trace viewer overlay |
| Image | `.png` `.jpg` `.jpeg` `.gif` `.webp` `.svg` | An image modal: the image fits the window; clicking it toggles actual size |
| Video | `.webm` `.mp4` | A video modal with `<video controls>` |
| Text | `.txt` `.log` `.json` `.xml` `.har` `.csv` `.md` `.html` `.htm` | A text modal: the content in a `<pre>`, set through `textContent` |
| Other | anything else | No **Open**. **Download** only |

- Images and videos are shown from a blob URL made with `URL.createObjectURL`. The modal revokes
  it when it closes. An SVG shown through `<img>` cannot run script.
- A text file over 1 MB shows its first 1 MB, with a line saying so and a **Download** button for
  the rest. HTML is shown as source, never rendered.
- **Download** makes a blob URL and clicks a temporary `<a download="{file name}">`.
- Every modal uses the dialog from `ui.js`: Esc and the close button close it, and focus returns to
  the button that opened it. Its title is the artifact's description and file name, and it has
  **Download** in its header.

### The trace viewer overlay

A full-window overlay. Its header holds the test name, the trace's file name, **Download** and a
close button. Below the header is an iframe of `https://trace.playwright.dev/`, with a short line
under the header saying that the viewer loads from trace.playwright.dev and needs internet access.

Handing the trace over:

1. Fetch the trace blob before opening the overlay, so a 404 shows as a toast, not an empty viewer.
2. Open the overlay and wait for the iframe's `load` event.
3. Post `{ method: "load", params: { trace: blob } }` to `iframe.contentWindow`, with target origin
   `https://trace.playwright.dev`.

**The one open question.** The viewer adds its `message` listener in a React effect after the page
loads, so a message sent at `load` may arrive before anyone listens. The first task of the plan is a
probe that settles how to deliver it. The rule it must meet: the trace loads exactly once. Retrying a
message the viewer has already handled would load the trace again. If `load` alone proves reliable,
nothing more is needed. If not, the fallback is a bounded retry, a few attempts over about two
seconds, that stops as soon as the viewer shows it has the trace. The probe decides how that is
detected.

If the iframe never loads, for example offline, the overlay keeps its note and **Download** still
works.

## Documentation

`docs/site/dashboard.md`:

- the Live runs detail (the line saying artifacts come "with a button to copy each one") and the
  **Last run** row of the detail panel table say that artifacts open from the dashboard;
- a short section under the detail panel, **Artifacts**, with the table of kinds from this spec in
  reader form, and the note that traces open in trace.playwright.dev, need internet access, and are
  not uploaded;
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
- a range request gets 206.

The page has no JavaScript test setup. It is checked by hand against a real run of a web scenario
with tracing, video, screenshots and HAR switched on: each kind opens, **Download** saves the file,
a 404 shows its toast, and the trace viewer shows the trace once. The check covers both detail
panels and both themes.

## Out of scope

- Hosting the trace viewer locally, from the project's own Playwright copy. That would work offline
  and could come later. It needs static routes and a service worker, and this design does not.
- Artifacts of a run the dashboard has forgotten, or from a TRX file.
- Previewing a file in place in the row, before it is opened.
