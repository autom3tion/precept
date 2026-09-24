# Dashboard local trace viewer Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.

**Goal:** A trace opens in Playwright's trace viewer served by the dashboard itself, on a second loopback port, instead of trace.playwright.dev.

**Architecture:** Kestrel listens on a second free loopback port, the viewer port. It serves the trace viewer's static files, embedded at build time from the pinned Microsoft.Playwright package, and `GET /t/{token}`. The page asks `POST /api/trace` (keyed, same allow-list as `/api/artifact`) for a one-hour token and frames `http://127.0.0.1:{viewerPort}/index.html?trace=/t/{token}`. The viewer fetches the trace itself.

**Spec:** `docs/superpowers/specs/2026-09-23-dashboard-attachments-design.md`, sections "Facts this rests on", "The trace viewer" and "The trace viewer overlay".

## Global Constraints

- Branch `feat/live-dashboard`. No merge, no `VersionPrefix` bump.
- Tests use `Check`, never `Assert.That`. Every check asserted in both directions where it has two.
- Package versions stay in `Directory.Packages.props`. The Microsoft.Playwright reference is build-time only: `ExcludeAssets="all"`, `PrivateAssets="all"`, `GeneratePathProperty="true"`, so no driver reaches the tool.
- No viewer route answers on the dashboard port, and no dashboard route on the viewer port.
- Comments explain why. Docs in plain short sentences.

## Review Focus

- A token URL requested on the dashboard port, or a dashboard route (`/api/sessions`, `/`) on the viewer port, must not answer.
- A viewer-port request with a foreign Host must get 400, as on the dashboard port.
- An embedded resource name built from `%(RecursiveDir)` uses `\` on Windows; the lookup must normalise it, or every viewer file 404s there.
- `/t/{token}` must not become a way to read any file: it serves only the path the token was issued for, and issuing checks the allow-list.

---

### Task 1: The viewer port and the token route

**Files:** create `src/Precept.Dashboard/TraceViewer.cs`; modify `Precept.Dashboard.csproj`, `DashboardServer.cs`, `ArtifactEndpoint.cs` (share the allow-list check); test `tests/Precept.Tests/DashboardTraceViewerTests.cs`.

**Produces:** `DashboardServer.ViewerPort`; `POST /api/trace?run=&path=` → `{ url }`; viewer port routes `/`, `/index.html`, the viewer's files, `/t/{token}`, `/ping`.

- [ ] Write the tests (RED): token issued for a reported trace and its URL serves the bytes on the viewer port; unreported path → 404 and no token; no key → 401; unknown token → 404; `/t/{token}` on the dashboard port → not served; viewer port serves `index.html` and `sw.bundle.js` with `frame-ancestors` naming the dashboard's origin, `nosniff`, `no-referrer`; viewer port with a foreign Host → 400; viewer port `/api/sessions` with the key → 404; `/ping` → 204.
- [ ] Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:DashboardTraceViewerTests"`. Expected: FAIL (no `ViewerPort`, compile error first; then 404s).
- [ ] Embed the viewer: `PackageReference Include="Microsoft.Playwright"` with the three flags; `EmbeddedResource Include="$(PkgMicrosoft_Playwright)/.playwright/package/lib/vite/traceViewer/**"` with `LogicalName="traceviewer/%(RecursiveDir)%(Filename)%(Extension)"`. The lookup replaces `\` with `/`.
- [ ] Listen on the second port, branch the pipeline on `Connection.LocalPort` after the Host check, serve the viewer, issue and redeem tokens.
- [ ] Run the class, then `--precept-filter "name:*Dashboard*"`. Expected: PASS.
- [ ] Commit: `feat: dashboard serves Playwright's trace viewer on a port of its own`.

### Task 2: The page opens traces in the local viewer

**Files:** `wwwroot/attachments.js`, `StaticAssets.cs` (CSP `frame-src` from the viewer port), `app.css` if needed; test `DashboardArtifactTests.PagePolicyAllowsOnlyTheTraceViewer` becomes "frames only the dashboard's own viewer".

- [ ] Change the CSP test to expect `frame-src http://127.0.0.1:{ViewerPort} http://localhost:{ViewerPort}` (RED), then make the policy per server (GREEN).
- [ ] `showTrace`: `POST /api/trace` with the key and the busy state; 404 → the usual toast; open the full dialog with an iframe of the returned URL. **Download** fetches through `/api/artifact` when pressed. Remove `traceViewer`, `traceDelay`, the note and **Load trace again**.
- [ ] Hand check: a cold Chromium, and one launched with `--test-third-party-cookie-phaseout`, show the trace from both panels; Download works; the network cut from the internet still shows it.
- [ ] Commit: `fix: dashboard opens a trace in the viewer it serves itself, offline too`.

### Task 3: Documentation and checks

- [ ] `docs/site/dashboard.md`: the Artifacts section says the viewer is Playwright's own, served by the dashboard, and works offline; drop the internet and **Load trace again** lines. Security: the viewer has a port of its own so the tested app's snapshots never share the page's origin.
- [ ] `.github/skills/precept-running/SKILL.md`: "the hosted trace viewer" → "Playwright's trace viewer, served by the dashboard".
- [ ] `.claude/CLAUDE.md`: one sentence in the dashboard-key bullet on the viewer port and why.
- [ ] Run the docs build, the full suite, the three `--check` scripts, and `eng/verify-packages.sh` (the csproj changed).
- [ ] Commit: `docs: the dashboard's trace viewer runs locally`.
