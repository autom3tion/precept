# Live Dashboard Phase 3 (Firefox and WebKit, and the Open Items) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the dashboard complete for the next release:
- Firefox and WebKit pages can be watched too.
- A stream that fails no longer leaves a frozen picture labelled "Live".
- Selecting text in a running test's log survives updates.
- The two remaining unbounded or sticky limits get fixed.

**Architecture:**
- **Firefox and WebKit.** `Precept.Web` gains `ScreenshotFrameSource`. It is a loop that takes a JPEG screenshot, hands it to `onFrame`, and repeats. The runner already paces a non-Chromium `full` watch at 2 fps and refuses a thumbnail for it, so no runner change is needed.
- **The page.** It learns three things:
  - A session's engine decides whether it gets a live thumbnail or a placeholder.
  - A `streamEnded` with an error means stop watching and say so.
  - The live log is appended to, not rebuilt.
- **The limits.** The dashboard's store gets a byte budget per run. A run's failed-connect count resets once it connects.

**Tech Stack:** .NET 10, Microsoft.Playwright 1.62 (`IPage.ScreenshotAsync`), ASP.NET Core, plain JS.

**Spec:** `docs/superpowers/specs/2026-09-22-live-dashboard-design.md` (section 5 "Firefox and WebKit source"; the stream mode table; Delivery item 3; "Open items after phase 2").

## Global Constraints

- **Branch.** Work on `feat/live-dashboard` as checked out. Push only when the user asks. Never touch `main`.
- **Spec §5, verbatim:** "Firefox and WebKit source: for a `full` watch only, a loop calls `page.ScreenshotAsync(new() { Type = ScreenshotType.Jpeg, Quality = … })` at no more than 2 fps. A screenshot that fails because the page is navigating is skipped. For `thumb` it sends nothing, and the UI shows the last full frame or a placeholder."
- **Mode table, unchanged:** `thumb` is 320 px, quality 40, 1 fps, Chromium only. `full` is 1280 px, quality 70, 15 fps on Chromium and 2 fps on Firefox and WebKit. `LiveViewModes` already encodes this. Do not change it.
- **A test never waits on the dashboard.** No screenshot runs before the first `watch`. Attaching stays a lock plus a dictionary add. Stopping never blocks a test thread.
- **Source contract** (in the `IPreceptFrameSource` docs since phase 2):
  - The runner calls `StopAsync` only after `StartAsync` has completed. It may call `StopAsync` on a source that was never started, or call it twice.
  - A new `StartAsync` comes only after the previous `StopAsync` on the same source has completed.
  - `onFrame` completes once the frame has left the connection's slot and the mode's interval has passed. A source awaits it before producing the next frame.
- **Failures are contained.** Exceptions in dashboard code, frame sources included, are caught. They end the stream and are written to the run's output at most once. They never change a test's outcome, timeout or artifacts.
- **The page writes test-provided text only with `textContent`**, through `el()`. The CSP is not changed.
- `DashboardProtocol.Version` stays 1.
- **Framework tests** use the `Check` helper (`tests/Precept.Tests/Assert.cs`), never Precept's own assertions. They are written as `[TestSuite("…")]`, `[TestCategory("unit")]`, `[Test("sentence")]`. A test that needs a real browser throws `PreceptIgnoreException` when that browser is not installed.
- **Build settings.** `TreatWarningsAsErrors`, `Nullable` and `GenerateDocumentationFile` are on. Package versions go in `Directory.Packages.props` only.
- **Comments** explain why, never what.
- **`docs/site` style:**
  - Plain, short sentences.
  - What it is first, then how to use it.
  - Tables and lists over long paragraphs.
  - No chains of em-dashes.
  - Headings unchanged, because anchors are linked.
  - Written for package consumers.
- **Commits.** One conventional commit per task. End the message with a blank line, then a `Co-Authored-By:` trailer naming the model that wrote it.
- **Commands.**
  - A subset: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*X"`.
  - The full suite: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`.

## Scope against the spec's open items

| Open item (spec, "Open items after phase 2") | In this plan? |
|---|---|
| Frozen picture labelled "Live" after a stream error | Yes, Task 2 |
| Selecting text in a running test's live log is lost | Yes, Task 3 |
| The store limits messages by count, not bytes | Yes, Task 4 |
| `DashboardFeed` never resets its failed-connect count | Yes, Task 4 |
| End of a failed attempt's log is not shown live | No. It appears at the verdict. |
| Tests finished before the first connect show only a note | No. The user decided to keep this. |
| Base64 decoding on Playwright's dispatch; no close reply in `CloseReceived`; one test-hang root cause unknown | No. They are harmless or bounded. They stay on the list. |

## Review Focus

1. **A Firefox or WebKit page that navigates while it is watched.** Screenshots fail during navigation. The loop must skip them, back off briefly, and carry on. It must never end the stream or spin at full speed. Pinned in Task 1 by a fake capture that fails, then succeeds.
2. **A watched page that closes: the test ends, or the session is disposed.** The loop must end promptly, `StopAsync` must finish, and no screenshot may be attempted on a closed page. Pinned in Task 1 by a stop-while-capturing test and a real-browser stop test.
3. **A session whose engine has no thumbnail.** The page must not ask for a thumbnail, because the runner would ignore it. It shows a placeholder, or the last full frame it received, instead of an empty box. Pinned in Task 2's manual check and a `desiredWatches` check.
4. **A stream error.** The page stops asking for the stream and says it stopped. It must not re-send the watch on every render, which would repeat the error in a loop. It must allow a retry when the test is selected again or a new attempt attaches. Pinned in Task 2.
5. **A run that logs very large lines, or very many.** The dashboard's memory for one run stays under its byte budget, and the page says earlier lines were trimmed. Pinned in Task 4.

---

## File Structure

| File | Responsibility |
|---|---|
| `src/Precept.Web/ScreenshotFrameSource.cs` (create) | The screenshot loop for engines without a screencast. |
| `src/Precept.Web/BrowserSession.cs` (modify) | Attach Firefox and WebKit sessions with `ScreenshotFrameSource`. |
| `src/Precept.Dashboard/wwwroot/app.js`, `app.css` (modify) | Engine-aware thumbnails, stream-error handling, the append-only live log. |
| `src/Precept.Dashboard/SessionStore.cs` (modify) | The per-run byte budget. |
| `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs` (modify) | Reset the failed-connect count on a successful connect. |
| `eng/dashboard-benchmark.sh` (modify) | Optional `BROWSER=firefox\|webkit` runs, reported for information only. |
| Docs (modify) | `docs/site/dashboard.md`, `docs/site/browsers.md`, `docs/packages/Precept.Dashboard.md`, the spec (status and open items), `.claude/CLAUDE.md`, `.github/skills/precept-running/SKILL.md`. |

---

### Task 1: Screenshot source for Firefox and WebKit

**Files:**
- Create: `src/Precept.Web/ScreenshotFrameSource.cs`
- Modify: `src/Precept.Web/BrowserSession.cs` (`Offer`)
- Test: `tests/Precept.Tests/ScreenshotLiveViewTests.cs` (new)

**Interfaces:**
- Consumes:
  - `IPreceptFrameSource`, `PreceptFrameRequest` and `PreceptFrame` from Core.
  - `JpegSize.TryRead` (internal, `Precept.Web`).
- Produces: `internal sealed class ScreenshotFrameSource : IPreceptFrameSource`, with two constructors:
  - `ScreenshotFrameSource(IPage page)` for production.
  - `internal ScreenshotFrameSource(Func<int, CancellationToken, Task<byte[]>> capture, Func<TimeSpan, CancellationToken, Task>? delay = null)` for tests. `capture(quality, token)` returns JPEG bytes. `delay` defaults to `Task.Delay`.
  - `public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(500)`
  - `public const int CaptureTimeoutMilliseconds = 2_000`

**Behaviour:**
- **Start.** `StartAsync` starts one background loop and returns.
- **The loop.** It repeats, until stopped:
  1. Capture.
  2. On success, `await onFrame(frame)`. The runner paces it.
  3. On failure, `await delay(RetryDelay)` and try again.
  4. On `OperationCanceledException` after stop, exit.
- **Stop.** `StopAsync` cancels the loop and awaits it. Every exception from the loop is swallowed.
- **Idempotence.** `StopAsync` on a source that is not running returns at once. `StartAsync` while a loop is running is a defensive no-op. The runner never does it.
- **Screenshot options.**
  - `Type = Jpeg`, with `Quality = request.Quality`.
  - `Timeout = CaptureTimeoutMilliseconds`, so a stuck screenshot never holds a stop for long.
  - `Caret = ScreenshotCaret.Initial`. Playwright's default hides the caret by changing the page's style, and watching must not touch the page.
  - `Scale = ScreenshotScale.Css`.
- **Frame size.** Frames are the page's CSS size. There is no scaler, so a viewport wider than `MaxWidth` sends a wider frame. The page's `<img>` scales it down. Width and height come from `JpegSize`.

- [ ] **Step 1: Write the failing tests** (`ScreenshotLiveViewTests.cs`)

```csharp
using System.Threading.Channels;
using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Tests;

[TestSuite("Screenshot live view")]
[TestCategory("unit")]
public class ScreenshotLiveViewTests
{
    private static readonly byte[] Jpeg =
    [
        0xFF, 0xD8,
        0xFF, 0xC0, 0x00, 0x11, 0x08, 0x02, 0xD0, 0x05, 0x00, 0x03,
    ];

    private static readonly PreceptFrameRequest Full = new(1280, 70, 2);

    [Test("Each captured screenshot is handed over, one at a time, sized from the image")]
    public async Task FramesAreDelivered()
    {
        var captures = 0;
        var source = new ScreenshotFrameSource((quality, _) =>
        {
            Interlocked.Increment(ref captures);
            Check.Equal(70, quality, "the watcher's quality");
            return Task.FromResult(Jpeg);
        });

        var frames = Channel.CreateUnbounded<PreceptFrame>();
        var inFlight = 0;
        var maxInFlight = 0;
        await source.StartAsync(Full, async frame =>
        {
            var now = Interlocked.Increment(ref inFlight);
            maxInFlight = Math.Max(maxInFlight, now);
            frames.Writer.TryWrite(frame);
            await Task.Delay(20);
            Interlocked.Decrement(ref inFlight);
        }, CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var first = await frames.Reader.ReadAsync(timeout.Token);
        await frames.Reader.ReadAsync(timeout.Token);
        await source.StopAsync();

        Check.Equal(1280, first.Width, "width read from the JPEG");
        Check.Equal(720, first.Height, "height read from the JPEG");
        Check.Equal(1, maxInFlight, "the next screenshot waits for the last frame to be taken");
    }

    [Test("A screenshot that fails is skipped after a short wait, and the loop carries on")]
    public async Task FailureIsSkipped()
    {
        var attempts = 0;
        var waits = new List<TimeSpan>();
        var source = new ScreenshotFrameSource(
            (_, _) => Interlocked.Increment(ref attempts) <= 2
                ? Task.FromException<byte[]>(new PlaywrightException("Navigation interrupted the screenshot"))
                : Task.FromResult(Jpeg),
            (delay, _) => { lock (waits) { waits.Add(delay); } return Task.CompletedTask; });

        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await source.StartAsync(Full, _ => { delivered.TrySetResult(); return ValueTask.CompletedTask; }, CancellationToken.None);

        await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await source.StopAsync();

        lock (waits)
        {
            Check.Equal(2, waits.Count, "one wait per failed screenshot");
            Check.True(waits.All(w => w == ScreenshotFrameSource.RetryDelay), "never a busy loop");
        }
    }

    [Test("Stopping while a screenshot is in progress ends the loop, and nothing is captured after")]
    public async Task StopEndsLoop()
    {
        var capturing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var captures = 0;
        var source = new ScreenshotFrameSource(async (_, token) =>
        {
            Interlocked.Increment(ref captures);
            capturing.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Jpeg;
        });

        await source.StartAsync(Full, _ => ValueTask.CompletedTask, CancellationToken.None);
        await capturing.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await source.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var after = captures;
        await Task.Delay(100);

        Check.Equal(after, captures, "no screenshot after the stop returned");
        await source.StopAsync();
    }

    [Test("A source can be started again after it was stopped")]
    public async Task RestartAfterStop()
    {
        var source = new ScreenshotFrameSource((_, _) => Task.FromResult(Jpeg));
        await source.StopAsync();

        for (var round = 0; round < 2; round++)
        {
            var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await source.StartAsync(Full, _ => { delivered.TrySetResult(); return ValueTask.CompletedTask; }, CancellationToken.None);
            await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await source.StopAsync();
        }
    }

    [Test("A watched Firefox page streams screenshots")]
    public Task FirefoxStreams() => RealBrowserStreams(p => p.Firefox, "firefox");

    [Test("A watched WebKit page streams screenshots")]
    public Task WebKitStreams() => RealBrowserStreams(p => p.Webkit, "webkit");

    private static async Task RealBrowserStreams(Func<IPlaywright, IBrowserType> engine, string name)
    {
        await RunAsync().WaitAsync(TimeSpan.FromSeconds(60));

        async Task RunAsync()
        {
            using var playwright = await Playwright.CreateAsync();
            IBrowser browser;
            try
            {
                browser = await engine(playwright).LaunchAsync(new() { Headless = true });
            }
            catch (PlaywrightException ex) when (ex.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
            {
                throw new PreceptIgnoreException($"{name} is not installed on this machine. `pwsh tests/Precept.Tests/bin/Debug/net10.0/playwright.ps1 install {name}` installs it.");
            }

            await using (browser)
            {
                var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 800, Height = 600 } });
                var page = await context.NewPageAsync();
                await page.SetContentAsync("<body style='background:#6667AB'><h1 id='n'>0</h1><script>let i=0;setInterval(()=>n.textContent=++i,50)</script></body>");

                var source = new ScreenshotFrameSource(page);
                var frames = Channel.CreateUnbounded<PreceptFrame>();
                await source.StartAsync(Full, frame => { frames.Writer.TryWrite(frame); return ValueTask.CompletedTask; }, CancellationToken.None);

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var first = await frames.Reader.ReadAsync(timeout.Token);
                await frames.Reader.ReadAsync(timeout.Token);
                await source.StopAsync();

                Check.Equal((byte)0xFF, first.Jpeg.Span[0], "a JPEG");
                Check.Equal((byte)0xD8, first.Jpeg.Span[1], "from its first two bytes");
                Check.Equal(800, first.Width, "the page's CSS width");
                await context.CloseAsync();
            }
        }
    }
}
```

Check the WebKit engine property name against Playwright 1.62. It is `IPlaywright.Webkit`. If the compiler disagrees, use the name it offers.

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*ScreenshotLiveViewTests"`
Expected: build error. `ScreenshotFrameSource` does not exist.

- [ ] **Step 3: Implement `ScreenshotFrameSource`**

```csharp
using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// Streams a Firefox or WebKit page as a series of JPEG screenshots. Those engines have no
/// screencast, so each frame is a screenshot the browser takes on demand; the runner paces
/// <c>onFrame</c> at two a second, and the loop takes the next screenshot only after the last frame
/// was handed over. A page nobody watches costs nothing: the loop exists only between a start and a stop.
/// </summary>
internal sealed class ScreenshotFrameSource : IPreceptFrameSource
{
    /// <summary>How long a failed screenshot — usually one the page's navigation interrupted — waits before the next.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>A stop waits for the screenshot in progress; this bounds how long that can be.</summary>
    public const int CaptureTimeoutMilliseconds = 2_000;

    private readonly Func<int, CancellationToken, Task<byte[]>> _capture;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _stop;
    private Task? _loop;

    public ScreenshotFrameSource(IPage page)
        : this((quality, _) => page.ScreenshotAsync(new PageScreenshotOptions
        {
            Type = ScreenshotType.Jpeg,
            Quality = quality,
            Timeout = CaptureTimeoutMilliseconds,
            Scale = ScreenshotScale.Css,

            // Playwright hides the caret by default, which it does by changing the page's style.
            // Watching must not touch the page under test.
            Caret = ScreenshotCaret.Initial,
        }))
    {
    }

    internal ScreenshotFrameSource(Func<int, CancellationToken, Task<byte[]>> capture, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _capture = capture;
        _delay = delay ?? Task.Delay;
    }

    public async Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loop is not null)
            {
                return;
            }

            var stop = new CancellationTokenSource();
            _stop = stop;
            _loop = Task.Run(() => LoopAsync(request.Quality, onFrame, stop.Token), CancellationToken.None);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_loop is not { } loop)
            {
                return;
            }

            await _stop!.CancelAsync().ConfigureAwait(false);
            await loop.ConfigureAwait(false);
            _stop.Dispose();
            (_stop, _loop) = (null, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task LoopAsync(int quality, Func<PreceptFrame, ValueTask> onFrame, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                var jpeg = await _capture(quality, stopping).ConfigureAwait(false);
                stopping.ThrowIfCancellationRequested();
                JpegSize.TryRead(jpeg, out var width, out var height);
                await onFrame(new PreceptFrame(jpeg, width, height, DateTimeOffset.UtcNow)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                // Usually a navigation that interrupted the screenshot, or the page closing under it.
                // Skipped after a pause: a page that stays unreadable must not be asked in a tight loop.
                try
                {
                    await _delay(RetryDelay, stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
```

`page.ScreenshotAsync` takes no cancellation token. A stop therefore waits for the screenshot already in progress, and `Timeout` bounds that wait. The loop checks `stopping` after every capture, so a late screenshot is never handed over after a stop.

- [ ] **Step 4: Attach Firefox and WebKit in `BrowserSession.Offer`**

Replace `Offer` in `src/Precept.Web/BrowserSession.cs` with:

```csharp
/// <summary>
/// Offers the page to the dashboard, if the runner has a live view. Free while nobody watches: the
/// runner records the source and starts nothing. Chromium streams through its screencast; Firefox
/// and WebKit have none, so they are watched through screenshots, full size only.
/// </summary>
private static IDisposable? Offer(PreceptTestContext? test, string name, IBrowser browser, IBrowserContext context, IPage page)
{
    if (test is null || test.Services.GetService(typeof(IPreceptLiveView)) is not IPreceptLiveView liveView)
    {
        return null;
    }

    var kind = browser.BrowserType.Name;
    IPreceptFrameSource? source = kind switch
    {
        "chromium" => new ChromiumFrameSource(context, page),
        "firefox" or "webkit" => new ScreenshotFrameSource(page),
        _ => null,
    };

    if (source is null)
    {
        return null;
    }

    try
    {
        return liveView.Attach(test, name, kind, source);
    }
    catch (Exception)
    {
        // Watching is a convenience; it must never cost a test its browser.
        return null;
    }
}
```

- [ ] **Step 5: Run to verify they pass**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*ScreenshotLiveViewTests"`, three times.
Expected: all pass. The Firefox and WebKit tests *run* on this machine, because both engines are installed under `~/Library/Caches/ms-playwright`. Say in the report whether each ran or was skipped.

Then run `--precept-filter "class:*ChromiumLiveViewTests"` and `"class:*LiveView*"`, and the full suite once. Afterwards, check that no `Precept.Tests` process is left: `ps -ax | grep Precept.Tests`.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.Web tests/Precept.Tests/ScreenshotLiveViewTests.cs
git commit -m "feat: Firefox and WebKit sessions can be watched on the dashboard through screenshots"
```

---

### Task 2: The page knows engines and stream errors

**Files:**
- Modify: `src/Precept.Dashboard/wwwroot/app.js`
- Modify: `src/Precept.Dashboard/wwwroot/app.css`

**Interfaces:**
- Consumes:
  - `liveSessionAttached.kind`: `chromium`, `firefox` or `webkit`. It is stored today in `t.browsers` as name → kind.
  - `streamStarted` and `streamEnded` (`streamId`, `testId`, `session`, `reason`) from the run, embedded in `{"kind":"message","session":<runId>,"message":…}`.
- Produces, in `app.js`:
  - `state.failedStreams: Map<frameKey, reason>`
  - `hasThumbnail(kind) : boolean`
  - `thumbSession(t)` is re-defined: the default session if it can have a thumbnail, else the first session that can, else `null`.

**Behaviour:**
- **Thumbnails.** A thumbnail is requested only for a session whose kind is `chromium`.
  - A running test whose sessions include none with a thumbnail shows a placeholder box in the list: "Firefox · open the test to watch", with the engine name capitalised. If the page already holds a full frame for that test's default or first session, the box shows that frame instead. That is the spec's "last full frame or a placeholder".
- **A failed stream.** `streamEnded` with a reason that starts with `error` records the key in `state.failedStreams`.
  - `desiredWatches` leaves failed keys out, so `syncWatches` sends `unwatch` for them once and never re-sends `watch`.
  - The full view shows "The live view stopped: <reason>" in place of the image. A thumbnail shows that text in place of the image.
- **Allowing a retry.**
  - Selecting a test in the list clears that test's failed keys.
  - `streamStarted` for a key clears it.
  - `liveSessionAttached` for a key clears it, which covers a new attempt's new session.
- **Cleaning up.** `forgetFrames(runId, testId)` also deletes the matching `failedStreams` keys, and so does a socket close.

- [ ] **Step 1: State and helpers**

Add `failedStreams: new Map()` to `state`. Add:

```js
// Only Chromium streams cheaply enough for a thumbnail; Firefox and WebKit are watched through
// screenshots, and the runner refuses a thumbnail for them.
function hasThumbnail(kind) { return kind === "chromium"; }

function engineName(kind) { return kind ? kind[0].toUpperCase() + kind.slice(1) : "Browser"; }
```

Replace `thumbSession`:

```js
// The session a thumbnail shows: the default one if it can have one, else the first that can.
// null when none can, which the list shows as a placeholder.
function thumbSession(t) {
  if (hasThumbnail(t.browsers.get(""))) return "";
  for (const [name, kind] of t.browsers) if (hasThumbnail(kind)) return name;
  return null;
}

// The session the full view shows first: the thumbnail's, else whichever the test opened first.
function firstSession(t) { return thumbSession(t) ?? t.browsers.keys().next().value; }
```

Change `selectedBrowser` so its fallback is `firstSession(t)`, not `thumbSession(t)`.

- [ ] **Step 2: Stream messages**

In `apply(s, m, runId)`, add:

```js
    case "streamStarted":
      state.failedStreams.delete(frameKey(runId, m.testId, m.session));
      break;
    case "streamEnded":
      // An error is final for this stream: watching again would only repeat it on every render.
      if ((m.reason || "").startsWith("error")) state.failedStreams.set(frameKey(runId, m.testId, m.session), m.reason);
      test(s, m.testId);
      break;
```

In the existing `liveSessionAttached` case, add `state.failedStreams.delete(frameKey(runId, m.testId, m.session));`.

In `forgetFrames`, inside the same `matches` filter, delete the matching `failedStreams` keys.

In `connect()`'s `onclose`, add `state.failedStreams.clear();` beside the frame cleanup.

In the test row's `onclick`, before `queueRender()`, clear this test's failures:

```js
for (const key of [...state.failedStreams.keys()]) {
  const [r, id] = JSON.parse(key);
  if (r === runId && id === t.id) state.failedStreams.delete(key);
}
```

- [ ] **Step 3: `desiredWatches`**

```js
function desiredWatches() {
  const want = new Map();
  if (document.visibilityState !== "visible" || socket?.readyState !== WebSocket.OPEN) return want;
  const runId = state.selectedSession;
  const s = state.sessions.get(runId);
  if (!s) return want;
  const add = (key, mode) => { if (!state.failedStreams.has(key)) want.set(key, mode); };
  for (const t of s.tests.values()) {
    const name = t.state === "running" ? thumbSession(t) : null;
    if (name !== null) add(frameKey(runId, t.id, name), "thumb");
  }
  const t = s.tests.get(state.selectedTest);
  if (t && t.state === "running" && t.browsers.size > 0) add(frameKey(runId, t.id, selectedBrowser(t)), "full");
  return want;
}
```

- [ ] **Step 4: Thumbnails and the full view**

Add a helper:

```js
// A live picture, a failed stream's reason, or — for an engine with no thumbnail — the last full
// frame the page received, else a placeholder naming the engine.
function liveBox(cls, runId, t, name, placeholder) {
  const key = frameKey(runId, t.id, name);
  if (state.failedStreams.has(key)) return el("div", { class: `${cls} stopped` }, `The live view stopped: ${state.failedStreams.get(key)}`);
  if (!placeholder || state.frames.has(key)) return frameImg(cls, runId, t.id, name);
  return el("div", { class: `${cls} placeholder` }, placeholder);
}
```

In `row(...)`, replace the thumbnail expression with:

```js
showLastLine && t.browsers.size > 0
  ? (thumbSession(t) !== null
      ? liveBox("thumb", runId, t, thumbSession(t), null)
      : liveBox("thumb", runId, t, firstSession(t), `${engineName(t.browsers.get(firstSession(t)))} · open the test to watch`))
  : null
```

In `renderDetail`, replace `nodes.push(frameImg("full", state.selectedSession, t.id, shown));` with `nodes.push(liveBox("full", state.selectedSession, t, shown, null));`.

Where the session tabs are built, label each tab with its engine when the test mixes engines. For example, "admin (firefox)" when `new Set(t.browsers.values()).size > 1`. Keep `data-key` unchanged.

Put the failure keys into the detail pane's rebuild key, so a stream error rebuilds it: append `|${[...state.failedStreams.keys()].filter(k => k.includes(JSON.stringify(t?.id ?? ""))).join()}` to `key`. Or compute a small signature for the selected test, which is cleaner.

- [ ] **Step 5: CSS** (append to `app.css`)

```css
.thumb.placeholder, .thumb.stopped, .full.stopped { display: flex; align-items: center; justify-content: center; text-align: center; padding: 8px; font-size: 12px; color: var(--text-soft); }
.full.stopped { aspect-ratio: 16 / 10; font-size: 13px; }
.stopped { color: var(--fail); }
```

- [ ] **Step 6: Checks**

`node --check src/Precept.Dashboard/wwwroot/app.js`, `dotnet build src/Precept.Dashboard`, and `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*Dashboard*"`.

The controller checks the page by hand in a real dashboard after the commit, with Chromium, Firefox and WebKit suites and a forced stream error. Do not do that step yourself.

- [ ] **Step 7: Commit**

```bash
git add src/Precept.Dashboard/wwwroot
git commit -m "feat: dashboard page shows Firefox and WebKit sessions and says when a live view stops"
```

---

### Task 3: The live log keeps the reader's selection

**Files:**
- Modify: `src/Precept.Dashboard/wwwroot/app.js` (`renderDetail`)

**Interfaces:**
- Consumes: `t.live` (an array of `{attempt, line}`), `liveLog(t)`, and `renderedDetail`.
- Produces: `renderedLog: { key: string, pre: HTMLElement, count: number } | null` at module level.

**Behaviour:** new lines for the running test on show are *appended* to its log's existing `<pre>`. The pane is not rebuilt, so a text selection in the log and the full-view `<img>` both survive. The pane is still rebuilt when anything else about it changes:
- the test, the run, or the selected browser tab;
- the test's state, attempt or verdict;
- its sessions or failed streams;
- the live lines shrinking, as after a reconnect's snapshot;
- the log going from empty to non-empty, because of the "Nothing logged yet." text.

- [ ] **Step 1: Implement**

Split `renderDetail`'s early-exit key into two parts:
- a **structure key**: everything the current version-based key covers except live lines;
- the **live line count**.

```js
let renderedLog = null;

function structureKey(t) {
  if (!t) return `${state.selectedSession}|${state.selectedTest}|none`;
  const failed = [...state.failedStreams.keys()].filter(k => { const [r, id] = JSON.parse(k); return r === state.selectedSession && id === t.id; });
  return [state.selectedSession, t.id, t.state, t.attempt, t.maxAttempts, t.final ? "final" : "", state.selectedBrowser,
    [...t.browsers.entries()].join(), failed.join()].join("|");
}
```

At the top of `renderDetail`, after `t` is resolved:

```js
  const structure = structureKey(t);
  // A running test's new lines only: append them where they belong, so a selection in the log and the
  // live picture above it survive. Anything else is a rebuild.
  if (t && renderedLog && renderedLog.key === structure && t.state === "running" && renderedLog.count > 0 && t.live.length > renderedLog.count) {
    const added = liveLog({ ...t, live: t.live.slice(renderedLog.count) }, renderedLog.lastAttempt);
    renderedLog.pre.append(document.createTextNode("\n" + added.join("\n")));
    renderedLog.count = t.live.length;
    renderedLog.lastAttempt = t.live[t.live.length - 1].attempt;
    renderedDetail = `${structure}|${t.live.length}`;
    return;
  }
  const key = `${structure}|${t?.live.length ?? 0}|${t?.final ? "f" : ""}`;
  if (key === renderedDetail) return;
  renderedDetail = key;
```

Give `liveLog` an optional second parameter, `previousAttempt`, used as the starting value of `current`. An appended chunk then gets an `[Attempt n of m]` header only when the attempt really changes. Attempt changes also change the structure key and rebuild the pane, so in practice the header comes from the rebuild. The parameter keeps `liveLog` correct if that ever changes.

Where the log's `<pre>` is built for a running test, keep a reference to it:

```js
    const pre = el("pre", {}, lines.length ? lines.join("\n") : "Nothing logged yet.");
    nodes.push(pre);
    renderedLog = t.state === "running" && !f
      ? { key: structure, pre, count: t.live.length, lastAttempt: t.live.length ? t.live[t.live.length - 1].attempt : 0 }
      : null;
```

Set `renderedLog = null` on every other path through `renderDetail`, and when there is no test.

Frames still never touch `version`. Log batches still bump it, which is what triggers `renderDetail`. The append path runs instead of the rebuild.

- [ ] **Step 2: Checks**

`node --check src/Precept.Dashboard/wwwroot/app.js`, `dotnet build src/Precept.Dashboard`, and `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*Dashboard*"`.

The controller checks the selection by hand after the commit. The check: select text in a running test's log, wait for several log batches, and confirm the selection is still there and the new lines appeared.

- [ ] **Step 3: Commit**

```bash
git add src/Precept.Dashboard/wwwroot/app.js
git commit -m "fix: dashboard appends a running test's new log lines instead of rebuilding the pane"
```

---

### Task 4: A byte budget for each run, and a connect count that forgives

**Files:**
- Modify: `src/Precept.Dashboard/SessionStore.cs`
- Modify: `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs`
- Test: `tests/Precept.Tests/SessionStoreTests.cs`, `tests/Precept.Tests/DashboardFeedTests.cs`

**Interfaces:**
- Produces:
  - `SessionStore.MaxBytesPerSession = 32 * 1024 * 1024`
  - `DashboardSession.Bytes : long`, the sum of `Json.Length` over `Messages`
  - In `DashboardFeed`, `_failedConnects` set to 0 after a successful connect.

**Store rule:** `Append` trims when either limit is exceeded, the existing `MaxMessagesPerSession` or the new `MaxBytesPerSession`. It trims in the same order as today:
1. Drop the live log batches first. A finished test's verdict carries its whole log again.
2. Then drop the oldest messages until both limits hold.

`Finish` and `RemoveAll` keep `Bytes` in step with `Messages`, and `Truncated` is set as today. The budget bounds memory. 20 runs × 32 MiB is the worst case, and a typical run is well under 1 MiB.

- [ ] **Step 1: Write the failing tests**

In `SessionStoreTests` (follow the file's existing helpers for creating a store and a session):

```csharp
[Test("A run that sends too many bytes is trimmed, live logs first")]
public void ByteBudgetTrims()
{
    var store = new SessionStore();
    var session = store.Open(new HelloMessage { RunId = "r" }, SessionStatus.Running, null, []);
    var verdict = new byte[1024];
    var log = new byte[4 * 1024 * 1024];

    store.Append(session, verdict, isLog: false);
    for (var i = 0; i < 9; i++)
    {
        store.Append(session, log, isLog: true);
    }

    Check.True(session.Bytes <= SessionStore.MaxBytesPerSession, "the run fits its budget");
    Check.True(session.Truncated, "and says it was trimmed");
    Check.True(session.Messages.Any(m => !m.IsLog), "the verdict outlived the log batches");
    Check.Equal(session.Messages.Sum(m => (long)m.Json.Length), session.Bytes, "the count of bytes matches what is kept");
}

[Test("A run over budget in verdicts alone loses its oldest messages")]
public void ByteBudgetDropsOldest()
{
    var store = new SessionStore();
    var session = store.Open(new HelloMessage { RunId = "r" }, SessionStatus.Running, null, []);
    var big = new byte[3 * 1024 * 1024];

    for (var i = 0; i < 12; i++)
    {
        var message = (byte[])big.Clone();
        message[0] = (byte)i;
        store.Append(session, message, isLog: false);
    }

    Check.True(session.Bytes <= SessionStore.MaxBytesPerSession, "within budget");
    Check.Equal((byte)11, session.Messages[^1].Json[0], "the newest is kept");
}

[Test("Finishing a run keeps its byte count honest")]
public void FinishKeepsBytes()
{
    var store = new SessionStore();
    var session = store.Open(new HelloMessage { RunId = "r" }, SessionStatus.Running, null, []);
    store.Append(session, new byte[100], isLog: true);
    store.Append(session, new byte[10], isLog: false);

    store.Finish(session);

    Check.Equal(10L, session.Bytes, "the dropped log batch's bytes are gone too");
}
```

In `DashboardFeedTests`, next to the existing "tried three times" test:

```csharp
[Test("A run that connected once is forgiven its earlier failed connects")]
public async Task ConnectResetsFailures()
{
    // Two failures, a success, a lost dashboard, then two more failures: the run must still be
    // looking, because the failures before it connected say nothing about the dashboard it lost.
    var harness = new Harness(Failing(), Failing(), Harness.Welcoming(), Failing(), Failing(), Harness.Welcoming());
    harness.Announce();

    await harness.Feed.TickAsync();
    await harness.Feed.TickAsync();
    await harness.Feed.TickAsync();
    Check.True(harness.Feed.IsConnected, "the third try connected");

    harness.Current.FailSends = true;
    harness.Feed.TestStarting(DashboardTestData.Starting("a"), 1);
    await Eventually.Until(() => !harness.Feed.IsConnected || harness.Current.Disposed, "the lost dashboard is noticed");
    await harness.Feed.TickAsync();
    await harness.Feed.TickAsync();
    await harness.Feed.TickAsync();
    await harness.Feed.TickAsync();

    Check.True(harness.Feed.IsConnected, "connected again after two more failures");
    await harness.Feed.CompleteAsync();
}
```

`Failing()` is whatever the existing "tried three times" test uses for a transport that fails the handshake, a fake that replies `null` before the welcome. Reuse it. If the lost-connection path needs a different nudge in this harness, copy the existing "A lost dashboard is looked for again" test, which shows how. The assertion that matters is this: after one successful connect, `MaxFailedConnects` counts again from zero.

- [ ] **Step 2: Run to verify they fail**

Run: `--precept-filter "class:*SessionStoreTests"` and `"class:*DashboardFeedTests"`
Expected: build errors (`MaxBytesPerSession`, `Bytes`), then `ConnectResetsFailures` fails.

- [ ] **Step 3: Implement**

`DashboardSession`: add `public long Bytes { get; set; }`.

`SessionStore`:

```csharp
/// <summary>
/// What one run's messages may cost the dashboard's memory. Count alone is not enough: a run that
/// logs very long lines sends few messages and many megabytes.
/// </summary>
public const long MaxBytesPerSession = 32L * 1024 * 1024;

public void Finish(DashboardSession session)
{
    session.Status = SessionStatus.Finished;
    Remove(session, m => m.IsLog);
}

public bool Append(DashboardSession session, byte[] json, bool isLog)
{
    session.Messages.Add((isLog, json));
    session.Bytes += json.Length;
    if (session.Messages.Count <= MaxMessagesPerSession && session.Bytes <= MaxBytesPerSession)
    {
        return false;
    }

    // Live log batches go first: a finished test's message carries its whole log again, so what
    // is lost is only the running commentary of tests that have already ended.
    Remove(session, m => m.IsLog);

    var drop = 0;
    var bytes = session.Bytes;
    while (drop < session.Messages.Count - 1 &&
           (session.Messages.Count - drop > MaxMessagesPerSession || bytes > MaxBytesPerSession))
    {
        bytes -= session.Messages[drop].Json.Length;
        drop++;
    }

    session.Messages.RemoveRange(0, drop);
    session.Bytes = bytes;
    session.Truncated = true;
    return true;
}

private static void Remove(DashboardSession session, Predicate<(bool IsLog, byte[] Json)> match)
{
    foreach (var message in session.Messages)
    {
        if (match(message))
        {
            session.Bytes -= message.Json.Length;
        }
    }

    session.Messages.RemoveAll(match);
}
```

The loop always keeps the newest message, even one larger than the budget on its own. A single message is capped by `DashboardProtocol.MaxMessageBytes` (4 MiB), so the budget is never exceeded by more than that.

`DashboardFeed.ConnectAsync`: right after the connection is published (after `lock (_gate) { _connection = connection; … }`), add:

```csharp
// The failures before a successful connect were about a dashboard that was starting or stopping;
// once one answered, a later loss deserves the full number of tries again.
_failedConnects = 0;
```

- [ ] **Step 4: Run to verify they pass**

Run: `--precept-filter "class:*SessionStoreTests"`, `"class:*DashboardFeedTests"` and `"class:*Dashboard*"`, then the full suite once.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Dashboard/SessionStore.cs src/Precept.TestPlatform/Dashboard/DashboardFeed.cs tests/Precept.Tests
git commit -m "fix: dashboard bounds each run's memory by bytes, and a run retries fully after a lost dashboard"
```

---

### Task 5: The benchmark can run on Firefox and WebKit

**Files:**
- Modify: `eng/dashboard-benchmark.sh`

**Behaviour:**
- `BROWSER=firefox eng/dashboard-benchmark.sh`, or `webkit`, runs the same conditions with `PRECEPT_WEB__BROWSER` set for the suite.
- The spec's limits are written for Chromium, so on another engine every verdict line is printed as informational: the same numbers, `(informational)` where PASS or FAIL would be.
- The default, with `BROWSER` unset or `chromium`, is unchanged.
- The viewer asks for thumbnails, and the runner refuses them for these engines. So "thumbnails + one full view" means one 2 fps full view there. Label that line accordingly.

- [ ] **Step 1: Implement**

Near the top of the script:

```bash
BROWSER="${BROWSER:-chromium}"
export PRECEPT_WEB__BROWSER="$BROWSER"
```

In `report`, if `$BROWSER` is not `chromium`, print the line with `(informational, $BROWSER)` instead of the limit and the verdict. When `BROWSER` is not `chromium`, change the condition-3 label to `one full view (no thumbnails on $BROWSER)`.

- [ ] **Step 2: Run it once on Firefox**

Run: `BROWSER=firefox eng/dashboard-benchmark.sh`
Expected: timing lines with informational labels, and the viewer's last line reporting frames. Put the output in the report. Leave no dashboard, Viewer or suite process running.

- [ ] **Step 3: Commit**

```bash
git add eng/dashboard-benchmark.sh
git commit -m "test: dashboard benchmark runs on Firefox and WebKit for information"
```

---

### Task 6: Documentation

**Files:**
- Modify: `docs/site/dashboard.md`
- Modify: `docs/site/browsers.md`
- Modify: `docs/packages/Precept.Dashboard.md`
- Modify: `docs/superpowers/specs/2026-09-22-live-dashboard-design.md`
- Modify: `.claude/CLAUDE.md`
- Modify: `.github/skills/precept-running/SKILL.md`

- [ ] **Step 1: `docs/site/dashboard.md`**

Keep the headings.
- Replace the "Browsers" bullet's Chromium-only wording with:

  > **Browsers.** A running test shows a live picture of its browser. Chromium shows a small picture in the list that updates once a second. Open a test to watch it at full size: up to 15 frames a second on Chromium, 2 on Firefox and WebKit. Firefox and WebKit have no small picture in the list. They show the last full-size frame you watched, or a note to open the test. A test with several browser sessions gets a tab for each.

- Under "What it costs a run", make sure the watching line covers screenshots:

  > Firefox and WebKit are watched through screenshots, at most two a second, and only while the test is open.

- In the table under "When a run does not appear":
  - Change the "no picture" row so it no longer says the test is not using Chromium.
  - Add a row: "The picture says the live view stopped | The browser could not be streamed. Select the test again to retry. The run's output says why."
- Mention that a very long run keeps its most recent messages in the dashboard, and that the TRX has everything. Put this in one sentence near the existing trimming note, if there is one. If there is none, add it under "What you see".

- [ ] **Step 2: `docs/site/browsers.md`**

Change the dashboard sentence added in phase 2 so it no longer says Chromium only. For example: "While [the dashboard](dashboard.md#what-you-see) is open, you can watch any running browser session live, headless ones included."

- [ ] **Step 3: Package README, spec and skill**

- `docs/packages/Precept.Dashboard.md`: drop any "Chromium" limitation from its one-line description.
- The spec:
  - Change the status line to `Status: Phases 1–3 built; phase 4 (control) not yet designed. Date: 2026-09-23.`
  - In "Open items after phase 2", rename the heading to "Open items", keeping the heading text simple.
  - Delete the four rows this plan closed: the frozen picture, the text selection, the byte budget, and the failed-connect count.
- `.github/skills/precept-running/SKILL.md`: the dashboard sentence says any browser, not just Chromium.

- [ ] **Step 4: `.claude/CLAUDE.md`**

Append this to the dashboard bullet:

> Firefox and WebKit have no screencast, so `ScreenshotFrameSource` loops `page.ScreenshotAsync` — full view only, paced at 2 fps by the same `onFrame` contract — with `Caret = Initial` because Playwright's default hides the caret by restyling the page under test. The page never asks those engines for a thumbnail; it shows their last full frame or a placeholder, and a `streamEnded` whose reason starts with `error` takes the stream out of the page's watches until the test is selected again, so a broken stream is not re-requested on every render.

- [ ] **Step 5: Build the docs**

Run: `dotnet run --project eng/DocsBuilder`
Expected: success. A broken link or anchor fails it.

- [ ] **Step 6: Commit**

```bash
git add docs .claude/CLAUDE.md .github/skills/precept-running/SKILL.md
git commit -m "docs: dashboard watches Firefox and WebKit, and the open items that closed"
```

---

## Finishing

1. The full suite: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`.
2. `eng/schema.sh --check`, `eng/set-version.sh --check` and `eng/release-notes.sh --check`.
3. `eng/verify-packages.sh`.
4. The controller checks the page by hand, with a Chromium, a Firefox and a WebKit suite running, and a forced stream error.
5. Push `feat/live-dashboard` only when the user asks.
