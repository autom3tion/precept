# Dashboard: running tests

The **Projects** tab of [the dashboard](dashboard.md) lists the Precept test projects on your
machine. From there you read a test's source and run one test, a suite, a tag or a whole project,
without a terminal.

## Adding projects

Press **+ Add folder** and browse to the folder, or paste its path. See
[The Add folder dialog](#the-add-folder-dialog).

A run of a project that is not on the list is not shown. Add the project's folder first.

Adding a folder asks MSBuild to evaluate each project it finds, and that runs the project's own
MSBuild files. Add only folders you trust. Nothing is built or run until you open a project or press
**Run**. An evaluation that takes longer than 2 minutes is stopped, and the card shows why. While a
project is being read, its card says "Reading project…".

Projects that are not test apps are left out without a note: libraries, and executables that set
`IsTestingPlatformApplication` to `false`. A project that has not been restored yet is listed until
a restore shows what it is.

The search skips `bin`, `obj`, `.git`, `node_modules` and hidden folders, goes 8 levels deep, and
stops after 500 projects in one folder.

To take a project off the list, press the bin button on its card and confirm with **Remove**. It stays
hidden when the folder is searched again. Adding its folder again brings it back. To stop watching a folder, remove it in
[Manage folders](#manage-folders). Its projects leave the list too, unless another folder you added
still holds them. When a project leaves the list, or its project file is deleted, a run the
dashboard started for it is stopped.

### The Add folder dialog

**+ Add folder** opens a dialog that browses the folders of the machine the dashboard runs on.

| Part | What it does |
| --- | --- |
| Places | Home, Desktop and Documents when they exist, the file system's roots (the drives on Windows), and the folders already on the list. A click goes there. |
| Path | Where you are, one part per folder. A click on a part goes back up to it. |
| Path field | The same folder as text. Paste a path here instead of browsing; completions appear as you type. To copy a path, Shift+right-click the folder in Explorer and choose Copy as path, or select it in Finder and press ⌥⌘C. |
| Folders | The folders inside the one you are in. A click goes in; **Up** goes back. Hidden folders and links are not shown. A folder with more than 500 folders shows the first 500. |
| Found | The test projects in the folder you are in, searched as you arrive. |

**Add folder** adds the folder you are in, and says how many test projects it found. It is off when
there are none. For a folder already on the list it reads **Search again**.

The dialog opens at your home folder. Arriving in a folder searches it for test projects, which
reads folder names and project files up to eight folders deep. Home and the roots are not searched
on arrival: go into a folder, or choose "search this one for test projects". The dashboard asks
MSBuild about a project only once its folder is added, so add only folders you trust.

**Add** names the folder it will add, for example **Add "samples" · 1 project**. Pressing Enter in
the path field adds a path you typed or pasted there, and never a folder you only browsed to.

The dialog tells you when there is no folder at that path, when it cannot read the folder, and when
it found no test projects. If the search stops after 500 projects, the dialog says so. You can
still add the folder, but a smaller one is better.

Once added, the dialog closes, a message confirms how many projects were added, and their cards
appear.

### Manage folders

**Manage folders** lists the folders you added. Each row shows its path, how many projects it holds
and when it was last searched.

Only one search runs for each listed folder. If you ask to search it again while a search is
running, the dashboard says “Already searching this folder.” Refresh skips that folder and
continues with the others. If two folders overlap, Refresh inspects each project at most once.
Adding a folder again brings back the projects you removed from the list, even while it is being
searched.

| Button | What it does |
| --- | --- |
| **↻** | Searches the folder again. The row shows how many folders it has looked at and how many projects it has found so far. |
| **✕** | Removes the folder. If the folder holds projects, the dialog asks first. |

The dialog also has **+ Add folder**.

## What a card shows

| Part | What it shows |
| --- | --- |
| Name and path | The project and its folder. |
| `Precept x.y.z` | The Precept version the project uses. |
| Test count | How many tests the project has. The dashboard counts them when you open the project, and remembers the number. Until then the card shows "—". |
| Ring | The pass rate of the latest run: passed tests out of all its results. Green when nothing failed, red otherwise. |
| Latest run | The latest run that finished: where, when, how long, and its counts. See [Latest run](#latest-run). |
| Last runs | One small bar for each of the last runs, up to ten. See [Last runs](#last-runs). |
| "Building…", "Running n / m" | A run started from the dashboard is in progress. |
| "Reading project…" | The dashboard is asking MSBuild about the project. |
| `Error: …` | Why the project could not be read. Hover for the full message. |

A card starts nothing. Open the project to choose an environment and run its tests.

One line above the cards says how the projects stand, for example
"6 projects · 1,176 tests · 3 passing · 3 not run yet". A project is passing when its latest run
had no failure.

Search the list by name or path with the box at the top.

### Latest run

A card shows the environment in its colour, then when the run was and how long it took, for example
"12 min ago · 2 min 42 s". Below that are the passed, failed and skipped counts, each with a bar and
a percentage. A run that covered only some tests says so, for example "6 of 38 run". A project never
run shows "Not run yet".

It is the latest run that finished, whether you started it here, from a terminal or from an IDE. It is
read from history, so it is still there after a restart. A run saved by an older version of the
dashboard shows no environment or duration.

### Last runs

The bars stand for the project's last runs that the dashboard keeps, up to ten, oldest on the left:

| Bar | The run |
| --- | --- |
| Green | Passed. |
| Red | Had a failure. |
| Amber | Only skipped tests. |
| Short and grey | Ended without finishing. |

Hover over a bar for where and when it ran and its counts. Beside the bars is the average duration of the
runs that finished.

## Opening a project

Opening a card builds the project and lists its tests, grouped by suite. The first open takes a few
seconds. The page says "Building and listing tests…" and shows how long it has taken. Each test
shows its tags, its retries and its source file and line.

Each test's dot, duration and **Log →** come from its latest run in this project. That can be a run
you started here, from a terminal or from an IDE. A run of a few tags or suites updates only the
tests it ran. The dot of a suite or tag shows the worst status of its tests.

Press **Refresh** to build and list again after you change the code. If the build fails, the page
keeps the tests from the last good build and says so. **Output**, at the bottom of the page, shows
the build's messages. It opens by itself when a build fails.

Press `/` to jump to the filter box.

### Suites and tags

The list on the left groups the tests. **Suites** and **Tags** above it switch between the two.

- **Suites** has one row per suite.
- **Tags** has one row per tag, such as `@smoke`. A test with two tags is under both. **No tag**, at
  the end, holds the tests with none.

Click a row to see its tests. Tick the boxes of several rows to see them all, one after another.
The panel above them then says how many tests they hold, and **▶ Run 3 tags** runs every test in any
of them. **Clear** goes back to one row.

A selected tag lists its suites beneath it, and its tests are grouped by those suites on the right.
Click a suite under the tag to scroll to it. Its **▶** runs only the tests with that tag in that
suite, for example "@smoke · Checkout".

**A–Z** sorts suites and tests by name. Without it they are in the order Precept finds them, which
follows the source files. Tags are always in alphabetical order. The choice is remembered in this browser.

Drag the list's right edge to make it wider or narrower. The width is remembered in this browser.
On a screen narrower than 900 px the list becomes a drop-down.

### The detail panel

Click a test to open the detail panel on the right. With the list focused, ↑/↓ moves through the
tests and Enter opens the panel. Drag the panel's left edge to resize it. On a screen narrower than
900 px it opens as a sheet over the list.

| Tab | What it shows |
| --- | --- |
| **Source** | A Gherkin test shows its scenario, the feature's Background, and the Examples row it ran. **Show whole feature** shows the whole file. A C# test shows its method. The file and line are shown with **Copy path**. |
| **Last run** | The test's latest run in this project: status, duration, attempts, the failure, the log, and the [artifacts](dashboard-runs.md#artifacts). The last run may be from days ago. Its log is loaded from history when you open the tab. |

The panel opens on **Last run** for a test that failed, and on **Source** otherwise.

**Open in *editor* ↗** opens the test's file at its line in your editor. Pick the editor under **⚙ →
Open tests in**:

| Choice | Notes |
| --- | --- |
| VS Code | The default. |
| VS Code Insiders | |
| Cursor | |
| JetBrains Rider | |
| None | Hides the button. |

The choice is remembered in this browser. Your browser may ask before it opens the editor.

## Running

| To run | Press |
| --- | --- |
| One test | **▶** on its row. |
| A suite or a tag | **▶** on its row in the list. |
| A tag within one suite | **▶** on the suite under the selected tag. |
| Several suites or tags | Tick them, then **▶ Run** above the tests. |
| Every test | **▶ Run all**. |

A suite or tag run starts every test the run finds in it, including tests added since the list was
last built.

- **Environment.** Pick one from the list beside the buttons. It offers the default environment and
  every `precept.{environment}.json` in the project.
- **Variables.** The environment variables the run is handed, typed in or imported from a
  `.runsettings` or `.env` file. See [Run variables](dashboard-variables.md#run-variables).
- **Project settings.** Every setting the run gets, where it comes from, and an override for any of
  them. See [Project settings](dashboard-variables.md#project-settings).
- **Output.** The build and the run's console output, up to the last 5,000 lines.
- **Log →.** On a test that ran, opens it in the **Runs** tab with its full log.

When you press a Run button, a message confirms the launch, and a run bar appears under the header.

| The run bar says | Meaning |
| --- | --- |
| "Building…" | The dashboard is building the project. |
| "Starting…" | The build is done and the tests are about to start. |
| "Running 3 / 6" | Tests are running. The bar shows live counts and the elapsed time. |
| "Finished · 5 passed · 1 failed · 4.2 s" | The run is over. Press ✕ to close the bar. |
| "Stopped" | The run was stopped, usually with **■ Stop**. |
| A red reason | The build failed. **Show output** has the details. |

If the dashboard refuses a run, the run does not start. A message and a notice on the project say
why, for example that the project is still being listed.

While the run is going, **■ Stop** ends it. **Open live run →**, on the bar and in the message, opens
the run in the **Runs** tab.

Tests turn green or red in place as the run goes. The run also appears in **Runs**. Its results
are written to `TestResults` beside the built app, for example `bin/Debug/net10.0/TestResults`. The
page follows a run started here from its first test. See [What it costs a run](dashboard-security.md#what-it-costs-a-run).

The dashboard builds the project first, then runs it. A build may take up to 10 minutes and a
listing up to 2 minutes before the dashboard cancels it.

### One run per project

Each project has one run at a time. While it runs, **Refresh** is disabled and a second run is refused.
A run is also refused while the project is being built and listed. Different projects can run at
the same time.

### When you close the dashboard

Closing the dashboard stops the runs it started. It prints how many. Runs you started yourself keep
going.

## Where it keeps the list

The folders and projects are saved in `~/.precept/dashboard-projects.json`, which only you can read.
It sits beside `dashboard.json`, so `PRECEPT_DASHBOARD_FILE` moves it too. A project's latest run
is not in this file. It comes from history.

If the file cannot be read, the dashboard starts with an empty list and says why. A file that is not
valid JSON is kept as `dashboard-projects.json.bak`. A file it could not open is left alone, and
changes are not saved until the dashboard restarts, so your list is not overwritten.
