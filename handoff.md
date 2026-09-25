# Handoff: the Precept dashboard

Branch: `feat/live-dashboard`, pushed to GitHub at `065bcd8`. Local and remote match. It is 118 commits ahead of `main`, whose latest commit is `a240dda`, the v0.12.0 release.

## 0. Resume here (updated 2026-09-24)

**Waiting on the user:** they're testing `0.13.0-rc.2` on a real project on the work PC. Next work comes from their feedback. Nothing is in progress, nothing is running, and the working tree is clean except for the untracked `.claude/launch.json`.

**Finished in the last session: dashboard attachments.**
- **Spec:** `docs/superpowers/specs/2026-09-23-dashboard-attachments-design.md`, revised as the work went.
- **Plans:** `docs/superpowers/plans/2026-09-23-dashboard-attachments.md` and `…/2026-09-24-dashboard-local-trace-viewer.md`.

What exists now:
- **Serving files:** `GET /api/artifact` serves only the exact paths a run reported, for that run only. It needs the key in the `X-Precept-Key` header, and answers the same 404 for an unknown run, an unreported path and a missing file.
- **Artifact tiles:** the Artifacts section in both detail panels is a grid of tiles (`attachments.list` in `wwwroot/attachments.js`). There are no local paths on screen and no Download: each tile has a copy-path icon. A screenshot's tile shows the image as its thumbnail.
- **Opening a file:** a click opens images, videos and text in the page dialog. Text is shown as text, cut at 1 MB. A file that can't be shown is a slim row with **Copy path**. A retried test's files are labelled "Attempt n of m".
- **Trace viewer:** the dashboard embeds Playwright 1.62's static viewer at build time, from a build-only Microsoft.Playwright reference. It serves it on a **second loopback port** that answers nothing else and sends `frame-ancestors 'none'`.
  - A trace tile opens a new tab inside the click, then points it at `index.html?trace=/t/{token}`. The one-hour token comes from `POST /api/trace`, which uses the same allow-list.
  - It works offline and with third-party cookies blocked.
  - The page's CSP has no `frame-src`.

What was learned (see section 5 for the approaches that failed):
- WebKit (Safari) can't run Playwright's viewer inside a frame, served from anywhere. As a page of its own it works.
- The desktop app's built-in browser pane can't register any service worker, so no trace viewer runs there. It also refuses clipboard writes. Check the dashboard in a real browser.
- A trace from a Playwright newer than 1.62 may not open in the embedded viewer. The docs give the `playwright.ps1 show-trace` fallback.
- Firefox is unchecked: Playwright's Firefox wouldn't launch on this machine.

**Deferred minors from the two final reviews** (not fixed, for the user to decide):
- the row comment claims the artifact buttons are blocked offline; they aren't;
- macOS uses case-insensitive path matching, which could serve a case variant on a case-sensitive volume (key holder only);
- a `TestFinishedMessage` with `"artifacts": null` ends that run's connection (the real feed never sends it);
- `response.blob()` failing mid-body shows no toast;
- a file is read whole even when only the first 1 MB is shown;
- no test pins a Windows alternate-separator path spelling;
- a trace token outlives its run by up to an hour;
- opening the dashboard as `localhost` by hand could matter to a browser blocking third-party storage (less relevant now that the viewer opens in a tab);
- token expiry is untested;
- the viewer's 1.6 MB of files are copied into memory at startup;
- nothing fails the build if the viewer files are missing.

**Local helper:** `.claude/launch.json` (untracked) has configs `dashboard` (`--no-browser`) and `dashboard-demo` (opens the default browser). Both use port 5178 and `--no-build`, so build `src/Precept.Dashboard` first. Stream artifacts into it with:
`PRECEPT_WEB__TRACE=Always PRECEPT_WEB__VIDEO=Always PRECEPT_WEB__HAR=Always PRECEPT_WEB__SCREENSHOT=Always dotnet run --project samples/Precept.Sample.Tests -- --precept-filter "web"`

## 1. Goal

The next Precept release should include a fully working dashboard: `precept-dashboard`, a local tool that opens in the browser. All the work is on one branch, `feat/live-dashboard`, so a release can be prepared from it. Nothing goes to `main` until the user decides to merge.

What the dashboard does:

- **Live runs:** watch local test runs as they happen, with each test's log and a live screencast of Chromium browsers.
- **Projects:** find the Precept test projects on this machine, list their tests, and run a single test, a suite or all of them, in a chosen environment.
- **Grid:** a wall of live tiles, one for each running browser.
- **Look:** modern and easy to read, with visible feedback for every action, and a light and a dark mode.

## 2. Current state

**Done, reviewed and pushed:**

| Piece | Spec | Plan |
|---|---|---|
| Live view, phases 1 and 2 (Chromium) | `docs/superpowers/specs/2026-09-22-live-dashboard-design.md` | `docs/superpowers/plans/2026-09-22-live-dashboard-phase-1.md`, `…-phase-2.md` |
| Projects: catalog, listing, running, page key | `docs/superpowers/specs/2026-09-23-dashboard-projects-design.md` | `docs/superpowers/plans/2026-09-23-dashboard-projects.md` |
| UI/UX overhaul: Graphite look, dialogs, run bar, detail panel, Grid | `docs/superpowers/specs/2026-09-23-dashboard-ux-design.md` | `docs/superpowers/plans/2026-09-23-dashboard-ux.md` |
| Attachments: artifact tiles, served files, local trace viewer | `docs/superpowers/specs/2026-09-23-dashboard-attachments-design.md` | `docs/superpowers/plans/2026-09-23-dashboard-attachments.md`, `…/2026-09-24-dashboard-local-trace-viewer.md` |

**Checks at `065bcd8`:**
- the full suite: 916 passed, 0 failed;
- the build has no warnings;
- `eng/schema.sh --check`, `eng/set-version.sh --check` and `eng/release-notes.sh --check`;
- the docs build (`dotnet run --project eng/DocsBuilder`);
- `eng/verify-packages.sh`, last run at `e20cea2`, after the csproj change. The Dashboard nupkg carries no Playwright files; the viewer is embedded in its dll.

**Parked, on purpose:** live view phase 3, which adds screenshots for Firefox and WebKit. Its plan is written (`docs/superpowers/plans/2026-09-23-live-dashboard-phase-3.md`), and the user asked to do it later. Until then, only Chromium browsers show a live picture, in Live runs and in the Grid.

**Prerelease:**
- `0.13.0-rc.1` was packed from `914af23` and tested earlier.
- `0.13.0-rc.2` was packed from `065bcd8` with `eng/pack.sh --version 0.13.0-rc.2 --output artifacts/precept-0.13.0-rc.2`: 17 packages plus symbols, in the git-ignored `artifacts/`. The user is testing it on a real project.
- Nothing has been published to nuget.org. The next test build would be `0.13.0-rc.3`.

**Running now:** nothing. The demo dashboard has been stopped.

## 3. Active files

**Server (`src/Precept.Dashboard`):**
- `DashboardServer.cs`: startup and wiring. `PublicPaths` lists every route that is open without the page key; anything else is refused by default.
- `PageKey.cs`: checks the page key, which the page keeps in `localStorage` and sends as `/ui?key=` or `X-Precept-Key`.
- `BrowserOpenFile.cs`: the owner-only redirect file the dashboard opens, so the key never appears on a command line.
- `UiHub.cs`: the page sockets, broadcasts, and per-page replies through `UiPage`.
- `UiMessages.cs`: every message the dashboard sends to the page.
- `StaticAssets.cs`: embedded page files, including the icon linked from `assets/precept-icon.*`, and the page CSP.
- `ArtifactEndpoint.cs`: `/api/artifact` and `/api/trace`, with the one allow-list (`IsServable`). `SessionStore.cs` holds `DashboardSession.ArtifactPaths`, and `RunEndpoint.cs` fills it from each `TestFinishedMessage`.
- `TraceViewer.cs`: the viewer port. It serves the embedded viewer files (`traceviewer/*` resources from `Precept.Dashboard.csproj`), and issues and redeems tokens.
- `Projects/`:
  - `ProjectCatalog.cs` and `CatalogFile.cs`: the project list, stored beside the address file as `dashboard-projects.json`;
  - `ProjectScanner.cs` and `ProjectInspector.cs`: finding projects in folders, and reading each one;
  - `FolderBrowser.cs`: folder suggestions and the preview search, both file-only;
  - `ProjectsHub.cs`: handles the page's project commands;
  - `TestLister.cs`, `ProjectBuild.cs`, `ProcessRunner.cs` and `IProcessRunner.cs`: building a project and listing its tests;
  - `RunLauncher.cs`: starting and stopping runs;
  - `SourceReader.cs`: cuts a test's Gherkin scenario or C# method out of its source file, inside the project only;
  - `UiPage.cs`: the per-page reply handle.

**Page (`src/Precept.Dashboard/wwwroot`), plain JS with no build step:**
- `index.html` and `app.css`: the shell, and the Graphite tokens for light and dark.
- `theme.js`: applies the saved theme before the first paint, and runs the sun/moon toggle.
- `app.js`: the router, the socket, the page key, Live runs, and watches and frames.
- `ui.js`: toasts, dialogs (with `size`), busy buttons and the connection banner.
- `attachments.js`: the artifact tiles and rows, thumbnails, copy path, the in-page viewers, and opening a trace in a tab.
- `projects.js`: the Projects page, the project view and the run bar.
- `folders.js`: the Add folder and Manage folders dialogs.
- `detail.js`, `highlight.js` and `editor.js`: the test detail panel, source highlighting and editor links.
- `grid.js`: the Grid view.

**Runner side (`src/Precept.TestPlatform`):**
- `Dashboard/DashboardFeed.cs`: a run's connection to the dashboard.
- `Dashboard/RunOrigin.cs`: reads `PRECEPT_DASHBOARD_LAUNCH` and the project path.
- `PreceptCommandLineProvider.cs`: `--precept-list-json` and `--precept-tests`.
- `Discovery/PreceptTestListing.cs`: the test listing file.

**Shared:** `src/Precept.Tooling`, the project-reading code used by both the MCP server and the dashboard.

**Tests (`tests/Precept.Tests`):**
- `DashboardUxServerTests.cs`, `FolderBrowserTests.cs`, `SourceReaderTests.cs`;
- `ProjectCatalogTests.cs`, `TestListerTests.cs`, `RunLauncherTests.cs`;
- `DashboardPageKeyTests.cs`, `DashboardFeedTests.cs`;
- `DashboardArtifactTests.cs`: the artifact route, the trace tokens, the viewer port and both CSPs;
- plus the other `Dashboard*Tests`.

**Docs:**
- `docs/site/dashboard.md` and `docs/site/filtering.md`;
- `.claude/CLAUDE.md`, the dashboard bullets.

## 4. Changes made

**Projects feature:**
- Discovery from folders you add, and from runs.
- Listing tests through `--precept-list-json`.
- Running tests from the page: one test, a suite or all, in a chosen environment. A run started from the page connects to the dashboard before its first test, so its results show live.
- One run per project at a time, with Stop.
- Every argument is built by the server from the catalog. The page never sends a path or a command line.

**Security:**
- The page key lives in the browser's per-origin storage, not in a cookie. Cookies would leak it to every port on 127.0.0.1.
- The browser is opened through a `0600` redirect file, so the key is never on a command line.
- Every route is refused unless it is in the public list.
- Source files are read only inside the project, symlinks included, and only `.feature` and `.cs` files up to 1 MB.

**UI/UX overhaul:**
- The Graphite design, in light and dark, with a sun/moon toggle stored under `precept-theme`, the same key as the docs site.
- The Precept icon in the tab and the top bar.
- Feedback everywhere: busy buttons, toasts, a connection banner, and a confirm before anything is removed.
- **Add folder:** suggestions as you type, and a preview of what will be found.
- **Manage folders:** each folder's project count and search progress, with search again and remove.
- **Project view:**
  - the run bar goes Building, then Running n/m, then Finished, with Stop and Open live run →;
  - a toast on launch;
  - a first-open screen and an output drawer.
- **Detail panel:** Source and Last run tabs, highlighting, and editor links for VS Code, Insiders, Cursor and JetBrains Rider.
- **Grid:** thumbnail watches capped at 48 tiles, and a focus overlay.
- **Live runs:** restyled, with a link back to the project that started each run.

**Runner fixes:**
- A fast run started from the dashboard now reaches it.
- `--precept-list-json` requires `--list-tests`.

## 5. Failed attempts

These were tried, found wrong, and replaced:

- **Page key in a cookie.** Replaced by `localStorage`, because cookies ignore ports and every service on 127.0.0.1 would have received the key.
- **Opening the keyed URL directly.** It showed up in other users' process lists. Replaced by the `0600` redirect file.
- **Launched runs connecting only at the end.** Runs under 100 ms finished before connecting. Connecting at the end only fixed that without logs or failure text. Launched runs now connect before their first test too.
- **The Grid rendering only on `requestAnimationFrame`.** That paused in a hidden page, so no tiles appeared. `queueRender` now also sets a 250 ms timer.
- **The plan's own code, fixed in review:**
  - stacked dialogs closing together on one Esc;
  - `busy()` re-enabling a button that was disabled for another reason;
  - a race in the preview swap;
  - a quadratic regex in the Gherkin highlighter;
  - size and extension checks that looked at a symlink instead of its target.
- **A folder note replayed to every page.** It stuck on every page, reloads included. Now a note travels only in the reply to its own command.
- **Splitting the first-open screen into "Build" and "List" steps.** The SDK prints its output in the machine's language (Russian here), so the page can't tell the steps apart. It is one step.
- **Traces in trace.playwright.dev inside a frame, handed over with `postMessage`.** The page can't tell when the viewer listens, and a second post resets what the user selected. Posting once after 750 ms, plus a **Load trace again** button, still never showed a trace for the user. Replaced by a viewer the dashboard serves itself.
- **The local viewer inside a dialog frame.** It worked in Chromium, but WebKit gives the viewer's service worker no client for a framed page, and it didn't work for the user either. Traces now open in a tab of their own.
- **`size: "full"` as a bare class on the dialog.** It collided with the existing `.full` rule for the live picture. Size classes are now `dialog-<size>`.
- **Download buttons and printed paths on artifacts.** The user rejected both, because the files are already local. Now there are tiles, with copy path.
- **Environment trap, not a code bug:** a long-running MSBuild worker that loaded the Reqnroll generator from another copy of the repository fails the next build with "Assembly with same name is already loaded". Run `dotnet build-server shutdown` and build again.

## 6. Next steps

1. **The user tests `0.13.0-rc.2` on a real project** and gives feedback. Act on it first.
   - **Optional:** a **Show in Finder/Explorer** icon on artifact tiles. It was offered and not built, and would reveal a reported file's folder from the dashboard.
2. **Decide when to do phase 3,** Firefox and WebKit screenshots. The plan is ready, and it would also bring those browsers to the Grid.
3. **Optional polish,** from the reviews' remaining small items:
   - after a reload, earlier runs of a project lose their "from Projects" link;
   - the phone-width detail sheet doesn't trap keyboard focus;
   - the detail panel's tabs have no tabpanel roles or arrow-key navigation;
   - "already searching" isn't checked atomically in every scan path.
4. **Release, when the user is ready:**
   - merge `feat/live-dashboard` into `main` through a pull request, since merges are squashed;
   - the PR title decides the version, and a `feat:` gives 0.13.0;
   - `release-on-merge.yml` then versions, packs and publishes.

   Never push to `main`, and never merge without the user asking.
