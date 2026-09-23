# Dashboard UI/UX overhaul

Status: Built on feat/live-dashboard. Date: 2026-09-23.
Builds on: `2026-09-22-live-dashboard-design.md` (live view) and `2026-09-23-dashboard-projects-design.md` (Projects).
Branch: `feat/live-dashboard`.

## Why

The Projects feature works, but using it is unclear. The clearest example is adding a folder: nothing
tells you whether it worked, is still working, or found nothing. Launching a suite gives no clear
confirmation either. The goal is a dashboard that looks modern and is easy to understand at a
glance, with visible feedback for every action.

The overhaul also adds four things:
- a way to see what a test actually is: its Gherkin scenario or its C# method;
- a link that opens the test in your editor;
- clear confirmation when a run starts, with a quick way to follow it;
- a **Grid** view that shows every running browser at once.

## Decisions made while designing

| Question | Decision |
|---|---|
| How far the redesign reaches | The whole dashboard: Projects, the project view, Live runs and the new Grid, in one visual language |
| After pressing Run | Stay in the project view. A toast confirms the launch, and a run bar shows progress, counts, Stop and **Open live run →** |
| Where a test's content appears | A detail panel on the right, with a **Source** tab and a **Last run** tab |
| Visual direction | **Graphite**: refined dark, calm neutral greys, one indigo accent, soft borders; a matching light mode |
| Adding a folder | An **Add folder** dialog that suggests folders as you type and previews what it will find before you confirm. Folders are managed in a separate **Manage folders** dialog |
| Editor links | A choice of editor, remembered in the browser: VS Code (default), VS Code Insiders, Cursor, JetBrains Rider, or none |
| Grid view | A third top tab, **Grid**, showing a tile for every running browser |

## Global constraints

- The page stays plain HTML, CSS and JavaScript served from `wwwroot`. No framework, no build step,
  no CDN. The CSP stays as it is: scripts only from `'self'`.
- All test-, project- and file-provided text reaches the DOM only through `textContent` (the `el()`
  helper) or attributes. Highlighted source is built from text nodes and `<span>` elements, never
  from HTML strings.
- The page key rules from the Projects feature still hold. Every new request needs the key. The
  page never sends a file path to read; it sends a project id and a test id.
- The only new page-supplied path is the partial path typed into the Add folder dialog, used for
  suggestions and the preview. Both only read directory entries.
- `DashboardProtocol.Version` does not change. This work touches only the page-to-dashboard
  messages, not the run-to-dashboard protocol.
- Comments explain why. Framework tests use the `Check` helper.
- Docs follow the house style: plain short sentences, for package consumers, headings unchanged.

## 1. Structure

### Server (`src/Precept.Dashboard`)

**`Projects/SourceReader.cs`** (new) answers "show me test *T* of project *P*".
- It finds *T* in *P*'s cached listing and takes `File` and `Line` from there.
- It resolves the file against the project folder and refuses anything that lands outside it after
  following `..` and symlinks.
- The file must end in `.feature` or `.cs` and be at most 1 MB.
- **For a `.feature` file** it returns:
  - the scenario block: the tags above the `Scenario`/`Scenario Outline` line down to the next
    scenario, rule or end of file;
  - for an outline, the index of the Examples row this test ran, when the listing's line points at
    that row (Reqnroll's `[TestSource]` line);
  - the `Background` block, if the feature has one;
  - the whole file, for the "Show whole feature" toggle, with the scenario's line range marked.
- **For a `.cs` file** it returns the method.
  - It starts at the listed line and walks up over attribute lines, blank lines and `///` comments.
  - It walks down to the brace that closes the method. The brace count ignores braces inside
    strings, chars and comments, including verbatim and raw strings, as far as a line scanner can.
  - An expression-bodied member ends at its `;`.
  - If the braces never balance within 400 lines, it returns about 40 lines around the listed line,
    with that line marked, and says so.
- Every result carries the absolute path and 1-based line, for the editor link, and a `language`:
  `gherkin` or `csharp`.

**`Projects/FolderBrowser.cs`** (new)
- **`Suggest(partial)`:**
  - Expands `~`. Splits the path into a parent folder and a name prefix, and lists the subfolders
    of the parent whose names start with the prefix, case-insensitively.
  - Returns folder names only, never files. Skips hidden folders and anything it can't read.
    Returns at most 50, sorted.
  - A relative path returns nothing.
- **`PreviewAsync(folder, onFound, ct)`:**
  - Runs the same file-only search `ProjectScanner` uses, with the same limits (depth 8,
    500 candidates) and the same skip rules.
  - Reports each candidate as it is found (name and path relative to the folder) and ends with a
    summary: `found`, `truncated`, `unreadable`.
  - Never starts MSBuild.
  - One preview runs at a time per page connection. A new one cancels the old, and closing the
    dialog cancels it.

**Catalog and scan progress.** `ProjectCatalog` reports the progress of a real folder search:
folders looked at, candidates found, done. `ProjectsHub` sends it to pages, at most every 200 ms
per folder. Each folder also records its last search time and project count, for **Manage folders**.

**New page commands:**

| Command | Fields | Notes |
|---|---|---|
| `suggestFolders` | `path` | Answered with `folderSuggestions` to the asking page only |
| `previewFolder` | `path`, `previewId` | Streams `folderPreview` to the asking page only; `path: null` cancels |
| `testSource` | `id` (project), `testId`, `requestId` | Answered with `testSourceResult` to the asking page only |
| `rescanFolder` | `path` | Searches one folder again |

`addFolder`, `removeFolder`, `refresh`, `removeProject`, `openProject`, `refreshProject`, `run` and
`stop` are unchanged.

**New page messages:**

| Message | Fields |
|---|---|
| `folderSuggestions` | `path`, `names[]` |
| `folderPreview` | `previewId`, `found[]` (appended), `done`, `truncated`, `problem` |
| `testSourceResult` | `requestId`, `ok`, `problem`, `language`, `file`, `absolutePath`, `line`, `block` {`startLine`, `lines[]`, `markLine`}, `background` {…} or null, `whole` {…} or null, `exampleRow` |
| `folders` (extended) | each folder gains `projectCount`, `searchedAt`, `searching` {`looked`, `found`} or null |

A reply meant for one page is sent only to the connection that asked. That is new: until now every
message went to every page. `UiHub` gains a "send to this page" path beside `Broadcast`.

### Page (`src/Precept.Dashboard/wwwroot`)

| File | Role |
|---|---|
| `app.css` | Rewritten: Graphite tokens (colour, space, radius, type), light and dark through `prefers-color-scheme`, and the shared components |
| `ui.js` (new) | Toasts, dialogs (focus trap, `Esc`, return focus), busy buttons, spinners, progress bars, the connection banner |
| `highlight.js` (new) | A small Gherkin and C# highlighter that returns DOM nodes |
| `editor.js` (new) | The editor choice (in `localStorage`) and the links it builds |
| `folders.js` (new) | The **Add folder** and **Manage folders** dialogs |
| `detail.js` (new) | The test detail panel: **Source** and **Last run** tabs |
| `grid.js` (new) | The **Grid** view |
| `app.js` | Routing, the socket, state for runs, the Live runs view |
| `projects.js` | The Projects page, the project view and the run bar |
| `index.html` | The shell: top bar with three tabs, a settings menu, the views, and a toast region |

Every new script is added to `StaticAssets.Files` and to the page key's public allowlist, like
`projects.js`.

## 2. Visual language: Graphite

- **Colour.** Dark mode, the default look:
  - backgrounds `#101115`, `#14151a` and `#1b1d24`;
  - borders `#22242c` and `#2a2d36`;
  - text `#e7e8ee`, muted text `#8b8e9c`;
  - one accent, indigo `#7c8cff`;
  - status colours: passed `#4ade80`, failed `#f87171`, running is the accent with a soft ring,
    skipped and pending `#f0c878`, idle `#3a3d48`.

  The light mode mirrors this: backgrounds `#ffffff`, `#f7f7f9` and `#eef0f4`, text `#1c1d22`,
  accent `#4f5bd5`, and statuses at AA contrast on white. Both are CSS custom properties on `:root`.
- **Type.** The system UI font stack for everything; a monospace stack for paths, source and logs.
  Sizes 12, 13, 15 and 18 px; weights 400, 500, 600 and 700.
- **Shape.** Radius 7 px for controls, 10 px for cards and panels, 12 px for dialogs. Spacing on a
  4 px grid.
- **Motion.** 120–180 ms fades and slides for toasts, dialogs, the panel and new cards. Under
  `prefers-reduced-motion` everything is instant and spinners become a static "…".
- **Components:**
  - **Buttons:** primary (accent), ghost and danger, each with a busy state: the label stays, a
    spinner replaces the icon, and the button is disabled.
  - **Chips:** a neutral chip, an environment chip, and status chips.
  - **Cards.**
  - **Dialog:** a title, a body and a footer with the actions.
  - **Toast:** stacked bottom right, 5 s, dismissible, with an optional action button. Error toasts
    stay until dismissed.
  - **Panel:** the right side; a sheet under 900 px.
  - **Progress:** a determinate bar, an indeterminate thin line, and a spinner.
  - **Empty states:** an icon, one sentence and one action.
  - **Banner:** a full-width strip under the top bar.

## 3. Screens and flows

### Top bar

- **Left:** the Precept brand, and three tabs: **Projects**, **Live runs** (with a count of running
  runs), and **Grid** (with a count of live browsers).
- **Right:** the connection state, and a ⚙ menu holding **Editor: VS Code ▾** and a link to the
  docs.
- **Connection lost:** a banner, "Connection lost. Reconnecting…", with a spinner. Every action
  button is disabled until the connection is back.

### Projects page

**Header row:** the title "Projects", a search box, **Manage folders · n**, and **+ Add folder**
(primary).

**Empty state:** "No projects yet. Add a folder that holds your test projects. Projects you run while
the dashboard is open also appear here." One primary **+ Add folder** button.

**Cards:**
- the name, and the folder with its parent;
- the Precept version chip and the environment chip;
- the last run, as a thin two-colour bar (passed and failed) with "5 passed · 1 failed · 2 h ago",
  or "Not run yet";
- while it is being read, "Reading project…" with a spinner;
- on error, a red line with the first line of the message and the full text on hover;
- "learned from a run" as a small note;
- while a run is going, "Building…" or "Running 3 / 6" with a progress line.

Click the card to open the project. The ⋯ menu offers **Remove from list**.

A new card fades in. A card whose project was just added gets a brief accent outline.

### Add folder dialog

- **Title:** "Add a folder with test projects". **Subtitle:** "The dashboard asks MSBuild about each
  project it finds. Add only folders you trust."
- **The path field.** It has focus when the dialog opens.
  - Typing sends `suggestFolders` after 150 ms of no typing.
  - Suggestions show under the field. ↑/↓ moves through them; Tab or Enter takes one and adds a
    `/`, so you can keep going down.
  - `~` works.
- **The preview.** Once the path is a real folder and you have stopped typing for 400 ms, the
  dialog sends `previewFolder`.
  - While it searches: "Searching… 3 found" with a spinner, and the found projects appear one by
    one, each with its name and relative path.
  - When done: "3 test projects found", or "No test projects here". A search that hit the limit
    adds "Stopped after 500. Add a smaller folder."
  - "Can't read this folder" and "No folder here" appear inline.
- **Footer:** Cancel, and **Add folder · 3 projects**. The Add button is disabled until the
  preview has found at least one project, and shows a spinner while the folder is added.
- **On success:**
  - the dialog closes;
  - the new cards appear with their "Reading project…" state;
  - a toast says "~/work/acme: 3 projects added".
- **On failure:** the dialog stays open and shows the reason under the field.
- **A folder already on the list:** "This folder is already on the list", and Add becomes
  **Search again**.

### Manage folders dialog

- One row per folder: the path, "3 projects · searched 2 min ago", **↻ Search again** and **✕**.
- While a folder is being searched, its row shows a spinner and "Searching… 212 folders looked at,
  3 found".
- **✕** asks "Remove ~/work/acme? Its 3 projects leave the list." A folder with no projects is
  removed without asking.
- The footer has **+ Add folder**, which opens the other dialog.

### Project view

**Header:**
- ← Projects, the name, and the Precept chip;
- the environment picker, the filter (`/` focuses it), Refresh (busy while listing), and **▶ Run all
  n** (primary).

**First open:** a centred panel, "Building and listing tests…", with a progress line, the elapsed
time, the latest output line, and a "Show output" link. The SDK localizes its build output, so the
page does not try to split the build and listing into separate steps.

**Run bar.** It appears under the header on any Run.
- **Left:** a status dot, the scope ("Checkout", "All tests" or a test's name), and the phase:
  "Starting…", "Building…", "Running 3 / 6" or "Finished".
- **Middle:** a progress line, determinate once running.
- **Right:** live counts (passed, failed, skipped), the elapsed time, **■ Stop** while active, and
  **Open live run →** once the run has linked.
- **When the run ends,** the bar turns into a summary: "Finished · 5 passed · 1 failed · 4.2 s" in
  the colour of the worst result, with ✕ to close it. It stays until the next run or until closed.
- **A failed build or refused run:** the bar shows the reason in red, with **Show output**.
- **A run that never linked:** "Live status is unavailable…", as today.

**Toast on Run:** "▶ Checkout launched · 6 tests", with **Open live run →**. It is enabled as soon
as the launch links.

**Suites and tests.** As today, restyled.
- Rows show a status dot, the name, tags and the duration. The ▶ appears on hover and focus, and is
  always visible on touch screens.
- Clicking a row selects it and opens the detail panel. ↑/↓ moves through the rows while the list
  has focus, and Enter opens the panel.

**Detail panel.** On the right, 420 px, resizable by drag. Under 900 px it becomes a full-height
sheet.
- **Header:** the test name, the status chip, **▶ Run this test**, **Open in *Editor* ↗**, and ✕.
- **Source tab:**
  - "Loading source…" while it loads.
  - **Gherkin:** the Background (muted, collapsible), then the scenario. Keywords are accent
    coloured, strings and tables green, tags muted, and the outline's Examples row for this test is
    highlighted. **Show whole feature** swaps in the full file with the scenario's lines marked, and
    scrolls to them.
  - **C#:** the method, with attributes. Keywords, strings, comments and attributes are coloured,
    and the listed line is marked. A cut-out that fell back to "lines around" says so above the
    code.
  - The file and line appear as a small caption with a copy button.
- **Last run tab:**
  - status, duration and attempts;
  - the failure message and stack, if it failed;
  - the log, streaming while the test runs;
  - attachments as links;
  - "This test hasn't run here yet", if it hasn't run.
- **Opening:** the panel opens on **Source** for a test that hasn't run, and on **Last run** for one
  that failed.

**Output drawer.** The build and listing output sits in a drawer along the bottom: collapsed shows
the last line, and it opens by itself on a failed build.

### Live runs

The same layout as today (runs, tests, detail with log and screencast), in the new components.
- A run started from the dashboard shows "from Projects · Checkout", with a link back to that
  project.
- The empty state reads: "No runs yet. Start one from **Projects**, or run your tests as usual.
  Local runs appear here by themselves."

### Grid

A wall of every running browser, across all runs.

- **Tiles.** There is one tile per live browser: each browser a running test has open. A test with
  two browsers has two tiles, labelled "browser 1" and "browser 2" by the session's name.
- **A tile shows:**
  - the screencast in `thumb` mode, 320 px at 1 frame per second;
  - the test name, and the project and run;
  - the elapsed time and "attempt 2 of 3" on a retry;
  - a coloured edge for its state: running is the accent; passed, failed and skipped are the status
    colours.
- **Finished tests** keep their tile for 10 s with their final state, then fade out. The toolbar
  toggle **Keep finished** keeps them until the run ends.
- **Toolbar:**
  - a run filter: "All runs" or one run;
  - tile size S, M or L, where M is the default and the size is remembered in the browser;
  - **Keep finished**;
  - a count: "12 live browsers".
- **Hover or focus on a tile** shows the test's last log line in a strip at the bottom.
- **Click a tile** to focus it. It grows into a large overlay in `full` mode, with the test's log
  beside it, **Open in Live runs →**, and ✕. `Esc` closes the overlay and returns the tile to
  `thumb`.
- **Limits:**
  - The page watches at most 48 tiles, under the dashboard's limit of 64 watches per page, which
    leaves room for a focused view.
  - Beyond 48, the rest show as "+n more" placeholders with no frames. Scrolling brings them into
    view and moves the watches with it: only tiles on screen are watched (`IntersectionObserver`).
  - As everywhere, the grid asks for frames only while its tab is visible.
- **Chromium only, for now.** Firefox and WebKit sessions are not offered to the live view until its
  phase 3, so they get no tile and stream nothing, in `thumb` or `full` mode. The page keeps a
  "No live preview for Firefox yet" tile for a non-Chromium session, ready for phase 3, but none
  arrives today.
- **Empty state:** "Nothing running. Tiles appear here while tests have a browser open."
- **Narrow screens:** under 900 px the tiles are one or two columns, and focusing a tile opens a
  full-screen sheet.

## 4. Editor links

- The choice lives in `localStorage` under `precept-dashboard-editor`. The default is VS Code.
- **Links**, where `<path>` is the absolute path URL-encoded per segment and `<line>` is 1-based:

  | Editor | Link |
  |---|---|
  | VS Code | `vscode://file/<path>:<line>` |
  | VS Code Insiders | `vscode-insiders://file/<path>:<line>` |
  | Cursor | `cursor://file/<path>:<line>` |
  | JetBrains Rider | `jetbrains://rider/navigate/reference?path=<path>&line=<line>` |
  | None | the button is hidden |

- On Windows the path is written with forward slashes and a leading `/` before the drive, as VS
  Code expects.
- The link opens with a plain `<a href>`, so the browser asks once before handing it to the
  editor. Nothing about it is automatic.

## 5. Feedback rules

These apply to every action on every screen.
1. **Instant acknowledgement.** Pressing a button changes it at once: busy state or pressed look.
2. **Progress past 300 ms.** Anything still going after 300 ms shows a spinner or progress, with
   words for what is happening ("Searching…", "Building…").
3. **Every result is said.** Success is a toast or a visible change on screen. Failure is a toast
   or an inline message with the reason, and never silent.
4. **Nothing is lost on reconnect.** The banner says so, the actions wait, and the replay restores
   the state.
5. **Destructive actions ask first.** This applies when they would take projects off the list.

## 6. Errors

| Situation | What the page shows |
|---|---|
| Suggestions can't read the parent folder | No suggestions; the field shows "Can't read this folder" |
| The path is not a folder | "No folder here"; Add disabled |
| The preview finds nothing | "No test projects here"; Add disabled |
| The preview hits the limit | "Stopped after 500. Add a smaller folder." Add still allowed |
| The source file is missing or out of the project | "The source isn't at <file>:<line> any more. Refresh the project." |
| The C# method can't be cut out cleanly | About 40 lines around the test, marked, with a note |
| The test has no source location | "No source location for this test"; the editor button hidden |
| A build fails or a run is refused | Run-bar message with the reason, plus **Show output** |
| The dashboard is unreachable | The connection banner; actions disabled |
| The key is refused | The locked page, as today |
| A test drives Firefox or WebKit | No Grid tile, as in Live runs (phase 3 of the live view) |

## 7. Testing

**Unit tests (`tests/Precept.Tests`):**
- **`SourceReaderTests`:**
  - a scenario, a scenario with tags, an outline with the example row matched, Background, a
    scenario in a `Rule`, and the last scenario in the file;
  - a C# method with attributes and `///` docs, generics, a lambda with braces, braces inside
    strings, verbatim and raw strings, an expression-bodied method, and an unbalanced file that
    falls back to lines around;
  - refusals: a path outside the project, `..`, a symlink out of the project, the wrong extension,
    a file over 1 MB, and an unknown test id.
- **`FolderBrowserTests`:**
  - suggestions: prefix matching, case-insensitive, hidden folders skipped, files never listed, the
    limit of 50, `~`, a relative path, and an unreadable folder;
  - the preview: candidates streamed, the limit and `truncated`, cancellation, and MSBuild never
    started (a fake runner that fails if called).
- **Hub tests:**
  - replies go only to the asking page;
  - a malformed `testSource`, `previewFolder` or `suggestFolders` is ignored without closing the
    socket;
  - scan progress is throttled;
  - `rescanFolder`.

**By hand in a real browser** (the controller). Every flow in section 3:
- the Add folder dialog with a slow folder, an empty folder and a folder already on the list;
- Manage folders;
- Run with the toast and run bar, a failed build, and Stop;
- the detail panel for a feature, an outline row and a C# test;
- the editor links in VS Code;
- the Grid with several browser tests running, focus and unfocus, and more tiles than fit;
- Live runs;
- both colour modes, 375 px and 1400 px, keyboard only, and reduced motion.

## 8. Docs

`docs/site/dashboard.md`:
- the new Projects flow with the Add folder dialog, which only reads files until you press Add;
- the detail panel;
- the editor choice;
- the run bar;
- the Grid.

`.claude/CLAUDE.md` gets one line on "replies to one page" in the dashboard bullet.

## 9. Delivery steps

1. **The visual system:** tokens, components, `ui.js`, the top bar, and the connection banner.
   The existing screens are moved onto them unchanged.
2. **Folders:** `FolderBrowser`, the new messages, scan progress, the two dialogs, and the Projects
   page restyle.
3. **The project view:** the run bar, the toast, the first-open steps, and the output drawer.
4. **Test source:** `SourceReader`, `testSource`, the detail panel, the highlighter, and the editor
   links.
5. **Grid:** the tab, tiles, focus, limits, and visibility.
6. **Live runs** restyle and link-back; docs.

## Non-goals

- Firefox and WebKit thumbnails. That is the live view's phase 3, still parked.
- Editing tests in the page.
- Themes beyond light and dark. A user-chosen accent colour.
- Visual Studio (it has no link that opens a file at a line).
- Watching files for changes, and a scheduled re-search of folders.
