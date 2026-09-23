# Live dashboard — design

Status: Phases 1 (tool and events) and 2 (Chromium live view) built; phases 3–4 not yet built. Date: 2026-09-23.

## Summary

`precept-dashboard` is a .NET global tool that serves a dashboard on localhost. While it is running,
every local Precept run connects to it automatically. The dashboard shows each run's tests as they
start and finish, their logs as they are written, and a live view of their browsers — including
headless ones.

The goal is to let people run large browser suites headless, so no windows take over the desktop,
and still watch any test when they want to.

```bash
dotnet tool install --global Precept.Dashboard
precept-dashboard
```

## Goals

- See every local run live: sessions, tests, outcomes, retries, logs and artifact paths.
- Watch any running browser, headless or not, without changing the test project.
- Zero setup in the test project. Installing and starting the tool is the whole setup.
- No measurable cost to a run when no dashboard is running, and a small, bounded cost when one is.

## Non-goals

- History. The dashboard keeps runs in memory only. TRX, the artifact folders and precept-vscode
  already hold the lasting record of a run.
- Recording frames. Traces and videos are the job of the Web module's recording modes; the
  dashboard links to them.
- CI. The dashboard is a local tool, and a run on CI never looks for it.
- Remote access. The dashboard binds to loopback only.
- Controlling a test (pause, click, resume). It is planned as a later phase, and the protocol and the
  seam leave room for it, but it is not part of this design's deliverables.

## Decisions

| Question | Decision |
|---|---|
| Scope | Live run view and live browser view. Control comes later. |
| Test project setup | None. Built into the runner, on by default, never on CI, off with `Dashboard:Enabled: false`. |
| History | Memory only, the last 20 sessions. |
| UI technology | Plain HTML, CSS and JS embedded in the tool. No framework, no CDN, no Node toolchain. |
| Topology | The dashboard listens; runs connect to it. |
| Distribution | A NuGet tool package, `Precept.Dashboard`, command `precept-dashboard`, installable globally or through a tool manifest. |

## Components

### 1. `Precept.Dashboard` (the tool)

A new packable project, `PackAsTool` with `ToolCommandName` `precept-dashboard`, like `Precept.Mcp`.

- Hosts ASP.NET Core on `127.0.0.1` on a free port (`--port` overrides it).
- Serves the static UI, embedded as resources in the assembly.
- Exposes two WebSocket endpoints: `/runs` for test runs and `/ui` for browser tabs.
- On start, writes `~/.precept/dashboard.json`, and deletes it on a clean exit:

  ```json
  { "port": 5391, "token": "<random 32 bytes, base64url>", "protocol": 1, "pid": 48213, "version": "<tool version>" }
  ```

  The file is created with owner-only permissions (`0600` on Unix). A file whose `pid` is not a
  live process is treated as absent, so a crashed dashboard does not leave runs connecting to
  nothing.
- If the file exists and its `pid` is alive, a second `precept-dashboard` prints the existing
  address and exits.
- Opens the default browser at its address unless `--no-browser` is given.
- Keeps the last 20 sessions in memory. The oldest finished session is dropped first. A running
  session is never dropped.
- References `Precept.Core` only, for the protocol types.

### 2. The protocol (internal, in `Precept.Core`)

The message types live in `Precept.Core` under the `Precept.Dashboard` namespace, `internal`, with
`InternalsVisibleTo` for `Precept.TestPlatform` and `Precept.Dashboard`. Both sides
compile against the same types, so they cannot drift apart. The protocol has a single integer
`ProtocolVersion`, starting at 1.

- **Text messages** are JSON, one message per WebSocket frame, with a `type` field.
- **Binary messages** carry frames: a fixed header followed by JPEG bytes.

Frame header (little-endian):

| Field | Type | Meaning |
|---|---|---|
| `streamId` | uint32 | Assigned by the run when a watch starts. |
| `sequence` | uint32 | Increases per stream. The UI drops a frame older than one it has shown. |
| `width`, `height` | uint16 each | Frame size in pixels. |
| `timestamp` | int64 | Unix milliseconds when the frame was captured. |

Messages from the run to the dashboard:

| `type` | Payload |
|---|---|
| `hello` | `token`, `protocol`, `preceptVersion`, `runId`, `assembly`, `environment`, `pid`, `testCount`, `maxParallelism` |
| `snapshot` | One row per test known so far: `testId`, `displayName`, `className`, `state`, `outcome`, `duration`, `attempt`; the running tests' live sessions |
| `testStarting` | The fields of `PreceptTestStarting`, plus `attempt` and `maxAttempts` |
| `attemptStarting` | `testId`, `attempt`: a retry has begun |
| `log` | A batch: `[{ testId, attempt, lines[] }]` |
| `liveSessionAttached` | `testId`, `session` (the browser session name, empty for the default), `browser` (`chromium`, `firefox`, `webkit`) |
| `liveSessionDetached` | `testId`, `session` |
| `streamStarted` / `streamEnded` | `streamId`, `testId`, `session`, `mode`; `reason` on end |
| `testFinished` | The fields of `PreceptTestReport`, with the failure as `type`, `message`, `stackTrace`, and artifacts as absolute paths |
| `dropped` | `count`: events that did not fit in the send queue since the last report |
| `runFinished` | The fields of `PreceptRunSummary` |

Messages from the dashboard to the run:

| `type` | Payload |
|---|---|
| `welcome` | `protocol`; or `rejected` with `reason` (`token`, `protocol`) |
| `watch` | `testId`, `session`, `mode` (`thumb` or `full`) |
| `unwatch` | `testId`, `session`; or `all: true` |

Stream modes:

| Mode | Max width | JPEG quality | Max rate |
|---|---|---|---|
| `thumb` | 320 px | 40 | 1 fps (Chromium only; Firefox and WebKit send no thumbnails) |
| `full` | 1280 px | 70 | 15 fps (Chromium), 2 fps (Firefox, WebKit) |

Compatibility rule: a message type or field the receiver does not know is ignored. A change that an
older receiver would misread increments `ProtocolVersion`. On a version mismatch the dashboard
answers `rejected`, keeps the session as a card that names both versions and says which side to
update, and the run writes one line to its output and stops looking for the dashboard.

### 3. The live-view seam (public, in `Precept.Core`)

```csharp
namespace Precept;

/// Registered by the runner. A module that owns something worth watching attaches it here.
public interface IPreceptLiveView
{
    IDisposable Attach(PreceptTestContext test, string name, string kind, IPreceptFrameSource source);
}

public interface IPreceptFrameSource
{
    Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken);
    Task StopAsync();
}

public sealed record PreceptFrameRequest(int MaxWidth, int Quality, double MaxFramesPerSecond);

public sealed record PreceptFrame(ReadOnlyMemory<byte> Jpeg, int Width, int Height, DateTimeOffset Timestamp);
```

- `Attach` must be cheap: with no dashboard connected it adds a dictionary entry and does nothing
  else. It must never throw into the caller.
- A source is started only when the dashboard watches it, and stopped when the dashboard stops
  watching, the test ends, or the connection closes.
- The seam is public so a suite that drives Playwright directly can offer its own pages.
- Room for control later: a frame source may also implement a future `IPreceptInputSink`. Nothing
  in this design depends on it.

### 4. The runner side (`Precept.TestPlatform/Dashboard/`, internal)

- **`DashboardLocator`** reads `~/.precept/dashboard.json` when the run starts. If the file is
  absent or stale, it checks again every 2 seconds for the rest of the run. Each check is one file
  stat, and the file is read only when its timestamp changes.
- **`DashboardConnection`** owns the socket, the handshake and the send queue. It sends `snapshot`
  when it connects after the first test has started. If the dashboard goes away, it stops all
  streams, discards its queue and hands control back to the locator.
- **`DashboardFeed`** is called by `PreceptTestFramework` at the same points as the reporting
  dispatcher (test starting, test finished, end of the run), and by the executor when each attempt
  starts and ends. It is deliberately *not* an `IPreceptReporter`: the dispatcher does not exist
  when `Reporting:Enabled` is false, which would switch the dashboard off with it; a reporter's
  events do not carry the test's `PreceptTestContext`, which the live log reads; and a reporter's
  events would be queued twice. Every call is a dictionary update and a `TryWrite`. The feed keeps
  the compact per-test table the snapshot needs (id, name, class, state, outcome, duration,
  attempt). It keeps no logs.
- **`LiveViewRegistry`** implements `IPreceptLiveView` and is registered as a singleton by
  `AddPrecept`. It maps `(testId, session)` to a source and starts and stops sources on `watch` and
  `unwatch`.
- **Live log lines** are read every 500 ms from the running tests' `PreceptTestContext.Messages`,
  and only the lines added since the last read are sent, in one `log` batch. This leaves the test's
  own logging path unchanged.
- **The gate:** nothing in this folder runs when `PreceptSettings.IsContinuousIntegration` is true
  or `Dashboard:Enabled` is false. The locator is not even started.

Settings, declared in Core as a nested section of `PreceptSettings` because the runner reads them:

```json
{
  "Dashboard": {
    "Enabled": true
  }
}
```

The address file's location can be overridden with `PRECEPT_DASHBOARD_FILE`, for tests and for
machines where the home directory is not writable.

### 5. Precept.Web

- `BrowserSession.CreateAsync` attaches the session's page to `IPreceptLiveView` when it has a
  test, with the session's name and the browser engine as its kind. `DisposeAsync` disposes the
  attachment before it captures diagnostics and closes the context.
- **Chromium source:** on `StartAsync`, opens `context.NewCDPSessionAsync(page)` and sends
  `Page.startScreencast` with `format: jpeg`, the requested quality and `maxWidth`. Each
  `Page.screencastFrame` goes to the stream's frame slot. The frame is acknowledged
  (`Page.screencastFrameAck`) only after it has been sent *and* the fps interval has passed, so
  Chrome never encodes frames faster than they can be shipped. `StopAsync` sends
  `Page.stopScreencast` and detaches the CDP session. No CDP session exists before the first watch.
- **Firefox and WebKit source:** for a `full` watch only, a loop calls
  `page.ScreenshotAsync(new() { Type = ScreenshotType.Jpeg, Quality = … })` at no more than 2 fps.
  A screenshot that fails because the page is navigating is skipped. For `thumb` it sends nothing,
  and the UI shows the last full frame or a placeholder.
- The page a session shows is its `Page` at the moment the watch starts. If a test replaces it,
  the stream restarts on the new page.

## Performance requirements

These are requirements. A phase that misses one does not ship.

| Situation | What the run is allowed to spend |
|---|---|
| No dashboard running | One file stat every 2 s. `Attach` is a dictionary add. No socket, no CDP session, no timer beyond the locator's. |
| Dashboard running, no UI tab open | Events and one log batch every 500 ms. No frames. |
| Watching | Frames only for the streams being watched, at the rates in the mode table. |

How the design holds to them:

- **A test never waits on the dashboard.** Every send is a `TryWrite` into a bounded queue
  (capacity 1,024 messages). The socket is written from one pump task.
- **Events that do not fit are dropped and counted.** The count is sent as `dropped`, and the UI
  shows "N events missed" on the session.
- **Frames never queue.** Each stream has one latest-frame slot; a new frame replaces an unsent
  one. The pump sends a frame only when the queue holds no pending events, so events always go
  first.
- **The UI asks for thumbnails only while its tab is visible** (`document.visibilityState`). Hiding
  or closing the tab sends `unwatch all`, which stops every source.
- **Failures are contained.** Every exception in dashboard code, the Web frame sources included, is
  caught, written once to the run's output, and ends the connection or the stream. It never changes
  a test's outcome, its timeout or its artifacts.
- **Timeouts are unaffected.** No dashboard work runs on a test's timeout path or its disposal path,
  except disposing an attachment, which only signals the pump.

Acceptance check, run by a script in `eng/` rather than in CI, because timing checks on shared agents
are unreliable: a benchmark suite of 8 parallel Chromium tests, each run five times, compared with
`Dashboard:Enabled: false`:

| Condition | Allowed slowdown (median wall time) |
|---|---|
| Dashboard not running | Within noise (≤ 1%) |
| Dashboard running, no tab open | ≤ 2% |
| Thumbnail grid visible and one test in full view | ≤ 5% |

## UI

One page, three panes, light and dark themes using the same tokens as the docs theme.

- **Sessions** (left): one row per run — assembly, environment, start time, and live counts of
  passed, failed, running and pending. A rejected session shows the version mismatch card.
- **Tests** (middle): grouped by class, which is the default scheduling unit. Running tests sit at
  the top, each with its thumbnail and last log line. Retries show "attempt n of m".
- **Detail** (right): the live log, split by attempt under `[Attempt n of m]` headers the way the
  result is; the failure and stack trace; artifact paths, each with a copy button; and, when the
  test has a browser session, the full view. A test with several named sessions gets one tab per
  session.

The page opens one WebSocket to `/ui` and draws frames by assigning each JPEG blob to an `<img>`,
revoking the previous object URL. It does not decode frames on the main thread in a loop.

## Security

- Bound to `127.0.0.1` only.
- A run must present the token from `dashboard.json`, which only the user can read.
- `/ui` accepts a connection only when its `Origin` is the dashboard's own address, so another site
  open in the same browser cannot read the stream.
- The docs page says plainly that the live view shows whatever the application under test shows,
  test credentials included.

## Errors

| Case | Behaviour |
|---|---|
| Dashboard closes mid-run | The run stops its streams, drops its queue, and goes back to looking for the file. |
| Dashboard restarts mid-run | The run connects to the new one and sends a snapshot. |
| Protocol mismatch | See the compatibility rule above. |
| Wrong token | The dashboard rejects the run; the run writes one line and stops looking. |
| Watched page closes | The stream ends with a reason and the UI shows "session ended". |
| A second dashboard | Prints the running one's address and exits. |

## Testing

In `tests/Precept.Tests`, using the `Check` helper as the rest of the suite does:

- Protocol: every message round-trips through JSON; the frame header round-trips; unknown fields
  and types are ignored.
- Handshake: a version mismatch and a wrong token are rejected in both directions.
- `DashboardLocator`: missing file, stale pid and late appearance, against a temporary directory
  through `PRECEPT_DASHBOARD_FILE`.
- `DashboardConnection` against an in-process fake server: a full queue counts drops; a server that
  stops reading never delays a test; a late connection sends a snapshot; a closed server returns the
  run to looking.
- Frame pacing: with a fake frame source, the slot keeps only the latest frame and the ack waits for
  both the send and the interval.
- The seam: `Attach` with no dashboard allocates no source and never throws.
- One real Chromium screencast test, gated the same way the existing web tests are.
- The tool's endpoints tested in-process with ASP.NET Core's test host.

## Delivery

One pull request per phase, each a `feat:` that ships on its own.

1. **Tool and events.** The tool, protocol, locator, connection, reporter, live logs, snapshot, and
   the UI without frames. The `IPreceptLiveView` seam ships here, registered but with nothing
   attached.
2. **Chromium live view.** The CDP source, thumbnails, full view, pacing, and the benchmark script.
3. **Firefox and WebKit fallback.**
4. **Later: control.** Pause at the next step, input forwarding, resume. It needs its own design:
   step boundaries, and how a paused test relates to its timeout.

## Documentation and packaging

- A new page, `docs/site/dashboard.md`, listed in `nav.json`: install, start, what it shows, the
  `Dashboard` setting, the performance limits in plain terms, and the security note.
- A package README, `docs/packages/Precept.Dashboard.md`.
- The `Dashboard` section reaches the schema and the settings reference through the existing
  catalogue (`eng/schema.sh`), and is added to both templates' `precept.json`.
- The `precept-running` skill under `.github/skills` gets a short section on the tool.
- `eng/package-tests` installs the tool from `artifacts/packages` into a temporary tool path and
  runs `precept-dashboard --version`.

## Open items after phase 2

Left for a later phase. None of them blocks a release.

| Item | Effect today |
|---|---|
| The dashboard's store limits messages by count, not bytes. | A run with very long messages can use a lot of the dashboard's memory. |
| The end of a failed attempt's log is not shown live. | It appears when the test finishes. |
| `DashboardFeed` never resets its count of failed connects. | After three failed connects, a run only tries again when the address file changes. |
| Selected text in a running test's live log is lost on the next update. | The reader has to select again. |
| Tests that finish before a run's first connect show only a note. | Their log is in the TRX report. |
| A run-side stream error leaves the page showing a frozen picture labelled "Live". | Rare. Reselecting the test recovers. |
| The Chromium source decodes base64 on Playwright's event dispatch. | Within the performance budget. Moving it off would save a little. |
| The run sends no close reply when the dashboard closed first. | Harmless: only happens as the dashboard exits. |
| The root cause of one `ChromiumStreams` test hang was never found. | The test is now bounded at 30 s, so a hang fails instead of stalling. |
