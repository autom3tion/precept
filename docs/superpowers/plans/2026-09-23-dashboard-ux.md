# Dashboard UI/UX Overhaul Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Rebuild the dashboard page in the Graphite visual language, with visible feedback for every action. Add the **Add folder** and **Manage folders** dialogs, the run bar and launch toast, a test detail panel with source and editor links, and a **Grid** view of every running browser.

**Architecture:** The server gains two small readers:
- `FolderBrowser` gives folder suggestions and a file-only preview of what a folder holds.
- `SourceReader` cuts a scenario or method out of a test's source file.

The server also gains per-page replies, since until now every message went to every page, plus folder scan progress. The page stays plain HTML, CSS and JS. The styles are rewritten around tokens, and the new behaviour lives in small focused scripts (`ui.js`, `highlight.js`, `editor.js`, `folders.js`, `detail.js`, `grid.js`) beside the existing `app.js` and `projects.js`.

**Tech Stack:** .NET 10, ASP.NET Core (the `precept-dashboard` tool), plain ES2022 JavaScript and CSS custom properties, and Precept's own test runner for the framework tests.

**Spec:** `docs/superpowers/specs/2026-09-23-dashboard-ux-design.md`

## Global Constraints

- The page stays plain HTML, CSS and JavaScript served from `wwwroot`. No framework, no build step, no CDN. The CSP is unchanged: scripts only from `'self'`.
- Test-, project- and file-provided text reaches the DOM only through `textContent` (the `el()` helper in `app.js`) or attributes. Highlighted source is built from text nodes and `<span>` elements, never from HTML strings. No `innerHTML` anywhere.
- Every new request needs the page key. The page never sends a file path to read: `testSource` sends a project id and a test id.
- The only new page-supplied path is the partial path typed into the Add folder dialog. Suggestions and the preview only read directory entries, and the preview never starts MSBuild.
- `DashboardProtocol.Version` does not change. Only the page-to-dashboard messages change.
- Every new script is added to `StaticAssets.Files` **and** to `DashboardServer.PublicPaths`. The shell and scripts are public, and only `/ui` and `/api/*` need the key.
- Limits:
  - suggestions: at most 50;
  - preview: depth 8 and 500 candidates, the `ProjectScanner` limits;
  - source file: at most 1 MB, `.feature` or `.cs` only;
  - C# fallback: 40 lines around the test, if braces don't close within 400 lines;
  - Grid: at most 48 watched tiles, with `thumb` 320 px at 1 fps;
  - scan-progress messages: at most one per folder every 200 ms;
  - finished Grid tiles stay 10 s.
- Graphite tokens (dark / light):
  - backgrounds `#101115` `#14151a` `#1b1d24` / `#ffffff` `#f7f7f9` `#eef0f4`;
  - borders `#22242c` `#2a2d36` / `#e2e3e8` `#d4d6de`;
  - text `#e7e8ee`, muted `#8b8e9c` / `#1c1d22` `#5d6070`;
  - accent `#7c8cff` / `#4f5bd5`;
  - passed `#4ade80` / `#15803d`, failed `#f87171` / `#b91c1c`, skipped `#f0c878` / `#a16207`, idle `#3a3d48` / `#c9cbd3`.
- Radius 7 / 10 / 12 px (controls / cards and panels / dialogs); spacing on a 4 px grid; motion 120–180 ms, none under `prefers-reduced-motion`.
- Editor link formats:
  - `vscode://file/<path>:<line>`, `vscode-insiders://file/<path>:<line>`, `cursor://file/<path>:<line>`;
  - `jetbrains://rider/navigate/reference?path=<path>&line=<line>`;
  - the choice is stored in `localStorage` under `precept-dashboard-editor`, default `vscode`.
- Framework tests use the `Check` helper (`tests/Precept.Tests/Assert.cs`), never Precept's assertions. Declare them with `[TestSuite("…")]`, `[TestCategory("unit")]` and `[Test("sentence")]`.
- Comments explain why, never what. `TreatWarningsAsErrors` is on.
- One conventional commit per task, ending with a blank line and `Co-Authored-By: <model> <noreply@anthropic.com>`. Never push, and never touch `main`.
- Commands:
  - a subset: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*X"`;
  - the full suite: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`;
  - scripts: `node --check <file>`.
- **Page tasks** (1, 4, 5, 7, 8, 9) have no JS test harness. The controller checks them by hand in a real dashboard, run from a `git archive HEAD` copy with `PRECEPT_DASHBOARD_FILE` pointing at a scratch folder. Implementers smoke-test the same way and stop processes by PID, never with `pkill -f Precept.Dashboard`.

## Review Focus

1. **A symlink inside the project that points outside it** must be refused by `SourceReader`, not read. Test in Task 6.
2. **Stale preview results.** Typing `~/work/a`, then `~/work/acme`, must never show `a`'s results under `acme`. The server cancels the old preview, and the page ignores any `folderPreview` whose `previewId` is not the current one. Server test in Task 2; page rule in Task 4.
3. **Hostile text** in a scenario, a test name or a folder name (`<img src=x onerror=alert(1)>`) must show as text everywhere, including in highlighted source. Highlighter rule and self-check in Task 7.
4. **Grid churn.** Tests that open and close browsers, or scroll tiles in and out of view, must not leak watches. The page never holds more than 48 thumb watches, and every tile that leaves sends `unwatch`. Page rule and hand check in Task 8.
5. **A page that closes mid-preview** leaves no search running. `PageClosed` cancels it. Test in Task 2.

---

## File Structure

**Server, `src/Precept.Dashboard/`**

| File | Change | Responsibility |
|---|---|---|
| `UiHub.cs` | modify | `UiCommand` gains `PreviewId` and `RequestId`; project commands get a `UiPage` (id and a send-to-this-page action); `PageClosed` on disconnect |
| `UiMessages.cs` | modify | `FolderSuggestions`, `FolderPreview`, `TestSourceResult`; `Folders` carries `FolderView` objects |
| `Projects/UiPage.cs` | create | `record UiPage(Guid Id, Action<byte[]> Send)` with `UiPage.None` |
| `Projects/FolderBrowser.cs` | create | `Suggest` and `PreviewAsync` |
| `Projects/ProjectScanner.cs` | modify | optional `onFolder` and `onFound` callbacks |
| `Projects/ProjectCatalog.cs` | modify | per-folder `FolderView` (count, searched at, searching), `RescanFolderAsync`, `foldersChanged` callback |
| `Projects/ProjectsHub.cs` | modify | the new commands; per-page previews; throttled folder progress |
| `Projects/SourceReader.cs` | create | the Gherkin and C# cut-outs |
| `DashboardServer.cs`, `StaticAssets.cs` | modify | wiring; new public scripts |

**Page, `src/Precept.Dashboard/wwwroot/`**

| File | Change | Responsibility |
|---|---|---|
| `app.css` | rewrite | tokens, light and dark, components |
| `index.html` | rewrite | shell: top bar with 3 tabs, ⚙ menu, banner, views, toast region, script tags |
| `ui.js` | create | `ui.toast`, `ui.dialog`, `ui.busy`, `ui.spinner`, `ui.progress`, `ui.banner` |
| `highlight.js` | create | `highlight.gherkin(lines)` and `highlight.csharp(lines)`, returning DOM nodes |
| `editor.js` | create | `editor.current()`, `editor.set(id)`, `editor.link(absPath, line)`, `editor.label()` |
| `folders.js` | create | `folders.openAdd()`, `folders.openManage()`, `folders.onMessage(m)` |
| `detail.js` | create | `detail.open(projectId, testId, tab)`, `detail.close()`, `detail.onMessage(m)`, `detail.render()` |
| `grid.js` | create | `grid.render()`, `grid.desiredWatches()` |
| `app.js` | modify | routing (3 tabs), message routing to the new modules, watch merging with the grid, Live runs restyle |
| `projects.js` | modify | the Projects page, the project view, the run bar and toast, the output drawer |

**Tests, `tests/Precept.Tests/`:** `FolderBrowserTests.cs` (new), `SourceReaderTests.cs` (new), `DashboardUxServerTests.cs` (new), plus `ProjectCatalogTests.cs` (extended).

---

### Task 1: The Graphite visual system and the new shell

**Files:**
- Rewrite: `src/Precept.Dashboard/wwwroot/app.css`, `src/Precept.Dashboard/wwwroot/index.html`
- Create: `src/Precept.Dashboard/wwwroot/ui.js`
- Modify: `src/Precept.Dashboard/wwwroot/app.js` (the tab router gains `grid`, the connection banner), `src/Precept.Dashboard/wwwroot/projects.js` (class names only), `src/Precept.Dashboard/StaticAssets.cs`, `src/Precept.Dashboard/DashboardServer.cs` (`PublicPaths`)

**Interfaces:**
- Produces `window.ui`:
  - `ui.toast({ text, kind = "info" | "success" | "error", action?: { label, onClick }, sticky = kind === "error" })` returns `{ close() }`.
  - `ui.dialog({ title, subtitle?, body: Node, actions: [{ label, kind: "primary" | "ghost" | "danger", onClick }] })` returns `{ close(), el, setBusy(label, on), setActions(list) }`. It traps focus, closes on `Esc`, and returns focus on close.
  - `ui.busy(button, on)` toggles `aria-busy` and `disabled`, and swaps the icon for a spinner.
  - `ui.spinner()` returns a node.
  - `ui.progress(fraction | null)` returns a node with `.set(fraction | null)`. `null` means indeterminate.
  - `ui.banner(text | null)` shows or hides the connection banner.
- `route()` in `app.js` returns `{ tab: "projects" | "live" | "grid", projectId? }`. `#/grid` routes to the grid view, which is an empty-state placeholder until Task 8.

- [ ] **Step 1: Write `app.css` from scratch.** Put the tokens on `:root`, the light values under `@media (prefers-color-scheme: light)`, and the components. The token block:

```css
:root {
  color-scheme: dark light;
  --bg: #101115; --bg-1: #14151a; --bg-2: #1b1d24;
  --line: #22242c; --line-2: #2a2d36;
  --text: #e7e8ee; --muted: #8b8e9c;
  --accent: #7c8cff; --accent-soft: #7c8cff26; --accent-ink: #0b0c10;
  --pass: #4ade80; --fail: #f87171; --skip: #f0c878; --idle: #3a3d48;
  --r-control: 7px; --r-card: 10px; --r-dialog: 12px;
  --font: -apple-system, BlinkMacSystemFont, "Segoe UI", Inter, system-ui, sans-serif;
  --mono: ui-monospace, "SF Mono", Menlo, Consolas, monospace;
  --shadow: 0 8px 24px #0008; --fast: 140ms;
}
@media (prefers-color-scheme: light) {
  :root {
    --bg: #f7f7f9; --bg-1: #ffffff; --bg-2: #eef0f4;
    --line: #e2e3e8; --line-2: #d4d6de;
    --text: #1c1d22; --muted: #5d6070;
    --accent: #4f5bd5; --accent-soft: #4f5bd522; --accent-ink: #ffffff;
    --pass: #15803d; --fail: #b91c1c; --skip: #a16207; --idle: #c9cbd3;
    --shadow: 0 8px 24px #0002;
  }
}
@media (prefers-reduced-motion: reduce) { :root { --fast: 0ms; } }
```

The components, each a class:
- `.btn` with `.btn.primary`, `.btn.ghost`, `.btn.danger`, `.btn[aria-busy=true]`, and `.icon-btn`;
- `.chip` with `.chip.env` and `.chip.pass`/`.fail`/`.skip`;
- `.card`, `.panel`, `.dialog-backdrop` and `.dialog` (with `.dialog-head`, `.dialog-body`, `.dialog-foot`);
- `#toasts` and `.toast` (with `.toast.success`/`.error`);
- `.spinner` (a 12 px ring rotating in 0.8 s; a static "…" under reduced motion);
- `.progress` (a 3 px bar; `.progress.indeterminate` animates a 30% segment);
- `.banner`, `.empty` (the empty state), `.dot` (with `.pass`/`.fail`/`.skip`/`.running`/`.idle`/`.stopped`);
- `.tabs` in the top bar, and `.menu` (the ⚙ popover).

Keep the class names the live view already uses (`.panes`, `.pane`, `.list`, `.detail`, the log classes and the frame classes) and restyle them with the tokens, so Live runs keeps working. Under `max-width: 900px`, panes stack and dialogs fill the width with 16 px margins.

- [ ] **Step 2: Write `ui.js`.**

```js
"use strict";
// Shared feedback pieces. Every node is built with el() from app.js, so no text is ever parsed as HTML.
window.ui = (() => {
  const region = () => document.getElementById("toasts");

  function toast({ text, kind = "info", action = null, sticky = kind === "error" }) {
    const close = () => { node.classList.add("leaving"); setTimeout(() => node.remove(), 160); };
    const node = el("div", { class: `toast ${kind}`, role: kind === "error" ? "alert" : "status" },
      el("span", { class: "toast-text" }, text),
      action ? el("button", { class: "btn ghost", type: "button", onclick: () => { action.onClick(); close(); } }, action.label) : null,
      el("button", { class: "icon-btn", type: "button", "aria-label": "Dismiss", onclick: close }, "✕"));
    region().append(node);
    if (!sticky) setTimeout(close, 5000);
    return { close };
  }

  function dialog({ title, subtitle = null, body, actions }) {
    const opener = document.activeElement;
    const foot = el("div", { class: "dialog-foot" });
    const box = el("div", { class: "dialog", role: "dialog", "aria-modal": "true", "aria-label": title },
      el("div", { class: "dialog-head" }, el("h2", {}, title), subtitle ? el("p", { class: "muted" }, subtitle) : null),
      el("div", { class: "dialog-body" }, body), foot);
    const backdrop = el("div", { class: "dialog-backdrop" }, box);
    const buttons = new Map();
    function setActions(list) {
      foot.replaceChildren();
      buttons.clear();
      for (const a of list) {
        const b = el("button", { class: `btn ${a.kind || "ghost"}`, type: "button", onclick: a.onClick }, a.label);
        if (a.disabled) b.disabled = true;
        buttons.set(a.label, b);
        foot.append(b);
      }
    }
    function close() { document.removeEventListener("keydown", onKey, true); backdrop.remove(); opener?.focus?.(); }
    function onKey(e) {
      if (e.key === "Escape") { e.preventDefault(); close(); return; }
      if (e.key !== "Tab") return;
      const focusable = [...box.querySelectorAll("button:not([disabled]), input, select, textarea, a[href], [tabindex='0']")];
      if (focusable.length === 0) return;
      const first = focusable[0], last = focusable.at(-1);
      if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    }
    setActions(actions);
    document.addEventListener("keydown", onKey, true);
    backdrop.addEventListener("mousedown", e => { if (e.target === backdrop) close(); });
    document.body.append(backdrop);
    (box.querySelector("input, button.primary, button") || box).focus();
    return { close, el: box, setActions, setBusy: (label, on) => { const b = buttons.get(label); if (b) busy(b, on); } };
  }

  function busy(button, on) {
    button.toggleAttribute("aria-busy", on);
    button.setAttribute("aria-busy", on ? "true" : "false");
    button.disabled = on;
    const existing = button.querySelector(".spinner");
    if (on && !existing) button.prepend(spinner());
    if (!on && existing) existing.remove();
  }

  const spinner = () => el("span", { class: "spinner", "aria-hidden": "true" });

  function progress(fraction) {
    const fill = el("i", {});
    const node = el("div", { class: "progress", role: "progressbar" }, fill);
    node.set = f => {
      node.classList.toggle("indeterminate", f == null);
      if (f == null) { node.removeAttribute("aria-valuenow"); fill.style.width = ""; }
      else { const pct = Math.round(Math.max(0, Math.min(1, f)) * 100); node.setAttribute("aria-valuenow", String(pct)); fill.style.width = `${pct}%`; }
    };
    node.set(fraction);
    return node;
  }

  function banner(text) {
    const node = document.getElementById("banner");
    node.hidden = text == null;
    node.replaceChildren(...(text == null ? [] : [spinner(), el("span", {}, text)]));
    document.body.classList.toggle("offline", text != null);
  }

  return { toast, dialog, busy, spinner, progress, banner };
})();
```

`body.offline` disables actions: in CSS, `body.offline .btn:not(.keep-online) { pointer-events: none; opacity: .5 }`.

- [ ] **Step 3: Rewrite `index.html`.** Keep the ids that `app.js` and `projects.js` use (`locked`, `app`, `views`, `connection`, `view-projects`, `projects`, `view-live`, `sessions`, `tests`, `tests-title`, `detail`, `live-count`, `project-search`). The folder form and the `refresh-projects` button move into Task 4. Until then, keep them in a `div` with `id="projects-toolbar"` so today's code still works.

```html
<body>
  <header class="bar">
    <span class="brand">Precept</span>
    <nav id="views" class="tabs" aria-label="Views">
      <a id="tab-projects" href="#/projects" aria-current="page">Projects</a>
      <a id="tab-live" href="#/live">Live runs <span id="live-count" class="count" hidden></span></a>
      <a id="tab-grid" href="#/grid">Grid <span id="grid-count" class="count" hidden></span></a>
    </nav>
    <span id="connection" class="pill">connecting…</span>
    <button id="settings" class="icon-btn keep-online" type="button" aria-haspopup="menu" aria-label="Settings">⚙</button>
  </header>
  <div id="banner" class="banner" role="status" hidden></div>
  <main id="locked" class="locked" hidden> … (same text as today) … </main>
  <main id="app">
    <section id="view-projects" aria-label="Projects"> … </section>
    <section id="view-live" class="panes" aria-label="Live runs" hidden> … (as today) … </section>
    <section id="view-grid" aria-label="Grid" hidden><div id="grid"></div></section>
  </main>
  <div id="toasts" class="toasts" aria-live="polite"></div>
</body>
```

The scripts, all `defer`, in this order: `app.js`, `ui.js`, `highlight.js`, `editor.js`, `projects.js`, `folders.js`, `detail.js`, `grid.js`. Scripts that don't exist yet are added by the task that creates them. In this task, add only `ui.js`.

- [ ] **Step 4: `app.js` changes.**
  - `route()` recognises `#/grid`. The view toggle hides and shows `view-grid`.
  - The socket's `onclose` calls `ui.banner("Connection lost. Reconnecting…")`, and `onopen` calls `ui.banner(null)`.
  - The ⚙ button opens a `.menu` popover. It stays empty until Task 7 adds the editor choice. Show "Settings" with a docs link, `https://autom3tion.github.io/precept-docs/dashboard.html`.
  - While `#/grid` is shown, `#view-grid` shows `el("div", { class: "empty" }, "Nothing running. Tiles appear here while tests have a browser open.")`.

- [ ] **Step 5: Register the script.** Add `("/ui.js", "wwwroot/ui.js", "text/javascript; charset=utf-8")` to `StaticAssets.Files`, and `"/ui.js"` to `DashboardServer.PublicPaths`. Add a line to the existing test that checks the public paths are served. Find it with `grep -n "projects.js" tests/Precept.Tests/*.cs` and add `/ui.js` beside it.

- [ ] **Step 6: Checks.**
  - `node --check` on every script.
  - `dotnet build src/Precept.Dashboard` gives 0 warnings.
  - `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*Dashboard*"` passes.
  - A smoke test in the browser: the three tabs, the banner when the dashboard is stopped, light and dark modes (DevTools rendering emulation), and 375 px.

- [ ] **Step 7: Commit.**

```bash
git add src/Precept.Dashboard tests/Precept.Tests
git commit -m "feat: dashboard page moves to the Graphite look, with shared toasts, dialogs and loaders"
```

---

### Task 2: Per-page replies, folder suggestions and the preview

**Files:**
- Create: `src/Precept.Dashboard/Projects/UiPage.cs`, `src/Precept.Dashboard/Projects/FolderBrowser.cs`
- Modify: `src/Precept.Dashboard/Projects/ProjectScanner.cs`, `src/Precept.Dashboard/UiHub.cs`, `src/Precept.Dashboard/UiMessages.cs`, `src/Precept.Dashboard/Projects/ProjectsHub.cs`
- Test: `tests/Precept.Tests/FolderBrowserTests.cs` (new), `tests/Precept.Tests/DashboardUxServerTests.cs` (new)

**Interfaces:**
- Produces:

```csharp
namespace Precept.Dashboard.Projects;

internal sealed record UiPage(Guid Id, Action<byte[]> Send)
{
    public static readonly UiPage None = new(Guid.Empty, _ => { });
}

internal sealed record FolderSuggestions(IReadOnlyList<string> Names, string? Problem);
internal sealed record PreviewedProject(string Name, string Folder);   // Folder: relative to the previewed folder, "." for itself
internal sealed record FolderPreview(int Found, bool Truncated, string? Problem);

internal static class FolderBrowser
{
    public const int MaxSuggestions = 50;
    public static FolderSuggestions Suggest(string partial, string? home = null);
    public static Task<FolderPreview> PreviewAsync(string path, Action<PreviewedProject> onFound, CancellationToken ct, string? home = null);
}
```

- `ProjectScanner.Scan(string folder, CancellationToken ct, Action<int>? onFolder = null, Action<string>? onFound = null)`: `onFolder(lookedSoFar)` after each folder is read, and `onFound(csprojPath)` for each candidate.
- `UiCommand` gains `public string? PreviewId { get; init; }` and `public string? RequestId { get; init; }`.
- `ProjectsHub.HandleAsync(UiCommand command, UiPage page, CancellationToken ct)`. The old `HandleAsync(UiCommand, CancellationToken)` stays as `=> HandleAsync(command, UiPage.None, ct)` for existing tests.
- `ProjectsHub.PageClosed(Guid page)`.
- Messages:
  - `UiMessages.FolderSuggestions(string path, FolderSuggestions s)` → `{"kind":"folderSuggestions","path","names","problem"}`;
  - `UiMessages.FolderPreviewFound(string previewId, IReadOnlyList<PreviewedProject> found)` → `{"kind":"folderPreview","previewId","found":[{name,folder}],"done":false}`;
  - `UiMessages.FolderPreviewDone(string previewId, FolderPreview p)` → `{"kind":"folderPreview","previewId","found":[],"done":true,"count","truncated","problem"}`.

- [ ] **Step 1: Write `FolderBrowserTests.cs` (failing).**

```csharp
using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Folder browser")]
[TestCategory("unit")]
public class FolderBrowserTests
{
    private readonly List<DirectoryInfo> _dirs = [];

    private DirectoryInfo Root()
    {
        var dir = Directory.CreateTempSubdirectory("precept-folders");
        _dirs.Add(dir);
        return dir;
    }

    [AfterTest]
    public void Cleanup()
    {
        foreach (var dir in _dirs)
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private static string Csproj(string folder, string name, bool precept = true)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".csproj");
        File.WriteAllText(path, precept ? "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>" : "<Project />");
        return path;
    }

    [Test("Suggestions list the subfolders that start with what was typed, ignoring case")]
    public void SuggestsByPrefix()
    {
        var root = Root();
        foreach (var name in new[] { "acme", "Acme-legacy", "beta", ".hidden" })
        {
            root.CreateSubdirectory(name);
        }
        File.WriteAllText(Path.Combine(root.FullName, "acme-notes.txt"), "");

        var result = FolderBrowser.Suggest(Path.Combine(root.FullName, "ac"));

        Check.Equal(new[] { "acme", "Acme-legacy" }, result.Names.ToArray(), "folders only, prefix, case-insensitive");
        Check.Null(result.Problem, "no problem");
    }

    [Test("A path that ends in a separator lists every visible subfolder")]
    public void TrailingSeparatorListsAll()
    {
        var root = Root();
        root.CreateSubdirectory("one");
        root.CreateSubdirectory(".git");

        var result = FolderBrowser.Suggest(root.FullName + Path.DirectorySeparatorChar);

        Check.Equal(new[] { "one" }, result.Names.ToArray(), "hidden folders are skipped");
    }

    [Test("Suggestions stop at fifty")]
    public void SuggestionsAreCapped()
    {
        var root = Root();
        for (var i = 0; i < 60; i++)
        {
            root.CreateSubdirectory($"f{i:D2}");
        }

        Check.Equal(FolderBrowser.MaxSuggestions, FolderBrowser.Suggest(root.FullName + "/").Names.Count, "capped");
    }

    [Test("A tilde means the home folder, and a relative path suggests nothing")]
    public void TildeAndRelative()
    {
        var home = Root();
        home.CreateSubdirectory("work");

        Check.Equal(new[] { "work" }, FolderBrowser.Suggest("~/w", home.FullName).Names.ToArray(), "~/ expands");
        Check.Equal(0, FolderBrowser.Suggest("work/a", home.FullName).Names.Count, "relative gives nothing");
    }

    [Test("A missing parent suggests nothing and reports no problem")]
    public void MissingParent()
    {
        var result = FolderBrowser.Suggest(Path.Combine(Root().FullName, "nope", "x"));

        Check.Equal(0, result.Names.Count, "nothing");
        Check.Null(result.Problem, "a folder that isn't there is not a problem while typing");
    }

    [Test("The preview streams each candidate project and reports the total")]
    public async Task PreviewStreams()
    {
        var root = Root();
        Csproj(Path.Combine(root.FullName, "src", "Api.Tests"), "Api.Tests");
        Csproj(Path.Combine(root.FullName, "Web.Tests"), "Web.Tests");
        Csproj(Path.Combine(root.FullName, "Lib"), "Lib", precept: false);

        var seen = new List<PreviewedProject>();
        var result = await FolderBrowser.PreviewAsync(root.FullName, seen.Add, CancellationToken.None);

        Check.Equal(2, result.Found, "two candidates");
        Check.False(result.Truncated, "not truncated");
        Check.True(seen.Any(p => p.Name == "Api.Tests" && p.Folder == Path.Combine("src", "Api.Tests")), "relative folder");
    }

    [Test("The preview says when the path is not a folder, or not a full path")]
    public async Task PreviewProblems()
    {
        var missing = await FolderBrowser.PreviewAsync(Path.Combine(Root().FullName, "nope"), _ => { }, CancellationToken.None);
        var relative = await FolderBrowser.PreviewAsync("work", _ => { }, CancellationToken.None);

        Check.Equal("No folder here.", missing.Problem, "missing");
        Check.Equal("Use a full path, like ~/work.", relative.Problem, "relative");
    }

    [Test("A cancelled preview stops")]
    public async Task PreviewCancels()
    {
        var root = Root();
        Csproj(Path.Combine(root.FullName, "A"), "A");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Check.ThrowsAsync<OperationCanceledException>(() => FolderBrowser.PreviewAsync(root.FullName, _ => { }, cts.Token), "cancelled");
    }
}
```

If `Check` lacks `Null`, `Equal` on arrays or `ThrowsAsync`, look in `tests/Precept.Tests/Assert.cs` for the existing names (for example `Check.Equal` over sequences, `Check.Throws`) and use those instead. Do not add Precept's assertions.

- [ ] **Step 2: Run it and see it fail.** `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*FolderBrowserTests"` fails to compile, because `FolderBrowser` doesn't exist yet.

- [ ] **Step 3: Add the callbacks to `ProjectScanner.Scan`.** Change the signature to `Scan(string folder, CancellationToken ct, Action<int>? onFolder = null, Action<string>? onFound = null)`. Keep a `looked` counter: after the `try` that reads a folder, run `onFolder?.Invoke(++looked)`. After each `found.Add(file)`, run `onFound?.Invoke(file)`. Existing callers are unchanged.

- [ ] **Step 4: Write `FolderBrowser.cs`.**

```csharp
namespace Precept.Dashboard.Projects;

internal sealed record FolderSuggestions(IReadOnlyList<string> Names, string? Problem);
internal sealed record PreviewedProject(string Name, string Folder);
internal sealed record FolderPreview(int Found, bool Truncated, string? Problem);

/// <summary>
/// What the Add folder dialog asks about a path while it is typed. Both answers read directory entries
/// only: a suggestion never names a file, and a preview never starts MSBuild, so a folder is shown before
/// the dashboard trusts it with anything.
/// </summary>
internal static class FolderBrowser
{
    public const int MaxSuggestions = 50;

    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
    };

    public static FolderSuggestions Suggest(string partial, string? home = null)
    {
        var expanded = ProjectCatalog.ExpandHome(partial, home);
        if (string.IsNullOrWhiteSpace(expanded) || !Path.IsPathFullyQualified(expanded))
        {
            return new FolderSuggestions([], null);
        }

        var endsInSeparator = expanded.EndsWith(Path.DirectorySeparatorChar) || expanded.EndsWith(Path.AltDirectorySeparatorChar);
        var parent = endsInSeparator ? expanded : Path.GetDirectoryName(expanded);
        var prefix = endsInSeparator ? "" : Path.GetFileName(expanded);
        if (parent is null || !Directory.Exists(parent))
        {
            return new FolderSuggestions([], null);
        }

        try
        {
            var names = Directory.EnumerateDirectories(parent, "*", Options)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !name.StartsWith('.') && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Take(MaxSuggestions)
                .ToList();
            return new FolderSuggestions(names, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FolderSuggestions([], "Can't read this folder.");
        }
    }

    public static Task<FolderPreview> PreviewAsync(string path, Action<PreviewedProject> onFound, CancellationToken ct, string? home = null)
    {
        ct.ThrowIfCancellationRequested();
        var full = ProjectCatalog.ExpandHome(path, home);
        if (string.IsNullOrWhiteSpace(full) || !Path.IsPathFullyQualified(full))
        {
            return Task.FromResult(new FolderPreview(0, false, "Use a full path, like ~/work."));
        }

        full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(full));
        if (!Directory.Exists(full))
        {
            return Task.FromResult(new FolderPreview(0, false, "No folder here."));
        }

        try
        {
            // The scan skips what it cannot read, so an unreadable root would look like an empty folder.
            using var probe = Directory.EnumerateFileSystemEntries(full).GetEnumerator();
            probe.MoveNext();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new FolderPreview(0, false, "Can't read this folder."));
        }

        return Task.Run(() =>
        {
            var count = 0;
            var scan = ProjectScanner.Scan(full, ct, onFound: file =>
            {
                count++;
                var folder = Path.GetRelativePath(full, Path.GetDirectoryName(file)!);
                onFound(new PreviewedProject(Path.GetFileNameWithoutExtension(file), folder));
            });
            return new FolderPreview(count, scan.Note is not null, null);
        }, ct);
    }
}
```

`ProjectCatalog.ExpandHome` is already `internal static` and takes an optional `home`.

- [ ] **Step 5: Run `class:*FolderBrowserTests`.** It passes.

- [ ] **Step 6: Add `UiPage`, the `UiCommand` fields and the per-page wiring in `UiHub`.**
  - Create `Projects/UiPage.cs` with the record above.
  - In `UiHub.Command(Guid page, byte[] json)`:
    - add `"suggestFolders"`, `"previewFolder"`, `"testSource"` and `"rescanFolder"` to the list of project command kinds;
    - pass `new UiPage(page, payload => Send(page, payload))` to `RunProjectCommandAsync`, and on to `projects.HandleAsync(command, uiPage, stopping)`.
  - Add a send-to-one-page method:

```csharp
/// <summary>A reply meant for the page that asked; every other message goes to every page.</summary>
private void Send(Guid page, byte[] payload)
{
    if (_clients.TryGetValue(page, out var client))
    {
        client.Enqueue(payload);
    }
}
```

  - In `HandleAsync`'s `finally`, after `_clients.TryRemove(client.Id, out _)`, call `Projects?.PageClosed(client.Id);`.

- [ ] **Step 7: The messages.** Add to `UiMessages`:

```csharp
public static byte[] FolderSuggestions(string path, FolderSuggestions s) =>
    JsonSerializer.SerializeToUtf8Bytes(new { kind = "folderSuggestions", path, names = s.Names, problem = s.Problem }, DashboardProtocol.Json);

public static byte[] FolderPreviewFound(string previewId, IReadOnlyList<PreviewedProject> found) =>
    JsonSerializer.SerializeToUtf8Bytes(new { kind = "folderPreview", previewId, found, done = false }, DashboardProtocol.Json);

public static byte[] FolderPreviewDone(string previewId, FolderPreview p) =>
    JsonSerializer.SerializeToUtf8Bytes(new { kind = "folderPreview", previewId, found = Array.Empty<PreviewedProject>(), done = true, count = p.Found, truncated = p.Truncated, problem = p.Problem }, DashboardProtocol.Json);
```

- [ ] **Step 8: `ProjectsHub`.**
  - Add `private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _previews = new();`.
  - Give `HandleAsync` the `UiPage page` parameter, and keep the old overload delegating with `UiPage.None`.
  - Add these cases:

```csharp
case "suggestFolders" when command.Path is not null:
    page.Send(UiMessages.FolderSuggestions(command.Path, FolderBrowser.Suggest(command.Path)));
    break;

case "previewFolder" when !string.IsNullOrEmpty(command.PreviewId):
    await PreviewAsync(page, command.PreviewId, command.Path, ct);
    break;
```

```csharp
/// <summary>
/// One preview per page: a new path cancels the search for the old one, so a slow folder typed past
/// never keeps reading the disk. Found projects are sent in batches, so a big folder is a handful of
/// messages rather than one per project.
/// </summary>
private async Task PreviewAsync(UiPage page, string previewId, string? path, CancellationToken ct)
{
    var mine = CancellationTokenSource.CreateLinkedTokenSource(ct);
    if (_previews.TryGetValue(page.Id, out var old))
    {
        await old.CancelAsync();
    }
    _previews[page.Id] = mine;
    if (string.IsNullOrEmpty(path))
    {
        return;
    }

    var batch = new List<PreviewedProject>();
    var lastSent = Environment.TickCount64;
    void Flush()
    {
        List<PreviewedProject> send;
        lock (batch)
        {
            if (batch.Count == 0) return;
            send = [.. batch];
            batch.Clear();
        }
        page.Send(UiMessages.FolderPreviewFound(previewId, send));
        lastSent = Environment.TickCount64;
    }

    try
    {
        var result = await FolderBrowser.PreviewAsync(path, found =>
        {
            lock (batch) batch.Add(found);
            if (Environment.TickCount64 - lastSent >= 150) Flush();
        }, mine.Token);
        Flush();
        page.Send(UiMessages.FolderPreviewDone(previewId, result));
    }
    catch (OperationCanceledException)
    {
        // Superseded or the page closed; the page ignores anything for an old previewId anyway.
    }
    finally
    {
        _previews.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(page.Id, mine));
        mine.Dispose();
    }
}

public void PageClosed(Guid page)
{
    if (_previews.TryRemove(page, out var preview))
    {
        preview.Cancel();
    }
}
```

- [ ] **Step 9: Write `DashboardUxServerTests.cs` (hub level, through the real server).** Reuse the `ReadUntil` shape from `DashboardProjectsServerTests` (copy that private helper into the new class), `DashboardTestPage.OpenAsync(server)` and `WebSocketText.SendAsync`.

```csharp
[Test("Suggestions go only to the page that asked")]
public async Task SuggestionsAreOnlyForTheAsker()
{
    var root = Directory.CreateTempSubdirectory("precept-ux-suggest");
    root.CreateSubdirectory("acme");
    await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
    using var asker = await DashboardTestPage.OpenAsync(server);
    using var other = await DashboardTestPage.OpenAsync(server);
    await ReadUntil(asker, m => Kind(m) == "replayed");
    await ReadUntil(other, m => Kind(m) == "replayed");

    await WebSocketText.SendAsync(asker, JsonSerializer.SerializeToUtf8Bytes(new { kind = "suggestFolders", path = Path.Combine(root.FullName, "ac") }), CancellationToken.None);
    var reply = (await ReadUntil(asker, m => Kind(m) == "folderSuggestions")).Last();

    Check.Equal("acme", reply.GetProperty("names")[0].GetString(), "the asker gets the names");
    await WebSocketText.SendAsync(other, JsonSerializer.SerializeToUtf8Bytes(new { kind = "refresh" }), CancellationToken.None);
    var otherSaw = await ReadUntilQuiet(other, TimeSpan.FromMilliseconds(500));
    Check.False(otherSaw.Any(m => Kind(m) == "folderSuggestions"), "the other page gets nothing");
}

[Test("A newer preview cancels the older one, and each reply carries its previewId")]
public async Task NewerPreviewWins()
{
    var root = Directory.CreateTempSubdirectory("precept-ux-preview");
    var dir = Path.Combine(root.FullName, "Acme.Tests");
    Directory.CreateDirectory(dir);
    File.WriteAllText(Path.Combine(dir, "Acme.Tests.csproj"), "<Project><ItemGroup><PackageReference Include=\"Precept.TestPlatform\" /></ItemGroup></Project>");
    await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
    using var page = await DashboardTestPage.OpenAsync(server);
    await ReadUntil(page, m => Kind(m) == "replayed");

    await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "previewFolder", previewId = "1", path = "/definitely/not/here" }), CancellationToken.None);
    await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "previewFolder", previewId = "2", path = root.FullName }), CancellationToken.None);
    var done = (await ReadUntil(page, m => Kind(m) == "folderPreview" && m.GetProperty("done").GetBoolean() && m.GetProperty("previewId").GetString() == "2")).Last();

    Check.Equal(1, done.GetProperty("count").GetInt32(), "preview 2 found the project");
}

[Test("A malformed folder command is ignored and the page stays connected")]
public async Task MalformedIgnored()
{
    await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
    using var page = await DashboardTestPage.OpenAsync(server);
    await ReadUntil(page, m => Kind(m) == "replayed");

    await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes("""{"kind":"previewFolder","previewId":7}"""), CancellationToken.None);
    await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes("""{"kind":"suggestFolders"}"""), CancellationToken.None);
    await WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(new { kind = "suggestFolders", path = "/" }), CancellationToken.None);

    await ReadUntil(page, m => Kind(m) == "folderSuggestions");
}
```

Add these helpers: `static string? Kind(JsonElement m) => m.GetProperty("kind").GetString();`, and `ReadUntilQuiet(page, window)`, which reads until nothing arrives for `window` and returns what it saw. Build it on `WebSocketText.ReceiveAsync` with a `CancellationTokenSource(window)`, and treat the `OperationCanceledException` as the end.

For the page-closed case, add a unit test in the same class that calls the hub directly. Build a `ProjectsHub` the way `RunLauncherTests` does (see the setup around its line 316). Start `HandleAsync(new UiCommand("previewFolder", …) { PreviewId = "p" }, new UiPage(id, _ => { }), ct)` on a folder holding 300 nested candidate folders, call `hub.PageClosed(id)` straight away, and check the returned task completes within 2 s.

- [ ] **Step 10: Run the tests.** Run `class:*DashboardUx*`, `class:*FolderBrowser*` and `class:*Dashboard*`, then the full suite. All pass.

- [ ] **Step 11: Commit.**

```bash
git add src/Precept.Dashboard tests/Precept.Tests
git commit -m "feat: dashboard suggests folders and previews what a folder holds, answering only the page that asked"
```

---

### Task 3: Folder status, search progress and searching one folder again

**Files:**
- Modify: `src/Precept.Dashboard/Projects/ProjectCatalog.cs`, `src/Precept.Dashboard/Projects/ProjectsHub.cs`, `src/Precept.Dashboard/UiMessages.cs`, `src/Precept.Dashboard/DashboardServer.cs`, `src/Precept.Dashboard/wwwroot/projects.js` (read the new `folders` shape)
- Test: `tests/Precept.Tests/ProjectCatalogTests.cs`, `tests/Precept.Tests/DashboardUxServerTests.cs`

**Interfaces:**
- Produces:

```csharp
internal sealed record FolderSearch(int Looked, int Found);
internal sealed record FolderView(string Path, int ProjectCount, DateTimeOffset? SearchedAt, FolderSearch? Searching);
```

- `ProjectCatalog`:
  - `IReadOnlyList<FolderView> FolderViews { get; }`;
  - `Task<string?> RescanFolderAsync(string path, CancellationToken ct)`;
  - a new optional constructor parameter `Action? foldersChanged = null`, placed last, raised outside the lock whenever a `FolderView` changes (search started, progress, finished, added, removed).
- `UiMessages.Folders(IReadOnlyList<FolderView> folders, string? note)` replaces the string-list version. The JSON is `{"kind":"folders","folders":[{"path","projectCount","searchedAt","searching":{"looked","found"}|null}],"note"}`.
- The page command `{"kind":"rescanFolder","path"}`.

- [ ] **Step 1: Add the failing tests to `ProjectCatalogTests.cs`**, using the class's existing helpers (`Root()`, `Csproj`-style writers, `Facts`):

```csharp
[Test("A folder reports its project count and when it was searched")]
public async Task FolderViewAfterAdd()
{
    var root = Root();
    WriteCandidate(Path.Combine(root.FullName, "A"), "A");
    WriteCandidate(Path.Combine(root.FullName, "B"), "B");
    var catalog = NewCatalog(out _);

    await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

    var view = catalog.FolderViews.Single();
    Check.Equal(2, view.ProjectCount, "two projects");
    Check.True(view.SearchedAt is not null, "searched");
    Check.Null(view.Searching, "not searching any more");
}

[Test("A folder search reports progress while it runs")]
public async Task FolderProgress()
{
    var root = Root();
    for (var i = 0; i < 20; i++)
    {
        WriteCandidate(Path.Combine(root.FullName, $"P{i}"), $"P{i}");
    }
    var snapshots = new List<FolderView>();
    ProjectCatalog? catalog = null;
    catalog = NewCatalog(out _, foldersChanged: () => snapshots.AddRange(catalog!.FolderViews));

    await catalog.AddFolderAsync(root.FullName, CancellationToken.None);

    Check.True(snapshots.Any(v => v.Searching is { Looked: > 0 }), "progress was reported");
    Check.True(snapshots.Last().Searching is null, "the last report is the finished one");
}

[Test("Searching one folder again finds a project added since")]
public async Task RescanFindsNew()
{
    var root = Root();
    WriteCandidate(Path.Combine(root.FullName, "A"), "A");
    var catalog = NewCatalog(out _);
    await catalog.AddFolderAsync(root.FullName, CancellationToken.None);
    WriteCandidate(Path.Combine(root.FullName, "B"), "B");

    await catalog.RescanFolderAsync(root.FullName, CancellationToken.None);

    Check.Equal(2, catalog.FolderViews.Single().ProjectCount, "B was found");
}
```

If the class's helpers are named differently, use the existing ones. `NewCatalog` stands for however the class builds a catalog today (see around line 52), extended with the `foldersChanged` argument. `WriteCandidate` is the class's existing writer of a candidate csproj.

- [ ] **Step 2: Run the tests and see them fail.**

- [ ] **Step 3: Implement in `ProjectCatalog`.**
  - Keep `private readonly Dictionary<string, (DateTimeOffset? SearchedAt, FolderSearch? Searching)> _folderState = new(StringComparer.Ordinal);`, under `_gate`.
  - `FolderViews` builds one `FolderView` per `_folders` entry. `ProjectCount` is the listed entries whose `Source` is `Folder`, that are not `Removed`, and that are under that folder.
  - In `AddFolderAsync`, `RefreshAsync` and the new `RescanFolderAsync`, wrap each `ProjectScanner.Scan(full, ct)` call:
    - before it, set `Searching = new(0, 0)` and raise;
    - pass `onFolder: looked => Progress(full, looked, null)` and `onFound: _ => Progress(full, null, +1)`, which update the tuple under the lock and raise `foldersChanged`;
    - after it, set `Searching = null`, set `SearchedAt = DateTimeOffset.UtcNow`, and raise.
  - `RescanFolderAsync(path)` expands `~`, and returns `"This folder is not on the list."` if it isn't there. Otherwise it scans that one folder and merges the result exactly as `AddFolderAsync` does for a folder already listed (`Merge(scan.Projects)`), and returns the scan's note.
  - `RemoveFolder` drops the folder's state and raises.
  - `foldersChanged` is always invoked outside `_gate`, with exceptions swallowed, like `Changed`/`Removed`.

- [ ] **Step 4: `ProjectsHub`.**
  - Build the catalog's `foldersChanged` in `DashboardServer` so it calls `projects.FoldersChanged()`.
  - `FoldersChanged()` throttles: when less than 200 ms have passed since the last `folders` broadcast, it sets a flag and schedules one broadcast at the 200 ms mark with `Task.Delay`. A finished search (every view has `Searching == null`) is always sent at once.
  - The broadcast is `UiMessages.Folders(_catalog.FolderViews, null)`, under the gate like every other broadcast.
  - The existing `addFolder`, `removeFolder` and `Replay()` calls send `FolderViews`.
  - Add `case "rescanFolder" when !string.IsNullOrEmpty(command.Path): var note = await _catalog.RescanFolderAsync(command.Path, ct); _broadcast(UiMessages.Folders(_catalog.FolderViews, note)); break;`.

- [ ] **Step 5: `projects.js` reads the new shape.** Where it stores `m.folders`, store `m.folders.map(f => f.path)` for today's chip rendering, and keep the full array as `state.folderViews` for Task 4.

- [ ] **Step 6: Add a hub test to `DashboardUxServerTests`.** `addFolder` over a temp folder with one candidate produces a `folders` message whose single folder has `projectCount` 1, a non-null `searchedAt`, and a null `searching`.

- [ ] **Step 7: Run the tests.** Run `class:*ProjectCatalogTests`, `class:*Dashboard*` and the full suite. All pass.

- [ ] **Step 8: Commit.**

```bash
git add src/Precept.Dashboard tests/Precept.Tests
git commit -m "feat: dashboard reports each folder's project count and search progress, and searches one folder again"
```

---

### Task 4: The Add folder and Manage folders dialogs, and the Projects page

**Files:**
- Create: `src/Precept.Dashboard/wwwroot/folders.js`
- Modify: `src/Precept.Dashboard/wwwroot/projects.js`, `index.html`, `app.css`, `app.js` (route `folderSuggestions` and `folderPreview` to `window.folders.onMessage`), `StaticAssets.cs`, `DashboardServer.cs` (`PublicPaths`)

**Interfaces:**
- Consumes:
  - `ui.dialog`, `ui.toast`, `ui.busy` and `ui.spinner` (Task 1);
  - the `folderSuggestions` and `folderPreview` messages (Task 2), and `folders` with `FolderView` objects (Task 3);
  - the commands `suggestFolders`, `previewFolder`, `addFolder`, `removeFolder` and `rescanFolder`;
  - `send(obj)` in `app.js` (the existing command sender; use whatever `projects.js` uses today to send).
- Produces `window.folders = { openAdd(), openManage(), onMessage(m) }`.

**Behaviour.** Build it exactly as the spec's "Add folder dialog" and "Manage folders dialog" sections describe. The details that matter:

- **The path field.** On `input`, clear the suggestion timer, then after 150 ms send `{kind:"suggestFolders", path}`. `folderSuggestions` is ignored unless `m.path === input.value`.
- **Suggestions** are a `role="listbox"` under the field, with each name as a `role="option"`.
  - ↑/↓ moves `aria-activedescendant`.
  - Tab or Enter on an active suggestion replaces the text after the last `/` (or `\`) with the name plus the separator, then fetches suggestions again.
  - `Esc` with suggestions open closes the suggestions, not the dialog: call `e.stopPropagation()` in the field's keydown before `ui.dialog` sees it.
- **The preview.** 400 ms after typing stops, send `{kind:"previewFolder", previewId: String(++previewSeq), path}`.
  - Ignore every `folderPreview` whose `previewId !== String(previewSeq)`.
  - On a `found` batch, append a row for each project: ✓, the name, then the folder in muted text.
  - On `done`:
    - show "3 test projects found" or "No test projects here";
    - add "Stopped after 500. Add a smaller folder." when `truncated`;
    - show `problem` inline in red.
  - On close, send `{kind:"previewFolder", previewId: String(++previewSeq), path: null}`.
- **Add button.**
  - Its label is `Add folder · ${count} project(s)`. It is disabled until `done && count > 0`.
  - A folder already on the list turns it into **Search again**, which sends `rescanFolder` and shows a toast.
- **On Add:**
  - `ui.busy(button, true)`, send `addFolder`, and remember `pendingAdd = expandedPath`.
  - When the next `folders` message contains the path: close the dialog, and show `ui.toast({ text: \`${shortPath}: ${n} projects added\`, kind: "success" })`.
  - If its `note` is set and the path isn't listed, show the note inline and clear the busy state.
- **Manage folders.**
  - One row per `FolderView`.
  - Idle rows show "n projects · searched 2 min ago"; relative times come from a small `ago(date)` helper in `projects.js`.
  - A searching row shows a spinner and "Searching… 212 folders looked at, 3 found".
  - **↻** sends `rescanFolder` and shows its button busy until `searching` is null again.
  - **✕** confirms with a second `ui.dialog` when `projectCount > 0` ("Remove ~/work/acme? Its 3 projects leave the list.", **Remove** as danger), then sends `removeFolder`.
  - The rows update live while the dialog is open.

**The Projects page** (`projects.js`):
- **Header row:** the title "Projects", the search box (`#project-search`, kept), `Manage folders · n` (ghost, calls `folders.openManage()`), and `+ Add folder` (primary, calls `folders.openAdd()`). Delete the old inline folder form, the chips and `#refresh-projects`. Refresh is now per folder, in Manage folders.
- **Empty state:** `el("div", { class: "empty" }, el("p", {}, "No projects yet. Add a folder that holds your test projects. Projects you run while the dashboard is open also appear here."), addButton)`.
- **Cards** as in the spec:
  - a last-run bar made of two `span`s whose widths are the passed and failed shares;
  - "Reading project…" with a spinner while `state === "inspecting"`;
  - a `.new` class for 2 s on a card first seen after the replay.

- [ ] **Step 1: Implement.** Write `folders.js` as an IIFE that assigns `window.folders`. In `app.js`, route the new message kinds. In `index.html`, add `<script src="/folders.js" defer></script>` after `projects.js`. Register `/folders.js` in `StaticAssets.Files` and `PublicPaths`.
- [ ] **Step 2: Checks.**
  - `node --check` on all scripts.
  - `dotnet build src/Precept.Dashboard`.
  - `class:*Dashboard*`.
  - Smoke test:
    - add a folder by typing with suggestions;
    - an empty folder;
    - a folder already listed;
    - Manage folders with rescan and remove;
    - 375 px.
- [ ] **Step 3: Commit.**

```bash
git add src/Precept.Dashboard
git commit -m "feat: dashboard adds folders through a dialog that suggests paths and previews what it will find"
```

---

### Task 5: The project view: run bar, launch toast, first-open steps and the output drawer

**Files:**
- Modify: `src/Precept.Dashboard/wwwroot/projects.js`, `app.css`

**Interfaces:**
- Consumes:
  - `ui.toast`, `ui.progress` and `ui.busy` (Task 1);
  - the existing `launch`, `launchRefused`, `tests` and `output` messages;
  - `statusOf` and `linkedRun` in `projects.js`.
- Produces `projects.js` state `runBar: Map<projectId, { scope: string, total: number, dismissed: boolean }>`. The `scope` label is "All tests", the suite's name, or the test's name.

**Behaviour** (spec, "Project view"):

- **Header:** ← Projects, the name, the Precept chip, the environment select, the filter (`/` focuses it unless an input already has focus), Refresh (busy while `busy`), and **▶ Run all n** (primary).
- **First open** (no listing yet, busy): a centred panel reading "Building and listing tests…" with an indeterminate progress line.
  - An elapsed-time counter ticks every second.
  - The last output line is shown under it in muted monospace, so something visibly moves.
  - **Show output** opens the drawer.
  - The build output is localized by the SDK, so the page never tries to tell the build and listing phases apart from it.
- **Run bar,** rendered from `state.launches.get(id)`, `runBar.get(id)` and `linkedRun(launch)`:

| Launch state | Bar |
|---|---|
| `building` | dot running · scope · "Building…" · indeterminate progress · **■ Stop** |
| `running`, no run yet | "Starting…" · indeterminate · **■ Stop** |
| `running`, linked | "Running n / m" · determinate (finished / total) · counts · elapsed · **■ Stop** · **Open live run →** |
| `finished` | "Finished · 5 passed · 1 failed · 4.2 s", coloured by the worst outcome · **Open live run →** · ✕ |
| `failed` | reason in red · **Show output** · ✕ |
| `stopped` | "Stopped" · ✕ |

  ✕ sets `dismissed`, and the next launch clears it.
- **Toast.** When this page sends `run`, it remembers `pendingToast = id`. When the first `launch` for that project arrives, it shows `ui.toast({ text: \`▶ ${scope} launched · ${total} test${total === 1 ? "" : "s"}\`, action: { label: "Open live run →", onClick } })`. The action navigates to `#/live` with the run selected once `runId` exists. Without a `runId`, it waits for the run link, so it can never open an empty view.
- **`launchRefused`:** an error toast with the reason (sticky), plus the existing inline notice.
- **Rows:** ▶ is visible on hover and focus, and always visible under `(hover: none)`. Keep the existing click-to-run on ▶. The row body click is wired in Task 7; until then it does nothing.
- **Output drawer:** a `<details class="drawer">` fixed to the bottom of the view.
  - The summary shows "Output" and the last line.
  - The body is the existing `<pre>`, with append, 5,000-line trimming, and scroll-to-bottom on open.
  - It opens by itself on a failed build.

- [ ] **Step 1: Implement.** Keep `runSignature` as the panes key (Task 11's rule from the last feature). The run bar renders from its own key: launch state + counts + dismissed. So a log line never rebuilds it.
- [ ] **Step 2: Checks.**
  - `node --check`, the build, and `class:*Dashboard*`.
  - Smoke test:
    - a suite run shows the toast and every bar state;
    - a failed build (a broken scratch copy);
    - Stop;
    - a refused run (press Run while Refresh is listing).
- [ ] **Step 3: Commit.**

```bash
git add src/Precept.Dashboard/wwwroot
git commit -m "feat: dashboard confirms a launch with a toast and follows it in a run bar"
```

---

### Task 6: `SourceReader` and the `testSource` command

**Files:**
- Create: `src/Precept.Dashboard/Projects/SourceReader.cs`
- Modify: `src/Precept.Dashboard/Projects/ProjectsHub.cs`, `src/Precept.Dashboard/UiMessages.cs`
- Test: `tests/Precept.Tests/SourceReaderTests.cs` (new), `tests/Precept.Tests/DashboardUxServerTests.cs`

**Interfaces:**
- Produces:

```csharp
namespace Precept.Dashboard.Projects;

internal sealed record SourceBlock(int StartLine, IReadOnlyList<string> Lines, int? MarkLine);

internal sealed record TestSource(
    string Language,           // "gherkin" | "csharp"
    string File,               // as listed, relative to the project
    string AbsolutePath,
    int Line,
    SourceBlock Block,
    SourceBlock? Background,   // gherkin only
    SourceBlock? Whole,        // gherkin only: the whole file, MarkLine = the scenario's first line
    int? ExampleRow,           // gherkin outline: 0-based row index in the Examples table that ran
    bool Approximate);         // csharp fallback: lines around the test

internal sealed record SourceResult(TestSource? Source, string? Problem);

internal static class SourceReader
{
    public const long MaxBytes = 1024 * 1024;
    public const int MaxMethodLines = 400;
    public const int FallbackRadius = 20;

    public static SourceResult Read(string projectFolder, ListedTestView? test);
}
```

- `UiMessages.TestSourceResult(string requestId, SourceResult r)` → `{"kind":"testSourceResult","requestId","ok","problem","source":{…TestSource…}|null}`.
- The page command `{"kind":"testSource","id":"<project>","testId":"…","requestId":"…"}`.

- [ ] **Step 1: Write `SourceReaderTests.cs` (failing).** Each test writes a temp project folder.

```csharp
using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Source reader")]
[TestCategory("unit")]
public class SourceReaderTests
{
    private readonly List<DirectoryInfo> _dirs = [];

    [AfterTest]
    public void Cleanup()
    {
        foreach (var dir in _dirs)
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private string Project(params (string File, string Text)[] files)
    {
        var dir = Directory.CreateTempSubdirectory("precept-source");
        _dirs.Add(dir);
        foreach (var (file, text) in files)
        {
            var path = Path.Combine(dir.FullName, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text.ReplaceLineEndings("\n"));
        }
        return dir.FullName;
    }

    private static ListedTestView Test(string? file, int? line, string id = "N.Tests.Adds") =>
        new(id, "name", "suite", "N.Tests", [], file, line, 1);

    private const string Feature = """
        Feature: Checkout

        Background:
          Given a shop

        @smoke
        Scenario: Paying with a saved card
          Given a basket
          When I pay
          Then it is paid

        Scenario Outline: Adding numbers
          When I add <a> and <b>
          Then I get <c>

          Examples:
            | a | b | c |
            | 1 | 2 | 3 |
            | 5 | 5 | 10 |

        Rule: Guests
          Scenario: Guest checkout
            Given no account
        """;

    [Test("A scenario comes with its tags, and the background comes with it")]
    public void Scenario()
    {
        var folder = Project(("Features/Checkout.feature", Feature));

        var r = SourceReader.Read(folder, Test("Features/Checkout.feature", 7)).Source!;

        Check.Equal("gherkin", r.Language, "language");
        Check.Equal("@smoke", r.Block.Lines[0].Trim(), "starts at the tag");
        Check.Equal("Then it is paid", r.Block.Lines.Last(l => l.Trim().Length > 0).Trim(), "ends before the next scenario");
        Check.Equal("Background:", r.Background!.Lines[0].Trim(), "background");
        Check.Equal(6, r.Whole!.MarkLine, "whole file marks the block's first line, the tag");
    }

    [Test("An outline example row is matched when the listed line points at it")]
    public void OutlineRow()
    {
        var folder = Project(("Checkout.feature", Feature));

        var r = SourceReader.Read(folder, Test("Checkout.feature", 19)).Source!;

        Check.Equal("Scenario Outline: Adding numbers", r.Block.Lines[0].Trim(), "the outline block");
        Check.Equal(1, r.ExampleRow, "the second data row");
    }

    [Test("A scenario inside a rule ends at the end of the file")]
    public void RuleScenario()
    {
        var folder = Project(("Checkout.feature", Feature));

        var r = SourceReader.Read(folder, Test("Checkout.feature", 22)).Source!;

        Check.Equal("Scenario: Guest checkout", r.Block.Lines[0].Trim(), "starts at the scenario");
        Check.Equal("Given no account", r.Block.Lines.Last().Trim(), "to the end");
    }

    private const string Code = """"
        namespace N;

        public class Tests
        {
            /// <summary>Docs.</summary>
            [Test("adds")]
            [Retry(2)]
            public async Task Adds()
            {
                var s = "{ not a brace }";
                var v = @"}}";
                var r = """
                    {
                    """;
                Func<int, int> f = x => { return x; };
                await Task.Delay(1);
            }

            [Test("short")]
            public void Short() => Check.True(true, "}");

            [Test("next")]
            public void Next() { }
        }
        """";

    [Test("A method comes with its attributes and docs, and braces in strings do not end it")]
    public void Method()
    {
        var folder = Project(("Tests.cs", Code));

        var r = SourceReader.Read(folder, Test("Tests.cs", 9)).Source!;

        Check.Equal("csharp", r.Language, "language");
        Check.Equal("/// <summary>Docs.</summary>", r.Block.Lines[0].Trim(), "starts at the docs");
        Check.Equal("}", r.Block.Lines.Last().Trim(), "ends at the method's brace");
        Check.True(r.Block.Lines.Any(l => l.Contains("Task.Delay", StringComparison.Ordinal)), "has the body");
        Check.False(r.Block.Lines.Any(l => l.Contains("Short", StringComparison.Ordinal)), "stops before the next method");
        Check.False(r.Approximate, "exact");
    }

    [Test("An expression-bodied method ends at its semicolon")]
    public void ExpressionBodied()
    {
        var folder = Project(("Tests.cs", Code));

        var r = SourceReader.Read(folder, Test("Tests.cs", 20, "N.Tests.Short")).Source!;

        Check.Equal("[Test(\"short\")]", r.Block.Lines[0].Trim(), "attribute");
        Check.True(r.Block.Lines.Last().TrimEnd().EndsWith(";", StringComparison.Ordinal), "ends at ;");
        Check.Equal(2, r.Block.Lines.Count, "two lines");
    }

    [Test("Braces that never close give the lines around the test, marked")]
    public void Unbalanced()
    {
        var body = string.Join("\n", Enumerable.Range(0, 500).Select(i => i == 100 ? "public void T() {" : "// filler {"));
        var folder = Project(("Broken.cs", body));

        var r = SourceReader.Read(folder, Test("Broken.cs", 101, "N.Tests.T")).Source!;

        Check.True(r.Approximate, "approximate");
        Check.Equal(101, r.Block.MarkLine, "the test's line is marked");
        Check.True(r.Block.Lines.Count <= 2 * SourceReader.FallbackRadius + 1, "about forty lines");
    }

    [Test("Paths outside the project, other file types, big files and missing locations are refused")]
    public void Refusals()
    {
        var outside = Project(("Secret.cs", "class S {}"));
        var folder = Project(("Tests.cs", Code), ("notes.txt", "x"), ("Big.cs", new string('a', (int)SourceReader.MaxBytes + 1)));

        Check.Equal("The source isn't in this project.", SourceReader.Read(folder, Test("../" + Path.GetFileName(outside) + "/Secret.cs", 1)).Problem, "..");
        Check.Equal("The source isn't in this project.", SourceReader.Read(folder, Test(Path.Combine(outside, "Secret.cs"), 1)).Problem, "absolute outside");
        Check.Equal("Only .feature and .cs files are shown.", SourceReader.Read(folder, Test("notes.txt", 1)).Problem, "extension");
        Check.Equal("The file is too big to show.", SourceReader.Read(folder, Test("Big.cs", 1)).Problem, "size");
        Check.Equal("No source location for this test.", SourceReader.Read(folder, Test(null, null)).Problem, "no location");
        Check.Equal("No source location for this test.", SourceReader.Read(folder, null).Problem, "unknown test");
        Check.True(SourceReader.Read(folder, Test("Gone.cs", 3)).Problem!.StartsWith("The source isn't at Gone.cs:3", StringComparison.Ordinal), "missing file");
    }

    [Test("A symlink inside the project that points outside it is refused")]
    public void SymlinkOut()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var outside = Project(("Secret.cs", "class S {}"));
        var folder = Project(("Tests.cs", Code));
        File.CreateSymbolicLink(Path.Combine(folder, "Link.cs"), Path.Combine(outside, "Secret.cs"));

        Check.Equal("The source isn't in this project.", SourceReader.Read(folder, Test("Link.cs", 1)).Problem, "symlink out");
    }
}
```

The line numbers in the tests are 1-based and follow the literals above. Raw literals drop their indentation, and their first line is line 1:
- in `Feature`: line 6 is `@smoke`, 7 is `Scenario: Paying…`, 12 is the outline, 19 is the `| 5 | 5 | 10 |` row, 22 is `Scenario: Guest checkout`;
- in `Code`: line 8 is `public async Task Adds()`, 9 is its `{`, and 20 is `Short`.

`Code` uses four-quote delimiters because it contains a three-quote raw string. If a number is off by one against the literal as written, fix the **test's number**, not the reader's rule.

- [ ] **Step 2: Run it and see it fail.**

- [ ] **Step 3: Write `SourceReader.cs`.** The rules:

```csharp
public static SourceResult Read(string projectFolder, ListedTestView? test)
{
    if (test is not { File: { } file, Line: { } line })
    {
        return new(null, "No source location for this test.");
    }

    var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectFolder));
    var full = Path.GetFullPath(Path.Combine(root, file));
    if (!IsInside(full, root))
    {
        return new(null, "The source isn't in this project.");
    }

    var extension = Path.GetExtension(full).ToLowerInvariant();
    if (extension is not (".feature" or ".cs"))
    {
        return new(null, "Only .feature and .cs files are shown.");
    }

    var info = new FileInfo(full);
    if (!info.Exists)
    {
        return new(null, $"The source isn't at {file}:{line} any more. Refresh the project.");
    }

    // A link resolved to its target must still be inside, or a project could point the page at any file.
    if (info.ResolveLinkTarget(returnFinalTarget: true) is { } target && !IsInside(Path.GetFullPath(target.FullName), root))
    {
        return new(null, "The source isn't in this project.");
    }

    if (info.Length > MaxBytes)
    {
        return new(null, "The file is too big to show.");
    }

    string[] lines;
    try
    {
        lines = File.ReadAllText(full).ReplaceLineEndings("\n").Split('\n');
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        return new(null, $"The source isn't at {file}:{line} any more. Refresh the project.");
    }

    if (line < 1 || line > lines.Length)
    {
        return new(null, $"The source isn't at {file}:{line} any more. Refresh the project.");
    }

    return new(extension == ".feature" ? Gherkin(file, full, line, lines) : CSharp(file, full, line, lines, test.Id), null);
}

private static bool IsInside(string path, string root) =>
    path.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
```

**Gherkin(file, full, line, lines),** with 1-based `line`:
- A trimmed line is a *header* when it starts with `Scenario:`, `Scenario Outline:`, `Scenario Template:`, `Example:` or `Background:`, or ends a block with `Rule:` or `Feature:`. Compare ordinally on the trimmed line. Non-English keywords are out of scope; they fall back to the whole file with the line marked.
- **Scenario start:** walk up from `line` to the nearest `Scenario*`/`Example:` header, then keep walking up over the `@tag` lines and blank lines directly above it. Drop leading blank lines, so the block starts at the first tag or the header.
- **Scenario end:** walk down from the header to the line before the next header, tag line or `Rule:`, or to the end of the file. Trim trailing blank lines.
- **Background:** the first `Background:` header in the file, down to the next header or tag. Null if there is none.
- **Example row:** when `line` falls on a table row (`|…|`) under an `Examples:` line inside the block, count the table's rows after the header row. The first data row is 0.
- **`Whole`:** every line, `StartLine` 1, `MarkLine` = the block's first line.
- **Fallback:** when no header is found above `line`, `Block` = `Whole` with `MarkLine = line`.

**CSharp(file, full, line, lines, testId):** the listed line comes from the PDB's first sequence point, so it is usually the method's `{` or its first statement, not the declaration.
- **Declaration.** The method name is `testId`'s last `.`-separated segment, cut before any `(`. Walk up from `line`, at most 50 lines, to the nearest line that matches `\b<name>\s*[<(]`. That line is the declaration; if none matches, the declaration is `line`. Pass `testId` from `Read` (`test.Id`).
- **Start.** From the line above the declaration, walk up over lines whose trimmed text starts with `[`, `///` or `//`, or is empty. Stop at anything else, and drop leading blank lines.
- **End.** Scan characters from the declaration line on, tracking `inString`, `inChar`, `inVerbatim` (`@"`, where `""` escapes), `inRaw` (N `"` quotes in a row, closed by the same count), `inLineComment` and `inBlockComment`.
  - Count `{` and `}` outside those.
  - If a `;` is reached before any `{`, with a `=>` seen on the declaration, the method ends at that line (expression-bodied).
  - Otherwise it ends at the line where the count returns to 0 after first reaching 1.
- **Fallback.** Past `MaxMethodLines` lines without closing, `Approximate = true`: `Block` = lines `line - FallbackRadius … line + FallbackRadius`, clamped, with `MarkLine = line`.
- **`MarkLine`.** The exact block sets `MarkLine = line`.

- [ ] **Step 4: Run `class:*SourceReaderTests`.** It passes.

- [ ] **Step 5: The command in `ProjectsHub`.**

```csharp
case "testSource" when !string.IsNullOrEmpty(command.Id) && !string.IsNullOrEmpty(command.TestId) && !string.IsNullOrEmpty(command.RequestId):
    var listed = ListingFor(command.Id)?.Tests.FirstOrDefault(t => t.Id == command.TestId);
    var folder = _catalog.Find(command.Id) is { } project ? Path.GetDirectoryName(project.Path)! : null;
    page.Send(UiMessages.TestSourceResult(command.RequestId,
        folder is null ? new SourceResult(null, "This project is not in the list.") : await Task.Run(() => SourceReader.Read(folder, listed), ct)));
    break;
```

Add `UiMessages.TestSourceResult`:

```csharp
public static byte[] TestSourceResult(string requestId, SourceResult r) =>
    JsonSerializer.SerializeToUtf8Bytes(new { kind = "testSourceResult", requestId, ok = r.Source is not null, problem = r.Problem, source = r.Source }, DashboardProtocol.Json);
```

- [ ] **Step 6: Add a hub test to `DashboardUxServerTests`.** `testSource` for a project that is not in the list replies `ok:false` with "This project is not in the list." to the asker only. The full path through a real listing is covered by the unit tests; the controller checks it by hand.

- [ ] **Step 7: Run `class:*SourceReader*`, `class:*Dashboard*` and the full suite.**

- [ ] **Step 8: Commit.**

```bash
git add src/Precept.Dashboard tests/Precept.Tests
git commit -m "feat: dashboard reads a test's scenario or method from its source file, inside the project only"
```

---

### Task 7: The detail panel, the highlighter and editor links

**Files:**
- Create: `src/Precept.Dashboard/wwwroot/highlight.js`, `editor.js`, `detail.js`
- Modify: `projects.js` (a row click opens the panel; the view's layout gains the panel column), `app.js` (the ⚙ menu gets the editor choice; route `testSourceResult` to `window.detail.onMessage`), `app.css`, `index.html`, `StaticAssets.cs`, `DashboardServer.cs` (`PublicPaths`)

**Interfaces:**
- Consumes: `testSource` / `testSourceResult` (Task 6), `ui.*` (Task 1), `projects.statusOf`, and the live session data in `state.sessions` for the Last run tab.
- Produces:
  - `window.highlight = { gherkin(lines: string[]): Node[], csharp(lines: string[]): Node[] }`: one `<span class="ln">` per line, holding text nodes and `<span class="tok-kw|tok-str|tok-cm|tok-tag|tok-attr|tok-num|tok-table">`.
  - `window.editor = { list, current(), set(id), label(), link(absPath, line) }`, with the ids `vscode`, `vscode-insiders`, `cursor`, `rider` and `none`.
  - `window.detail = { open(projectId, testId, tab?), close(), onMessage(m), render() }`.

- [ ] **Step 1: Write `editor.js`.**

```js
"use strict";
window.editor = (() => {
  const key = "precept-dashboard-editor";
  const list = [
    { id: "vscode", label: "VS Code" },
    { id: "vscode-insiders", label: "VS Code Insiders" },
    { id: "cursor", label: "Cursor" },
    { id: "rider", label: "Rider" },
    { id: "none", label: "None" },
  ];
  function current() {
    let id = null;
    try { id = localStorage.getItem(key); } catch { }
    return list.some(e => e.id === id) ? id : "vscode";
  }
  function set(id) { try { localStorage.setItem(key, id); } catch { } }
  const label = () => list.find(e => e.id === current()).label;
  // Windows paths become /C:/dir/file, the form VS Code's file handler reads; each segment is encoded
  // so a space or # in a folder name cannot end the path early.
  function encodePath(abs) {
    const slashed = abs.replaceAll("\\", "/");
    const withRoot = /^[A-Za-z]:\//.test(slashed) ? "/" + slashed : slashed;
    return withRoot.split("/").map((s, i) => (i === 1 && /^[A-Za-z]:$/.test(s)) ? s : encodeURIComponent(s)).join("/");
  }
  function link(abs, line) {
    const id = current();
    const p = encodePath(abs);
    switch (id) {
      case "vscode": return `vscode://file${p}:${line}`;
      case "vscode-insiders": return `vscode-insiders://file${p}:${line}`;
      case "cursor": return `cursor://file${p}:${line}`;
      case "rider": return `jetbrains://rider/navigate/reference?path=${encodeURIComponent(abs)}&line=${line}`;
      default: return null;
    }
  }
  return { list, current, set, label, link };
})();
```

- [ ] **Step 2: Write `highlight.js`.** It is a line-by-line tokenizer that emits DOM only.

```js
"use strict";
// Emits text nodes and spans, never markup: the source is the project's own text and must never be
// parsed as HTML, whatever a scenario or a string literal happens to contain.
window.highlight = (() => {
  const span = (cls, text) => { const s = document.createElement("span"); s.className = cls; s.textContent = text; return s; };
  const gherkinKeywords = /^(\s*)(Feature:|Rule:|Background:|Scenario Outline:|Scenario Template:|Scenario:|Example:|Examples:|Given |When |Then |And |But |\* )/;

  function gherkin(lines) {
    return lines.map(line => {
      const out = document.createElement("span");
      out.className = "ln";
      const trimmed = line.trim();
      if (trimmed.startsWith("#")) { out.append(span("tok-cm", line)); return out; }
      if (trimmed.startsWith("@")) { out.append(span("tok-tag", line)); return out; }
      if (trimmed.startsWith("|")) { out.append(span("tok-table", line)); return out; }
      let rest = line;
      const m = gherkinKeywords.exec(rest);
      if (m) { out.append(document.createTextNode(m[1]), span("tok-kw", m[2])); rest = rest.slice(m[0].length); }
      for (const part of rest.split(/("[^"]*"|<[^>]+>)/)) {
        if (!part) continue;
        out.append(part.startsWith("\"") ? span("tok-str", part) : part.startsWith("<") ? span("tok-num", part) : document.createTextNode(part));
      }
      return out;
    });
  }

  const csKeywords = new Set("abstract as async await base bool break byte case catch char class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get goto if implicit in init int interface internal is lock long namespace new null object operator out override params private protected public readonly record ref return sealed set short sizeof static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while with yield".split(" "));

  function csharp(lines) {
    let inBlock = false;
    return lines.map(line => {
      const out = document.createElement("span");
      out.className = "ln";
      let i = 0;
      const push = (cls, text) => out.append(cls ? span(cls, text) : document.createTextNode(text));
      while (i < line.length) {
        if (inBlock) {
          const end = line.indexOf("*/", i);
          const stop = end < 0 ? line.length : end + 2;
          push("tok-cm", line.slice(i, stop)); i = stop; inBlock = end < 0; continue;
        }
        const rest = line.slice(i);
        if (rest.startsWith("//")) { push("tok-cm", rest); break; }
        if (rest.startsWith("/*")) { inBlock = true; continue; }
        const str = /^(\$?@?"(?:[^"\\]|\\.|"")*"?|'(?:[^'\\]|\\.)*'?)/.exec(rest);
        if (str) { push("tok-str", str[0]); i += str[0].length; continue; }
        if (rest[0] === "[" && /^\[\s*[A-Z]\w*/.test(rest)) {
          const attr = /^\[[^\]]*\]?/.exec(rest)[0];
          push("tok-attr", attr); i += attr.length; continue;
        }
        const word = /^[A-Za-z_]\w*/.exec(rest);
        if (word) { push(csKeywords.has(word[0]) ? "tok-kw" : null, word[0]); i += word[0].length; continue; }
        const num = /^\d[\d_.]*[a-zA-Z]*/.exec(rest);
        if (num) { push("tok-num", num[0]); i += num[0].length; continue; }
        push(null, rest[0]); i += 1;
      }
      return out;
    });
  }

  return { gherkin, csharp };
})();
```

It is purely visual: a mis-coloured token is acceptable, and text is never lost. Every character reaches the DOM either through `textContent` or a text node. A string-attribute case such as `[Test("a")]` falls under `tok-attr`.

- [ ] **Step 3: Write `detail.js`.**
  - **Layout.** The panel is a `<aside class="detail-panel" role="complementary">` in the project view's grid, as a third column (420 px, with a drag handle on its left edge that saves its width in `localStorage` under `precept-dashboard-panel`). Under 900 px it is a fixed full-height sheet with a backdrop.
  - **`open(projectId, testId, tab)`:**
    - It remembers the selection and sends `{kind:"testSource", id, testId, requestId: String(++seq)}`.
    - It shows "Loading source…" with a spinner, and ignores replies whose `requestId` isn't the latest.
    - The default tab is `"source"`, or `"run"` when the test's status is `failed`.
  - **Header:**
    - the test name, and a status chip from `projects.statusOf`;
    - **▶ Run this test**, which sends the same `run` command the row's ▶ sends;
    - **Open in {editor.label()} ↗**, an `<a href>` from `editor.link(source.absolutePath, markLine ?? source.line)`, hidden when the link is null or there is no source;
    - ✕.
  - **Source tab:**
    - **Gherkin:** show `background` (muted, inside `<details open>`), then `block` through `highlight.gherkin`. Mark the example row: find the `ExampleRow`-th data row line in the block and add the class `hl` to its `.ln`. A **Show whole feature** toggle swaps in `whole`, adds `hl` to lines `block.startLine … block.startLine + block.lines.length - 1`, and scrolls the first one into view.
    - **C#:** show `block` through `highlight.csharp`, with `hl` on `markLine`. Show "Showing the lines around this test; the method's end could not be found." above it when `approximate` is set.
    - **Line numbers** are a separate gutter column from `startLine`, as text.
    - **Caption:** `file:line`, with a copy button using `navigator.clipboard.writeText`, and a toast "Copied".
    - **A problem** is shown as `.empty` with the text, and the editor button is hidden.
  - **Last run tab.** Read from the linked session (`linkedRun` in `projects.js`, or the latest session whose tests contain `testId`):
    - status, duration and attempts;
    - the failure message and stack (`<pre>`);
    - the log lines, reusing the Live runs log renderer if it is exposed. If not, render `<pre>` lines with `el()`.
    - Show "This test hasn't run here yet." when there's nothing.
    - It re-renders when that test's signature (state, outcome, durationMs, log length) changes.
  - `Esc` closes the panel when no dialog is open. ↑/↓ in the tests list moves the selection and updates the panel.

- [ ] **Step 4: Wire it up.**
  - `projects.js`: a row click (outside ▶) calls `detail.open(projectId, test.id)`. The selected row gets `aria-selected="true"` and the accent edge.
  - `app.js`:
    - route `testSourceResult` to `detail.onMessage`;
    - the ⚙ menu shows "Open tests in", with a `<select>` over `editor.list` bound to `editor.set`, followed by `detail.render()`.
  - `index.html`: add the scripts. `StaticAssets` and `PublicPaths`: add `/highlight.js`, `/editor.js` and `/detail.js`.

- [ ] **Step 5: Self-check hostile text by hand.** In a scratch copy of the sample, add `Scenario: <img src=x onerror=alert(1)> "<b>bold</b>"` to a feature file and a C# test whose string literal contains `<script>`. Open both in the panel. They must show as literal text, and no dialog may pop.

- [ ] **Step 6: Checks.**
  - `node --check` on all scripts, the build, and `class:*Dashboard*`.
  - Smoke test:
    - a scenario, an outline row, the whole feature, and a C# test;
    - the VS Code link opens the file at the line; Rider link format only;
    - the editor choice survives a reload;
    - 375 px sheet;
    - the Last run tab on a failed test.
- [ ] **Step 7: Commit.**

```bash
git add src/Precept.Dashboard
git commit -m "feat: dashboard shows a test's scenario or method beside its last run, with a link that opens it in your editor"
```

---

### Task 8: The Grid view

**Files:**
- Create: `src/Precept.Dashboard/wwwroot/grid.js`
- Modify: `app.js` (watch merging, the grid-count badge, `#/grid` rendering), `app.css`, `index.html`, `StaticAssets.cs`, `DashboardServer.cs` (`PublicPaths`)

**Interfaces:**
- Consumes these from `app.js`:
  - `state.sessions` (each with `tests: Map`, each test with `state`, `outcome`, `browsers: Map<name, …>`, `attempt`, `maxAttempts`, `log`, and start and end times);
  - `frameKey(runId, testId, session)` and `frameImg(mode, runId, testId, session)` (or the existing frame element helper);
  - the frame map `state.frames`, and `desiredWatches()` / `syncWatches()`.

  Read `app.js` for the exact names before writing, and use them.
- Produces `window.grid = { render(), desiredWatches(): Map<frameKey, "thumb" | "full"> }`. `app.js`'s `desiredWatches()` merges in `grid.desiredWatches()` while `route().tab === "grid"`. A key both views want takes `"full"` over `"thumb"`.

**Behaviour** (spec, "Grid"):

- **Tiles.**
  - A tile is `(runId, testId, browserName)` for every session and every test with `state === "running"`, and every browser in `test.browsers`.
  - It is also shown for finished tests: 10 s after their end time, or until their run ends when **Keep finished** is on.
  - Order: running first by start time, then finished by end time, newest first.
- **Tile markup:** `.tile` holding:
  - a `.tile-frame`: the frame `<img>`, or a `.tile-empty` "No live preview for Firefox yet" when the browser's `kind` isn't `chromium`;
  - a `.tile-meta`: the test name, then "project · run" in muted text, the elapsed time, and "attempt n of m" when `m > 1`.
  - A 3 px left edge in the state colour. Hover or focus shows a strip with the last log line.
  - A tile is a `<button>` so it is keyboard-focusable. It has `data-key` for focus keeping.
- **Toolbar:**
  - a run filter `<select>`: "All runs" plus each session's "project · time";
  - S / M / L as a segmented control, with minimum tile widths of 200 / 280 / 400 px, stored in `localStorage` under `precept-dashboard-grid-size`;
  - a **Keep finished** checkbox;
  - a "12 live browsers" count, which is also the `#grid-count` badge in the top bar.
- **Watches.**
  - `IntersectionObserver` with `rootMargin: "200px"` marks the tiles near the screen.
  - `desiredWatches()` returns `"thumb"` for at most 48 visible, running, Chromium tiles, the first 48 in tile order, plus `"full"` for the focused tile.
  - Tiles beyond 48 show "+ more below. Scroll to see them" placeholders without frames.
  - The frames are only asked for while `document.visibilityState === "visible"` and the tab is Grid; the existing `app.js` rule already covers visibility.
  - Every tile that leaves (scrolled out, finished and faded, filtered out) drops out of `desiredWatches()`, and `syncWatches()` sends the `unwatch`.
- **Focus.**
  - Clicking a tile opens a `.grid-focus` overlay: a large frame in `"full"` mode, the test's log beside it (the same renderer as Live runs), **Open in Live runs →** (sets `state.selectedSession`, `selectedTest` and `selectedBrowser`, then `navigate("#/live")`), and ✕.
  - `Esc` or ✕ closes it, and focus returns to the tile.
  - Under 900 px the overlay is full screen.
- **Empty state:** "Nothing running. Tiles appear here while tests have a browser open."
- **Rendering.**
  - The grid rebuilds only when the tile set or a tile's state changes. Keep a signature over `(key, state, outcome, attempt)`.
  - Frames update by swapping the `<img>` `src` in place, as Live runs already does.
  - Elapsed times tick every second with an interval that runs only while the Grid is shown.

- [ ] **Step 1: Implement** `grid.js` and the `app.js` merge. Register `/grid.js`.
- [ ] **Step 2: Checks.**
  - `node --check`, the build, and `class:*Dashboard*`.
  - Smoke test with a scratch sample that runs several browser scenarios in parallel (the sample's web features, with `MaxParallelism` 4). Check:
    - tiles appear with frames;
    - focus and unfocus;
    - Open in Live runs;
    - Keep finished;
    - sizes;
    - the tab hidden stops frames: watch the network or the `watch`/`unwatch` messages in DevTools;
    - after scrolling up and down several times, the dashboard holds no more than 48 thumb watches for the page. Check by adding a temporary `console.debug` of `sentWatches.size`, and remove it before committing.
- [ ] **Step 3: Commit.**

```bash
git add src/Precept.Dashboard
git commit -m "feat: dashboard Grid shows every running browser as a live tile"
```

---

### Task 9: Live runs in the new look, the link back to a project, and the docs

**Files:**
- Modify: `src/Precept.Dashboard/wwwroot/app.js` (Live runs markup: new classes, the empty state, the "from Projects" link), `app.css`, `docs/site/dashboard.md`, `.claude/CLAUDE.md`, `docs/superpowers/specs/2026-09-23-dashboard-ux-design.md` (the status line)

**Interfaces:**
- Consumes `window.projects.launches` (for each project, the launch whose `runId` equals a session's id). Use it to show "from Projects · <scope>" with a link to `#/projects/<id>`.

- [ ] **Step 1: Restyle Live runs** with the Task 1 components:
  - the runs list as cards with counts chips;
  - the tests list with status dots and durations as in the project view;
  - the detail with the log in the monospace token and the screencast in a `.panel`;
  - the empty state text from the spec.

  A session launched from Projects shows the link. Behaviour doesn't change.
- [ ] **Step 2: Docs, `docs/site/dashboard.md`.** Keep every existing heading. Update the Projects section:
  - **Add folder:** the dialog, the suggestions, and the preview that only reads files until you press Add;
  - **Manage folders;**
  - **the project view:** the run bar and toast, the detail panel with Source and Last run, and the editor choice in ⚙;
  - a new `## Grid` section after the Live runs material: what a tile shows, focus, Keep finished, sizes, the 48-tile limit, and Firefox and WebKit showing no preview yet.

  Plain short sentences, tables for what a tile or card shows.
- [ ] **Step 3: `.claude/CLAUDE.md`.** In the dashboard bullet about the page key, add one sentence: page commands are answered on the asking page only when the answer is for it (suggestions, previews, test source), through `UiPage`; everything else is broadcast.
- [ ] **Step 4: The spec's status line:** `Status: Built on feat/live-dashboard. Date: 2026-09-23.`
- [ ] **Step 5: Checks.**
  - `node --check`, the build, and `class:*Dashboard*`.
  - `dotnet run --project eng/DocsBuilder`.
  - `eng/schema.sh --check`.
  - The full suite.
- [ ] **Step 6: Commit.**

```bash
git add src/Precept.Dashboard docs .claude/CLAUDE.md
git commit -m "feat: dashboard Live runs in the new look, linked back to the project that started a run"
```

---

## Finishing

1. The full suite, then `eng/verify-packages.sh`.
2. **The controller's walk-through** in a real dashboard, from a `git archive HEAD` copy, of every flow in the spec's section 3:
   - light and dark;
   - 375 px and 1400 px;
   - keyboard only (Tab through the Projects page, the dialogs, the project view and the panel; `/`; `Esc`);
   - reduced motion.
3. Push only when the user asks.
