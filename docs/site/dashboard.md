# Watching a run

`precept-dashboard` is a page on your own machine that shows your local test runs as they happen, and
keeps them afterwards. Use it to run a large suite headless and still see which tests are running, what
they log, and the page each Chromium browser is on. When a test fails, its log, screenshot and trace are one
click away. You can also start runs from it.

![An open run in the dashboard. The tests are listed by class, and the selected one shows its log and screenshot](assets/dashboard-run.png)

Your test project needs no changes. Three steps get you there:

1. [Install it](#install-it) once.
2. [Start it](#start-it) and leave it running.
3. On the **Projects** tab, press **+ Add folder** and [add the folder](dashboard-projects.md#adding-projects)
   that holds your test projects. Then run your tests as usual.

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
`http://127.0.0.1:5123/?key=…`, and the page works only with that key. If an editor opens instead of
a browser, open the printed link yourself: the dashboard opens it through a small `.html` file, so
whatever handles `.html` files gets it.

| Option | What it does |
| --- | --- |
| `--port <n>` | Listen on this port instead of a free one. |
| `--no-browser` | Do not open the page. |
| `--version` | Print the version. |

Starting it a second time prints the link of the one already running, key included, and opens it.
Use it to open the page in another browser, or after you restart yours.

To have it start when you log in, see [Keep it running](dashboard-security.md#keep-it-running).

The top bar also holds:

| Control | What it does |
| --- | --- |
| **⚙** | Settings. **Open tests in** picks your editor. See [The detail panel](dashboard-projects.md#the-detail-panel). |
| Sun and moon | Switches between light and dark. Your choice is remembered in this browser. |

If the page loses the dashboard, a banner says "Connection lost. Reconnecting…". Buttons wait until
it is back, and the page then shows everything again.

`Esc` closes a dialog, the detail panel, and the Grid's focused view.

The dashboard answers only to the host and port in the link. It refuses any other hostname for the
same machine.

## How it finds runs

Every local run leaves a small record beside its built app, whether or not a dashboard is running. It
also opens a pipe that only your account can use, which is how a run is followed live. See
[the run record](artifacts-and-logging.md#the-run-record). A run never looks for a dashboard.

```mermaid
flowchart TD
    accTitle: A run is followed live through a pipe, and its record on disk feeds the dashboard and its history
    run["<b>Your test run</b><br/>terminal, IDE or dashboard"]
    record[("<b>The run record</b><br/>beside the built app")]
    dashboard["<b>precept-dashboard</b>"]
    history[("<b>History</b><br/>~/.precept/dashboard.db")]
    page["<b>The page</b><br/>in your browser"]

    run -->|"live, through a pipe"| dashboard
    run -->|"writes"| record
    record -->|"found and read"| dashboard
    dashboard -->|"finished runs"| history
    dashboard --> page
```

The dashboard looks in the output folders of the projects on its list. A run of a project that is
not on the list is not shown. Add its folder under [Projects](dashboard-projects.md#adding-projects).

A run is usually picked up within two seconds of starting, whether the dashboard was already open
or not. The page then shows everything the run has done so far, logs included. The first run from a
build output folder the dashboard has not seen yet, such as a first Release build, can take up to
half a minute to appear. Runs that ended while the dashboard was closed are added to
[History](#history) when it next starts.

A run on a build agent, or with `IsContinuousIntegration` set, opens no pipe and writes no record,
so the dashboard never sees it. To change that, or to turn both off on your own machine, see
[Turning it off](#turning-it-off).

### Turning it off

The `Dashboard` setting in `precept.json` says whether a run opens its pipe and writes its record.

| Value | What it does |
| --- | --- |
| `Auto` | The default. On for a local run, off on a build agent. |
| `Never` | Off everywhere: no pipe and no record. |
| `Always` | On everywhere, a build agent too. |

```json
{
  "Dashboard": "Never"
}
```

`Never` suits a machine whose policy does not allow programs to open local pipes, or a suite that
does not want its test logs written down a second time. Like any setting, it can be set for one
run with an environment variable instead: `PRECEPT_DASHBOARD=Never`.

## Runs

The **Runs** tab shows every run of the projects on your list, whether you started it from a
terminal, an IDE or the Projects tab. The page opens on this tab.

- **Now.** The runs that are going, one card each. A card shows the project, the environment, when
  the run started and how long it has been going, how many tests are done, and the counts so far.
- **History.** Every run the dashboard keeps, in a table. See [History](#history).

A run you started from the **Projects** tab says so on its card, for example "from Projects ·
Checkout". Click that line to go to the project. Runs started from a terminal or an IDE have no
such line.

Before the first run the tab says "No runs yet". Start one from **Projects**, or run your tests as
usual.

If you ran tests and nothing appeared, the project is not on the list yet. See
[When a run does not appear](#when-a-run-does-not-appear).

Click a run to open it. You see its tests as they start and finish, each with its status, duration and
live log. A failed test shows its failure, stack trace and artifacts. See
[Opening a run](dashboard-runs.md#opening-a-run) and [Artifacts](dashboard-runs.md#artifacts).

### History

Runs are kept for 90 days, and you can change that. A past run opens the same way as one that is
running. See [History](dashboard-runs.md#history) for how long runs are kept, and what is kept of each.

### Grid

While tests have browsers open, **Watch browsers** shows them all side by side. Only Chromium browsers
appear for now. See [Grid](dashboard-runs.md#grid).

## Projects

The **Projects** tab lists the Precept test projects in the folders you add. Open one to read its tests,
pick an environment, and run one test, a suite, a tag or everything. See
[Running tests](dashboard-projects.md).

Add only folders you trust. Adding a folder asks MSBuild to evaluate each project in it, and that runs
the project's own MSBuild files.

### Run variables

A password or an API key does not belong in a committed file. Store it under **Variables**, for one
environment or for all of them, and the runs you start from the dashboard get it. See
[Run variables](dashboard-variables.md#run-variables), and
[Project settings](dashboard-variables.md#project-settings) to see where each setting's value comes
from.

## Security

The page is reachable only from your own machine, and only with the key in the link. It shows whatever
your tests log, test credentials included. [Security](dashboard-security.md#security) has the rest, and
[What it costs a run](dashboard-security.md#what-it-costs-a-run) says why a run is not slowed down.

## When a run does not appear

| What you see | What to do |
| --- | --- |
| The run is not in **Runs** at all | Add the project's folder under **Projects**. The dashboard only looks at the runs of projects on its list. |
| The run appears only when it has finished | The run could not open its pipe. Its console says "This run cannot be followed live" and why. |
| The run prints `A dashboard tried to follow this run but speaks protocol N` | Update whichever is older. The message says which: `dotnet tool update --global Precept.Dashboard`, or the project's Precept packages. |
| A run shows "The run ended without finishing" | Its process stopped before the run ended, or was killed. The page shows the tests it got to. |
| A running test has no picture | The test is not using Chromium, the session was opened outside a test, or the dashboard tab is hidden. |
| **History** shows a notice that it could not be opened | The dashboard could not open `~/.precept/dashboard.db`. The message says why. Runs are shown while the dashboard is open and not kept. |
| A past run's screenshot says "No longer on disk" | The file was deleted after the run, often by a clean build. History keeps the path, not the file. |
| A past run has no artifacts, but showed them while it ran | Its `ArtifactDirectory` is outside the test app's folder. Artifacts of a past run are shown only from inside that folder. See [Security](#security). |
| A run with `IsContinuousIntegration` set is not shown | Such a run opens no pipe and writes no record, as on a build agent. Set `Dashboard` to `Always` to follow it. |
| No run is shown at all | Check that `Dashboard` is not `Never` in `precept.json` or `PRECEPT_DASHBOARD`. |

On the page itself:

| The page says | What to do |
| --- | --- |
| Open the link `precept-dashboard` printed | Open the full link, key included. Run `precept-dashboard` again to print it. A tab left open while the dashboard restarted shows this too. |
| Update Precept to see suites and tags | The project uses an older Precept. Its tests are listed by name only, and **Run** on a test runs every test with that name. Update its Precept packages. |
| Live status is unavailable | The run uses a Precept from before runs kept a record. **Output** still shows everything. Update the project's Precept packages. |
