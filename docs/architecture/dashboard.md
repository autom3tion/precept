# The dashboard

What a run leaves behind, how the dashboard finds and follows it, and what keeps other accounts on the machine out.

## The shape of it

```mermaid
flowchart TD
    subgraph run["The run"]
        observers["<b>PreceptRunObservers</b>"]
        writer["<b>RunRecordWriter</b>"]
        feed["<b>DashboardFeed</b>"]
        observers --> writer
        observers --> feed
    end

    record[("<b>The record</b><br/>run.json, results.jsonl")]

    subgraph dashboard["The dashboard"]
        watcher["<b>RunWatcher</b>"]
        conversation["<b>RunConversation</b>"]
        store[("<b>RunStore</b><br/>dashboard.db")]
        history["<b>HistoryHub</b>"]
        hub["<b>UiHub</b>"]
        watcher -->|"settled runs"| store
        store --> history
        history -->|"past runs"| hub
        watcher -->|"finished runs"| hub
        conversation -->|"live runs"| hub
    end

    page["<b>The page</b>"]

    writer --> record
    record --> watcher
    feed -->|"pipe"| conversation
    hub -->|"/ui"| page
```

The run is in `src/Precept.TestPlatform`, the dashboard in `src/Precept.Dashboard`, and the page in `src/Precept.Dashboard.Client`. Arrows follow the data, not who opens the connection: the dashboard connects to the run's pipe, and the page connects to `/ui`. `RunWatcher` starts a `RunConversation` for each live run it finds.

Four rules hold the design together:

1. **The dashboard reaches a run.** A run never looks for a dashboard.
2. **The record is the truth.** History is written from it, never from what a connection carried.
3. **A record is untrusted input.** Anyone who can write the project folder can write one.
4. **The page needs a key**, because the dashboard runs projects and every account on the machine can reach loopback.

| Shared code | Where it lives | Who uses it |
| --- | --- | --- |
| Record and protocol types | `Precept.Core`, namespace `Precept.Dashboard`; internal, shared by `InternalsVisibleTo` | The runner, the dashboard and the page, which compiles the protocol from source. `Precept.Mcp` reads the record. |
| The page's own records | `Precept.Dashboard.Shared` | The dashboard and the page |
| Project-reading code | `Precept.Tooling`, never packed on its own | `Precept.Dashboard` and `Precept.Mcp` |

Three version numbers, each raised only for a change that an older reader, peer or dashboard would misread: `RunRecord.FormatVersion`, `DashboardProtocol.Version` and `RunStore.SchemaVersion`.

## The run record

Every local run leaves a record beside the app, and nothing in the run reads it. `RunRecordWriter` writes `run.json` and `results.jsonl` to `PreceptRuns/<run id>/` under `AppContext.BaseDirectory`.

- **The place is fixed, not a setting.** A tool finds it from what MSBuild says about a project, without loading the project's settings. The header carries `ArtifactDirectory` for the same reason.
- **`PreceptRunObservers` starts it for a run**, never for a discovery request, and only where `PreceptSettings.DashboardEnabled` holds.
- **The `Dashboard` setting (`Auto`, `Never`, `Always`) gates the record and the pipe together.** `Auto` is off on a build agent, because the record repeats every test's log beside the TRX and nothing on the agent reads it.
- **It is not an `IPreceptReporter`**, because the reporting pipeline does not exist when `Reporting:Enabled` is false.
- **A test thread only counts an outcome and makes one `TryWrite`.** The pump trims the log, appends and flushes per result, so a crashed run has every finished test on disk.
- **After a failed write the pump keeps reading**, for the same reason the report dispatcher's pump does.
- **The record is finished when the session closes**, not when the run request ends. `AfterRunAsync` runs in between and can still fail the run. The dashboard settles a run once its record is finished, so a later correction would not be read. A cancelled run is the exception: after Ctrl+C the platform never closes the session, so its record is finished with the request.
- **`Failure` holds what failed the run without failing a test**, in the record and in `runFinished`. The counts alone call such a run passed, while its process exits with code 10. The store keeps it in the `detail` column of a finished run, which an older dashboard ignores, so it needed no new schema version.
- **The run id is made once**, in `PreceptRunObservers.StartRunAsync`, and given to both the record and the feed.

## The feed, on the run's side

`DashboardSnapshot` owns the current rows and each running attempt's log cursor. `DashboardFeed` holds its gate while it connects the registry and posts every snapshot chunk so live events cannot overtake the rows. The first chunk carries the logs and sessions even for an empty run. A reconnect rewinds every cursor, including those whose lines must wait for the next tick's character budget.

`DashboardFeed` is called by `PreceptRunObservers` beside the reporting dispatcher, and by the executor through `ITestAttemptObserver`.

It cannot be an `IPreceptReporter`:

- The dispatcher does not exist when `Reporting:Enabled` is false.
- A reporter's events do not carry the `PreceptTestContext` whose `MessageCount` the live log polls.
- Every event would be queued twice.

### Waiting for a dashboard

`PreceptRunObservers.StartRunAsync` opens a `RunPipe` and writes its name into the run's record. There is none when `DashboardEnabled` is false, and none for a discovery request.

- **A run nobody follows does nothing at all.** The feed takes whoever has connected when its loop next wakes, and the loop waits on the listener, not on a timer.
- **A dashboard refused for its protocol is named once**, and the run keeps listening, because another tool may connect later. The run prints nothing when one is welcomed.
- **`_connectAbort` is a separate token from `_stop`.** The end of a run waits for a handshake in flight, for at most `HandshakeTimeout`, instead of leaving the tool a hello with no run behind it. A run nobody is connecting to does not wait.

### Live frames

Frames and events go from the run to the page. A request to watch goes the other way:

1. A page sends `watch`.
2. `WatchBoard` merges every page's watches into one mode per session.
3. The run's `LiveViewRegistry` starts an `IPreceptFrameSource`, and only then.

Both hops keep one latest-frame slot per stream and send events before frames. A source awaits `onFrame`, which is what paces the Chromium screencast.

## The connection

The dashboard connects, and the run still speaks first: it says `hello` and the dashboard answers. `RunConversation` is the handshake, storing and broadcasting of one run's connection. It is written against `IRunChannel` so it can be tested with no pipe, and `PipeRunChannel` is the one real channel.

A pipe differs from a WebSocket in ways the code has to make up for:

| Constraint | What the code does |
| --- | --- |
| A pipe has no message boundaries and no text-or-binary | `PipeFrames`, in `Precept.Core`, adds both. A frame it cannot accept reads as a closed stream. |
| A pipe has no close frame | Closing is disposing. On Windows `PipeTransport` waits for the pipe to drain first, or the run's last message goes with its own goodbye. |
| On Unix the other end reads the end of the stream only once every copy of the socket is closed, and on macOS a process started while the socket was being made can hold one | Both ends close through `PipeEnd`, which shuts the socket down first. With only a dispose, the dashboard kept following a finished run until that process exited. |
| .NET puts a pipe at `<temp>/CoreFxPipe_<name>`. macOS allows 104 characters for that path, and its per-user temp folder takes 49. | `RunPipe` names its pipe `precept-` plus sixteen hex characters, never the run id. |
| A connect to a dead run is not refused, it waits | The watcher checks the process id first, and connects with a one-second timeout. |

## Finding runs

### Project folders

`ProjectCatalog` keeps a `FolderScanCoordinator` for each listed folder. Membership, restoration of removed projects on add and scan admission share the catalog lock. Refresh skips a busy folder. Adding it again still restores its hidden projects. The coordinator merges results before broadcasting completion so the count is current, and releases the reservation on cancellation.

File checks and SQLite lookups run outside the catalog lock. Before applying their results, the catalog checks that the same folder or entry still owns the path. Removing and re-adding a folder creates a fresh coordinator, so an old worker cannot overwrite its progress. A full refresh checks each folder's results as they arrive, then checks the other known projects once.

### Run folders

`RunWatcher` scans `PreceptRuns` folders every two seconds:

- **A live process with a pipe** is followed.
- **A run that is finished, or whose process is gone,** is shown from its record, through `RecordSessions`.

### A record is not trusted

- **Only some artifacts are passed on.** `RecordSessions` takes those under the folder the record's own header names, and only when that folder lies in the app folder the record was found in. Links are followed for both (`RealPaths`). A header naming `/Users` once had the dashboard serve any file the user could read.
- **`ArtifactEndpoint` refuses a reported file that has since become a link.**
- **A pipe name must be `precept-` and sixteen hex characters** before it is connected to. On Unix a rooted "name" is a socket path.
- **`RunConversation` hangs up on a hello whose run id is not the one the record named.**

## History

`RunStore` is one SQLite file beside the address file: `dashboard.db`, owner-only, one connection under one lock. `RunWatcher` writes a run into it when it settles the run, the one moment it already holds the run's whole record.

- **What a pipe carried is never stored.** The store holds what the run itself wrote down, and an artifact of a past run is served only if the record reported it under the folder its own header names.
- **The same step heals a run that was followed live.** A test that finished while a dashboard was mid-handshake is a row in the run's snapshot and in no message. Its result is in the record by the time the header says finished.

What happens to a run depends on when it is found:

| Run | What the watcher does |
| --- | --- |
| Of another sitting: over before this dashboard started, and never on its page | Imports it whenever it is found, and does not put it on the page |
| Of another sitting, and older than the retention | Does not import it |
| Kept as "ended without finishing" or "written by a newer Precept" | Replaces the row when the record later says more |
| Any, with no store, because it could not be opened or a newer dashboard wrote it | Shows the newest twenty from their records, and keeps nothing |

An older dashboard leaves a newer store alone rather than move it aside.

### What the page is sent

The page is sent none of the past unasked. `HistoryHub` answers `history`, `openRun`, `projectResults` and `setRetention`.

A past run goes only to the page that asked, as a `storedSession` followed by the same `message` payloads a live run produces, because the page has one way of reading a run and it is the protocol's. `storedSession` is a kind of its own so the page does not take an old run for one that has just appeared.

## The page and its key

Loopback is reachable by every account on the machine, and the dashboard runs projects, so its page needs a key.

- **The key is never a cookie**, because cookies ignore the port. The page keeps it in `localStorage` and takes it out of the address at once.
- **It is presented as `?key=` on `/ui` only**, because a browser cannot set a header on a WebSocket handshake, and as `X-Precept-Key` on `/api`.
- **Everything needs it** that is not in `DashboardServer.PublicPaths` or `StaticAssets.IsPublic`.
- **It never goes on a command line.** `open`, `xdg-open` and `start` keep their arguments where any account can read them, so the browser is opened through `dashboard-open.html` (`BrowserOpenFile`, owner-only).

### What the page may contain

The page is Blazor WebAssembly, published and embedded by `_PreceptEmbedClient`.

- **It renders everything as text.** `DashboardClientSecurityTests` fails on `MarkupString`, `innerHTML` and the like.
- **Its policy allows inline styles and nothing else inline.** MudBlazor's theme is a `<style>` element and its components set `style` attributes, which no nonce covers. The page's own components set no inline style at all.
- **`script-src` stays `'self' 'wasm-unsafe-eval'`.** `DashboardPageKeyTests` asserts the whole policy string, so a second relaxation cannot ride along.
- **The trace viewer is Playwright's own, on a second loopback port**, so snapshots of the application under test never share an origin with the key. It opens in a tab of its own because WebKit cannot run it framed.

## Runs the dashboard starts

- **The run is handed nothing.** `RunLauncher` keeps the app's process id, and tells the watcher where the app's record will be before it starts it.
- **The first run whose record names that process id owns the launch.** A child run that a test starts has another process, so it cannot take the view over. A run that ended before anyone looked is still matched.
- **Commands from the page never carry a command line.** The server builds every argument from the catalog and the listing.

## Starting and stopping the server

- **It is built with no configuration sources**: `Sources.Clear()`, and the tool's own folder as content root. `CreateSlimBuilder` reads `appsettings.json` from the working directory and `Kestrel__Endpoints__*` from the environment, and either added a listener of its own.
- **Its shutdown token is its own, not `ApplicationStopping`**, which Ctrl+C fires at once.
- **`DashboardServer.WaitForShutdownAsync` stops nothing.** The host's own version stops the host before returning. That closed every socket before `DisposeAsync` withdrew the address file and killed the runs the dashboard launched.
