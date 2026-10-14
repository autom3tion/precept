# Precept dashboard — the page on MudBlazor

Status: **design, not implemented**. Date: 2026-10-13.

This rebuilds the dashboard's page (`src/Precept.Dashboard.Client`) on MudBlazor. It is a change to
how the page is drawn. What the page says to the server changes in one place only: a new message
for browsing folders.

---

## 1. Why

The page is about 60 hand-written components over 690 lines of hand-written CSS. It works, but:

- It adapts to screen width in three media queries, and the test explorer is hard to use below
  900px.
- The environment a run is launched against is a plain `<select>` in the project header, away from
  the button that starts the run.
- Adding a folder means typing or pasting a path.
- Every primitive (dialog, menu, toast, button, icon) is our own, with its own script in `page.js`.

## 2. What was decided

| Question | Decision |
|---|---|
| How far MudBlazor goes | The whole page, in this branch. |
| The page's Content-Security-Policy | Styles only are relaxed: `style-src 'self' 'unsafe-inline'`. `script-src` is unchanged. |
| Picking a folder | A folder browser inside the page, served by the dashboard. |
| Showing the environment | On the Run button itself, with a stable colour per environment. |

Rejected:

- **The browser's own folder picker** (`showDirectoryPicker`). It never gives the page the folder's
  full path, which is the one thing the dashboard needs, and Firefox and Safari do not have it.
- **A native OS dialog opened by the dashboard process.** Three per-OS shell-outs, a window that can
  open behind the browser, and no preview of the projects until after a pick.
- **A banner or a confirmation step for the environment.** A banner separates the target from the
  action; a confirmation costs a click on every run.
- **One tree for the explorer.** A component per node is slow at thousands of tests, and the group
  list is what makes "select three suites and run them" possible.

## 3. What does not change

- The wire protocol, the server hubs, the run store and the run record.
- The state classes and their APIs: `ProjectPage`, `ProjectsState`, `ProjectRuns`, `RunsState`,
  `RunHistory`, `TestDetail`, `LiveSelection`, `GridWall`, `WatchPlanner`, `Preferences`, `Toasts`.
  Logic moves *into* them from components (section 9), but nothing they offer today is removed.
- `HashRouter` and the routes.
- The page key: where it is kept, how it is presented, and that it leaves the address at once.
- The rule that everything is rendered as text. `DashboardClientSecurityTests` stays as it is.
- The trace viewer on its own port and in its own tab.

## 4. Foundation

### 4.1 Package

`MudBlazor` 9.11.0 goes into `Directory.Packages.props` and is referenced by
`Precept.Dashboard.Client` only. The first step of the work is to confirm that this version restores
and publishes for `net10.0` WebAssembly with trimming; if it does not, the newest version that does
is used.

Nothing is loaded from a CDN. MudBlazor's stylesheet and script are static web assets of the client,
so `_PreceptEmbedClient` embeds them and `StaticAssets` serves them like every other file. The font
stays the system stack the page uses today, so no Roboto is downloaded or bundled.

### 4.2 Content-Security-Policy

`StaticAssets` adds one directive:

```
style-src 'self' 'unsafe-inline'
```

MudBlazor needs it: its theme provider writes a `<style>` element and its components set `style`
attributes, which a nonce cannot cover.

Why this is acceptable on a page that holds a key:

- `script-src 'self' 'wasm-unsafe-eval'` is unchanged, so no injected script can run.
- An inline style can only do harm if an attacker can first put markup on the page. The page renders
  everything as text, and a test fails the build on `MarkupString`, `innerHTML` and the like.

A new test asserts the whole policy string, so `script-src` cannot be loosened unnoticed.

### 4.3 Theme

- `Theme/DashboardTheme` holds the light and dark palettes. They carry over today's colours.
- `Theme/StatusStyle` maps each status (passed, failed, skipped, running, stopped, not run) to a
  colour and an icon. Every status dot, chip and count reads from it. A component never builds a
  status class name itself.
- `Theme/EnvironmentColor` maps an environment name to one slot of a fixed palette, by a stable hash
  of the name. The same name has the same colour in every project and on every visit. The colours
  carry no meaning: there is no "production is red".
- The existing light/dark toggle and its stored preference drive `MudThemeProvider`.

### 4.4 Shell

`App.razor` becomes a `MudLayout`:

- **App bar**: the brand, the Runs and Projects tabs (Runs keeps its running-count badge), the
  connection state as a chip, the settings menu, the theme toggle.
- **Below 600px**: the tabs move to a bottom navigation bar. The app bar keeps the brand, the
  connection chip and the menu.
- The locked notice and the connection banner are `MudAlert`s.

### 4.5 Transitions

`Shell/ViewTransition` wraps the routed view and replays a 150 ms fade-and-slide when the route
changes:

| Change | Direction |
|---|---|
| Runs ↔ Projects | Sideways, towards the tab that was picked. |
| Opening a project or a run | Inward. |
| Going back | Outward. |

The direction is worked out from the old and the new `Route` by a plain function. The animation is
CSS, and is off under `prefers-reduced-motion`.

### 4.6 Primitives that are deleted

| Ours | Replaced by |
|---|---|
| `Feedback/Dialog.razor` and the focus trap in `page.js` | `MudDialog` |
| `Feedback/ToastHost.razor` | `MudSnackbar`, driven by the unchanged `Toasts` service |
| `Components/ActionButton.razor` | `MudButton` with its loading state |
| `Components/Icon.razor` | `MudIcon` |
| The popup of `Components/SettingsMenu.razor` and the menu code in `page.js` | `MudMenu` |

## 5. Shared pieces

In `Shared/`, used by every view:

| Component | What it is |
|---|---|
| `StatusIcon` | One status, from `StatusStyle`. |
| `StatusFilter` | Chips with counts: All, Failed, Passed, Skipped, Not run. Used by the explorer and by an open run. Replaces `StatusFilterBar`. |
| `EnvironmentChip` | An environment's name with its colour. Draws nothing when there is no environment. |
| `RunButton` | The one way to start a run (section 6.2). |
| `OutcomeBar` | A stacked bar of passed, failed and skipped with the counts. Replaces `Counts`. |
| `EmptyState` | An icon, one sentence, and one action. |

## 6. The test explorer

### 6.1 Layout

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ ← Projects / Acme.Tests   Precept 0.14   ⟳      [ ▶ Run all 128 on ● staging ▾]│
├──────────────────────────────────────────────────────────────────────────────┤
│ ● staging · Checkout suite · Running  ▓▓▓▓▓░░░ 41/128  ✓38 ✗2 ⊘1  01:12  ■ Stop│
├───────────────┬───────────────────────────────────────┬──────────────────────┤
│ 🔍 Filter  (/)│ All 128 · Failed 3 · Passed 112 · …   │ Pay with saved card  │
│ Suites | Tags │───────────────────────────────────────│ ✗ failed · 2.1 s     │
│ ▓▓▓▓▓▓▓░ 112/3│ Checkout                    ▶ Run suite│ [▶ Run on ● staging] │
│───────────────│  ✓ Pay with saved card   @smoke  2.1 s│ Open in Rider ↗      │
│ ☐ ✗ Checkout 12│  ✗ Pay with expired card        0.8 s │──────────────────────│
│ ☐ ✓ Login     8│  ○ Refund an order                    │ Source | Last run    │
│ ☐ ○ Search   21│ Login                       ▶ Run suite│  …                   │
├───────────────┴───────────────────────────────────────┴──────────────────────┤
│ Output ▸ last line of build or run output                                    │
└──────────────────────────────────────────────────────────────────────────────┘
```

| Width | Layout |
|---|---|
| 1280px and up | Groups, tests and detail side by side. Both resize handles are kept. |
| 900–1280px | Groups and tests side by side. The detail opens as a drawer over the right edge. |
| Under 900px | One column. Groups are a picker above the tests. The detail opens full screen. |

### 6.2 The environment on every launch

- The primary button is a split button: `Run all 128 on ● staging`. Its menu is the environment
  picker. Each entry shows the environment's colour; the default is marked, with where it comes from
  (`DefaultEnvironmentOrigin`, which the server already sends).
- Small run buttons (a suite, a tag, one test) show the coloured dot, and their tooltip says
  "Run on staging".
- The multi-select bar and the detail panel's button spell the name out.
- The run bar leads with the `EnvironmentChip`. So do run cards and history rows.
- A project that offers no environments shows no chip and a plain `Run all 128`.

Every one of these is the same `RunButton`. It takes the project and what to run, and draws the
environment itself, so a new run button cannot forget to show its target.

What is sent does not change: only the reader's own pick goes in the command, and no pick lets the
run resolve its environment the way a terminal run would.

### 6.3 Finding tests

- One search field, focused by `/` as today.
- **New:** the `StatusFilter` chips, reading each test's latest run. A test matches when its status
  is the chosen one. The filter is kept per project in `ProjectPage`, beside the text filter, and
  both apply together.
- Suites / Tags and A–Z stay, as toggle groups.

### 6.4 Groups pane

- A summary on top: an `OutcomeBar` of the latest run.
- Each row: a checkbox, the group's status icon, its name, its test count, and a run button shown on
  hover or focus (always shown on a touch screen).
- A selected tag still lists its suites beneath it.

### 6.5 Tests pane

- Sticky group headers, each with its run button.
- Rows are virtualised with Blazor's `Virtualize` and are plain markup: status icon, name, tags,
  duration, `file:line`, and Run and Log actions on hover or focus.
- ↑, ↓ and Enter work as today.
- With several groups selected, a bar is pinned to the bottom:
  `3 suites · 41 tests · Run on ● staging · Clear`.

### 6.6 Run bar, detail, output

- The run bar sticks under the header while the page scrolls. Its content is today's, plus the
  environment chip.
- The detail panel uses `MudTabs` for Source and Last run.
- The output drawer stays at the bottom with its last-line preview.

### 6.7 Loading, empty and error states

| State | What is shown |
|---|---|
| First listing | Skeleton rows under a build progress card with the clock, the last output line and "Show output". |
| Listed, no tests | `EmptyState`: "No tests found." with Refresh. |
| No test matches the filters | `EmptyState` naming the filter, with "Clear filter". |
| Not listed yet | `EmptyState` with Refresh. |
| Project error, refused run, unlinked run | A `MudAlert` with the first line and "Show output". |

## 7. The Projects list

- Cards in a responsive grid: one column on a phone, up to four on a wide screen.
- A card shows the name, the test count, the latest run as an `OutcomeBar`, when it ran, the
  `EnvironmentChip` of that run, and a `RunButton`.
- Inspecting or building: a progress line on the card's top edge. An error: a red line with the first
  line of the message.
- "Add folder" and "Manage folders" are toolbar buttons. With no projects, the page is one
  `EmptyState` with "Add a folder".

## 8. The folder browser

### 8.1 The dialog

```
┌ Add a folder with test projects ──────────────────────────────┐
│ Places        │ 🏠 › dev › precept                    [✎ path] │
│  🏠 Home      │────────────────────────────────────────────────│
│  🖥 Desktop   │ 📁 docs                                        │
│  📄 Documents │ 📁 eng                                         │
│  💽 /         │ 📁 samples                                   › │
│  Recent       │ 📁 src                                         │
│  📁 ~/work    │ 📁 tests                                       │
│               │────────────────────────────────────────────────│
│               │ ✓ 3 test projects found in this folder         │
│               │   Precept.Tests · Precept.Sample.Tests · …     │
│                              [Cancel]  [Add "precept" · 3 projects]│
└───────────────────────────────────────────────────────────────┘
```

- **Places**: Home, Desktop, Documents, the file system roots (the drives on Windows), and the
  folders already on the dashboard's list.
- **Breadcrumbs**: a click on a segment goes there. The pencil turns the bar into a text field for
  pasting a path, with the suggestions the dialog has today.
- **Folders**: a click selects, a double-click or Enter goes in, Backspace goes up, typing letters
  moves to the first match.
- **Preview**: the test projects in the folder being looked at, searched as the reader navigates.
  This is today's preview, unchanged.
- **Add**: names the folder and the count. Disabled when nothing was found or the folder is already
  listed. The trust sentence ("The dashboard asks MSBuild about each project it finds. Add only
  folders you trust.") stays in the dialog.
- The dialog opens at Home.
- Under 600px the dialog is full screen and Places is a row of chips.

### 8.2 On the server

One new command and one new answer, beside `Suggest` and `Preview`:

- The page sends `browseFolder` with a path. An empty path means Home.
- `FolderBrowser.Browse(path)` answers with a `FolderListingMessage`, to the asking page only:

| Field | Meaning |
|---|---|
| `Path` | The path that was asked, so a late answer to an old question is ignored. |
| `Folder` | The full folder it resolved to. |
| `Parent` | The folder above, or null at a root. |
| `Names` | The child folders' names, sorted. |
| `Truncated` | True when there were more than the cap. |
| `Places` | Name and path of each place. |
| `Problem` | Why nothing is listed, or null. |

It follows the rules `FolderBrowser` already has:

- Directory entries only. It never names a file.
- Hidden folders, names that start with a dot, and reparse points are left out.
- At most 500 names, and `Truncated` says when there were more.
- A folder that cannot be read answers "Can't read this folder." A path that is not full answers
  "Use a full path, like ~/work." A missing one answers "No folder here."
- A place that does not exist on this machine is left out.

The page sends a path and nothing else. `DashboardProtocol.Version` does not change, and neither does
anything a run sees: this is between the page and the dashboard, and an older page never sends the
command.

### 8.3 On the page

`Catalog/FolderBrowserModel` holds where the reader is, what is selected, going in and going up, and
the preview of the current folder. `AddFolderModel` keeps the path field and its suggestions, which
are now the paste mode, and loses the rest.

## 9. The Runs tab

- **Live runs**: cards in the same grid as projects. Each leads with the `EnvironmentChip`, then a
  progress bar, the counts and the elapsed time.
- **History**: a `MudTable` with status, project, environment, counts, duration and when. Sortable.
  On a phone each row is a stacked card. The retention setting sits in the table's toolbar.
- **An open run, list view**: `StatusFilter`, virtualised test rows, and the detail with the log and
  the artifacts.
- **An open run, grid view**: the live tiles stay plain markup, because frames are painted many times
  a second. The controls around them are Mud's.
- **Artifacts**: a responsive tile grid. The viewer is a `MudDialog`. Local paths and "copy path"
  stay as they are.

## 10. Code organisation

### 10.1 Folders

| Folder | Holds |
|---|---|
| `Theme/` | `DashboardTheme`, `StatusStyle`, `EnvironmentColor`. |
| `Shell/` | The layout, the app bar, the bottom navigation, `ViewTransition`. |
| `Shared/` | The components of section 5. |
| `Catalog/` | The Projects list, the explorer, the folder dialogs. |
| `Runs/` | The run views that are in `Components/` today. |
| `Grid/`, `Attachments/` | As now. |

`Components/` and `Feedback/` are gone when the work is done. `Toasts.cs` moves to `State/`.

### 10.2 Rules

- A component draws and a state class decides. Logic that components compute inline today moves into
  the state class that owns it: the group filtering repeated in `SuiteList` and `TestsPane`, and the
  tone logic of `RunBar`, go to `ProjectPage`.
- Every place that starts a run uses `RunButton`.
- Status goes through `StatusStyle`, never through a class-name string.
- No inline `style=` in our own markup. Layout comes from Mud's components and utility classes; what
  is left is in `app.css`.
- Test rows, log lines, highlighted source and live tiles stay plain markup styled from the theme's
  CSS variables. A project can list thousands of tests, and a Mud component for every chip and button
  on every row is slow in WebAssembly.

### 10.3 What is left of the hand-written files

- `app.css`: highlighted source, log lines, test rows, live tiles, the view transition.
- `page.js`: frame painting, the pane resizers, row keyboard navigation, the `/` shortcut, and
  storage. The focus trap, the menu and the combobox wiring go.

## 11. Testing

All in `tests/Precept.Tests`, with the `Check` helper.

**Server**

- `FolderBrowser.Browse` against real throwaway directories, each rule in both directions: it lists
  folders and never a file; it leaves out hidden folders and links; it caps and says so, and does not
  say so under the cap; it reports a folder it cannot read; it refuses a path that is not full; an
  empty path is Home; a root has no parent.
- The policy: the whole string is asserted.

**Client**

- `EnvironmentColor`: the same name gives the same slot; the slot is always inside the palette.
- `FolderBrowserModel`: going in and up, selection, a late listing for an old path is ignored, the
  preview follows the current folder, Add is off when nothing was found or the folder is listed.
- The status filter in `ProjectPage`: alone, together with the text filter, and remembered per
  project.
- The transition's direction for each pair of routes.
- The existing client tests keep passing. One that has to change is named in the pull request with
  the reason.
- `DashboardClientSecurityTests` is unchanged.

**By hand**

No component-rendering test library is added. The markup is checked by running the dashboard from
source against `samples/Precept.Sample.Tests`, in light and dark, at 375, 768 and 1280 px wide:
both tabs, the explorer with a run in progress, the folder browser, an open run in both views, an
artifact.

**Performance**

- `eng/dashboard-benchmark.sh` before and after. It is the dashboard's acceptance check.
- The published page's download size before and after, reported in the pull request.

## 12. Documentation and release

- `docs/site/dashboard.md`: the folder browser, the environment on the Run button, the status filter.
- `.claude/CLAUDE.md`: the paragraph about the page's key says why styles, and only styles, are
  allowed inline.
- One pull request titled `feat:`, so a minor bump.

## 13. Order of work

1. The package, the policy, the theme, the shell and the transitions.
2. The shared pieces and the Projects list.
3. The test explorer.
4. The folder browser, on the server and on the page.
5. Runs, history, the grid and artifacts.
6. Delete the old CSS, primitives and script. Documentation.

The page works after each step: until step 6 the old stylesheet is still loaded for the views not
yet moved.

---

## 14. Amendments

### 14.1 The environment is its own control, and the Projects page starts nothing (2026-10-13)

Decided after plans 2 and 3 were built and looked at. This replaces what sections 2, 5, 6.2 and 7
say about the same things.

**The environment is not part of a button.**

- A project's page has one `Environment` dropdown in its header, beside Refresh and Run. The field
  shows the environment's name as plain text, not as a chip: a chip inside a dropdown reads as a
  control inside a control. The field carries the environment's colour instead, as a bar on its left
  edge and a tint on its outline. In the open list each entry is a dot in its colour and a plain
  name; the default is marked with where it comes from, in the list only.
- A project with one environment shows it as a label. A project with none shows nothing.
- Every run button says only what it runs: `Run all 38`, `Run 3 suites`, `Run this test`, and a bare
  ▶ on rows and group heads. There is no split button, no menu on a button, and no dot on a row's
  button.
- A button's tooltip still names the target ("Run all 38 on staging"), from the same answer the
  command is built from.
- The run bar keeps its environment chip: it reports a run, and says what the run itself reports.

**The Projects page is a summary.**

- A card has no Run button. Runs are started on the project's own page, where the environment is
  chosen.
- A card shows the test count, the pass-rate ring, the latest run's environment, when and how long,
  and the Passed / Failed / Skipped rows with bars, counts and percentages.
- **New:** a strip of the project's last runs, up to ten, one bar per run in its verdict's colour,
  oldest on the left, with the average duration of the runs that finished. A run that ended without
  finishing is drawn short.
- **New:** one line above the cards says how the projects stand:
  `6 projects · 1,176 tests · 3 passing · 3 not run yet`.
- While a project builds or runs, its card says so in place of the latest result.

**On the server**, one request beside `projectResults`: the page sends `recentRuns` with a project
file's path, and `HistoryHub` answers the asking page with a `RecentRunsMessage` holding up to ten
`RunSummaryView`s, newest first. With no store the answer is empty. An older page never sends it.

**Not included:** analytics per test (flaky tests, slowest tests, a test's duration over time). The
store keeps only each test's latest result, so that needs its own design.

### 14.2 A run has its own page, and where this step departs from sections 5 and 9 (2026-10-13)

Decided while planning step 5.

- **A run opens on its own page, at `#/live/run/{id}`.** Section 9 lists "an open run" without
  saying where; section 4.5 already has "opening a project or a run" move inward. The Runs tab is
  the overview (live cards and the history table) and nothing is selected on it. The page no longer
  opens the newest run by itself: a run going now is a card at the top, one click away.
- **The retention setting is in the history table's toolbar and nowhere else.** It left the ⚙ menu,
  so the setting sits beside the runs it deletes.
- **The history table sorts the runs it has loaded.** The dashboard hands history out fifty runs at
  a time, newest first. Sorting on the server is not added.
- **An open run's test rows are not virtualised in this step.** A row is skipped when its test has
  not changed, as before. Virtualising rows is one piece of work for the explorer and for a run, and
  has its own plan (3b).
- **The grid's focused tile and the artifact viewer are inline `MudDialog`s**, shown while the state
  that owns them says so.
- **An open run's status chips are All, Failed, Passed and Skipped.** Section 5's "Not run" chip is
  not offered there (`LiveSelection.RunFilters`): a run has no test it has not run, so the chip
  would always count nothing.
- **A live run's card leads with the run's name, with the environment chip in the state row under
  it and the progress bar along its top edge**, rather than section 9's "EnvironmentChip, then a
  progress bar". The card wears the project card's shell so the two tabs look alike.
