# Precept dashboard — moving the page to Blazor WebAssembly

Status: **done**. Phases 0 to 5 are built on `feat/live-dashboard-blazor` (§14 to §19): the Blazor page is the dashboard's page, and the JavaScript page is gone. Date: 2026-09-24.

This document proposes replacing the dashboard's page (`src/Precept.Dashboard/wwwroot/*.js`) with a
Blazor WebAssembly app written in C#. The server, the run protocol and the security model stay as
they are. How the dashboard works today is described in
[`2026-09-24-dashboard-implementation-spec.md`](2026-09-24-dashboard-implementation-spec.md), and
this document refers to its sections as "impl §n".

---

## 1. Why

The page does its job, but it is hard for a person to change:

- **About 4,000 lines of plain JavaScript** in ten files. `projects.js` alone is 1,284 lines and
  `app.js` 817.
- **The markup is built by hand.** Every view is a tree of `el("div", {...}, ...)` calls, rebuilt in
  code. You can't read the shape of a screen anywhere.
- **The state is global.** `state`, `version`, `renderQueued` and the like live at the top of
  `app.js`, and any file can change them.
- **Nothing is typed.** The page reads `message.kind`, `session.view.status` and so on, written in
  C# records on the server. Renaming a field in `SessionView` or `UiMessages` compiles, passes every
  test and breaks the page.
- **The page has no tests.** Every rule in impl §11 is tested on the server side. What the page does
  with a message is checked only by looking at it.

The people who own this code write C# and think in classes. A page in C# would give them:

- components that show their markup,
- state held in classes with names,
- one definition of every message, shared with the server and checked by the compiler,
- page logic they can unit test like the rest of the repository.

That makes features cheaper to ship.

### 1.1 Options considered

| Option | Why not chosen |
|---|---|
| **MVC or Razor Pages** | Each navigation is a new request, and a browser can't attach `X-Precept-Key` to one. That leaves a cookie, which the design rules out (impl §6.3), or the key in every URL. Server-rendered HTML also can't show live runs without the same JavaScript client the page has today. |
| **Blazor Server** | It opens a second real-time connection (SignalR) beside `/ui`, and its circuit authentication runs into the same no-cookie rule. The server would also render every live update for every page. |
| **Blazor Web App with prerendering** | Prerendering renders data on the server for a plain GET, which needs the key on that GET. Same problem as MVC. |
| **htmx with Razor partials** | Nearly all the code would be C#, but the server would have to track what each page shows. The live log and the frames still need custom JavaScript, and rendering HTML for every event is costly at the rates a run produces. |
| **TypeScript with Lit, Vue or Angular** | It adds types and components, but also an npm toolchain in the repo and CI, and a second language to maintain. Message types would have to be generated from the C# records. |
| **Blazor WebAssembly, standalone** (chosen) | It builds to static files, so the page is still a public shell that talks to a keyed API (impl §2.4). The security model doesn't change. The code is C#, and the message records can be shared. |

Blazor is Microsoft's main web UI framework. It has shipped since .NET Core 3.0 (2019), WebAssembly
since 2020, and the .NET Aspire dashboard, a local live dashboard much like this one, is built with it.

---

## 2. What stays the same

- **The server:** Kestrel, the two middlewares, `/runs`, `/ui`, `/api/*`, `SessionStore`, `UiHub`,
  `WatchBoard`, `ProjectsHub` and the trace viewer on its own port. None of it changes.
- **The wire:** the `/ui` messages and commands (impl §5) and the binary frame layout (impl §5.4).
  Only the type definitions move (§4).
- **The security model:** no cookie, the key in `localStorage`, `?key=` on `/ui` only,
  `X-Precept-Key` on `/api`, the key taken out of the address at once, the `/api/key` check on close,
  and the viewer on a second origin (impl §6).
- **The look:** `app.css` is reused as it is, with the same class names, so the new page looks like
  the old one without any design work.
- **Hash routes:** `#/live`, `#/live/grid`, `#/projects` and `#/projects/<id>`. Links people saved
  keep working, and the server doesn't need a catch-all route that would widen `PublicPaths`.
- **One tool assembly.** The client is embedded in `Precept.Dashboard.dll` like the page is today, so
  the tool can't serve a stale page from disk.
- **The run side.** Nothing in `Precept.Core`, `Precept.TestPlatform` or `Precept.Web` changes
  behaviour.

---

## 3. Projects

```mermaid
flowchart LR
    CORE["Precept.Core<br/>Dashboard/*.cs<br/>(run protocol, internal)"]
    SHARED["Precept.Dashboard.Shared<br/>(new, not packed)<br/>SessionView, ProjectView,<br/>LaunchView, UiCommand, UiMessage…"]
    CLIENT["Precept.Dashboard.Client<br/>(new, BlazorWebAssembly SDK,<br/>not packed)"]
    SERVER["Precept.Dashboard<br/>(the tool)"]
    CORE -- "ProjectReference" --> SERVER
    SHARED -- "ProjectReference" --> SERVER
    SHARED -- "ProjectReference" --> CLIENT
    CORE -. "source files linked<br/>(Compile Include)" .-> CLIENT
    CLIENT -. "published output embedded<br/>as resources at build" .-> SERVER
```

| Project | SDK | Holds |
|---|---|---|
| `src/Precept.Dashboard.Shared` | `Microsoft.NET.Sdk`, `net10.0` | The records the dashboard and its page exchange: `SessionView`, `ProjectView`, `LaunchView`, `TestListing`, `FolderView`, `UiCommand` and a `UiMessage` hierarchy, one record per `kind` in impl §5.2. Plus one `JsonSerializerContext` for all of them. Never packed, like `Precept.Tooling`: the tool carries its dll. |
| `src/Precept.Dashboard.Client` | `Microsoft.NET.Sdk.BlazorWebAssembly` | The page: components, state classes, the connection, and a few small JavaScript modules (§6). Never packed on its own. |
| `src/Precept.Dashboard` | `Microsoft.NET.Sdk` (unchanged) | The server. It now builds the client and embeds its output (§8). |

**Why the run protocol is linked, not referenced.** The client needs the run's message records
(`TestStartingMessage`, `LogMessage` and so on), because `/ui` passes the run's JSON through byte
for byte (impl §5.2, `message`). Those records must stay in `Precept.Core`, because a run
references Core and nothing else. The client can't reference Core: Core brings configuration,
dependency injection and file-system code into the browser. The client compiles
`src/Precept.Core/Dashboard/*.cs` into itself with `<Compile Include="…" Link="…" />`. That's one
source file and two compilations, so a field renamed in Core fails the client's build. The records
are `internal`, which is fine, because the client uses its own copy.

The server's UI records move from `UiHub.cs`, `SessionStore.cs`, `ProjectCatalog.cs`,
`RunLauncher.cs` and `TestLister.cs` into `Shared`. `UiMessages` switches from anonymous objects to
`UiMessage` records. The JSON stays byte-identical, which a round-trip test pins down (§10).

---

## 4. Typed messages

Today the page does this:

```js
if (msg.kind === "session") { … msg.session.status … }
```

In the client, every text frame deserializes into one polymorphic type:

```csharp
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(SessionMessage), "session")]
[JsonDerivedType(typeof(RemovedMessage), "removed")]
[JsonDerivedType(typeof(RunMessage), "message")]
[JsonDerivedType(typeof(ReplayedMessage), "replayed")]
[JsonDerivedType(typeof(ProjectMessage), "project")]
// … one line per kind in impl §5.2
internal abstract record UiMessage;

internal sealed record SessionMessage(SessionView Session) : UiMessage;
internal sealed record RunMessage(string Session, DashboardMessage Message) : UiMessage;
```

`RunMessage.Message` is the run's own `DashboardMessage` hierarchy from Core, which is already
polymorphic. A `kind` or a run message type this build doesn't know deserializes as the base record
and is ignored. That's the rule the protocol already follows (the comment on `DashboardMessage`).

The server writes `kind` first in every message. It can do that because the discriminator is the
first property of every record. .NET needs it first unless `AllowOutOfOrderMetadataProperties` is
set, and the client sets that anyway so it can't break by accident.

All serialization goes through a source-generated `JsonSerializerContext`, because reflection-based
serialization and trimming don't mix (§8).

---

## 5. The client's structure

The shape follows how the page already divides its work. Each piece is now a class with a name.

```mermaid
flowchart TB
    subgraph Services["Services (plain C# classes, singletons, unit-testable)"]
        CONN["DashboardConnection<br/>socket, key, reconnect, lock"]
        DISP["MessageDispatcher<br/>UiMessage → the store that owns it"]
        RUNS["RunsState<br/>sessions, tests, logs, versions"]
        PROJ["ProjectsState<br/>catalog, folders, listings, launches, output"]
        FRAMES["FrameView<br/>which frame key goes where"]
        WATCH["WatchPlanner<br/>what the page should watch now"]
        PREFS["Preferences<br/>theme, widths, sort, editor"]
        NAV["HashRouter<br/>#/live, #/projects/…"]
        RS["RenderSchedule<br/>coalesces redraws"]
    end
    subgraph Components["Components (.razor)"]
        APP["App / TopBar"]
        LIVE["LiveRuns: RunList, TestList,<br/>TestDetail, LogView, Attachments"]
        GRID["Grid: GridView, GridTile"]
        PJ["Projects: ProjectCards, ProjectPage,<br/>TestTree, RunDialog, OutputPane,<br/>SourceView, FolderPicker"]
        UI["Shared: Toasts, Splitter, Pill"]
    end
    CONN --> DISP --> RUNS & PROJ & FRAMES
    RUNS & PROJ --> RS --> Components
    Components -- "commands" --> CONN
    NAV & RUNS & PROJ --> WATCH --> CONN
```

### 5.1 Services

| Class | Replaces | Responsibility |
|---|---|---|
| `DashboardConnection` | the socket code, `takeKey`, `showLocked` in `app.js` | Opens `/ui?key=…`, reads frames and hands them to the dispatcher, sends `UiCommand`s. On close it clears all state and reconnects after 1 s, asking `/api/key` first; a `401` raises `Locked` (impl §6.4). Watches `localStorage` for a new key so a locked tab unlocks. |
| `MessageDispatcher` | the `switch (msg.kind)` in `app.js` and `projects.js` | Sends each `UiMessage` to the state class that owns it. Pattern matching on the record type, so a new kind that nobody handles shows up as a missing `case`. |
| `RunsState` | `state.sessions`, `version` | Sessions, their tests and log lines, and the per-test version counter the detail pane uses to skip redundant redraws. |
| `ProjectsState` | the module state in `projects.js` and `folders.js` | Catalog, folders, listings, launches, output lines, pending folder previews and source requests (matched by `previewId` and `requestId`). |
| `FrameView` | `state.frames` and the blob handling in `app.js` | Which elements show which stream. The frames themselves never enter .NET (§6.2). |
| `WatchPlanner` | `syncWatches()` in `app.js`, the observer in `grid.js` | Works out the watch set from the route, the selection, the filter, visible Grid tiles and page visibility, and sends unwatches before watches (impl §7.6). This is the most rule-heavy code on the page, and here it becomes a pure function of its inputs. |
| `Preferences` | the `localStorage` reads in five files | Named, typed settings with defaults. Reads and writes are wrapped the way they are today, because storage can throw. |
| `HashRouter` | `route()` and `navigate()` | Parses the fragment into a `Route` record and raises `Changed`. It includes the old `#/grid` redirect. |
| `RenderSchedule` | `renderQueued` and `queueRender()` | Coalesces changes so a burst of 500 log lines causes one redraw, not 500 (§7). |

State classes raise a `Changed` event. Components subscribe in `OnInitialized` and unsubscribe in
`Dispose`. That's the plain observer pattern, with no state library.

### 5.2 Components

The ten JavaScript files map onto components by what they already contain. Here is roughly what one
looks like, to judge readability:

```razor
@* TestRow.razor — one row of the test list *@
@implements IDisposable
@inject RunsState Runs

<li class="test @Test.Outcome.CssClass()" aria-selected="@Selected" @onclick="Select">
    <span class="name">@Test.DisplayName</span>
    <span class="duration">@Test.Duration.ToShortText()</span>
    @if (Test.Attempts > 1)
    {
        <span class="pill">attempt @Test.Attempt of @Test.Attempts</span>
    }
</li>

@code {
    [Parameter, EditorRequired] public required TestRowView Test { get; set; }
    [Parameter] public bool Selected { get; set; }
    [Parameter] public EventCallback<string> OnSelect { get; set; }

    private Task Select() => OnSelect.InvokeAsync(Test.Id);
}
```

The names are for illustration. The point is that the markup reads like the finished HTML, the
inputs are typed properties, and `@Test.DisplayName` is HTML-encoded by Razor with no extra work.

---

## 6. The JavaScript that remains

Blazor doesn't reach every browser API from C#. What's left is small, lives in
`Precept.Dashboard.Client/wwwroot/js/`, and each module has one job:

| Module | Why it can't be C# |
|---|---|
| `theme.js` (kept as is) | Has to run before the body paints so a dark-mode reader never sees a light flash, which is before .NET has loaded. |
| `storage.js` | `localStorage` get, set and remove, and the `storage` event. |
| `frames.js` | Turns frame bytes into a `blob:` URL on an `<img>`, and revokes the previous one (§6.2). |
| `observe.js` | `IntersectionObserver` for Grid tiles, `visibilitychange`, and `matchMedia`. Each reports back through a callback into C#. |
| `clipboard.js` | `navigator.clipboard.writeText`. |

Each is a few dozen lines, called through `[JSImport]`. The target is **under 300 lines of
JavaScript in total**, down from about 4,000.

### 6.1 The key, in the client

`DashboardConnection` does exactly what `app.js` does today (impl §6.4), in C#:

1. Read `key` from the address through `NavigationManager`.
2. Remove it with `NavigationManager.NavigateTo(uri, replace: true)`, which calls
   `history.replaceState`, before anything else is requested.
3. Save it through `storage.js`, then open `/ui?key=…` and send `X-Precept-Key` on every `HttpClient`
   call to `/api`.

### 6.2 Frames

Frames are the page's hot path: up to 48 thumbnails plus one full view, several times a second each.
They should never become .NET objects:

- The socket is .NET's `ClientWebSocket`. In the browser that's a thin wrapper over the browser's
  WebSocket. A binary message's bytes are read into a pooled buffer.
- The dispatcher parses only the small JSON header (impl §5.4) and passes the JPEG to
  `frames.js` as a `Span<byte>`. `[JSImport]` marshals a span as a view onto .NET memory. The only
  copy is the one into the `Blob`, which the old page made too.
- `frames.js` sets `src` on the `<img>` for that key. Blazor renders the `<img>`, and JavaScript owns
  its `src`. Razor never re-renders a frame.

The spike (§11) measures this against keeping the whole socket in a JavaScript module. If the .NET
socket can't keep up, the fallback is a JavaScript socket that passes text frames to C# and handles
binary frames itself.

---

## 7. Performance

The existing benchmark (`eng/dashboard-benchmark.sh`) measures what the dashboard costs **a run**,
and its `Viewer` is a C# client, not a browser. It doesn't change, and it doesn't cover the page at
all. The page has one hard limit of its own: `UiHub.MaxBacklog` (20,000 messages) closes a page that
falls behind. So a page that is too slow doesn't just stutter, it gets disconnected.

Measures to take from the start:

- **Coalesced rendering.** State changes mark components dirty. `RenderSchedule` calls
  `StateHasChanged` at most once per animation frame. The old page does the same with `renderQueued`.
- **Virtualized lists.** The test list, the log view and the output pane use `<Virtualize>`, so
  10,000 log lines render as the 50 you can see.
- **Replay in slices.** A reconnect replays every stored session. The dispatcher applies messages in
  batches and yields between them (`await Task.Yield()`), so the tab stays responsive and the socket
  keeps being read.
- **Row components with `ShouldRender`.** Rows compare a version number, the way the detail pane
  uses `version` today, so a new log line doesn't redraw 2,000 rows.

**New acceptance check, added to `eng/dashboard-benchmark.sh` as an informational row.** A headless
Chromium, driven by Playwright (already in the repo), opens the page while the benchmark suite runs
in stress mode. It must record:

- no disconnect for backlog,
- a replay of 20 sessions of 2,000 tests that becomes interactive in under 2 s,
- the full view showing at least 90 % of the frames the dashboard forwarded.

---

## 8. Build and packaging

- **Debug builds.** `Precept.Dashboard` references the client with
  `ReferenceOutputAssembly="false"`, so it's built first. In Debug, `StaticAssets` serves the client's
  build output **from disk** (the client's `bin/.../wwwroot`). Rebuild the client, refresh the page,
  no server restart. `dotnet run --project src/Precept.Dashboard -- --no-browser` keeps working.
- **Release builds and `pack`.** A target in `Precept.Dashboard.csproj` runs `dotnet publish` on the
  client (trimmed, no AOT) into `obj/`, and embeds every published file as `wwwroot/<path>`.
  `StaticAssets` stops listing files by hand. It serves every embedded `wwwroot/*` resource, with a
  content-type table (`.wasm` → `application/wasm`, `.dat`, `.json`, `.js`, `.css`) and the
  precompressed `.br` copy when the request accepts Brotli.
- **Caching.** Files under `_framework/` have fingerprints in their names from .NET 9 on, so they can
  be `Cache-Control: immutable`. `index.html` stays `no-store`, as the shell does today.
- **`PublicPaths`.** It gains `/_framework/*` and `/js/*`. These are static code with no data, like
  the current shell. The allow-list is still matched before routing (impl §6.3), and a test pins the
  new entries (§10).
- **No workload.** Trimmed Blazor WebAssembly without AOT needs no `wasm-tools` workload, so CI and
  contributors need nothing new installed. AOT is out of scope: it needs the workload and makes the
  download larger.
- **Globalization.** `InvariantGlobalization=true` removes the ICU data (about 1 MB). The page formats
  times and durations with explicit patterns in the browser's local time zone, which .NET WebAssembly
  reads from the browser.
- **Size.** Expected: 2–3 MB compressed for the client, added to the tool package. The spike
  measures the real number.

### 8.1 Content Security Policy

WebAssembly compiles code, and a CSP without the permission for it blocks the runtime. The page
policy (impl §2.4) gains exactly one source:

```
default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'
```

`'wasm-unsafe-eval'` allows compiling WebAssembly only. It doesn't allow `eval` or inline script. The
page must not use an inline import map or inline boot script. Blazor's standalone template can emit
both, and the `index.html` for this project leaves them out. A test asserts the served `index.html`
has no inline `<script>`.

---

## 9. Security rules that move with the page

The old page promised "every string that came from a test is written with `textContent`" (impl
§6.3, last row). The new page keeps the same promise another way:

- **Razor encodes everything it renders.** `@value` is always text.
- **`MarkupString` is banned** in `Precept.Dashboard.Client`. So is any interop that sets
  `innerHTML`. A test scans the client's sources and fails on either, the same way the key tests
  scan the page today (`DashboardPageKeyTests`).
- **The source view highlighter** (`highlight.js` today) becomes a C# tokenizer that produces a list
  of `(cssClass, text)` spans for Razor to render. It stays text-only by construction.
- **The key** follows §6.1, and the existing key tests are rewritten against the client's
  `DashboardConnection` instead of `app.js`.

---

## 10. Testing

The page becomes testable in two layers. That's the main thing the move buys beyond readability.

| Layer | How | Examples |
|---|---|---|
| **State and rules** | Plain unit tests in `tests/Precept.Tests`, with the `Check` helper, no browser. The state classes and `WatchPlanner` take messages in and expose state out. | Replay then live gives no duplicates. `WatchPlanner` sends unwatches before watches and never goes over 48 thumbnails. A `401` on `/api/key` locks, a network error retries. Unknown `kind` is ignored. |
| **Components** | bUnit (a new test package, version in `Directory.Packages.props`). It renders a component in memory and inspects the markup. | A test name that contains `<script>` renders as text. The detail pane shows attempt headers. The run dialog builds the right `run` command. |
| **Wire contract** | Round-trip tests in `Precept.Tests`. | Every `UiMessage` serializes to the same JSON the anonymous objects produced. A captured `/ui` replay deserializes with no unknown kinds. |
| **End to end** | One Playwright smoke test (optional, not on CI at first). | Open the page with a key, see a run appear, open a test, see its log. |

The fixtures follow the repository's rule: the framework's own tests don't use Precept's assertions.

---

## 11. Migration plan

A page can't be half JavaScript and half Blazor on the same DOM: both would own the same socket and
render into the same elements. So the new page is built **beside** the old one and replaces it in a
single switch at the end.

- During the migration the Blazor page is served at **`/next/`**, with its own `<base href>`.
  `/` stays the JavaScript page, and it's the only one the tool opens.
- The JavaScript page is **frozen except for fixes**. New features wait for the Blazor page, or go
  into both if they can't wait.
- Each phase ends with its part of `/next/` matching `/` for the same run.

| Phase | Scope | Done when |
|---|---|---|
| **0. Spike** | The client project, packaging, CSP, key flow, connection, and one view: the test detail pane with a live log (`detail.js`). | Go/no-go (§11.1). |
| **1. Foundation** | `Shared` project and typed messages on the server, `HashRouter`, `Preferences`, theme, toasts, `RenderSchedule`, source-scanning security test. | The server sends typed records with unchanged JSON, and every server test passes. |
| **2. Live runs** | Run list, test list with filter, detail pane, logs, attachments, trace link. | Parity with `/#/live` for a finished and a running run. |
| **3. Live browser** | Frames, thumbnails, the full view, `WatchPlanner`, the Grid. | The page acceptance check (§7) passes. |
| **4. Projects** | Cards, folders and the folder picker, the test tree, the run dialog, output, the source view with "Open in". | Parity with `/#/projects`. |
| **5. Switch** | `/` serves the Blazor page, `/next/` is removed, the old `wwwroot/*.js` is deleted. | Docs updated (§12). |

### 11.1 Go/no-go after the spike

Continue only if all of these hold:

1. **Readability.** The owner reads the detail pane's components and state classes and finds them
   easier to change than `detail.js`. This is the reason for the move, so it comes first.
2. **Size.** The compressed download is at most 3 MB.
3. **Startup.** The page is interactive within 1.5 s of a cold load on a developer machine.
4. **Throughput.** The page keeps up with a stress-mode benchmark run with no backlog disconnect.
5. **Build.** `dotnet build Precept.slnx` and `eng/verify-packages.sh` pass with no new workload.

If readability or throughput fails, stop and keep the JavaScript page. The fallback plan is the
TypeScript option in §1.1, applied to the same structure as §5: the classes and components transfer.

---

## 12. Documentation to update at the switch

- `docs/superpowers/specs/2026-09-24-dashboard-implementation-spec.md`: the page row in §1
  ("Plain JS, no framework"), the static routes and CSP in §2.4, the key lifecycle in §6.4
  (`app.js takeKey` → `DashboardConnection`), §7.6 (`syncWatches` → `WatchPlanner`), and the test
  table in §11. The Russian copy alongside it too.
- `CLAUDE.md`: the dashboard bullet (`app.js takes ?key=…` and "the page writes text only through
  `textContent`"), and the command list if the dev loop changes.
- `docs/site/dashboard.md`: only if something visible changes. The goal is that nothing does.
- `eng/dashboard-benchmark.sh`: the new page row (§7).

---

## 13. Risks

| Risk | Effect | Mitigation |
|---|---|---|
| The page falls behind a large run | `MaxBacklog` disconnects it, and it replays again | Coalesced rendering, virtualized lists, sliced replay (§7). Measured in the spike. |
| First load feels slow | The tool opens to a spinner for a second | Fingerprinted `_framework` files cached as `immutable` after the first visit. The shell shows the header and "connecting…" while .NET loads. |
| The CSP has to loosen | `'wasm-unsafe-eval'` added | It only allows WebAssembly compilation. No `unsafe-eval`, no inline script, checked by a test (§8.1). |
| A trimmed build drops types that are only used through reflection | Messages fail to deserialize in Release only | Source-generated JSON. The end-to-end smoke test runs against a Release build. |
| Two pages during the migration | Features land in one and not the other | The JavaScript page is frozen except for fixes (§11). |
| Debugging WebAssembly | Harder than debugging server code | Most logic is in plain state classes, tested and debugged without a browser (§10). |

---

## 14. Spike results (phase 0)

Built on `feat/live-dashboard-blazor`. The Blazor page is served at `/next/` beside the JavaScript
page, which is unchanged.

### 14.1 What was built

The spike ported **Live runs** (run list, test list with status filter and search, detail pane with
failure, live log, artifact names and the live browser view) instead of the project detail pane
named in §11. Live runs exercises the questions the go/no-go turns on: typed run messages, message
throughput, frames and the key. The project detail pane depends on most of `projects.js`, so porting
it first would have meant porting Projects.

| Part | Where |
|---|---|
| Page, 1,850 lines, of which 89 JavaScript | `src/Precept.Dashboard.Client` |
| Shared records (`SessionView`, `SessionStatus`, `UiCommand`) | `src/Precept.Dashboard.Shared` |
| Serving `/next/` | `src/Precept.Dashboard/ClientAssets.cs`, and the `_PreceptEmbedClient` target in the tool's project file |
| Tests: state built from the server's real JSON, watch planning | `tests/Precept.Tests/DashboardClientStateTests.cs` |

### 14.2 Against the go/no-go (§11.1)

| # | Criterion | Result |
|---|---|---|
| 1 | Readability | **For the owner to judge.** Start with `State/RunsState.cs`, `State/WatchPlanner.cs`, `Components/TestDetail.razor` and `Components/TestRow.razor`, beside `apply()`, `syncWatches()`, `renderDetail()` and `row()` in `app.js`. |
| 2 | Size ≤ 3 MB compressed | **Met.** Release publish: 2.2 MB Brotli, 6.8 MB raw. The tool serves it raw, since compression gains nothing on loopback. The tool package grows to 3.55 MB. |
| 3 | Interactive within 1.5 s | **Borderline.** 1.4–1.7 s from navigation to "live" on a Release build. The files arrive in 55 ms, so the rest is the .NET runtime starting. The JavaScript page is effectively instant. Measured with the browser pane hidden, which can slow timers, so it may be pessimistic. |
| 4 | Throughput | **Met, and better than the JavaScript page.** See §14.3. |
| 5 | Build | **Met.** The solution builds with no workload. The full suite passes (927, plus 1 Unix-only skip). The tool packs. `eng/verify-packages.sh` was not run. A no-op build of the tool takes 3.9 s, because it republishes the client each time. |

### 14.3 Measurements

All on one Windows developer machine. Both pages were measured the same way against the same Debug
dashboard.

| Scenario | JavaScript page | Blazor page |
|---|---|---|
| Synthetic run flood: 2,000 tests, 50 lines each (14,002 messages, 100,000 lines) sent in 0.5 s. Time until the page shows every result | 13.2 s | **5.8 s** |
| Longest main-thread block during that flood | 262 ms | **100 ms** |
| Disconnects for falling behind (`MaxBacklog`) | 0 | 0 |
| Reload with about 30,000 stored messages: navigation until the big run is drawn | **2.1 s** | 3.3 s (about 1.5 s of it is .NET starting) |
| Benchmark suite, 8 headless browsers: frames shown per second (thumbnails and one full view) | 20.6 | 20.6 |
| Longest main-thread block while showing those frames | 15 ms | 16 ms |

The frame rate is identical because the run's stream modes set it, not the page. Frames reach the
screen without a .NET-side copy beyond one `byte[]` per frame.

Also checked by hand: the key is taken out of the address and stored; a restarted dashboard locks
the page; opening the new link in another tab unlocks the locked one without a reload; test output
containing markup (`<b>not markup</b>`) shows as text; the CSP with `'wasm-unsafe-eval'` produces no
console errors.

### 14.4 Where the build differs from this design

- **Interop uses `IJSRuntime`, not `[JSImport]` (§6).** One interop style for the whole page is
  easier to follow. In WebAssembly the calls are synchronous (`IJSInProcessObjectReference`), and a
  `byte[]` crosses as a `Uint8Array` without base64. Frames did not need anything faster.
- **`UiMessage` was in the client during the spike.** Phase 1 moved it to `Shared` (§15).
- **Razor components are always public.** So is every type used as a component parameter
  (`RunView`, `TestView`, `ConnectionState`, `SessionView`). Members that expose internal wire types,
  such as `TestView.Final`, are `internal`, which components in the same assembly can still read.
- **The tests reference the client under an alias.** The client compiles Core's `Outcomes.cs`, so
  `PreceptOutcome` exists twice for a project that references both. `Aliases="client"` on the
  reference in `Precept.Tests` keeps every existing use unambiguous.
- **Debug builds embed a publish too (§8).** Serving from disk in Debug was not needed: a no-op
  build costs 3.9 s, and one code path for Debug and Release is simpler.
- **The page keeps its DOM between redraws**, so focus and a text selection in the log survive
  without the JavaScript page's `data-key` focus restoring.

### 14.5 Not done in the spike

bUnit component tests, the source-scanning security test (§9), the reconnect banner, the Grid,
Projects, attachment thumbnails and the trace link, hash routing, the settings menu, virtualized
lists (not needed at 2,000 tests), and a Release end-to-end smoke test.

---

## 15. Phase 1 results

- **Typed messages on the server.** Every page message is a record in `Precept.Dashboard.Shared`
  (`UiMessage.cs`), and `UiMessages` builds those records instead of anonymous objects. The payload
  records they carry (`ProjectView`, `TestListing`, `TestSource`, `LaunchView` and the rest) moved to
  `Shared/Projects` with their namespace unchanged. `DashboardUiMessagesTests` recorded the exact
  JSON of every kind *before* the change, and still passes after it: the bytes did not change.
- **One kind stays outside `Shared`:** `message`, a run's own message, whose payload is Core's
  `DashboardMessage`. `Shared` cannot reference Core, since the page must not bring Core into the
  browser. The server splices it in as bytes, as before. The page declares `RunMessage` for it, and
  `PageMessages.Read` looks at `kind` first to pick between that and `Shared`'s list.
  `DashboardClientPageTests` checks that the page reads every kind the server sends as its own record.
- **`Shared`'s types are public**, because Razor components are, and a component parameter cannot
  be less visible than its component. Nothing in `Shared` is internal, so it needs no
  `InternalsVisibleTo`.
- **`HashRouter` and `Route`** read and write the JavaScript page's `#/…` forms, including the old
  `#/grid` link, which is rewritten in place. Blazor's `NavigateTo` ignores a change to the hash
  alone, so the router changes the hash through the browser and follows it through
  `NavigationManager.LocationChanged`. Projects and the Grid show a link to the same view on the
  JavaScript page until their phases.
- **`Preferences`** reads and writes the JavaScript page's storage names, so a choice made on either
  page carries over. It sits on `IPageStorage`, which `BrowserPage` implements and tests replace with
  a dictionary. `PageKey` uses it too.
- **Toasts** (`Feedback/Toasts.cs`, `ToastHost.razor`): two live regions, errors sticky, others gone
  after 5 s, and an action that returns false keeps its toast open. First use: "Copy path" on an
  artifact. **The connection banner** and `body.offline` follow the connection state, and command
  buttons are blocked while offline, as on the JavaScript page.
- **`DashboardClientSecurityTests`** scans the page's sources for anything that parses text as markup
  or runs it as code (`MarkupString`, `innerHTML`, `eval(` and the like), and checks that
  `index.html` has no inline script, style or event handler.
- **Checked in a browser:** tab links, Back, a route in the opening link (kept when the key is
  removed), the old Grid link, the banner and the offline state when the dashboard stops.

---

## 16. Phase 2 results

Live runs on `/next/` now matches `/#/live`, compared side by side on the same run: a failed test
retried once with four artifacts, a skipped test with a reason, and a test still running with a
growing log.

- **Artifacts** (`Attachments/`, not `Artifacts/`: `.gitignore` ignores any folder by that name, and on Windows in any case): `ArtifactInfo` classifies a file as a trace, image, video, text or
  anything else, and reads the attempt out of a retried test's description. That is plain C#, and
  `DashboardClientPageTests` covers it. `ArtifactFiles` fetches files in the browser with the key and
  hands the page a `blob:` URL, keeps up to 120 image thumbnails, and says in a toast why a file could
  not be read. `ArtifactTile`, `ArtifactViewer` and `CopyPathButton` are the old tiles, viewer and
  copy button. A text file is shown through Razor, so markup in it stays text (checked with
  `<b>not markup</b>` in a log file).
- **The trace tab** opens inside the click and is pointed at the viewer once its token arrives, as
  on the JavaScript page. Checked: the token is issued and Playwright's viewer loads from its own
  port.
- **`Dialog`** (`Feedback/Dialog.razor`) is the old `ui.dialog`: Esc, a click outside and Close
  all close it, Tab stays inside, and focus goes back to the button that opened it. A button that
  was disabled while its file loaded gets focus back before the viewer opens, as on the old page.
- **"from Projects · scope" on a run card**: `ProjectsState` remembers which launch became which
  run, and links a run to its project while the catalog lists the project. It forgets runs the
  dashboard no longer holds at the end of a replay.
- **Smaller parity items:** the ⚙ menu (editor choice and documentation link, closed by Esc or a
  click outside), the empty state's link to Projects, "The browser session ended." for a running
  test whose browser closed, and `/` to put the cursor in the search box.
- **One Razor pitfall found:** `class="keep-online@(...)"` reads as an email address, not an
  expression. Every conditional class is now written as one expression, `class="@(...)"`.

---

## 17. Phase 3 results

Live runs on `/next/` now has the Grid, so everything under `/#/live` is on the Blazor page.

- **`GridWall`** (`State/GridWall.cs`) is `grid.js`'s rules as plain C#. It decides which tiles are
  on the wall: running tests' browsers oldest first, then finished ones newest first, each for 10 s
  unless "Keep finished" holds it until its run ends. It filters by run and by the list's search.
  It picks the streams: a thumbnail for each running Chromium tile near the screen, up to 48, and
  the focused tile in full; tiles past the limit are marked. The page tells it what time it is and
  which tiles are near the screen, so all of this is tested without a browser
  (`DashboardClientStateTests`).
- **`WatchPlanner`** now only turns a wanted set into commands, unwatches first. The view on screen
  decides what is wanted: `ListWatches()` for the list, `GridWall.Watches` for the Grid, nothing
  for any other view or a hidden tab.
- **Tests keep their start and end times and every browser they opened**, because a finished test
  keeps its tile after its browser has closed.
- **Components** (`Grid/`): `GridControls` (run, tile size, keep finished, live count),
  `GridView`, `GridTileView` and `GridFocus` (one tile large with its log, modal, and "Open in
  results"). "Watch browsers N" appears on the list while browsers are open. Switching layout moves
  focus to the button that switches back.
- **Two things the page's policy decided.** Tile size was a style property set from script; it is
  now a `data-size` attribute with three rules in `page.css`, because Blazor writes a style
  attribute and the policy forbids those. A finished tile's fade needs a negative animation delay
  when the tile is drawn part-way through its 10 s, which `page.js` sets through the style object
  (the policy allows that). A tile that finishes on screen needs neither: its element survives, and
  the fade starts when its class changes.
- **Near-screen tiles** come from an IntersectionObserver in `page.js` that also picks up tiles
  Blazor adds later. A hidden page runs no layout, so the observer does not fire. That is correct,
  since a hidden page watches nothing, but it means the Grid can only be verified in a visible
  page, which is why the checks below run in headless Chromium.

### 17.1 The page check (§7)

`eng/dashboard-benchmark/PageCheck` opens a page's Grid in headless Chromium during a run of the
8-browser suite and reports frames shown per second, tiles streamed, the longest block of the
page's thread, reconnects, and the focused tile in full. It takes `blazor` or `javascript`, not a
path, because Git Bash on Windows rewrites an argument that looks like a path.
`eng/dashboard-benchmark.sh` runs it for both pages as informational rows at the end.

First results, same machine, same suite:

| Page | Grid frames/s | Tiles streamed | Longest block | Reconnects | Focused frames/s | Longest block |
|---|---|---|---|---|---|---|
| Blazor | 8.0 | 8/8 | 13 ms | 0 | 19.6 | 14 ms |
| JavaScript | 8.0 | 8/8 | 17 ms | 0 | 20.3 | 28 ms |

The Grid's 8 frames/s is eight thumbnails at the thumbnail mode's one frame a second each; the
focused tile's rate is the full mode's. Both are set by the run, and both pages show all of them.

---

## 18. Phase 4 results

Projects on `/next/` is the JavaScript page's `#/projects`, ported whole: the project cards, the
folder dialogs, the project page with its suites, tags, tests, run bar and output, and the detail
panel with the test's source and last run. `/next/` now has every view the JavaScript page has.

### 18.1 The rules, as classes (`Catalog/`)

| Class | Replaces | What it decides |
|---|---|---|
| `ProjectsState` (grown) | `projects.js`'s `state` | The catalog: projects, folders, listings, output (trimmed at 5,000 lines), launches, refusals. Messages only. |
| `ProjectRuns` | `projectRuns`, `latestRun`, `statusOf` | Which runs belong to a project (its launch, or the same project file) and a test's status in it, "stopped" included. |
| `TestGroups` | `groupsOf` | Suites and tags, their order, A to Z with numbers as numbers, and what a run of several rows is called. |
| `ProjectPage` | the rest of `projects.js` | The reader's choices, the run bar, pending clicks, launch toasts and "Open live run" waiting for its link, refresh, stop. |
| `TestDetail` | `detail.js` | The open test, its tab, the source request, debounced while ↑/↓ walks the list and asked again after a reconnect. |
| `FolderCatalog`, `AddFolderModel` | `folders.js` | The dialogs, the path field's suggestions and preview, adding, and "N projects added" once the first search ends. |
| `SourceHighlighter`, `EditorLinks`, `CatalogText` | `highlight.js`, `editor.js`, the wording helpers | Text-only tokens, "Open in" links, and how times and shares are written. |

`ProjectPage`, `TestDetail` and `FolderCatalog` send through `ICommandChannel`, which the
connection implements and `DashboardClientCatalogTests` replaces with a recorder. Those tests cover
grouping, highlighting, links, wording, output trimming, statuses, running (the command, the pending
button, the run bar's total, the toast), refusals, the detail panel, and the folder field.

### 18.2 What the page's policy and Blazor decided

- **Bars without style attributes.** The breakdown rows on a card and the progress bars were widths
  set from script. `Bar.razor` draws them as an SVG rect whose width is an attribute; `page.css`
  gives it the colours app.css gave the old `<i>`.
- **Script for what C# cannot do**, in `page.js`: resizing the suite list and the panel
  (`resizeSide`, `resizePanel`, which report the width back to `Preferences`), ↑/↓ between test
  rows, the folder field's keys, scrolling a tag's suite into view, opening the output drawer, and Esc
  for the panel. The dialogs' own Esc moved from the capturing to the bubbling phase, so the folder
  field's open suggestion list takes Esc first, as it did on the old page.
- **A component with no parameters is drawn once.** Blazor redraws a child only when its parameters
  change, so a component that reads state from a service and takes nothing stays as first drawn.
  `ProjectsGrid`, `LastRunView` and, from phase 3, `GridControls` did exactly that in the browser; each
  is now a `LiveComponent`. This is the pitfall to look for in every new component.
- **Ids the old CSS styles by.** `#test-search`, `#sessions`, `#project-search` and `#projects` are
  selectors in app.css, and the Blazor markup now carries them too (the first two were missing since
  phase 2: the Live runs search box was not 220 px wide).

### 18.3 Checked in a browser

Adding a folder (suggestions, Tab to take one, the preview's count, Enter to add, the toast once),
the project page's first listing (the building screen with its clock and last output line), 38 tests
in 6 suites, tags with a selected tag's suites beneath it, the detail panel's highlighted source and
"Open in VS Code", running a suite (the launch toast, the run bar's "Finished · 7 passed · 3 skipped",
every row's dot and time, the suite's dot), the Last run tab with the retried test's attempt headers,
Manage folders with Search again and Esc, and the remove confirmation. The same project on the
JavaScript page looks the same.

Not checked in a browser: dragging the resize handles (the pane was hidden, and drags need it on
screen), the narrow-screen sheet, Stop on a running launch, and "Open live run" clicked before the run
connects. Two things seen that are the server's, not the page's: build output in the SDK's Russian
console encoding arrives garbled, and a folder whose only project was already learned from a run
counts 0 projects.

---

## 19. Phase 5 results: the switch

`/` serves the Blazor page. `/next/` and the JavaScript page are gone.

- **Deleted:** `src/Precept.Dashboard/wwwroot` (ten scripts and the old `index.html`) and
  `ClientAssets.cs`. `app.css` and `theme.js` moved into the client, as `css/app.css` and
  `js/theme.js`, and `page.css` was folded into the end of `app.css`, so the page has one
  stylesheet. `theme.js` only applies the stored theme before the first paint now; switching it
  was already `page.js`'s `toggleTheme`.
- **One `StaticAssets`** serves every embedded `wwwroot/*` resource: the client's publish output and
  the two icons, with `/` as `index.html` and `/favicon.ico` as the PNG. It maps a route per file,
  not a catch-all, so a path that is not a file still needs the key and gets a 404 like any unknown
  route. `DashboardServer.PublicPaths` is down to `/runs`; the page's files are public through
  `StaticAssets.IsPublic`, which is exactly the embedded list.
- **Caching stays `no-store` everywhere (§8 said `immutable` for `_framework`).** The dashboard
  listens on a free port unless `--port` says otherwise, and a browser caches by origin, port
  included, so a cached runtime would almost never be found again.
- **Storage names, routes and preferences are unchanged**, so a key, a theme, an editor choice or a
  saved `#/…` link from before the switch still works. `#/grid` is still rewritten to `#/live/grid`.
- **Tests:** the page-shell tests check the runtime's loader instead of `app.js`, that every file
  the shell names is served without the key under the `'wasm-unsafe-eval'` policy, that the runtime's
  `.wasm` is served as `application/wasm`, and that a made-up `_framework` path needs the key. The
  shell no longer carries the locked message in its HTML: `LockedNotice.razor` draws it once .NET
  has loaded. `eng/verify-packages.sh` checks the packed tool the same way.
- **The benchmark's page check** takes `<port> <seconds>` and measures the one page.
- **JavaScript:** 396 lines (`page.js` 384, `theme.js` 12), down from 4,675 in the old `wwwroot`,
  above the 300 hoped for in §6. `page.js` holds what phase 4 added for resizing, keys and
  scrolling (§18.2).
- **Checked in a browser:** the keyed link at `/` loads, stores the key and takes it out of the
  address; a run appears live and finishes; the theme switch; `#/grid` lands on the Grid;
  Projects; no console errors. `/next/`, `/app.js` and `/projects.js` now answer 401 like any
  unknown path.

§12's first item, the implementation spec, is not in this repository, so there was nothing to
update there. `docs/site/dashboard.md` needed no change: nothing visible changed.
