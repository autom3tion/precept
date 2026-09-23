# Dashboard attachments Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A finished test's artifacts open from the dashboard: traces in the Playwright trace viewer, images and videos in a modal, text as text, anything else as a download.

**Architecture:** The dashboard records every artifact path a run reports, and serves exactly those files from `GET /api/artifact` behind the page key. The page fetches a file as a `Blob` and shows it from that blob. A trace goes into an iframe of `https://trace.playwright.dev` by `postMessage`, so the viewer never sees a URL, the key or a local address.

**Tech Stack:** ASP.NET Core minimal APIs (in `src/Precept.Dashboard`), plain browser JavaScript with no build step (`src/Precept.Dashboard/wwwroot`), Precept's own test suite (`tests/Precept.Tests`, `[TestSuite]`/`[Test]` with the `Check` helper).

**Spec:** `docs/superpowers/specs/2026-09-23-dashboard-attachments-design.md`

## Global Constraints

- Branch: `feat/live-dashboard`. Do not merge to `main`, and do not bump `VersionPrefix`.
- The framework's own tests use the `Check` helper from `tests/Precept.Tests/Assert.cs`, never `Assert.That`.
- Every string that came from a test or a file is written with `textContent` (through `el()` from `app.js`), never parsed as HTML.
- Comments explain *why*, usually a platform constraint. A comment that restates the code is noise here.
- Only a path a run reported is served, for a run the dashboard still remembers. An unknown run, an unreported path and a deleted file all get the same 404.
- Every `/api/artifact` response carries `X-Content-Type-Options: nosniff`, `Cache-Control: no-store` and `Content-Security-Policy: sandbox`.
- The trace viewer is `https://trace.playwright.dev`. It is sent `{ method: "load", params: { trace: Blob } }` with target origin `https://trace.playwright.dev`, and never a URL.
- A text file over 1 MB shows its first 1 MB. HTML is shown as source, never rendered.
- `docs/site` pages use plain, short sentences: lead with what a thing is, then the rule, then the reason if it helps.
- Commit messages follow Conventional Commits and end with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

- **A path spelled differently from the reported one** (`dir/sub/../failure.png`, a different separator) must get 404 even though the file exists. Only the exact reported string opens anything. Pinned in Task 2.
- **The key as `?key=` on `/api/artifact`**, which is what an `<img src>` pointing at the route would try, must get 401. The query form is for `/ui` only. Pinned in Task 2.
- **File names with spaces, `#`, `&` and non-ASCII letters** must round-trip through the query string and be served. Pinned in Task 2.
- **One run's file requested under another run's id** must get 404. The allow-list is per run. Pinned in Task 2.
- **Closing the trace overlay while the trace is still being delivered** must stop the retries. A closed overlay must not keep posting to a detached frame, and opening it again must deliver once. Pinned by a hand check in Task 4.

---

## File structure

| File | Change | Responsibility |
|---|---|---|
| `src/Precept.Dashboard/ArtifactEndpoint.cs` | Create | The `/api/artifact` handler: the allow-list check, headers, streaming |
| `src/Precept.Dashboard/SessionStore.cs` | Modify | `DashboardSession.ArtifactPaths`, the per-run allow-list |
| `src/Precept.Dashboard/RunEndpoint.cs` | Modify | Records a finished test's artifact paths as the run streams |
| `src/Precept.Dashboard/DashboardServer.cs` | Modify | Maps the route; adds `/attachments.js` to `PublicPaths` |
| `src/Precept.Dashboard/StaticAssets.cs` | Modify | Serves `attachments.js`; the page CSP gains `media-src` and `frame-src` |
| `src/Precept.Dashboard/wwwroot/attachments.js` | Create | The artifact row, fetching, download, and the four viewers |
| `src/Precept.Dashboard/wwwroot/ui.js` | Modify | `dialog()` gains `size` and a `keepOnline` action flag |
| `src/Precept.Dashboard/wwwroot/app.js`, `detail.js` | Modify | Both detail panels render rows through `attachments.row` |
| `src/Precept.Dashboard/wwwroot/index.html`, `app.css` | Modify | Script tag; viewer styles |
| `tests/Precept.Tests/DashboardArtifactTests.cs` | Create | The route's tests and the page CSP test |
| `docs/site/dashboard.md`, `.github/skills/precept-running/SKILL.md` | Modify | Documentation |
| `docs/superpowers/specs/2026-09-23-dashboard-attachments-design.md` | Modify | Corrections found while planning, and the probe's result |

---

### Task 1: Probe how the trace viewer takes a trace (throwaway)

This settles the spec's one open question before anything depends on it. Nothing from this task is kept except the recorded result.

What is already known, from reading Playwright 1.62's bundled viewer (`.playwright/package/lib/vite/traceViewer/index.*.js`):
- it listens for `message` events with `{ method: "load", params: { trace: Blob } }` and does not check the origin;
- before it renders, it awaits `navigator.serviceWorker.controller`, so on a first visit its listener is added *after* the frame's `load` event, and a message posted at `load` is lost;
- it never posts anything back to its parent.

The hypothesis to test: `iframe.contentWindow.length` (the number of frames inside the viewer, readable across origins) is 0 until a trace is showing, and above 0 once it is, because the viewer renders snapshots in frames of its own. If that holds, the page can post, wait, and post again only while the count is 0.

**Files:**
- Create (scratch only, never committed): `$SCRATCH/probe/probe.html`, `$SCRATCH/probe/probe.js`, `$SCRATCH/probe/run.cjs`, `$SCRATCH/probe/trace.zip`

`$SCRATCH` is the session's scratchpad directory.

- [ ] **Step 1: Produce real artifacts from a web run**

```bash
touch "$SCRATCH/stamp"
PRECEPT_WEB__TRACE=Always PRECEPT_WEB__VIDEO=Always PRECEPT_WEB__HAR=Always PRECEPT_WEB__SCREENSHOT=Always \
  dotnet run --project samples/Precept.Sample.Tests -- --precept-filter "web"
find samples/Precept.Sample.Tests -newer "$SCRATCH/stamp" \( -name "*.zip" -o -name "*.png" -o -name "*.webm" -o -name "*.har" \) | head -20
```

Expected: at least one `trace*.zip`, one `.png`, one `.webm` and one `.har`. A non-zero exit is fine. Copy the largest `trace*.zip` to `$SCRATCH/probe/trace.zip` and note its size.

- [ ] **Step 2: Write the probe page**

`$SCRATCH/probe/probe.html`:

```html
<!doctype html>
<meta charset="utf-8">
<title>probe</title>
<pre id="log"></pre>
<iframe id="viewer" style="width:1200px;height:800px"></iframe>
<script src="probe.js"></script>
```

`$SCRATCH/probe/probe.js`:

```js
// ?mode=once posts once at load; ?mode=retry posts again every ?wait= ms while no frames show.
const params = new URLSearchParams(location.search);
const mode = params.get("mode") ?? "once";
const wait = Number(params.get("wait") ?? 1000);
const log = (...a) => { document.getElementById("log").textContent += a.join(" ") + "\n"; };
const t0 = performance.now();
const ms = () => Math.round(performance.now() - t0);
window.result = { posts: 0, framesAt: null, loadAt: null };

(async () => {
  const blob = await (await fetch("trace.zip")).blob();
  const frame = document.getElementById("viewer");
  const post = () => { window.result.posts++; log(ms(), "post", window.result.posts); frame.contentWindow.postMessage({ method: "load", params: { trace: blob } }, "https://trace.playwright.dev"); };
  frame.addEventListener("load", () => {
    window.result.loadAt = ms();
    log(ms(), "load");
    post();
    let lastPost = performance.now();
    const timer = setInterval(() => {
      const frames = frame.contentWindow.length;
      if (frames > 0 && window.result.framesAt === null) { window.result.framesAt = ms(); log(ms(), "frames", frames); }
      if (frames === 0 && mode === "retry" && performance.now() - lastPost >= wait) { post(); lastPost = performance.now(); }
      if (ms() > 20000) { clearInterval(timer); window.result.done = true; log(ms(), "done"); }
    }, 50);
  }, { once: true });
  frame.src = "https://trace.playwright.dev/";
})();
```

- [ ] **Step 3: Write the runner, which uses a fresh browser context (cold) and then a second page in it (warm)**

`$SCRATCH/probe/run.cjs`:

```js
const { chromium } = require(process.env.PW_PACKAGE);
(async () => {
  const browser = await chromium.launch();
  const context = await browser.newContext();
  for (const [label, query] of [["cold once", "mode=once"], ["warm once", "mode=once"], ["warm retry", "mode=retry&wait=1000"]]) {
    const page = await context.newPage();
    await page.goto(`http://localhost:8765/probe.html?${query}`);
    await page.waitForFunction(() => window.result.done === true, null, { timeout: 30000 });
    console.log(label, JSON.stringify(await page.evaluate(() => window.result)));
    await page.close();
  }
  const cold = await browser.newContext();
  const page = await cold.newPage();
  await page.goto("http://localhost:8765/probe.html?mode=retry&wait=1000");
  await page.waitForFunction(() => window.result.done === true, null, { timeout: 30000 });
  console.log("cold retry", JSON.stringify(await page.evaluate(() => window.result)));
  await browser.close();
})();
```

- [ ] **Step 4: Run it**

```bash
python3 -m http.server 8765 -d "$SCRATCH/probe" &
PW=tests/Precept.Tests/bin/Debug/net10.0/.playwright
PW_PACKAGE="$PWD/$PW/package" "$PW/node/darwin-arm64/node" "$SCRATCH/probe/run.cjs"
kill %1
```

Use the `node/<rid>` folder that exists on the machine. It needs internet access.

Expected output: four lines of `{ posts, framesAt, loadAt }`.

- [ ] **Step 5: Decide, using this table**

| Observation | Decision |
|---|---|
| `cold retry` and `warm retry` both reach `framesAt`, and `framesAt` stays `null` for a run whose post was lost | **Hypothesis holds.** Task 4 uses the retry loop as written. Set `TRACE_WAITS` so its first wait is at least twice (`framesAt` − the time of the accepted post) on the largest trace, and never less than 1000 ms. |
| `cold once` and `warm once` both reach `framesAt` | The listener is ready at `load`. Task 4 still uses the loop, which then posts only once. No change. |
| No run ever reaches `framesAt`, but the trace is visible in a headed run (`chromium.launch({ headless: false })`) | **The frame count is not a signal.** Stop, and report to the user before Task 4. |
| The viewer never shows the trace | Stop, and report to the user. |

To see whether a second post reloads a trace that is already showing, run `mode=retry&wait=200` warm and headed. Watch whether the viewer resets. Record the result either way. It explains why the loop stops as soon as frames appear.

- [ ] **Step 6: Record the result in the spec, together with the corrections found while planning**

In `docs/superpowers/specs/2026-09-23-dashboard-attachments-design.md`:

1. In "Facts this rests on", replace the bullet `- The dashboard sends no CSP of its own today, so framing needs no header change.` with:

```markdown
- The page is served with a CSP (`StaticAssets.ContentSecurityPolicy`) whose `default-src 'self'`
  blocks both a frame from another site and a video from a blob. It gains
  `frame-src https://trace.playwright.dev` and `media-src 'self' blob:`, and nothing else.
- The viewer awaits its service worker before it renders, so on a first visit its listener is
  added after the frame's `load` event. It posts nothing back to its parent.
```

2. Replace the paragraph that starts `**The one open question.**` with the probe's result, for example:

```markdown
**How the trace is delivered (settled by a probe).** The page posts the trace at `load`, then waits
and posts again while `iframe.contentWindow.length` is 0. The count is the number of frames inside
the viewer, which can be read across origins. It stays 0 until a trace is showing, because the
viewer renders snapshots in frames of its own. The waits grow ({the TRACE_WAITS values}), and the
first is at least twice the time the largest probe trace took to show ({n} ms for {size} MB). The
loop stops as soon as frames appear, when the overlay closes, or after the last wait. Then it says
the viewer did not take the trace, and **Download** still works.
```

Fill in the measured numbers.

3. In "Fetching", replace `On a network error it shows the dashboard's usual connection message.` with `On a network error it shows a toast: "The dashboard could not be reached."`

4. In "Opening, by kind", replace `and it has **Download** in its header.` with `and it has **Download** and **Close** at the bottom, like every other dialog.`

5. In "The trace viewer overlay", replace `Its header holds the test name, the trace's file name, **Download** and a close button.` with `Its title is the artifact's description, its subtitle the test name and the trace's file name, and **Download** and **Close** are at the bottom.`

- [ ] **Step 7: Commit the spec change**

```bash
git add docs/superpowers/specs/2026-09-23-dashboard-attachments-design.md
git commit -m "docs: dashboard attachments spec records how the trace viewer takes a trace

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 2: Serve reported artifacts from `/api/artifact`

**Files:**
- Create: `src/Precept.Dashboard/ArtifactEndpoint.cs`
- Modify: `src/Precept.Dashboard/SessionStore.cs` (`DashboardSession`, after the `Messages` property)
- Modify: `src/Precept.Dashboard/RunEndpoint.cs` (the `switch (message)` inside `lock (store.Gate)`, around line 112)
- Modify: `src/Precept.Dashboard/DashboardServer.cs` (after `app.MapGet("/api/key", …)`, around line 160)
- Test: `tests/Precept.Tests/DashboardArtifactTests.cs`

**Interfaces:**
- Produces: `GET /api/artifact?run={runId}&path={path}`, which needs the `X-Precept-Key` header. It answers 200 (or 206 for a range) with the file, 404, or 401.
- Produces: `DashboardSession.ArtifactPaths` (`HashSet<string>`, read and written under `SessionStore.Gate`), and `ArtifactEndpoint.PathComparer`.

- [ ] **Step 1: Write the failing tests**

Create `tests/Precept.Tests/DashboardArtifactTests.cs`:

```csharp
using System.Net;
using System.Net.Http.Headers;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

/// <summary>The real tool, in process, serving files a real feed reported.</summary>
[TestSuite("Dashboard artifacts")]
[TestCategory("unit")]
public class DashboardArtifactTests
{
    private readonly List<DirectoryInfo> _dirs = [];

    private DirectoryInfo Dir()
    {
        var dir = Directory.CreateTempSubdirectory("precept-artifacts");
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

    private string AddressFile() => Path.Combine(Dir().FullName, "dashboard.json");

    private string WriteFile(string name, byte[] content)
    {
        var path = Path.Combine(Dir().FullName, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>Streams one finished run whose only test reported <paramref name="artifacts"/>; returns its run id.</summary>
    private static async Task<string> RunAsync(DashboardServer server, string addressFile, params string[] artifacts)
    {
        var runId = Guid.NewGuid().ToString("N");
        var feed = new DashboardFeed(
            new HelloMessage { RunId = runId, Assembly = "Acme.Tests", Protocol = DashboardProtocol.Version },
            new DashboardLocator(addressFile),
            WebSocketTransport.ConnectAsync,
            (_, _, _) => Task.CompletedTask);

        await feed.TickAsync();
        feed.TestFinished(
            Report("a", PreceptOutcome.Failed) with { Artifacts = [.. artifacts.Select(p => new PreceptArtifact(p, "Screenshot"))] },
            1);
        await feed.CompleteAsync();

        await Eventually.Until(
            () =>
            {
                lock (server.Store.Gate)
                {
                    return server.Store.Sessions.Any(s => s.Id == runId && s.Status == SessionStatus.Finished);
                }
            },
            "the run finished");
        return runId;
    }

    private static string Url(DashboardServer server, string run, string path) =>
        $"{server.Address.PageUrl}api/artifact?run={Uri.EscapeDataString(run)}&path={Uri.EscapeDataString(path)}";

    [Test("A file a run reported is served, typed by its extension and with headers that keep it inert")]
    public async Task ReportedFileIsServed()
    {
        byte[] content = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
        var file = WriteFile("failure.png", content);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, address, file);
        using var http = DashboardTestPage.Http(server);

        var response = await http.GetAsync(Url(server, run, file));

        Check.Equal(HttpStatusCode.OK, response.StatusCode, "a reported file is served");
        Check.True((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(content), "byte for byte");
        Check.Equal("image/png", response.Content.Headers.ContentType?.MediaType, "typed by its extension");
        Check.Equal("nosniff", string.Join(",", response.Headers.GetValues("X-Content-Type-Options")), "the browser trusts that type");
        Check.Equal("sandbox", string.Join(",", response.Headers.GetValues("Content-Security-Policy")), "an HTML or SVG artifact runs no script here");
        Check.True(response.Headers.CacheControl?.NoStore == true, "never cached: the next run writes the same name");
    }

    [Test("A file the run did not report is refused, even beside one it did")]
    public async Task UnreportedFileIsRefused()
    {
        var reported = WriteFile("failure.png", [1]);
        var neighbour = Path.Combine(Path.GetDirectoryName(reported)!, "secret.txt");
        File.WriteAllText(neighbour, "not an artifact");
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, address, reported);
        using var http = DashboardTestPage.Http(server);

        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, run, neighbour))).StatusCode, "only reported paths are served");
    }

    [Test("A reported file spelled another way is refused: only the exact reported path opens")]
    public async Task OtherSpellingIsRefused()
    {
        var reported = WriteFile("failure.png", [1]);
        var dir = Path.GetDirectoryName(reported)!;
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        var detour = Path.Combine(dir, "sub", "..", "failure.png");
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, address, reported);
        using var http = DashboardTestPage.Http(server);

        Check.True(File.Exists(detour), "the detour does reach the file");
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, run, detour))).StatusCode, "a path is never normalized into a match");
        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url(server, run, reported))).StatusCode, "the reported spelling still works");
    }

    [Test("A file is served only under the run that reported it")]
    public async Task OtherRunIsRefused()
    {
        var file = WriteFile("failure.png", [1]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var reporter = await RunAsync(server, address, file);
        var other = await RunAsync(server, address);
        using var http = DashboardTestPage.Http(server);

        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, other, file))).StatusCode, "another run's allow-list does not count");
        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url(server, reporter, file))).StatusCode, "the reporting run's does");
    }

    [Test("An unknown run, and a reported file that was deleted, get 404")]
    public async Task UnknownRunAndDeletedFileAreNotFound()
    {
        var file = WriteFile("failure.png", [1]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, address, file);
        using var http = DashboardTestPage.Http(server);

        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, "no-such-run", file))).StatusCode, "an unknown run");
        File.Delete(file);
        Check.Equal(HttpStatusCode.NotFound, (await http.GetAsync(Url(server, run, file))).StatusCode, "a deleted file");
    }

    [Test("Without the key in its header the route is refused, and a key in the query does not count")]
    public async Task KeyIsRequired()
    {
        var file = WriteFile("failure.png", [1]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, address, file);
        using var bare = new HttpClient();

        Check.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync(Url(server, run, file))).StatusCode, "no key");
        var keyed = $"{Url(server, run, file)}&key={Uri.EscapeDataString(server.Address.Key)}";
        Check.Equal(HttpStatusCode.Unauthorized, (await bare.GetAsync(keyed)).StatusCode, "the query form is for the page socket only");
        using var http = DashboardTestPage.Http(server);
        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url(server, run, file))).StatusCode, "the header form works");
    }

    [Test("A range request gets only the range, so a long video can seek")]
    public async Task RangeIsHonoured()
    {
        var file = WriteFile("video.webm", [0, 1, 2, 3, 4, 5, 6, 7]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, address, file);
        using var http = DashboardTestPage.Http(server);
        using var request = new HttpRequestMessage(HttpMethod.Get, Url(server, run, file));
        request.Headers.Range = new RangeHeaderValue(2, 4);

        var response = await http.SendAsync(request);

        Check.Equal(HttpStatusCode.PartialContent, response.StatusCode, "206 for a range");
        Check.True((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(new byte[] { 2, 3, 4 }), "bytes 2 to 4 only");
    }

    [Test("A name with spaces, # and & and non-ASCII letters round-trips")]
    public async Task AwkwardNameRoundTrips()
    {
        var file = WriteFile("shot #1 & ü.png", [7]);
        var address = AddressFile();
        await using var server = await DashboardServer.StartAsync(0, address, CancellationToken.None);
        var run = await RunAsync(server, address, file);
        using var http = DashboardTestPage.Http(server);

        Check.Equal(HttpStatusCode.OK, (await http.GetAsync(Url(server, run, file))).StatusCode, "escaped once by the page, matched as written");
    }
}
```

If `PreceptTestReport` is not a record that supports `with`, check `src/Precept.Core/Reporting/PreceptReportModels.cs:58`; it is declared `public sealed record PreceptTestReport`. `Eventually.Until(Func<bool>, string)` is in `tests/Precept.Tests/DashboardFakes.cs:234`.

- [ ] **Step 2: Run the tests to see them fail**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:DashboardArtifactTests"`
Expected: FAIL. The authorized requests get 404 from the fallback, so `ReportedFileIsServed`, `RangeIsHonoured` and `AwkwardNameRoundTrips` fail. Tests that expect 404 or 401 may pass already; that is fine.

- [ ] **Step 3: Add the allow-list to the session**

In `src/Precept.Dashboard/SessionStore.cs`, inside `DashboardSession`, after the `Messages` property:

```csharp
    /// <summary>
    /// Every artifact path the run reported: the only files <see cref="ArtifactEndpoint"/> serves for
    /// it. Read and written with <see cref="SessionStore.Gate"/> held.
    /// </summary>
    public HashSet<string> ArtifactPaths { get; } = new(ArtifactEndpoint.PathComparer);
```

- [ ] **Step 4: Record paths as the run streams**

In `src/Precept.Dashboard/RunEndpoint.cs`, add a case to the `switch (message)` inside `lock (store.Gate)`, next to the `StreamEndedMessage` case:

```csharp
                        case TestFinishedMessage finishedTest:
                            // Whether or not the store keeps the message: a run trimmed later still has
                            // pages that showed this test live, and their rows must keep working.
                            running.ArtifactPaths.UnionWith(finishedTest.Artifacts.Select(a => a.Path));
                            break;
```

- [ ] **Step 5: Write the endpoint**

Create `src/Precept.Dashboard/ArtifactEndpoint.cs`:

```csharp
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;

namespace Precept.Dashboard;

/// <summary>Serves a file a run reported as a test's artifact, and nothing else.</summary>
internal static class ArtifactEndpoint
{
    // The disk's own rule. On a case-insensitive disk a path that differs only by case names the same
    // file, and refusing it would only break a page that spelled it back differently.
    public static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    public static IResult Serve(HttpContext context, SessionStore store, string? run, string? path)
    {
        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers.XContentTypeOptions = "nosniff";

        // An artifact is a test's output and can hold anything, an HTML page included. Sandboxed, it runs
        // no script under the dashboard's origin however a browser comes to open it.
        headers.ContentSecurityPolicy = "sandbox";

        if (string.IsNullOrEmpty(run) || string.IsNullOrEmpty(path))
        {
            return Results.NotFound();
        }

        bool reported;
        lock (store.Gate)
        {
            reported = store.Sessions.FirstOrDefault(s => s.Id == run)?.ArtifactPaths.Contains(path) == true;
        }

        // One answer for an unknown run, an unreported path and a deleted file, so the route never
        // tells anyone which files exist. The path is matched as sent and never normalized, so a
        // detour through ".." cannot turn into a match.
        if (!reported || !File.Exists(path))
        {
            return Results.NotFound();
        }

        var contentType = ContentTypes.TryGetContentType(path, out var known) ? known : "application/octet-stream";
        return Results.File(path, contentType, enableRangeProcessing: true);
    }
}
```

- [ ] **Step 6: Map the route**

In `src/Precept.Dashboard/DashboardServer.cs`, after `app.MapGet("/api/key", () => Results.NoContent());`:

```csharp
        // Not in PublicPaths: the key is checked above like every other /api route.
        app.MapGet("/api/artifact", (HttpContext context, string? run, string? path) =>
            ArtifactEndpoint.Serve(context, store, run, path));
```

If `HttpContext` is not already in scope in that file, add `using Microsoft.AspNetCore.Http;`.

- [ ] **Step 7: Run the tests to see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:DashboardArtifactTests"`
Expected: PASS, 8 tests.

Then run the other dashboard tests to catch a regression:
Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "name:*Dashboard*"`
Expected: PASS.

- [ ] **Step 8: Commit**

```bash
git add src/Precept.Dashboard/ArtifactEndpoint.cs src/Precept.Dashboard/SessionStore.cs src/Precept.Dashboard/RunEndpoint.cs src/Precept.Dashboard/DashboardServer.cs tests/Precept.Tests/DashboardArtifactTests.cs
git commit -m "feat: dashboard serves the files a run reported as artifacts, and no others

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 3: Open and download images, videos and text from both detail panels

**Files:**
- Create: `src/Precept.Dashboard/wwwroot/attachments.js`
- Modify: `src/Precept.Dashboard/wwwroot/index.html` (script tags, around line 14)
- Modify: `src/Precept.Dashboard/StaticAssets.cs` (`Files` and `ContentSecurityPolicy`)
- Modify: `src/Precept.Dashboard/DashboardServer.cs` (`PublicPaths`)
- Modify: `src/Precept.Dashboard/wwwroot/ui.js` (`dialog`)
- Modify: `src/Precept.Dashboard/wwwroot/app.js:470-474`, `src/Precept.Dashboard/wwwroot/detail.js:331-336`
- Modify: `src/Precept.Dashboard/wwwroot/app.css` (after the `.artifacts` rules, around line 234)
- Test: `tests/Precept.Tests/DashboardArtifactTests.cs` (the page CSP test); `DashboardPageKeyTests.PageAssetsArePublic` (existing)

**Interfaces:**
- Consumes: `GET /api/artifact` from Task 2; `el()` and the global `pageKey` from `app.js`; `ui.toast`, `ui.dialog`, `ui.busy` from `ui.js`.
- Produces: `window.attachments.row({ runId, artifact, key, testName, onCopy })`, which returns an `<li>`. `artifact` is `{ path, description }`, and `key` is a prefix that `row` extends with `:copy`, `:open` and `:download`.
- Produces: `window.attachments.kindOf(artifact)`, which returns `"trace" | "image" | "video" | "text" | "other"`.
- Produces: `ui.dialog({ …, size })`, where `size` is `undefined | "wide" | "full"`, and an action flag `keepOnline: true`.
- Produces: in `attachments.js`, the internal `showTrace(blob, artifact, testName)`. In this task it only saves the trace, because `kindOf` sends traces to it. Task 4 replaces its body.

- [ ] **Step 1: Write the failing CSP test**

Add to `tests/Precept.Tests/DashboardArtifactTests.cs`:

```csharp
    private static async Task<Dictionary<string, string>> PagePolicyAsync(DashboardServer server)
    {
        using var http = new HttpClient();
        var response = await http.GetAsync(server.Address.PageUrl);
        var policy = string.Join(";", response.Headers.GetValues("Content-Security-Policy"));
        return policy.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(d => d.Split(' ')[0], d => d);
    }

    [Test("The page may play a video from a blob it made, and nothing else changes")]
    public async Task PagePolicyAllowsBlobMedia()
    {
        await using var server = await DashboardServer.StartAsync(0, AddressFile(), CancellationToken.None);

        var directives = await PagePolicyAsync(server);

        Check.Equal("media-src 'self' blob:", directives["media-src"], "a video plays from the blob the page fetched");
        Check.Equal("default-src 'self'", directives["default-src"], "everything else stays same-origin");
        Check.Equal("frame-ancestors 'none'", directives["frame-ancestors"], "and nothing frames the dashboard");
    }
```

- [ ] **Step 2: Add the script tag, then run both tests to see them fail**

In `src/Precept.Dashboard/wwwroot/index.html`, after `<script src="/ui.js" defer></script>`:

```html
  <script src="/attachments.js" defer></script>
```

Create `src/Precept.Dashboard/wwwroot/attachments.js` with only `"use strict";` for now, so the build embeds it.

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:DashboardArtifactTests or class:DashboardPageKeyTests"`
Expected: FAIL in two tests: `PagePolicyAllowsBlobMedia` (no `media-src` directive, a `KeyNotFoundException`) and `PageAssetsArePublic` (`/attachments.js` is neither public nor registered, 401). The rest pass.

- [ ] **Step 3: Register the script and widen the policy**

In `src/Precept.Dashboard/DashboardServer.cs`, add to `PublicPaths`, keeping the list alphabetical after `"/app.js"`:

```csharp
        "/attachments.js",
```

In `src/Precept.Dashboard/StaticAssets.cs`, add to `Files` after the `/app.js` entry:

```csharp
        ("/attachments.js", "wwwroot/attachments.js", "text/javascript; charset=utf-8"),
```

and change the policy:

```csharp
    // The page shows test output, which can contain anything. The policy is the second line of
    // defence behind the page writing text with textContent: no inline script, nothing from elsewhere.
    // A video artifact plays from a blob the page fetched, which media-src has to name.
    private const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'";
```

- [ ] **Step 4: Run the tests to see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:DashboardArtifactTests or class:DashboardPageKeyTests"`
Expected: PASS.

- [ ] **Step 5: Give `ui.dialog` a size and an offline-safe action**

In `src/Precept.Dashboard/wwwroot/ui.js`:

Change the signature line to:

```js
  function dialog({ title, subtitle = null, body, actions, onClose = null, size = null }) {
```

Change the `box` element's class:

```js
    const box = el("div", { class: `dialog${size ? " " + size : ""}`, role: "dialog", "aria-modal": "true", "aria-label": title, tabindex: "-1" },
```

In `setActions`, change the button line to:

```js
        // Cancel still has to work while the dashboard is unreachable. It is marked rather than read off
        // the look: a ghost action that sends a command must stay blocked offline like any other. An
        // action on data the page already holds (saving a fetched file) is marked the same way.
        const b = el("button", { class: `btn ${kind}${a.dismiss || a.keepOnline ? " keep-online" : ""}`, type: "button", onclick: a.onClick }, a.label);
```

- [ ] **Step 6: Write `attachments.js`**

Replace `src/Precept.Dashboard/wwwroot/attachments.js` with:

```js
"use strict";
// Opening a test's artifacts. The dashboard serves only the files a run reported (/api/artifact),
// behind the page key, which a plain link or <img src> cannot carry. So every file is fetched as a
// blob and shown from it, and nothing a test wrote is ever parsed as HTML on this page.
window.attachments = (() => {
  const textLimit = 1024 * 1024;
  const extensions = {
    image: ["png", "jpg", "jpeg", "gif", "webp", "svg"],
    video: ["webm", "mp4"],
    text: ["txt", "log", "json", "xml", "har", "csv", "md", "html", "htm"],
  };

  const fileName = path => path.split(/[\\/]/).pop();

  function extension(path) {
    const name = fileName(path);
    const dot = name.lastIndexOf(".");
    return dot < 0 ? "" : name.slice(dot + 1).toLowerCase();
  }

  // Precept.Web names its trace trace.zip (trace-{session}.zip for a named session) and describes it
  // as "Playwright trace"; either is enough, so a trace a suite attached itself is found too.
  function kindOf(artifact) {
    const ext = extension(artifact.path);
    if (ext === "zip" && (/trace/i.test(fileName(artifact.path)) || artifact.description === "Playwright trace")) return "trace";
    for (const [kind, list] of Object.entries(extensions)) if (list.includes(ext)) return kind;
    return "other";
  }

  const megabytes = bytes => `${(bytes / (1024 * 1024)).toFixed(1)} MB`;

  // Null once a toast has said why.
  async function fetchArtifact(runId, path) {
    let response;
    try {
      response = await fetch(`/api/artifact?run=${encodeURIComponent(runId)}&path=${encodeURIComponent(path)}`,
        { headers: { "X-Precept-Key": pageKey }, cache: "no-store" });
    } catch {
      ui.toast({ text: "The dashboard could not be reached.", kind: "error" });
      return null;
    }
    if (response.status === 404) {
      ui.toast({ text: "This file is gone, or the dashboard no longer remembers this run.", kind: "error" });
      return null;
    }
    if (!response.ok) {
      ui.toast({ text: `The file could not be read (${response.status}).`, kind: "error" });
      return null;
    }
    return await response.blob();
  }

  async function withBusy(button, work) {
    ui.busy(button, true);
    try { return await work(); } finally { ui.busy(button, false); }
  }

  function save(blob, path) {
    const url = URL.createObjectURL(blob);
    const link = el("a", { href: url, download: fileName(path), hidden: "" });
    document.body.append(link);
    link.click();
    link.remove();
    // Revoked later rather than now: a browser may still be reading the blob when click() returns.
    setTimeout(() => URL.revokeObjectURL(url), 60_000);
  }

  function viewer(artifact, blob, body, { size = "wide", subtitle = fileName(artifact.path), onClose = null } = {}) {
    const d = ui.dialog({
      title: artifact.description || fileName(artifact.path),
      subtitle,
      body,
      size,
      onClose,
      actions: [
        { label: "Download", keepOnline: true, onClick: () => save(blob, artifact.path) },
        { label: "Close", kind: "primary", dismiss: true, onClick: () => d.close() },
      ],
    });
    return d;
  }

  function showImage(blob, artifact) {
    const url = URL.createObjectURL(blob);
    const image = el("img", { src: url, alt: artifact.description || fileName(artifact.path), class: "av-image" });
    image.addEventListener("click", () => image.classList.toggle("actual"));
    viewer(artifact, blob, el("div", { class: "av-frame" }, image), { onClose: () => URL.revokeObjectURL(url) });
  }

  function showVideo(blob, artifact) {
    const url = URL.createObjectURL(blob);
    viewer(artifact, blob, el("div", { class: "av-frame" }, el("video", { src: url, controls: "", class: "av-video" })),
      { onClose: () => URL.revokeObjectURL(url) });
  }

  async function showText(blob, artifact) {
    const cut = blob.size > textLimit;
    const text = await blob.slice(0, textLimit).text();
    viewer(artifact, blob, el("div", {},
      cut ? el("p", { class: "faint small" }, `Showing the first 1 MB of ${megabytes(blob.size)}. Download the file to see all of it.`) : null,
      el("pre", { class: "av-text" }, text)));
  }

  // Replaced by the trace viewer in the next task.
  function showTrace(blob, artifact, testName) {
    save(blob, artifact.path);
  }

  async function open(runId, artifact, button, testName) {
    const blob = await withBusy(button, () => fetchArtifact(runId, artifact.path));
    if (!blob) return;
    switch (kindOf(artifact)) {
      case "trace": showTrace(blob, artifact, testName); break;
      case "image": showImage(blob, artifact); break;
      case "video": showVideo(blob, artifact); break;
      case "text": await showText(blob, artifact); break;
    }
  }

  async function download(runId, artifact, button) {
    const blob = await withBusy(button, () => fetchArtifact(runId, artifact.path));
    if (blob) save(blob, artifact.path);
  }

  // One row, the same in both detail panels. Open and Download ask the dashboard, so they stay
  // blocked offline; Copy path does not.
  function row({ runId, artifact, key, testName, onCopy }) {
    const kind = kindOf(artifact);
    const openButton = kind === "other" ? null
      : el("button", { type: "button", "data-key": `${key}:open` }, kind === "trace" ? "View trace" : "Open");
    openButton?.addEventListener("click", () => open(runId, artifact, openButton, testName));
    const downloadButton = el("button", { type: "button", "data-key": `${key}:download` }, "Download");
    downloadButton.addEventListener("click", () => download(runId, artifact, downloadButton));
    return el("li", {},
      el("span", {}, artifact.description),
      el("code", {}, artifact.path),
      openButton,
      downloadButton,
      el("button", { type: "button", class: "keep-online", "data-key": `${key}:copy`, onclick: onCopy }, "Copy path"));
  }

  return { row, kindOf };
})();
```

- [ ] **Step 7: Render both panels' rows through it**

In `src/Precept.Dashboard/wwwroot/app.js`, replace the artifacts block (lines 470-474):

```js
  if (f?.artifacts?.length) {
    nodes.push(el("h4", {}, "Artifacts"));
    nodes.push(el("ul", { class: "artifacts" }, f.artifacts.map((a, i) =>
      attachments.row({ runId: state.selectedSession, artifact: a, key: `artifact:${t.id}:${i}`, testName: t.name,
        onCopy: () => navigator.clipboard?.writeText(a.path) }))));
  }
```

In `src/Precept.Dashboard/wwwroot/detail.js`, replace the artifacts block (lines 331-336):

```js
    if (f?.artifacts?.length) {
      nodes.push(el("h4", {}, "Artifacts"));
      nodes.push(el("ul", { class: "artifacts" }, f.artifacts.map((a, i) =>
        attachments.row({ runId: found.runId, artifact: a, key: `detail-artifact:${i}`, testName: t.name, onCopy: () => copy(a.path) }))));
    }
```

`found` is the `lastRun()` result already in scope in `renderRun`.

- [ ] **Step 8: Style the viewers**

In `src/Precept.Dashboard/wwwroot/app.css`, after the `.artifacts button:hover` rule:

```css
.dialog.wide { width: min(1100px, 100%); }
.dialog.full { width: 100%; height: calc(100dvh - 32px); }
.dialog.full .dialog-body { flex: 1; display: flex; flex-direction: column; gap: 8px; }
.av-frame { display: grid; place-items: center; overflow: auto; }
/* Fitted to the window until clicked; a checkerboard shows where a transparent screenshot ends. */
.av-image { max-width: 100%; max-height: calc(100dvh - 220px); cursor: zoom-in; border-radius: var(--r-control); background: repeating-conic-gradient(var(--bg-2) 0 25%, transparent 0 50%) 0 0 / 16px 16px; }
.av-image.actual { max-width: none; max-height: none; cursor: zoom-out; }
.av-video { max-width: 100%; max-height: calc(100dvh - 220px); border-radius: var(--r-control); background: #000; }
.av-text { margin: 0; font: 12px/1.5 var(--mono); white-space: pre-wrap; overflow-wrap: anywhere; }
```

`.dialog.full` beats the narrow-screen `.dialog { width: 100% }` rule on specificity, which is what is wanted.

- [ ] **Step 9: Check it by hand**

Start the dashboard, then run the sample's web scenarios with every recording on, so it streams to the dashboard:

```bash
dotnet run --project src/Precept.Dashboard -- --no-browser
```

```bash
PRECEPT_WEB__TRACE=Always PRECEPT_WEB__VIDEO=Always PRECEPT_WEB__HAR=Always PRECEPT_WEB__SCREENSHOT=Always dotnet run --project samples/Precept.Sample.Tests -- --precept-filter "web"
```

Open the printed link in the built-in browser. In **Live runs**, select a finished web test and check each of the following. Then check them again in the Projects detail panel's **Last run** tab (add the `samples` folder to see the project):

- the screenshot opens fitted, clicking toggles actual size, Esc closes it, and focus returns to **Open**;
- the video plays and seeks;
- the HAR opens as text. A HAR is often over 1 MB; if this one is, the "first 1 MB" line shows above it. If none is that large, note in the report that the cut was not seen;
- **Download** saves each kind under its own file name;
- **View trace** saves the trace for now;
- delete one artifact file on disk, then press **Open**: the toast says "This file is gone…";
- both themes, and a 375 px width.

Stop the dashboard afterwards.

- [ ] **Step 10: Commit**

```bash
git add src/Precept.Dashboard/wwwroot/attachments.js src/Precept.Dashboard/wwwroot/index.html src/Precept.Dashboard/wwwroot/ui.js src/Precept.Dashboard/wwwroot/app.js src/Precept.Dashboard/wwwroot/detail.js src/Precept.Dashboard/wwwroot/app.css src/Precept.Dashboard/StaticAssets.cs src/Precept.Dashboard/DashboardServer.cs tests/Precept.Tests/DashboardArtifactTests.cs
git commit -m "feat: dashboard opens a test's screenshots, videos and text files, and downloads any artifact

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 4: The trace viewer overlay

**Files:**
- Modify: `src/Precept.Dashboard/wwwroot/attachments.js` (`showTrace`, plus a `deliver` function)
- Modify: `src/Precept.Dashboard/StaticAssets.cs` (`ContentSecurityPolicy`)
- Modify: `src/Precept.Dashboard/wwwroot/app.css`
- Test: `tests/Precept.Tests/DashboardArtifactTests.cs` (extend the CSP test)

**Interfaces:**
- Consumes: `viewer(artifact, blob, body, { size, subtitle, onClose })` and `save(blob, path)` from Task 3, and the probe's `TRACE_WAITS` from Task 1.
- Produces: nothing new outside `attachments.js`.

- [ ] **Step 1: Extend the CSP test so it fails**

In `tests/Precept.Tests/DashboardArtifactTests.cs`, add:

```csharp
    [Test("The page may frame the trace viewer, and no other site")]
    public async Task PagePolicyAllowsOnlyTheTraceViewer()
    {
        await using var server = await DashboardServer.StartAsync(0, AddressFile(), CancellationToken.None);

        var directives = await PagePolicyAsync(server);

        Check.Equal("frame-src https://trace.playwright.dev", directives["frame-src"], "one site may be framed");
    }
```

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:DashboardArtifactTests"`
Expected: FAIL in `PagePolicyAllowsOnlyTheTraceViewer` only, with `KeyNotFoundException` (no `frame-src`).

- [ ] **Step 2: Allow the frame**

In `src/Precept.Dashboard/StaticAssets.cs`:

```csharp
    // The page shows test output, which can contain anything. The policy is the second line of
    // defence behind the page writing text with textContent: no inline script, nothing from elsewhere.
    // A video artifact plays from a blob the page fetched, which media-src has to name, and a trace
    // opens in Playwright's hosted viewer, the one site the page may frame.
    private const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' blob: data:; media-src 'self' blob:; frame-src https://trace.playwright.dev; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'";
```

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:DashboardArtifactTests"`
Expected: PASS, all tests.

- [ ] **Step 3: Replace `showTrace` with the overlay**

In `src/Precept.Dashboard/wwwroot/attachments.js`, add at the top of the IIFE, beside `textLimit`:

```js
  const traceViewer = "https://trace.playwright.dev";
  // Waits between posts while the viewer shows no trace; from the probe recorded in the spec. The
  // first is at least twice the time a large trace took to show, so a trace still being unpacked is
  // not posted again.
  const TRACE_WAITS = [1000, 2000, 3000, 4000, 5000];
```

Put the probe's values in `TRACE_WAITS` if Task 1 chose different ones.

Replace the placeholder `showTrace` with:

```js
  // The viewer listens only once its service worker controls it, which on a first visit is after the
  // frame's load event, and it answers nothing. What the page can see across origins is how many
  // frames the viewer holds: none until a trace is showing, because it renders snapshots in frames of
  // its own. So the trace is posted at load and again, with growing waits, only while there are none.
  // A post after the trace is showing would load it a second time.
  async function deliver(frame, blob, note, isClosed) {
    const showing = () => (frame.contentWindow?.length ?? 0) > 0;
    const post = () => frame.contentWindow?.postMessage({ method: "load", params: { trace: blob } }, traceViewer);
    post();
    for (const wait of TRACE_WAITS) {
      await new Promise(resolve => setTimeout(resolve, wait));
      if (isClosed() || showing()) return;
      post();
    }
    await new Promise(resolve => setTimeout(resolve, TRACE_WAITS.at(-1)));
    if (!isClosed() && !showing()) {
      note.textContent = "The trace viewer did not take the trace. Download it and drop it on trace.playwright.dev.";
    }
  }

  function showTrace(blob, artifact, testName) {
    let closed = false;
    const frame = el("iframe", { src: `${traceViewer}/`, title: "Playwright trace viewer", class: "av-trace" });
    const note = el("p", { class: "faint small" },
      "The trace viewer loads from trace.playwright.dev and needs internet access. The trace opens in your browser and is not uploaded.");
    frame.addEventListener("load", () => deliver(frame, blob, note, () => closed), { once: true });
    viewer(artifact, blob, el("div", { class: "av-trace-body" }, note, frame), {
      size: "full",
      subtitle: `${testName} · ${fileName(artifact.path)}`,
      onClose: () => { closed = true; },
    });
  }
```

`{ once: true }` matters: the viewer's own navigation must not start a second delivery loop.

- [ ] **Step 4: Style the overlay**

In `src/Precept.Dashboard/wwwroot/app.css`, after the `.av-text` rule:

```css
.av-trace-body { flex: 1; display: flex; flex-direction: column; gap: 8px; min-height: 0; }
/* White in both themes: the viewer paints its own colours and has no transparent background. */
.av-trace { flex: 1; width: 100%; min-height: 0; border: 1px solid var(--line); border-radius: var(--r-control); background: #fff; }
```

- [ ] **Step 5: Check it by hand**

Rebuild and start the dashboard, then stream the web run as in Task 3, Step 9. In the built-in browser, in both **Live runs** and the Projects detail panel:

- **View trace** opens the full-window overlay, and the trace shows once, with no reload flicker. Also check a cold start: open it in a fresh browser profile, or clear site data for trace.playwright.dev first.
- Close the overlay within half a second of opening it, then reopen it at once. The trace shows once. Leave the browser console open throughout: no errors from posting to a detached frame. This pins the Review Focus item.
- **Download** in the overlay saves `trace*.zip`.
- With the network off (disconnect Wi-Fi), the overlay keeps its note, and after the waits the note says the viewer did not take the trace. **Download** still works.
- Both themes, and a 375 px width.

Stop the dashboard afterwards.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.Dashboard/wwwroot/attachments.js src/Precept.Dashboard/wwwroot/app.css src/Precept.Dashboard/StaticAssets.cs tests/Precept.Tests/DashboardArtifactTests.cs
git commit -m "feat: dashboard opens a Playwright trace in the trace viewer

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```

---

### Task 5: Documentation, and the whole-branch checks

**Files:**
- Modify: `docs/site/dashboard.md` (lines 82-83, the **Last run** row near line 229, a new `#### Artifacts` section after the detail panel's editor table, and the Security section near line 355)
- Modify: `.github/skills/precept-running/SKILL.md` (the "Watching a run" paragraph, line 31-36)

- [ ] **Step 1: Update the Live runs list**

In `docs/site/dashboard.md`, replace:

```markdown
- **Detail.** The selected test's log, live while it runs. Its failure and stack trace. The paths of
  its artifacts, with a button to copy each one.
```

with:

```markdown
- **Detail.** The selected test's log, live while it runs. Its failure and stack trace. Its
  artifacts, which open from the page. See [Artifacts](#artifacts).
```

- [ ] **Step 2: Update the Last run row**

Replace `the failure, the log, and artifact paths. |` in the **Last run** row with `the failure, the log, and the [artifacts](#artifacts). |`.

- [ ] **Step 3: Add the Artifacts section**

After the editor choice table that follows `#### The detail panel`, before the next `###` heading, add:

```markdown
#### Artifacts

A finished test lists the files it recorded: screenshots, videos, traces, network logs and
downloads. Each one opens from the dashboard.

| File | What **Open** does |
| --- | --- |
| Playwright trace (`trace.zip`) | **View trace** opens it in the Playwright trace viewer, over the whole page. |
| Image (`.png`, `.jpg`, `.gif`, `.webp`, `.svg`) | Shows it fitted to the window. Click the image for actual size. |
| Video (`.webm`, `.mp4`) | Plays it. |
| Text (`.txt`, `.log`, `.json`, `.xml`, `.har`, `.csv`, `.md`, `.html`) | Shows it as text. An HTML file is shown as source. A file over 1 MB shows its first 1 MB. |
| Anything else | No **Open**. Use **Download**. |

**Download** saves any artifact. **Copy path** copies where it is on disk.

The trace viewer is Playwright's own, loaded from trace.playwright.dev, so it needs internet
access. The trace is opened in your browser and is not uploaded. Without internet access, download
the trace and open it with `pwsh bin/Debug/net10.0/playwright.ps1 show-trace <file>`.

The dashboard opens only files a run reported, and only while it remembers that run. After the
dashboard restarts, or once a run falls out of the last 20, use the path instead.
```

- [ ] **Step 4: Add one line to Security**

In `## Security`, after the bullet list, add a paragraph after `- **Other websites** open in your browser cannot connect to it.`:

```markdown
The page can open a file only if a run reported it as a test's artifact. It cannot ask the
dashboard for any other file on the machine.
```

- [ ] **Step 5: Update the skill**

In `.github/skills/precept-running/SKILL.md`, at the end of the "Watching a run" paragraph that ends `…and nothing about the test project changes for that either.`, add:

```markdown
A finished test's artifacts open from its detail panel: a Playwright trace in the hosted trace
viewer, screenshots, videos and text files in the page, anything else as a download.
```

- [ ] **Step 6: Build the docs**

Run: `dotnet run --project eng/DocsBuilder`
Expected: `[docs] 44 pages → …/artifacts/site`, with no broken-link or broken-anchor error. `#artifacts` must resolve. If an existing heading named "Artifacts" makes the id `artifacts-1`, fix the links to match the id the builder reports.

- [ ] **Step 7: Run every check CI runs**

```bash
dotnet build Precept.slnx
dotnet test --project tests/Precept.Tests/Precept.Tests.csproj
eng/schema.sh --check
eng/set-version.sh --check
eng/release-notes.sh --check
```

Expected: the build has no warnings (they are errors here), every test passes, and the three checks are clean. Nothing in packaging changed (`wwwroot/*` is embedded by wildcard), so `eng/verify-packages.sh` is not needed. Run it if anything in a `.csproj` changed.

- [ ] **Step 8: Commit**

```bash
git add docs/site/dashboard.md .github/skills/precept-running/SKILL.md
git commit -m "docs: dashboard artifacts open from the detail panel

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
```
