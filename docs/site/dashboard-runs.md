# Dashboard: runs and history

This page covers the **Runs** tab of [the dashboard](dashboard.md): following a run test by test,
finding an older run, watching browsers side by side, and opening the screenshots, videos and traces
a test left behind.

## Opening a run

Click a card, or a row of the table, to open the run. A past run opens the same way as one that is
running. Each run has its own address, so you can reload the page, use the browser's Back button, or
send the link to yourself. The back arrow at the top takes you back to **Runs**.

- **Header.** The project, the environment, how the run stands, and when it started. While the run
  is going, a bar shows how far it has got.
- **Tests.** Running tests at the top, with their latest log line. Finished tests grouped by class,
  each with its status and duration. A retried test shows which attempt it is on.
- **Detail.** Click a test to open its panel: the log, live while the test runs, its failure and
  stack trace, and its artifacts, which open from the page. See [Artifacts](#artifacts). `↑` and `↓`
  move between tests, and `Esc` closes the panel.
- **Browsers.** A running test that drives Chromium shows a small live picture of its page. Open the
  test to watch it at full size. A test with several browser sessions gets a tab for each. Firefox
  and WebKit are not shown yet.

A past run is loaded when you open it. Until it arrives the page says "Loading the run…". If the
dashboard no longer keeps the run, for example after you shortened how long runs are kept, it says
"This run is no longer kept."

## Filtering tests

The toolbar of an open run narrows the tests you see.

| Control | What it does |
| --- | --- |
| **All**, **Failed**, **Passed**, **Skipped** | Shows only tests with that outcome. **Skipped** includes inconclusive tests. Each button shows how many tests it would show. |
| Search | Shows only tests whose name or class contains the text. Press `/` to jump to it. |

Running tests always stay visible whatever outcome you pick, so a run in progress never looks empty.
When nothing matches, **Clear the filters** resets both. The search also applies in the [Grid](#grid).

## Artifacts

A finished test shows the files it recorded as tiles: screenshots, videos, traces and network logs.
Click a tile to open it. A screenshot's tile shows the picture itself.

| File | What a click does |
| --- | --- |
| Playwright trace (`trace.zip`) | Opens it in Playwright's trace viewer, in a new browser tab. |
| Image (`.png`, `.jpg`, `.gif`, `.webp`, `.svg`) | Shows it fitted to the window. Click the image for actual size. |
| Video (`.webm`, `.mp4`) | Plays it. |
| Text (`.txt`, `.log`, `.json`, `.xml`, `.har`, `.csv`, `.md`, `.html`, `.htm`) | Shows it as text. An HTML file is shown as source. A file over 1 MB shows its first 1 MB. |

A file the dashboard cannot show, such as a PDF a test downloaded, is listed below the tiles. The
copy button on every tile and row copies the file's path, so you can open it from disk. A retried
test's files are labelled with the attempt that wrote them.

The trace viewer is Playwright's own, served by the dashboard. It works offline, and the trace
never leaves your machine. A trace opens in the viewer of the Playwright that recorded it, which
the build copied into the test app's folder as `bin/Debug/net10.0/.playwright`. Your project can
move to a newer Playwright than the dashboard was built with, and its traces still open.

A trace that is not inside the test app's folder, because `ArtifactDirectory` puts it elsewhere,
opens in the viewer built into the dashboard. If that viewer is older than the Playwright that
recorded the trace, it reports that the trace "was created by a newer version of Playwright". Copy
the trace's path and run `pwsh bin/Debug/net10.0/playwright.ps1 show-trace <file>` in the test
project, which uses the project's own Playwright.

The dashboard opens only files a run reported, for as long as it keeps that run and the file is
still on disk.

## History

Under **History** the tab lists the runs the dashboard keeps.

- Click a column's heading to sort by it, and again to reverse the order. The table sorts the runs
  it has loaded. **Show older runs** loads more.
- **Project** shows one project's runs, or every project's.
- A run that stopped before it finished says "The run ended without finishing", and shows the tests
  it got to.
- A run that says "Failed outside its tests" is failed even when every test passed. An `[AfterSuite]`
  hook or `AfterRunAsync` threw, for example. Open the run to read the reason.

Runs are kept in `~/.precept/dashboard.db`, which only you can read, for 90 days. **Keep runs for**,
above the table, changes that to 30, 90 or 180 days, or a year. This is the dashboard's setting,
not the browser's: every page open on the dashboard shares it. Choosing a shorter time deletes the
older runs at once, and they cannot be brought back from the page.

What is kept for each test: its outcome, duration, failure and log, and the paths of its artifacts.
Screenshots, videos and traces are not copied. They stay where the run wrote them. If one has been
deleted since, for example by a clean build, its tile says "No longer on disk" and still offers the
path.

If the file cannot be opened, the dashboard says why when it starts and on the **Runs** tab. It
then shows runs while it is open and keeps none. A file that is not a database is kept as
`dashboard.db.bak`. A file written by a newer dashboard is left alone.

A run written by a newer Precept than the dashboard reads is listed as "Written by a newer Precept",
with no results. Update the tool.

## Grid

The Grid shows every Chromium browser that a running test has open, across all runs. Use it to
watch a parallel run at a glance.

While any test has a browser open, **Runs** and an open run show a **Watch browsers** button with
the number of live browsers. Click it to open the Grid, and the back arrow to go back. The Grid
stays on screen when the last browser closes. It then says "No browsers open", and the back arrow takes you back.

Only Chromium browsers appear for now. Firefox and WebKit get no tile yet, as in **Runs**.

There is one tile per browser. A test with two browser sessions has two tiles.

| Part of a tile | What it shows |
| --- | --- |
| Picture | The browser's page, updated once a second. |
| Name | The test's name. |
| Run | The project and the time the run started. |
| Clock | How long the test has been running, or took. |
| Attempt | "attempt 2 of 3" when the test is being retried. |
| Session | The browser session's name, when it has one. |
| Left edge | Accent while running. Green, red or amber once the test passed, failed or was skipped. |

Hover over a tile, or move the focus to it, to see the test's latest log line.

**Focus a tile.** Click it to open it large, with the page at full size and the test's log beside
it. **Open in results** takes you to the test in its run. Press `Esc` or **Close** to
close it.

The Grid keeps the search box and hides the outcome buttons, because a finished tile fades within
seconds. Its toolbar adds:

| Control | What it does |
| --- | --- |
| Run list | Shows all runs, or one run. |
| **S**, **M**, **L** | The tile size. **M** is the default. Your choice is remembered in this browser. |
| **Keep finished** | Keeps finished tests' tiles until their run ends. Without it, a finished tile stays 10 seconds, then fades out. |
| Count | How many browsers are live. |

The page asks for pictures for at most 48 tiles at a time, and only for tiles on screen. Scroll to
bring others into view.
