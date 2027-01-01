# Screenshots, traces and logs

When a browser test fails, this is what you have to work with afterwards: a screenshot, a Playwright
trace, and what the page wrote to its console. This page says what is recorded, how to record more or
less, and why the files need care.

## What a test records

A browser test can leave four kinds of file behind. Each one is a setting with the same three
values:

| Value | What it does |
| --- | --- |
| `Never` | Nothing is recorded. |
| `OnFailure` | Recorded, kept only when the test fails. |
| `Always` | Recorded, kept whatever the outcome. |

| Setting | Default | The file |
| --- | --- | --- |
| `Screenshot` | `OnFailure` | `failure.png`, or `screenshot.png` after a test that passed. |
| `Trace` | `OnFailure` | `trace.zip`, opened in the [Playwright trace viewer](https://playwright.dev/dotnet/docs/trace-viewer). |
| `Video` | `Never` | The recording of the whole test. |
| `Har` | `Never` | `network.har`, the session's network traffic. |

```json
{
  "Web": { "Video": "Always", "Har": "OnFailure" }
}
```

The trace, the video and the HAR have to cover the whole test, so they run from the first line
whenever the value is not `Never`. A failure cannot be recorded from the moment it happens. The
value decides what becomes of the file at the end, not whether the browser was recording.

Video and HAR are off because the trace already carries both the screen and the requests, and it is
searchable. Turn the HAR on when the traffic is read somewhere else: by an API team, in a browser's
own network panel, or by a tool that reads HARs.

Three more settings shape what is recorded. None of them turns a recording on:

| Setting | Default | What it does |
| --- | --- | --- |
| `TraceAriaSnapshots` | `false` | Adds the page's accessibility tree to the trace for every action. The trace viewer shows it beside the DOM snapshot, which answers what `GetByRole` saw. |
| `TraceScreenSnapshots` | `false` | Adds a screenshot to the trace for every action. Use it for a canvas, a video or a WebGL scene, which a DOM snapshot cannot replay. It stores images for every action, so the trace becomes several times larger. |
| `VideoFps` | not set | Frames a second in the video. Playwright records 25 when it is not set. A lower number makes smaller files. Firefox and WebKit record at most 25. |

```json
{
  "Web": { "TraceAriaSnapshots": true, "Video": "OnFailure", "VideoFps": 10 }
}
```

`Always` is for a run whose files are the point: a regulated release, or a record of what was
exercised. Every test then keeps its files, so a large suite costs a large amount of disk, and
upload time wherever a [reporter](reporting.md) attaches artifacts.

A coding agent can [read the trace as text](coding-agents.md#browser-tests).

The files land in the test's artifact directory and are listed with its result; see
[Artifacts and logging](artifacts-and-logging.md). A [named session](browser-sessions.md#more-than-one-user-in-a-scenario)
puts its name in the file name, so `alice` and `bob` do not overwrite each other.

### More than one tab

When a test opens more tabs, such as a popup or a new page, every tab that is still open at the end
gets a screenshot. The first open tab is `failure.png`, and the rest are numbered in the order they
were opened: `failure-tab-2.png`, `failure-tab-3.png`, and so on. A test with one tab gets the same
single `failure.png` as before.

A tab the test closed has nothing left to capture. With `Video` on, each tab records its own video,
closed tabs included, and each one is kept or deleted the same way. The trace already covers every
tab.

## Traces and HARs hold credentials

A trace and a HAR record everything the test did, and that includes what a password manager would
keep:

- **Typed text.** A value passed to `FillAsync` is in the trace as it was typed, a password
  included, and in the request that sent the form.
- **Cookies and headers.** Every request is recorded with its `Cookie` and `Authorization`
  headers, and every response with its `Set-Cookie`. A signed-in test's session cookie is in both
  files.
- **Request and response bodies.** A token the application receives, or sends, is in them.

Anyone who can open the file can sign in as the test's user until the session expires, and can read
any password it typed. Precept does not edit these files. Removing every secret from them would
need a change at each place Playwright writes one, and a file that has been partly cleaned still
looks safe when it is not.

Treat them like a password:

- Run browser tests against test accounts in a test environment, never against a real user or a
  production account.
- Set `Trace` and `Har` to `Never` where the report is read by more people than should have those
  accounts. A trace is copied into the TRX and the pipeline's attachments, and a reporter uploads
  it, so on a build agent the setting itself is what keeps it in. Set it in the agent's overlay, or
  as `PRECEPT_WEB__TRACE=Never`.
- To keep traces on disk but out of a reporter, set that reporter's `AttachArtifacts` to `false`.
  See [What gets attached](reporting.md#what-gets-attached-and-what-does-not).

## What the page says about itself

Console errors and uncaught exceptions go into the test's own log. From there they reach the TRX, a
test explorer and every [reporter](reporting.md#reporting):

```
[console:error] Failed to load resource: the server responded with a status of 500
[page error] TypeError: order is undefined
```

`ConsoleLogging` decides how much of the console is logged:

| | |
|---|---|
| `None` | Nothing from the console is logged. |
| `Errors` | The error lines only. The default. |
| `All` | Every message the page writes, whatever its level. |

`Errors` suits most suites. A console error helps to explain a failure even when it did not cause it,
and the rest of an application's logging is normally noise. Use `All` when that logging is the only
account of what the page was doing. Use `None` for an application that always logs errors, where they
only make every report longer:

```json
{
  "Web": { "ConsoleLogging": "None" }
}
```

The setting decides what is written down, not what is watched. Console errors are collected at every
level, so the session still carries them and `FailOnConsoleErrors` still fails on them and lists
them. Uncaught page exceptions are logged at every level too, because no application has a steady
state that throws them.

Either can also decide the verdict:

```json
{
  "Web": { "FailOnConsoleErrors": true, "FailOnPageErrors": true }
}
```

Both are off by default. An application that always logs an error would fail every test at once and
teach the team to ignore the suite.

`FailOnPageErrors` is the narrower net and the
stronger signal: an uncaught exception is a bug on the page rather than something the application
chose to log. The check runs
[after the test's last line](artifacts-and-logging.md#failing-a-test-after-its-last-line), so a
test that passed every assertion and left a broken page still fails, and still gets its failure
screenshot and trace.

The errors are on the session as well, for a test that would rather assert on them than be failed
by them:

```csharp
await Assert.That(Browser.Current!.ConsoleErrors).ToBeEmptyAsync();
```

## Files the page produced

A file the page downloads is saved into the test's artifacts and reported with it. Playwright itself
deletes a download when the test ends, so without this it would be gone by the time anyone reads the
report. Turn it off with `"SaveDownloads": false`.

The copy is waited for as the test tears down, for no longer than `TimeoutMilliseconds`. A download
the server never finishes sending is logged as missing from the artifacts instead of holding the
test open.
