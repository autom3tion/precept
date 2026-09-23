# Watching a run

`precept-dashboard` is a page on your own machine that shows local test runs as they happen. You can
run a large suite headless and still follow which tests are running, what they log, and the
Chromium page a test drives. It can also start runs for you.

The page has two tabs:

- **Projects** lists the test projects on your machine. From there you run a test, a suite or a
  whole project. See [Projects](#projects).
- **Live runs** shows each run's tests as they start and finish, their outcome and retries, and each
  test's log as it is written. See [What you see](#what-you-see).

## Install it

It is a .NET tool, installed once per machine:

```bash
dotnet tool install --global Precept.Dashboard
```

A team that wants everyone on the same version can pin it in a tool manifest instead:

```bash
dotnet new tool-manifest
dotnet tool install Precept.Dashboard
```

Then start it with `dotnet precept-dashboard`.

## Start it

```bash
precept-dashboard
```

It prints a link and opens it in your browser. The link carries a key, like
`http://127.0.0.1:5123/?key=…`. The page works only with that key. If an editor opens instead of
a browser, open the printed link yourself: the dashboard opens it through a small `.html` file, so
whatever handles `.html` files gets it. Leave the dashboard running, then
run your tests as usual. Your test project needs no changes: a local run looks for the dashboard and
connects to it.

The sun and moon button in the top bar switches between light and dark. Your choice is remembered
in this browser.

The dashboard answers only to the host and port in the link. It refuses any other hostname for the
same machine.

A run that starts before the dashboard does is picked up within two seconds, and the page shows
what that run has done so far. Logs of tests that finished before it joined are not shown; the
TRX report has them.

| Option | What it does |
| --- | --- |
| `--port <n>` | Listen on this port instead of a free one. |
| `--no-browser` | Do not open the page. |
| `--version` | Print the version. |

Starting it a second time prints the link of the one already running, key included. Use it to open
the page in another browser, or after you restart yours.

## What you see

The **Live runs** tab shows every local run, whether you started it from a terminal, an IDE or the
Projects tab.

- **Runs.** One row per test run, with its environment and live counts. The dashboard keeps the last
  20 runs while it is open. Closing it forgets them.
- **Tests.** Running tests at the top, with their latest log line. Finished tests grouped by class.
  A retried test shows which attempt it is on.
- **Detail.** The selected test's log, live while it runs. Its failure and stack trace. The paths of
  its artifacts, with a button to copy each one.
- **Browsers.** A running test that drives Chromium shows a small live picture of its page. Open the
  test to watch it at full size. A test with several browser sessions gets a tab for each. Firefox
  and WebKit are not shown yet.

## Projects

The **Projects** tab lists the Precept test projects on your machine as cards. Open one to see its
suites and tests, and run them without a terminal.

### Adding projects

- **Add a folder.** Type a folder's path and press **+ Folder**. `~` and `~/…` work. The dashboard
  finds the test projects in that folder and its subfolders.
- **Run a project.** A project you run while the dashboard is open is added by itself. Its card
  says "learned from a run". This needs a Precept version that tells the dashboard where the
  project lives. An older one still shows its runs under **Live runs**.

Adding a folder asks MSBuild to evaluate each project it finds, and that runs the project's own
MSBuild files. Add only folders you trust. Nothing is built or run until you open a project or press
**Run**. An evaluation that takes longer than 2 minutes is stopped, and the card shows why.

Projects that are not test apps are left out without a note: libraries, and executables that set
`IsTestingPlatformApplication` to `false`. A project that has not been restored yet is listed until
a restore shows what it is.

The search skips `bin`, `obj`, `.git`, `node_modules` and hidden folders, goes 8 levels deep, and
stops after 500 projects in one folder.

To take a project off the list, press **⋯** on its card. It stays hidden when the folder is searched
again. Adding its folder again brings it back. To stop watching a folder, press **×** on its chip.
Its projects leave the list too, unless another folder you added still holds them. When a project
leaves the list, or its project file is deleted, a run the dashboard started for it is stopped.

### What a card shows

| Part | What it shows |
| --- | --- |
| Name and path | The project and its folder. |
| `Precept x.y.z` | The Precept version the project uses. |
| Environment | The project's default environment. |
| Last run | Passed, failed and skipped counts and when, or "never run here". |
| `building…`, `running n/m` | A run started from the dashboard is in progress. |
| `Error: …` | Why the project could not be read. Hover for the full message. |

Search the list by name or path with the box at the top.

### Opening a project

Opening a card builds the project and lists its tests, grouped by suite. The first open takes a few
seconds. Each test shows its tags, its retries and its source file and line.

Press **Refresh** to build and list again after you change the code. If the build fails, the page
keeps the tests from the last good build and says so. **Output** shows the build's messages.

### Running

| To run | Press |
| --- | --- |
| One test | **▶** on its row. |
| A suite | **▶** on the suite. |
| Every test | **▶ Run all**. |

- **Environment.** Pick one from the list beside the buttons. It offers the default environment and
  every `precept.{environment}.json` in the project.
- **Stop.** While a run is going, **Run all** becomes **■ Stop**. It ends the run.
- **Output.** The build and the run's console output, up to the last 5,000 lines.
- **Log →.** On a test that ran, opens it in the **Live runs** tab with its full log.

Tests turn green or red in place as the run goes. The run also appears in **Live runs**. Its results
are written to `TestResults` in the project folder. A run started here connects to the dashboard
before its first test, so the page misses nothing. See [What it costs a run](#what-it-costs-a-run).

The dashboard builds the project first, then runs it. A build may take up to 10 minutes and a
listing up to 2 minutes before the dashboard cancels it.

### One run per project

Each project has one run at a time. While it runs, **Refresh** is disabled and a second run is refused.
A run is also refused while the project is being built and listed. Different projects can run at
the same time.

### Where it keeps the list

The folders and projects are saved in `~/.precept/dashboard-projects.json`, which only you can read.
It sits beside `dashboard.json`, so `PRECEPT_DASHBOARD_FILE` moves it too.

If the file cannot be read, the dashboard starts with an empty list and says why. A file that is not
valid JSON is kept as `dashboard-projects.json.bak`. A file it could not open is left alone, and
changes are not saved until the dashboard restarts, so your list is not overwritten.

### When you close the dashboard

Closing the dashboard stops the runs it started. It prints how many. Runs you started yourself keep
going.

## Switch it off for a project

A run never looks for the dashboard on a build agent. To stop a local run looking too, add this to
`precept.json` or an overlay:

```json
{
  "Dashboard": { "Enabled": false }
}
```

`PRECEPT_DASHBOARD__ENABLED=false` does the same for one shell.

## What it costs a run

- **No dashboard running:** one file check every two seconds.
- **Dashboard running:** the run's events and a batch of new log lines twice a second.
- **Run started from the dashboard:** the run connects before its first test and waits up to three
  seconds to do so. If that fails, its end waits up to three seconds more to send its results. Other
  runs never wait.

A test never waits for the dashboard. If the dashboard falls behind, the run drops events rather
than slowing down, and the page says how many it missed.

**Watching:** frames only for the pages you are looking at. Thumbnails update once a second and the
open test up to 15 times a second. A hidden or closed tab stops every stream.

Nothing is recorded. For a lasting record use the Web module's
[trace and video settings](browsers.md#what-a-test-records).

## Security

The dashboard listens on `127.0.0.1` only. When it starts it writes its port, a random token and the
page key to `~/.precept/dashboard.json`, which only you can read.

- **Runs** must present the token.
- **The page** needs the key. The link the dashboard prints carries it once. The page stores the
  key in the browser for this address and port only, and takes it out of the address bar. Other
  tabs on the same address use the stored key.
- **The key changes** each time the dashboard starts. A tab that holds an old key shows "Open the
  link `precept-dashboard` printed". Open the new link and the tab works again.
- **Other people** logged in to the same machine cannot use the page without the key. The dashboard
  never puts the key on a command line: to open your browser it opens a small file that only you
  can read, `dashboard-open.html` next to `dashboard.json`, and that file forwards to the link.
- **Other websites** open in your browser cannot connect to it.

The dashboard builds and runs a project only when you open it or press **Run**. Adding a folder
asks MSBuild to evaluate each project in it, which runs that project's MSBuild files. Add only
folders you trust.

The page shows whatever your tests log, and whatever the application under test shows on screen,
including any test credentials it displays.

To keep the file somewhere else, set `PRECEPT_DASHBOARD_FILE` to an absolute path. Set it both where
you start the dashboard and where you run the tests.

## When a run does not appear

| The run prints | What to do |
| --- | --- |
| Nothing about the dashboard | The run is on CI, or `Dashboard:Enabled` is `false`, or the dashboard and the run use different `PRECEPT_DASHBOARD_FILE` values. |
| `speaks protocol N and this run speaks M` | Update whichever is older. The message says which: `dotnet tool update --global Precept.Dashboard`, or the project's Precept packages. |
| `refused this run (token)` | The address file changed under the run. Restart the dashboard, then the run. |
| A running test has no picture | The test is not using Chromium, the session was opened outside a test, or the dashboard tab is hidden. |

On the page itself:

| The page says | What to do |
| --- | --- |
| Open the link `precept-dashboard` printed | Open the full link, key included. Run `precept-dashboard` again to print it. A tab left open while the dashboard restarted shows this too. |
| Update Precept to see suites and tags | The project uses an older Precept. Its tests are listed by name only. Update its Precept packages. |
| Live status is unavailable | The run uses an older Precept, or the project sets `Dashboard:Enabled` to `false`. **Output** still shows everything. |
