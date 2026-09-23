# Dashboard projects: design

Status: Built on feat/live-dashboard. Date: 2026-09-23. It builds on the live dashboard (`2026-09-22-live-dashboard-design.md`, phases 1–2).

## Summary

The dashboard gains a **Projects** tab: every Precept test project on this machine, as a grid of cards. Opening a card shows the project full screen, with its suites and tests. From there you can run one test, a suite, or all of them, in an environment you pick. The run starts on this machine, and its tests turn green or red in place as it goes.

The existing live view moves to a **Live runs** tab and keeps working as it does today. A run started from the Projects tab shows up there too.

The goal is one place to find, inspect and run local test projects, without switching to a terminal.

## Goals

- **See every project.** Every Precept project in the folders you choose appears, together with any project that has run while the dashboard was open.
- **Read each project at a glance:** its Precept version, the environment a run would use, its tests, and its last result.
- **Start a run with one click:** one test, one suite, or all tests, in any environment the project defines.
- **Follow the run in place:** live status per test, a Stop button, and the build and run output.
- **Stay safe.** Other websites, and other users on the same machine, cannot start anything.

## Non-goals

- **Remote machines.** The dashboard stays on loopback.
- **Editing a project.** No settings edits, no adding tests, no changing files.
- **Debugging.** Attaching a debugger is the IDE's job.
- **History beyond the last run.** TRX files and the artifact folders are the record.
- **Picking a build configuration or target framework.** Builds are Debug, and the first target framework is used.
- **Watching the file system.** Projects are refreshed at startup, on demand, and when a card is opened.

## Decisions

| Question | Decision |
|---|---|
| Finding projects | Folders you add, plus projects learned from runs. |
| Finding tests | Build the project and ask it, with a new `--precept-list-json` option. |
| Environment | Show the one a run would use, and let you pick another for one launch. |
| After pressing Run | Stay in the project view; tests update in place; a link opens the run in Live runs. |
| Runs at once | One per project. Different projects can run at the same time. |
| Navigation | Tabs in the top bar: **Projects** and **Live runs**. |
| Project view | Full screen: suites on the left, the selected suite's tests on the right. |
| Architecture | The dashboard does it itself, reusing the MCP server's project-reading code through a shared library. |

## Components

```
┌──────────── precept-dashboard (one process) ─────────────┐
│  Page (tabs: Projects | Live runs)                        │
│     ↕ /ui socket (commands: scan, open, run, stop)        │
│  ProjectCatalog  ──uses──▶  Precept.Tooling (shared lib)  │
│   • folders + learned projects, saved to disk             │
│   • inspect: version, environments (MSBuild)              │
│  TestLister: dotnet build → app --precept-list-json       │
│  RunLauncher: starts the built app, one per project,      │
│               captures output, Stop kills the process     │
│  (existing) RunEndpoint ◀── the launched run connects ────┤
└───────────────────────────────────────────────────────────┘
```

### 1. `Precept.Tooling` (a new library, not packaged)

- **What moves into it.** The project-reading code now in `src/Precept.Mcp/Projects`: `ProjectContext`, `ProjectEvaluation`, `MsBuildEvaluator`, `EnvironmentResolution` and `PreceptVersions`, plus whatever those need.
- **Who uses it.** `Precept.Mcp` and `Precept.Dashboard` both reference it. Each tool package carries its dll. The project is `IsPackable=false`, and each tool package includes the referenced dll the way a `PackAsTool` project includes any project reference.
- **Behaviour.** The move changes no behaviour. The MCP server's existing tests keep passing, pointed at the new namespace.
- **`MsBuildEvaluator` gains two properties:** `TargetPath` and `TargetFramework(s)`, which the lister needs.

### 2. Runner additions (`Precept.TestPlatform`)

- **`--precept-list-json <file>`.** It runs discovery exactly as `--list-tests` does, with the `Filter` section applied, and writes the file. Then it exits 0 without running anything:

  ```json
  {
    "preceptVersion": "0.13.0",
    "tests": [
      { "id": "…", "name": "Paying with a saved card", "suite": "Checkout", "className": "Acme.Checkout.CheckoutFeature",
        "tags": ["smoke"], "file": "Features/Checkout.feature", "line": 12, "maxAttempts": 3 }
    ]
  }
  ```

- **`--precept-tests <file>`.** It selects exactly the tests whose IDs are listed in the file, one per line. It combines with `--precept-filter` as an AND. An ID can contain spaces and parentheses, which the filter language cannot express. An ID that matches nothing is ignored.
- **`hello` gains two fields.** Both are new, and older peers ignore them, so `DashboardProtocol.Version` stays 1.
  - **`projectPath`.** The project file this run was built from. It comes from a runtime config property, `Precept.ProjectPath`, which `build/Precept.TestPlatform.targets` writes from `$(MSBuildProjectFullPath)` the same way it writes `Precept.Environment`. When that property is missing, for example in a project that references Precept's source projects, the run walks up from its own assembly's folder to the nearest single `*.csproj`.
  - **`launchId`.** The value of the `PRECEPT_DASHBOARD_LAUNCH` environment variable, or empty.

### 3. `ProjectCatalog` (dashboard)

- **Where it is saved.** In `~/.precept/dashboard-projects.json`, with owner-only permissions:
  - the folders you added;
  - the projects it knows, each with its ID (a hash of the full path), its path, whether it was found in a folder or learned from a run, and whether you removed it;
  - each project's last run summary: passed, failed, skipped, and when.
- **What counts as a candidate.** A `*.csproj` whose text mentions `Precept.TestPlatform`, as a `PackageReference` or a `ProjectReference`. MSBuild then confirms it.
- **Scanning.**
  - When: at startup, when a folder is added, and on Refresh.
  - Skipped: `bin`, `obj`, `.git`, `node_modules` and hidden folders.
  - At most 8 levels deep, and at most 500 candidates per folder. Past that the scan stops, with a note.
- **Learned projects.** A run whose `hello` carries a `projectPath` adds the project at once, marked "learned from a run".
- **Inspection.** MSBuild evaluation runs through `Precept.Tooling`, two projects at a time, in the background. It reads:
  - the name and path;
  - the Precept version: the evaluated `Precept.*` package version, or "source" for a project reference;
  - the default environment, in Precept's own order: `PRECEPT_ENVIRONMENT`, `DOTNET_ENVIRONMENT`, the `PreceptEnvironment` property, `"Environment"` in `precept.json`, then `local`;
  - the available environments, from `precept.json` and each `precept.{env}.json`.
- **Caching.** Results are kept until the project file, the nearest `Directory.Build.props` or `Directory.Packages.props`, or any `precept*.json` changes. Change is detected by timestamps on the next refresh or open.
- **Removing.** A removed card stays hidden across scans. A project whose file is gone is dropped at the next refresh.

### 4. `TestLister` (dashboard)

It runs when a project is opened and its cached list is stale, and on Refresh:
1. `dotnet build <project>` (Debug). Its output goes to the project's Output.
2. `dotnet <TargetPath> --precept-list-json <temp file>`. With several target frameworks, the first one is used, and the view says so.
3. **Fallback.** If the option is rejected by an older Precept, it runs `--list-tests` and uses the names only, all in one suite, with the note "update Precept for suites and tags".
4. **Cache.** The list is kept until any file under the project folder, outside `bin` and `obj`, has a newer timestamp than the list.
5. **A failed build** keeps the last good list, marked "from the last successful build".
6. **Time limits.** 10 minutes for the build and 2 minutes for the listing. Past either, it is cancelled with a reason.

### 5. `RunLauncher` (dashboard)

- **One run per project.** Different projects can run at once.
- **A run:**
  1. Build first. It is incremental, so it takes about a second when nothing changed.
  2. Start `dotnet <TargetPath>` in the project folder, with:
     - `--precept-environment <env>` when you picked one other than the default;
     - `--precept-filter "class:<ClassName>"` for a suite, or `--precept-tests <temp file>` for one test;
     - `--results-directory <project>/TestResults`;
     - the environment variables `PRECEPT_DASHBOARD_LAUNCH=<launch id>` and `PRECEPT_DASHBOARD_FILE=<this dashboard's address file>`.
- **Output.** Everything printed is captured into a buffer of 5,000 lines for the Output panel.
- **Stop** ends the process tree, browsers included (`Kill(entireProcessTree: true)`).
- **When the dashboard exits,** the runs it started are stopped, and the console says so. Runs started elsewhere are never touched.
- **Linking the run.** When a run connects with a matching `launchId`, the project view follows that run's messages. Test IDs from the listing match the run's test IDs. When it finishes, its counts become the project's last run summary.

## UI

- **Tabs.** Two tabs in the top bar: **Projects** and **Live runs**, the second with a count of running runs. The address follows the view (`#/projects`, `#/projects/<id>`, `#/live`), so back, reload and bookmarks work. The dashboard opens on Projects. It opens on Live runs when you have no projects yet but a run is streaming.
- **The Projects tab.**
  - **Toolbar:** search by name or path, **+ Folder**, and **Refresh**, with the watched folders listed, each with a remove button.
  - **Cards:** name, shortened path, a Precept version chip, a default environment chip, and the last run ("142 passed · 3 failed · 2 h ago", or "never run here").
  - **Card state:** a thin progress line while inspecting; "running 37/210" during a run; a red note when the project cannot be read.
  - **Empty state:** one sentence, a **+ Folder** button, and a note that projects you run appear by themselves.
- **The project view (full screen).**
  - **Header:** ← Projects, the name, the version, the environment picker (it starts on the default, marked "default"), a test filter, and **Run all** or **Stop**.
  - **Left:** the suites, each with a status dot (the worst result of its tests), a count, and ▶ on hover.
  - **Right:** the selected suite's tests. Each shows a status dot, the name, tags, "retries n", the duration, and ▶ on hover, or ■ while it runs. A test that ran links to its log in Live runs.
  - **Bottom:** the Output panel, folded to one line. It opens by itself on a build failure, or on a non-zero exit that was not caused by failed tests.
  - **Filter:** it matches test names across all suites, and the suite list narrows to the suites that match.
- **Narrow screens.** Under 900 px, cards stack in one column, the suite list becomes a dropdown, and the header wraps.
- **Unchanged from the live view:** the same colour tokens, dark mode, real buttons, focus kept across updates, and every test-provided string written with `textContent`.

## Security

The dashboard now builds and runs code as the user, so the page needs a key.
- **The key.** The dashboard makes a random key at startup and prints `http://127.0.0.1:<port>/?key=<key>`. The page reads the key from its address, keeps it in `localStorage` (scoped to the origin, port included) and removes it from the address. It is never a cookie: cookies ignore the port, so one would be sent to every other service on 127.0.0.1.
- **Where it is required.** The page shell is public. `/ui` requires the key as `?key=` on the socket address, and every `/api` endpoint as an `X-Precept-Key` header. Keys are compared in constant time. Without a key, or with one the dashboard refuses (it restarted with a new key), the page shows only "Open the link `precept-dashboard` printed."
- **Opening the browser.** The key never goes on a command line, where other accounts can read it. The dashboard writes an owner-only `dashboard-open.html` beside the address file, which forwards to the keyed link, and opens that file instead. It is deleted on shutdown.
- **The printed address** includes the key. A second `precept-dashboard` that finds one already running prints the running one's full address, key included. For that, the key is stored in `dashboard.json` next to the run token, and the file stays owner-only.
- **Existing protections stay:** the Host allow-list, the Origin check on `/ui`, and the run token on `/runs`.
- **Commands carry no paths or command lines,** except **+ Folder**.
  - A run names a project ID from the catalog, and a suite's class name or test IDs from that project's listing.
  - The environment must be one of that project's environments.
  - The server builds every argument itself.
- **Adding a folder evaluates its projects.** Finding candidates reads files only, but each candidate is then evaluated by MSBuild (`dotnet msbuild -getProperty`), which runs the project's props and property functions. Add only folders you trust. A build or a run happens only when a project is opened or a run is started. An evaluation is limited to 2 minutes.
- **Only test apps are listed.** A candidate that is not an `Exe`, or that sets `IsTestingPlatformApplication` to `false`, is dropped without a card. An unrestored project is kept until a restore can tell.

## Errors

| Case | Behaviour |
|---|---|
| MSBuild cannot evaluate a project | The card shows a red note with the first line of the error. Hovering shows the rest. |
| The build fails | The Output panel opens with the errors. The last good test list stays, marked. |
| Precept is too old for `--precept-list-json` | Names only, with "update Precept for suites and tags". |
| A launched run never connects (an old Precept, or `Dashboard:Enabled` false) | No live status. The Output panel shows everything, and the view says why. |
| The project folder was deleted | The card goes at the next refresh. A running launch is stopped. |
| The build or listing times out | Cancelled, and the reason is shown in Output. |
| The catalog file is unreadable | The dashboard starts with an empty catalog and says so once. The broken file is kept as `dashboard-projects.json.bak`. |

## Performance

- **A run from a terminal** costs exactly what it does today. The only additions are two strings in `hello`.
- **The catalog** works only at startup, on **+ Folder**, on Refresh, and when a card is opened. MSBuild evaluation is limited to two at a time.
- **Nothing polls** while the Projects tab is idle.

## Testing

- **The moved project code** keeps the MCP server's existing tests, updated for the new namespace.
- **`--precept-list-json` and `--precept-tests`** are tested in `tests/Precept.Tests` against fixture tests, the way the runner's other options are.
- **`hello`:** `projectPath`, from the runtime property and from the walk-up; and `launchId`, from the variable.
- **`ProjectCatalog`**, against temporary folders and a fake evaluator:
  - candidate detection and skipped folders;
  - the depth and count limits;
  - learned projects;
  - removal that survives a rescan;
  - an unreadable catalog file.
- **`TestLister` and `RunLauncher`** go through a small process interface (`IProcessRunner`). Unit tests fake it. One test starts a real short-lived process to check output capture and killing the process tree.
- **The page key:** `/ui` and `/api` refuse a request without the key or with a wrong one, and accept the right one; the shell sets no cookie; the browser is opened on the owner-only file, never the keyed link.
- **The page** is checked by hand in a real dashboard against a real Precept project: scan, open, run one test, run a suite, run all, stop.
- Tests use the `Check` helper, as the rest of the suite does.

## Delivery

On `feat/live-dashboard`, in four steps. Each step is usable on its own:
1. **Groundwork.** `Precept.Tooling`, `--precept-list-json`, `--precept-tests`, `projectPath` and `launchId` in `hello`, and the page key.
2. **Tabs and the Projects grid.** Read-only: scanning, learning from runs, cards.
3. **The project view.** Listing, suites, filter, environment picker.
4. **Running.** Run and Stop, live status, Output.

Phase 3 of the live view (Firefox and WebKit, `2026-09-23-live-dashboard-phase-3.md`) is independent of this work and stays parked.

## Documentation

- **`docs/site/dashboard.md`** gets a "Projects" section: adding folders, what a card shows, opening a project, running, stopping, and the environment picker. It also gets the page key in its Security section.
- **`docs/site/running.md`** gets `--precept-list-json` and `--precept-tests`.
- **The `precept-running` skill** gets one paragraph on running tests from the dashboard.
- **`.claude/CLAUDE.md`** gets `Precept.Tooling` and why it exists, and the run-linking rule (`launchId`).
