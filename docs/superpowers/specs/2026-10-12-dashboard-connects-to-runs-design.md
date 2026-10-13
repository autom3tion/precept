# Precept dashboard — the dashboard connects to the run

Status: **implemented** (plans 1 to 4: the record, the pipe, the switch, history). The Windows and
Linux cells of section 9 are still not run. Date: 2026-10-12.

This is part 1 of turning `precept-dashboard` into a local hub for Precept test projects. It
reverses who connects to whom and makes runs last on disk. The later parts are named in section 2
so this one is designed with them in mind.

---

## 1. Why

Today every local test run looks for the dashboard: it checks `~/.precept/dashboard.json` every two
seconds, dials in with a token, and carries a `Dashboard:Enabled` setting. That is a lot of
machinery in every test project for a tool that is only ever local and never hosted.

The new direction: **a test project knows nothing about the dashboard.** A run leaves a record on
disk and holds an idle pipe. The dashboard owns the relationship: it knows the projects, starts
runs, finds runs in progress and connects to them, and keeps history.

The dashboard has not been released. It is not on `main` and not in the changelog, so nothing here
breaks a consumer.

## 2. Where this sits

The hub is too large for one spec. The parts, in order:

| Part | What it adds |
|---|---|
| **1. This document** | The dashboard connects to runs. Runs are saved. |
| 2. Hub shell | Navigation and project management. |
| 3. Azure DevOps | Pipelines and their results. See `2026-10-02-dashboard-azure-devops-pipelines-design.md`. |
| 4. ReportPortal | Its results, read locally. |
| 5. Analytics | Trends, flaky tests, statistics. |

Each later part gets its own spec. This part answers two open questions of the paused Azure DevOps
spec: whether local runs are persisted (question 5: yes, section 6.3) and how a CI run's results
can be found (question 6: the run record is written on build agents too, section 5.1).

## 3. Decisions

1. **A run started from a terminal or an IDE is followed live too**, because the run listens and
   the dashboard connects. The run never looks for a dashboard.
2. **A project appears in the dashboard only when its folder is added.** The "learned from a run"
   card goes away. A run writes nothing per-user.
3. **The dashboard keeps its own copy of results**, for 90 days by default. Screenshots, videos and
   traces stay where the run wrote them and are linked by path.
4. **The dashboard starts runs from the command line, as it does today**, and follows every run
   over the run's pipe. Considered and set aside:
   - *Driving the run through the test platform's client protocol* (`--server --client-port`, what
     Visual Studio uses). A probe on 2026-10-12 showed it works against `Precept.Tests`: discovery
     of all 964 tests and a run of two, with results streamed. It carries no live log, retry
     attempts or browser frames, so the Precept channel is needed anyway, and `TestLister` and
     `RunLauncher` would be rewritten for gains the page barely shows. It stays available later
     for a graceful cancel.
   - *The platform protocol alone.* Loses the live log, attempts and the browser view.
   - *Attaching through the .NET runtime's diagnostics pipe.* Carries status and log lines but not
     frames or watch commands.
5. **Two command line options are renamed.** Neither was released.
   - `--precept-list-json` becomes `--precept-list-tests-json`.
   - `--precept-tests` becomes `--precept-tests-file`.

   Both keep the `precept-` prefix: the platform refuses to start when two options share a name, so
   an unprefixed option could break every project on a platform upgrade.
6. **No setting for the record or the pipe.** One is added only when someone has a real reason.

## 4. The overall shape

```
test run (any: terminal, IDE, dashboard-launched)
  ├─ writes a run record on disk, beside the built app
  └─ holds an idle per-user pipe, named in that record
                    ▲
                    │ the dashboard connects when it sees a record "running"
                    │
precept-dashboard
  ├─ run watcher   watches the run folders of the projects on its list
  ├─ run client    connects to a run's pipe: snapshot, events, logs, frames
  ├─ run store     its own copy of results, 90 days, under ~/.precept
  └─ launcher      builds and starts runs from the command line, as today
```

What goes away:

- On the run side: the two-second poll for `dashboard.json` (`DashboardLocator`), the dial-in, the
  token, `PreceptDashboardSettings` and `Dashboard:Enabled`, `PRECEPT_DASHBOARD_LAUNCH`
  (`RunOrigin`), and the three-second waits a launched run made to connect.
- On the dashboard side: the `/runs` endpoint (`RunEndpoint`, `RunLink`) and the "learned from a
  run" card.

What stays:

- The messages in `DashboardMessages.cs` (snapshot, test starting and finished, log batches, live
  sessions, watch and unwatch, stream started and ended, frames) and the protocol version check.
  They move from a WebSocket to the pipe. `HelloMessage` loses `Token` and `LaunchId`.
- The page, its key, the project catalog, the lister, the launcher and the trace viewer.
- `dashboard.json`, for the dashboard's own use only: a second start finds the first and prints its
  link.

## 5. The run side

### 5.1 The run record

**Where.** `PreceptRuns/<run id>/` in the build output folder, beside the built app. The location
is fixed, so the dashboard finds it from what MSBuild already says about a project, without loading
the project's settings.

**`run.json`** is the header:

- record format version;
- run id, process id, pipe name;
- Precept version, project path, assembly, environment;
- test count, parallelism, start time;
- the run's artifact directory;
- state: `running`, then `finished` with the end time and the passed, failed, skipped and
  inconclusive counts.

It is written at the start and rewritten at the end. Each write goes to a temporary file that is
then renamed over the old one, so a reader never sees half a file.

**`results.jsonl`** has one line per finished test, appended and flushed as each test finishes:

- id, display name, class, suite, tags;
- outcome, start, end, duration;
- attempts and maximum attempts, skip reason;
- failure (type, message, stack trace);
- the log, merged across attempts as the result carries it today;
- artifact paths with their descriptions.

A run that crashes still leaves every result it got to.

**Limits.** The caps the live feed has today apply: 5,000 log lines and 256,000 characters per
test, 4,000 characters per line, 16,000 characters per failure field.

**Off the test path.** Results go through a bounded queue to one writer task, the way reporting
works. A test never waits for the disk. If a write fails, the run prints one warning and stops
writing the record. The tests carry on.

**Housekeeping.** At start a run deletes all but the newest 20 record folders in its output folder.

**When.** On every run request, build agents included. Not for `--list-tests` or a discovery
request: the writer is created where the reporting pipeline is, on the first run request.

### 5.2 The pipe

**What.** One named pipe per run, with a short random name (see the findings in section 9), opened with .NET's current-user-only
option. That is a Windows named pipe or a Unix domain socket from one piece of code. Section 9
lists what has to be proven about it first.

**Conversation.**

1. Something connects.
2. The run sends `hello` with its protocol version and the run's facts.
3. The dashboard answers `welcome`, or `rejected` on a version mismatch.
4. The run sends a snapshot of the run so far, then live events.
5. `watch` and `unwatch` come back the other way and start or stop frame sources, as today.

**One connection at a time.** If the dashboard disconnects or restarts, the run goes back to
listening. The next connection gets a fresh snapshot.

**Cost when nobody connects.** One idle listener. No log batching and no frame capture.

**A slow dashboard.** Unchanged: the run drops events instead of slowing down and says how many.

**At the end.** The run sends `runFinished`, allows up to two seconds for it to go out, and closes
the pipe. It never waits for a dashboard to appear.

**When not.** No pipe when `IsContinuousIntegration` is true, and none for listing or discovery.

### 5.3 Code

- `DashboardFeed` keeps its job as the source of events and loses its locate-and-connect loop. It
  serves whatever the pipe listener hands it.
- `IDashboardTransport` stays as the seam; its implementation becomes the pipe.
- New: a record writer and a pipe listener under `Precept.TestPlatform`.
- Removed: `DashboardLocator`, `RunOrigin`, `PreceptDashboardSettings`, and the run's reading of
  `DashboardAddress`.
- The protocol records stay internal in `Precept.Core`, shared by `InternalsVisibleTo`. The record
  format's types join them, so the writer and the reader share one definition.

## 6. The dashboard side

### 6.1 Run watcher

**Where it looks.** For each project on the list: the output folder MSBuild names for it, plus any
`PreceptRuns` folder under the project's `bin`. That covers a Release run or another target
framework started from a terminal.

**How.** The operating system's file notifications, with a rescan every two seconds, because file
notifications get lost.

*As built:* a scan every two seconds, and every tenth of a second for half a minute after the
dashboard starts a run. File notifications were not needed and are not used.

**What it does with a record.**

| The record | The watcher |
|---|---|
| `running`, process alive | Connects to the pipe. |
| `running`, process gone or pipe refuses | Marks the run "ended without finishing" and imports the results it wrote. |
| `finished`, not in the store | Imports it. |
| `finished`, already in the store | Nothing. |

**Limit.** A project that redirects its output outside `bin` is seen only in the configuration
MSBuild reports by default.

### 6.2 Run client

- It feeds the same in-memory session (`SessionStore`) the page reads today, so the live part of
  the page does not change.
- **A launched run.** `RunLauncher` hands the watcher the process id it started. The watcher checks
  for that record ten times a second until it appears, so the page follows from the first test.
  The launch is matched to the run by process id.
- **Joining late is complete.** Tests that finished before the dashboard connected are read from
  `results.jsonl`, logs included.

### 6.3 Run store

- **What.** One SQLite file, `~/.precept/dashboard.db`, readable only by the user.
  `Microsoft.Data.Sqlite` is already in `Directory.Packages.props`.
- **Holds.** Runs, test results with failure and log, and artifact paths. A run belongs to a
  project by its project file path.
- **Retention.** 90 days by default. Pruned at start and once a day. Adjustable in the page's
  settings.
- **Replaces.** The last 20 runs in memory, and the `LastRun` summary in `dashboard-projects.json`.

### 6.4 The page

- **Live runs becomes Runs.** Running runs at the top. History from the store below, filterable by
  project. A past run opens in the same detail view as a live one.
- **Project cards and a test's Last run tab** read from the store, so they survive a restart.
- **Artifacts.** A file opens if the run reported its path and the file still exists. Otherwise the
  tile says the file is no longer on disk and offers the path.
- **Gone.** The "learned from a run" label.
- **A project on an already released Precept** writes no record and opens no pipe. The dashboard
  still lists and launches it and shows its console output, with no results. The page says to
  update Precept.

Hub navigation, trends and charts are not in this part.

## 7. Failure cases

| Case | What happens |
|---|---|
| The run crashes | `run.json` still says `running` and the process is gone. The run is marked "ended without finishing", with the results it wrote. |
| The dashboard closes mid-run | The run goes back to listening. At its next start the dashboard reconnects, or imports the finished record. |
| Two runs of one project at once | Each has its own run id, folder and pipe. Both are followed. |
| The process id was reused | The pipe name contains the run id, so the connect fails and the run counts as crashed. |
| Protocol mismatch | The dashboard refuses the live connection, says which side to update, and imports the record when the run ends. |
| The record format is newer than the dashboard | The run is listed as "written by a newer Precept" and not imported. |
| A half-written last line in `results.jsonl` | It is skipped. The rest is imported. |
| The store cannot be opened | The dashboard starts with live runs only and says why. A damaged file is kept as `.bak`. |
| A build agent | A record, no pipe. Nothing reads it until the Azure DevOps part does. |

## 8. Security

- **The pipe** accepts only the current user. It carries what the token-protected socket carries
  today: logs and browser frames.
- **The record** has ordinary file permissions, like the TRX and artifacts beside it, and holds
  nothing they do not.
- **The store** is owner-only, like the other files in `~/.precept`.
- **The page** is unchanged: the key, the trace viewer on its own port.
- **A record is input from a project folder.** It is parsed with size limits and rendered as text.
  An artifact is served only if its path was reported by a run and lies inside the artifact
  directory that run's header names. This is no wider than what the dashboard already does with
  that folder: it builds and runs the project's code, which is why the docs say to add only folders
  you trust.

## 9. Spike, before anything else

One throwaway probe on macOS and Windows of two things not yet verified:

1. A current-user-only pipe refuses another account on both systems.
2. What a crashed run leaves behind on a Unix machine, and whether the next run or the dashboard
   has to clean it up.

If the pipe fails either, the fallback is a loopback port with a token written into `run.json`.
Nothing else in this design changes.

### Findings

Probed on 2026-10-12 with the .NET SDK 10.0.400, on macOS. Windows has not been run yet.

| Question | macOS | Windows |
|---|---|---|
| Same account connects, and again after a disconnect | Yes, three times in a row against one listener. | not run |
| Another account is refused | Yes. A client run as `nobody` against a live listener gave `TimeoutException`, while the same client run as the owner connected. What stopped it is the per-user temp folder (mode `0700`), which holds the socket file. .NET's own current-user check was therefore never reached, and stays untested. | not run |
| A crashed run leaves a socket file | Yes: `CoreFxPipe_<name>` stays in the temp folder. A listener ended with `kill` leaves it too. | not applicable |
| A client against a dead run fails quickly | No. It retries until its connect timeout runs out, then throws `TimeoutException`. | not run |
| A new server can reuse a crashed run's name | Yes. | not run |
| What a run writes just before closing still arrives | Yes. A client that started reading 1.5 seconds after the listener wrote one line and exited still read it. | not run, with or without the drain |

Three things plan 2 has to take from this:

1. **`precept-run-<run id>` is too long.** .NET puts the socket at `<temp>/CoreFxPipe_<name>` and
   macOS allows 104 characters for that path. The per-user temp folder is 49 characters, so a name
   with a 32-character run id makes 104 and the listener throws `ArgumentOutOfRangeException`. The
   pipe name must be short, for example `precept-` and 16 hexadecimal characters (84 in all), and a
   listener that still cannot be opened must cost the run one warning, not a failure. The record
   already names its pipe in `run.json`, so nothing derives the name from the run id.
2. **The dashboard checks the process before it connects, and connects with a short timeout.** A
   connect to a dead run does not fail by itself.
3. **Socket files are left behind.** A run deletes its own when it ends. A crashed run's stays until
   the system clears the temp folder; the dashboard may delete the file of a record it has marked
   "ended without finishing".

4. **Linux is a different case from macOS.** There the temp folder is shared (`/tmp`), so only
   .NET's current-user check stands between another account and the pipe. That check has not been
   exercised by this probe on any system.

Decision: the pipe as designed, with a short name. Confirmed on macOS. **Provisional** for Windows
and Linux until the probe has been run there: Linux has no column yet because it was not run (no
Docker on the machine that ran the others), and it is the system where another account can only be
kept out by .NET's own check.

## 10. Testing

- **Run side.** The record writer and the pipe listener are tested through the transport seam, with
  a real pipe in a few end-to-end cases. Each rule is asserted in both directions: a pipe on a local
  run; none on a build agent or when listing. The tests state `IsContinuousIntegration` themselves.
- **Dashboard side.** The watcher is tested against throwaway directories with hand-written
  records, the way the MCP checks are. The store is tested against a temporary database file. The
  crash, process id reuse and half-line cases each get a test.
- **Acceptance.** `eng/dashboard-benchmark.sh` is rerun, since the transport under it changes.
- The framework's own tests keep using `Check`, not Precept's assertions.

## 11. Documentation

- `docs/site/dashboard.md` is rewritten around the new model. "Switch it off for a project", "What
  it costs a run" and "When a run does not appear" shrink or go.
- `Dashboard` leaves the settings schema and reference (`eng/schema.sh`). The environment variables
  page loses its entries.
- `docs/site/filtering.md` gets the two renamed options.
- The published skills and the dashboard paragraphs of `.claude/CLAUDE.md` are updated in the same
  pull request.
- `2026-10-02-dashboard-azure-devops-pipelines-design.md` gets a note that its open questions 5 and
  6 are answered here.

## 12. Order of work

1. The spike (section 9).
2. The run record and the two renames.
3. The pipe, replacing the dial-in.
4. The watcher and run client, then removal of the old endpoint.
5. The store, and the Runs tab reading history.
6. Documentation.
