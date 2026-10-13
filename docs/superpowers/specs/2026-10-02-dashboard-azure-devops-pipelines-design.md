# Precept dashboard — Azure DevOps pipelines and CI results

Status: **draft, brainstorming paused**. Nothing here is approved for implementation. Sections 3 and
4 are decided; section 7 lists what is still open, in the order to pick it up. Date: 2026-10-02.

This document records a brainstorming session about making Precept the place an automation engineer
works from: code, runs, pipelines and results in one window, inside VS Code. It covers the first
module only, and names the later ones so the first is designed with them in mind.

---

## 1. Why

The goal is a "QA IDE": VS Code as the one place for quality engineering work, not only for writing
test code. The person it is for is an **automation engineer** who already writes test code.

What they should be able to do without leaving the editor:

- see pipeline runs, and start one, with no Azure DevOps page open;
- see local runs and CI runs of the same tests in one place;
- have a pipeline linked to the test project it runs;
- later: have test cases and specs linked to the real tests, ask agents for help, and read analytics.

The UI has to be a responsive dashboard, not VS Code's default list views.

## 2. What already exists

Most of the pieces are in Precept already. Verified by reading the code on 2026-10-02:

| Piece | Where | State |
|---|---|---|
| Dashboard UI | `src/Precept.Dashboard`, `src/Precept.Dashboard.Client` | Live runs, Projects, artifacts, trace viewer. Local runs only. Keeps the last 20 runs in memory and forgets them on close. |
| Blazor page | `feat/live-dashboard-blazor` | Phases 0 to 4 built. The switch (phase 5) is outstanding. See `2026-09-24-dashboard-blazor-design.md`. |
| Test case links | `src/Precept.Reporting.AzureDevOps` | Results are filed against Test Case work items named by `[41207]` in a title or a `@tc:` tag. |
| CI result identity | `AzureDevOpsReporter.cs` | Each result is filed with `automatedTestName` = `{ClassName}.{MethodName}` and, when `BuildId` is set, linked to the build. |
| Connection settings | `PreceptAzureDevOpsSettings` | A project's `precept.json` may already name `OrganizationUrl` and `Project` under `Reporting:AzureDevOps`. |
| Agent tools | `src/Precept.Mcp` | Answers agents out of the real code. Knows nothing about runs or pipelines. |
| VS Code extension | `autom3tion/precept-vscode` (separate repository) | Its own activity bar container with three tree views: Tests, Configuration, Report. No webview. |

What is missing for the goal in section 1:

- **CI runs.** A run never looks for the dashboard on a build agent, so the dashboard knows nothing
  about CI.
- **Pipelines.** Nothing lists or triggers Azure DevOps pipeline runs.
- **The dashboard inside VS Code.** It opens in a browser.

## 3. Decisions made

1. **It is part of Precept, not a separate product.** The dashboard is the UI; the VS Code extension
   hosts it in a panel. Considered and rejected:
   - *New dashboard views as TypeScript webviews in `precept-vscode`.* It duplicates the dashboard in
     the language the Blazor move is leaving.
   - *A framework-agnostic product.* Largest audience, but it needs an adapter per test framework
     and gives up Precept's test ids, live feed and test case links. A far larger build.

   The cost of this decision is reach: it serves people who adopt Precept, and nobody else.
2. **Azure DevOps first.** Other CI systems are out of scope for this module.
3. **Module 1 comes first** (section 4), because every later module depends on its model of one
   test with one identity across local and CI runs.
4. **Configuration is a settings screen in the dashboard**, not an environment variable. The flow:
   1. Open *Settings → Azure DevOps integration* and paste an access token.
   2. Pick the organization, then the team project.
   3. The dashboard lists that project's pipelines, and the user ticks the ones they care about.
   4. Only the ticked pipelines appear in the dashboard.
5. **The token never goes back to the page** once saved. The page sees "connected as …" and nothing
   else. (Where the server keeps it is open: section 7.)

## 4. Scope of module 1: runs and results

In scope:

- The settings flow in decision 4.
- For each selected pipeline: its recent runs, their status, and a button to start one.
- CI results shown on the same tests as local results, with recent history.
- The dashboard opened in a VS Code panel by `precept-vscode`.

Not in scope, by module, in the order they would follow:

| Module | What it adds |
|---|---|
| 2. Test case linking | Tests tied to Azure DevOps test cases in the UI, with gaps shown both ways. |
| 3. Spec linking | Feature files or requirements tied to the tests that cover them. |
| 4. Agent tools | `Precept.Mcp` answers questions about runs, failures and links. |
| 5. Analytics | Flaky tests, duration trends, test case coverage. |

Also parked: element inspection and locator picking for web and mobile, and a locator-quality
check. Both came up in the session and would be later modules.

## 5. What is known about the hard parts

**Matching CI results to local tests.** `automatedTestName` gives class and method, which is enough
for most tests. Two known gaps: every row of a scenario outline shares one method name, and a
renamed test loses its link. This is where most of the design effort will go.

**Embedding in VS Code.** Both dashboard pages send `frame-ancestors 'none'` (`ClientAssets.cs`,
`StaticAssets.cs`), so a VS Code panel cannot frame them today. The proposed fix is to allow VS Code
webviews as a frame parent only when the extension asks for it. The page keeps its own origin
inside the frame, so `DashboardOrigin.IsOwn` and the page key should work unchanged. **This has not
been tried in a real VS Code panel**, and third-party storage rules inside a webview frame may
affect where the page keeps its key. The trace viewer cannot run framed and stays in a browser tab.

**Run status.** Azure DevOps offers no push feed the dashboard can use here, so run status has to
be polled without flooding the API or showing stale state.

**History.** CI history can be read from Azure DevOps on demand. One timeline of local and CI runs
means deciding whether local runs are saved, which they are not today.

**Listing organizations.** Believed, not verified: Azure DevOps lists a user's organizations only
for a token created with "All accessible organizations". If so, the organization has to be a field
the user can type, pre-filled from `Reporting:AzureDevOps:OrganizationUrl` when the project names
one, with a pick list only when the token allows it. Projects and pipelines list with either kind
of token.

## 6. Prerequisite

New screens are built on the Blazor page only. The switch in
`2026-09-24-dashboard-blazor-design.md` (phase 5) lands first, or every screen is built twice.

## 7. Open questions, in order

Questions 5 and 6 are answered by `2026-10-12-dashboard-connects-to-runs-design.md`, which is
implemented: local runs are kept, in the dashboard's own store (its section 6.3), and a run on a
build agent writes the same record a local run does (its section 5.1), which is what this part will
read.

1. **Where the server keeps the token.** Options discussed:
   - an owner-only file under `~/.precept`, encrypted with the per-user protection Windows offers
     and plain text elsewhere (recommended: one small piece of code, survives restarts);
   - the operating system's credential store (strongest, three implementations, often absent on
     Linux without a desktop);
   - memory only (nothing on disk, pasted at every start).
2. **How a pipeline is linked to a test project.** One pipeline may run several projects, and one
   project may run in several pipelines. Not discussed yet.
3. **Which token scopes the screen asks for**, and what it shows when one is missing.
4. **How scenario outline rows and renamed tests are matched** (section 5).
5. **Whether local runs are persisted**, and how many.
6. **How a CI run's results are found**: through the test runs the reporter files (needs the
   reporter enabled and `BuildId` set), through the build's published test results, or both.
7. **Polling**: interval, back-off, and what stops it.
8. **The VS Code proof**: frame a dashboard page in a panel before any design depends on it.
9. **Who starts the dashboard for the extension**: the extension, or the user.

Once these are settled the remaining steps are: approaches with trade-offs, the design in sections,
a review of this document, and then an implementation plan.

## 8. Background: what was ruled out before this

The session started wider, as open-source quality tool ideas for web and mobile testing. A locator
linter was the first pick, then dropped in that form after a search found the JavaScript and Python
side already served (`eslint-plugin-playwright`, Biome's Playwright rule, QAPAL, several
self-healing libraries). No equivalent was found for .NET or for Appium. That gap is still open and
is what the parked locator-quality module in section 4 would address.
