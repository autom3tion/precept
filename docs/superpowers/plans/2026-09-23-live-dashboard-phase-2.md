# Live Dashboard Phase 2 (Chromium Live View) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Let the dashboard show a live view of every running Chromium page: a thumbnail next to each running test, and a full-size view in the detail pane. Streams are started only while someone is watching.

**Architecture:**
- A page on the dashboard says what it wants to watch. The dashboard merges what every open page wants and sends `watch`/`unwatch` to the run.
- The run's `LiveViewRegistry` starts and stops the attached `IPreceptFrameSource` and paces its frames.
- Frames go back as binary WebSocket messages. On both hops, each stream has a single latest-frame slot, and events are always sent before frames.
- `Precept.Web` attaches each Chromium session through a CDP screencast source.

**Tech Stack:** .NET 10, ASP.NET Core (Kestrel, WebSockets), Microsoft.Playwright 1.62 (`ICDPSession`), plain JS/CSS in the page.

**Spec:** `docs/superpowers/specs/2026-09-22-live-dashboard-design.md` (sections 2, 3, 4, 5, Performance requirements, UI, Errors, Testing; Delivery item 2).

## Global Constraints

- **Branch.** Work on a new branch, `feat/dashboard-live-view`, created from `feat/live-dashboard` (phase 1 is not merged yet). Push it at the end. Do not open a PR.
- **No blocking.** A test never waits on the dashboard. Every send from a test thread or a Playwright event is a non-blocking write. Frames never queue: one latest-frame slot per stream, and a new frame replaces an unsent one.
- **Events before frames.** The run's pump sends a frame only when no event is waiting. The dashboard's page pump does the same.
- **Stream modes.** Copied from the spec:
  - `thumb`: 320 px, JPEG quality 40, 1 fps, Chromium only. Firefox and WebKit send no thumbnails.
  - `full`: 1280 px, quality 70, 15 fps on Chromium. The 2 fps rate for Firefox and WebKit belongs to phase 3.
- **Frame header, little-endian:** `streamId` uint32, `sequence` uint32, `width` uint16, `height` uint16, `timestamp` int64 (Unix ms). 20 bytes, then the JPEG bytes.
- **No version bump.** `DashboardProtocol.Version` stays 1: every addition is a message type or field an older peer ignores. A phase-1 run never reads after the handshake. A phase-1 dashboard never sends `watch`, so it never receives a frame.
- **Nothing to spend when nobody watches.** With no dashboard, `Attach` is a lock plus a dictionary add. No CDP session exists before the first `watch`. With a dashboard but no watching page, no source is started.
- **Failures are contained.** Exceptions in dashboard code, the Web frame source included, are caught. They end the stream or the connection and are written to the run's output at most once. They never change a test's outcome, timeout or artifacts.
- **Only Chromium is attached in this phase.** Sessions on `firefox` and `webkit` are not attached until phase 3.
- **Test code:**
  - Framework tests use the `Check` helper (`tests/Precept.Tests/Assert.cs`), never Precept's own assertions.
  - They are Precept tests: `[TestSuite("…")]`, `[TestCategory("unit")]`, `[Test("sentence")]`.
- **Build settings.** `TreatWarningsAsErrors`, `Nullable`, and `GenerateDocumentationFile` are on. Every public member needs XML docs. Package versions go in `Directory.Packages.props` only.
- **Comments** explain why, never what.
- **Docs:** `docs/site` pages use plain, short sentences: what it is, then how to use it. Keep existing headings, because anchors are linked from elsewhere.
- **Commits:** one conventional commit per task (`feat:`, `fix:`, `test:`, `docs:`), ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- **Commands:**
  - Run a subset: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*X"`. `--treenode-filter` is unavailable in this build.
  - Full suite: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`.

## Carry-overs from phase 1

| Item | In this plan? |
|---|---|
| Attach race: an attach landing between the snapshot and `Connect` was lost | **Yes, Task 3.** The spec says it must be fixed before the first real source. |
| Store byte budget, failed attempt's live log tail, `_failedConnects` never resetting, log selection lost while a test runs | No. Not needed for the live view; stays on the phase-1 list. |

## Review Focus

1. **A page closes while it is watching** (tab closed, laptop sleeps). The run must stop the source within a second or two. A forgotten CDP screencast keeps Chrome encoding frames for the rest of the test. Pinned by Task 6's page-close test.
2. **A test ends, or its browser session is disposed, while it is watched.** The stream must end with a reason and the source must be stopped. The test's disposal must not wait on CDP. Pinned by Task 3's detach and end-test tests, and Task 4's dispose-while-streaming test.
3. **The run reconnects** (dashboard restarted, or dropped and came back) **while a page watches.** The new connection gets the current watches, and the old connection's streams are stopped. Pinned by Task 6's reconnect test and Task 3's disconnect test.
4. **A slow page or a slow dashboard.** Frames must never pile up in memory on either hop. Only the latest frame per stream is kept. Pinned by Task 2's slot test and Task 6's page-slot test.
5. **Two pages watch the same session in different modes.** The run streams the higher mode. When the `full` page leaves, it falls back to `thumb`, and it stops only when both have left. Pinned by Task 5's `WatchBoard` tests.

---

## File Structure

| File | Responsibility |
|---|---|
| `src/Precept.Core/Dashboard/DashboardMessages.cs` (modify) | `watch`, `unwatch`, `streamStarted`, `streamEnded` records. |
| `src/Precept.Core/Dashboard/DashboardFrameHeader.cs` (create) | The 20-byte binary frame header: write, read, encode. |
| `src/Precept.Core/Dashboard/DashboardStreamMode.cs` (create) | The mode names, `thumb` and `full`. |
| `src/Precept.Core/Dashboard/WebSocketText.cs` (modify) | Receive any message (text or binary), send binary. |
| `src/Precept.TestPlatform/Dashboard/IDashboardTransport.cs` (modify) | `SendFrameAsync`, `CloseAsync`; a disposal that does not race a running reader. |
| `src/Precept.TestPlatform/Dashboard/DashboardConnection.cs` (modify) | Frame slots, a wake-driven pump that sends events first, a receive loop for commands. |
| `src/Precept.TestPlatform/Dashboard/ILiveViewSink.cs` (create) | What the registry needs from a connection. |
| `src/Precept.TestPlatform/Dashboard/LiveViewModes.cs` (create) | Mode plus kind, turned into a `PreceptFrameRequest`. |
| `src/Precept.TestPlatform/Dashboard/LiveViewRegistry.cs` (rewrite) | Attachments, streams, watch and unwatch, pacing, errors. |
| `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs` (modify) | Connects the registry under the gate before the snapshot (the race fix), routes commands, ends a test's streams. |
| `src/Precept.Web/ChromiumFrameSource.cs` (create) | CDP `Page.startScreencast` source, with the ack gated on `onFrame`. |
| `src/Precept.Web/JpegSize.cs` (create) | Reads a JPEG's width and height from its SOF marker. |
| `src/Precept.Web/BrowserSession.cs` (modify) | Attaches Chromium sessions; detaches first thing in `DisposeAsync`. |
| `src/Precept.Dashboard/WatchBoard.cs` (create) | Every page's watches merged into one mode per `(run, test, session)`. |
| `src/Precept.Dashboard/RunLink.cs` (create) | The dashboard's send side to one run connection, and its stream map. |
| `src/Precept.Dashboard/RunEndpoint.cs` (modify) | Binary frames in, `watch` out, current watches sent on connect. |
| `src/Precept.Dashboard/UiHub.cs` (modify) | Page commands in, frames out through per-page latest-frame slots. |
| `src/Precept.Dashboard/UiMessages.cs` (modify) | `Frame(...)`, the binary message sent to a page. |
| `src/Precept.Dashboard/wwwroot/app.js`, `app.css` (modify) | Thumbnails, full view with session tabs, watch reconciliation, visibility. |
| `eng/dashboard-benchmark/**`, `eng/dashboard-benchmark.sh` (create) | The acceptance benchmark from the spec. |
| Docs (modify) | `docs/site/dashboard.md`, `docs/packages/Precept.Dashboard.md`, spec status line, `.claude/CLAUDE.md` dashboard bullet, `.github/skills/precept-running/SKILL.md`. |

---

### Task 1: Protocol additions

**Files:**
- Modify: `src/Precept.Core/Dashboard/DashboardMessages.cs`
- Create: `src/Precept.Core/Dashboard/DashboardFrameHeader.cs`
- Create: `src/Precept.Core/Dashboard/DashboardStreamMode.cs`
- Modify: `src/Precept.Core/Dashboard/WebSocketText.cs`
- Test: `tests/Precept.Tests/DashboardProtocolTests.cs`

**Interfaces:**
- Produces:
  - `WatchMessage { TestId, Session, Mode }`
  - `UnwatchMessage { TestId, Session, bool All }`
  - `StreamStartedMessage { uint StreamId, TestId, Session, Mode }`
  - `StreamEndedMessage { uint StreamId, TestId, Session, Reason }`
  - `DashboardStreamMode.Thumb` = `"thumb"` and `DashboardStreamMode.Full` = `"full"`
  - `readonly record struct DashboardFrameHeader(uint StreamId, uint Sequence, ushort Width, ushort Height, long Timestamp)`, with `Size = 20`, `Write(Span<byte>)`, `static bool TryRead(ReadOnlySpan<byte>, out DashboardFrameHeader)` and `static byte[] Encode(DashboardFrameHeader, ReadOnlySpan<byte> jpeg)`
  - `readonly record struct WebSocketPayload(bool IsText, byte[] Bytes)`
  - `WebSocketText.ReceiveAnyAsync(WebSocket, int maxBytes, CancellationToken) : Task<WebSocketPayload?>`
  - `WebSocketText.SendBinaryAsync(WebSocket, ReadOnlyMemory<byte>, CancellationToken) : Task`

- [ ] **Step 1: Write the failing tests** (append to `DashboardProtocolTests`; add the four new records to the existing round-trip test's list of messages if it enumerates them)

```csharp
[Test("The live view messages survive a round trip")]
public void LiveViewMessagesRoundTrip()
{
    DashboardMessage[] messages =
    [
        new WatchMessage { TestId = "a", Session = "admin", Mode = DashboardStreamMode.Full },
        new UnwatchMessage { All = true },
        new StreamStartedMessage { StreamId = 7, TestId = "a", Session = "", Mode = DashboardStreamMode.Thumb },
        new StreamEndedMessage { StreamId = 7, TestId = "a", Session = "", Reason = "unwatched" },
    ];

    foreach (var message in messages)
    {
        var back = DashboardProtocol.Deserialize(DashboardProtocol.Serialize(message));
        Check.Equal(message, back, $"{message.GetType().Name} reads back as itself");
    }

    Check.Contains("\"type\":\"streamStarted\"", System.Text.Encoding.UTF8.GetString(DashboardProtocol.Serialize(messages[2])), "camel-case discriminator");
}

[Test("The frame header is twenty little-endian bytes in front of the JPEG")]
public void FrameHeaderRoundTrips()
{
    var header = new DashboardFrameHeader(StreamId: 0x01020304, Sequence: 9, Width: 320, Height: 180, Timestamp: 1_758_000_000_123);
    byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xD9];

    var encoded = DashboardFrameHeader.Encode(header, jpeg);

    Check.Equal(DashboardFrameHeader.Size + jpeg.Length, encoded.Length, "header then image");
    Check.Equal((byte)0x04, encoded[0], "stream id is little-endian");
    Check.True(DashboardFrameHeader.TryRead(encoded, out var read), "a whole header reads");
    Check.Equal(header, read, "every field survives");
    Check.True(encoded.AsSpan(DashboardFrameHeader.Size).SequenceEqual(jpeg), "the image follows untouched");
    Check.False(DashboardFrameHeader.TryRead(encoded.AsSpan(0, 19), out _), "a short message is not a frame");
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*DashboardProtocolTests"`
Expected: build error. `WatchMessage`, `DashboardFrameHeader` and `DashboardStreamMode` do not exist.

- [ ] **Step 3: Implement**

In `DashboardMessages.cs`, add these to the attribute list on `DashboardMessage`:

```csharp
[JsonDerivedType(typeof(WatchMessage), "watch")]
[JsonDerivedType(typeof(UnwatchMessage), "unwatch")]
[JsonDerivedType(typeof(StreamStartedMessage), "streamStarted")]
[JsonDerivedType(typeof(StreamEndedMessage), "streamEnded")]
```

Then add the records at the end of the file:

```csharp
/// <summary>From the dashboard: start streaming this session, or switch it to <see cref="Mode"/>.</summary>
internal sealed record WatchMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    /// <summary><see cref="DashboardStreamMode.Thumb"/> or <see cref="DashboardStreamMode.Full"/>; anything else is ignored.</summary>
    public string Mode { get; init; } = "";
}

/// <summary>From the dashboard: stop streaming this session, or every session when <see cref="All"/> is set.</summary>
internal sealed record UnwatchMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public bool All { get; init; }
}

/// <summary>A stream began. Its frames carry <see cref="StreamId"/> in their binary header.</summary>
internal sealed record StreamStartedMessage : DashboardMessage
{
    public uint StreamId { get; init; }

    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public string Mode { get; init; } = "";
}

/// <summary>A stream ended: <c>unwatched</c>, <c>session ended</c>, <c>test ended</c>, <c>mode changed</c>, or <c>error: …</c>.</summary>
internal sealed record StreamEndedMessage : DashboardMessage
{
    public uint StreamId { get; init; }

    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public string Reason { get; init; } = "";
}
```

`DashboardStreamMode.cs`:

```csharp
namespace Precept.Dashboard;

/// <summary>How closely a session is being watched. The rates and sizes behind each live in the runner.</summary>
internal static class DashboardStreamMode
{
    public const string Thumb = "thumb";

    public const string Full = "full";

    public static bool IsKnown(string? mode) => mode is Thumb or Full;
}
```

`DashboardFrameHeader.cs`:

```csharp
using System.Buffers.Binary;

namespace Precept.Dashboard;

/// <summary>
/// The fixed header in front of every frame's JPEG bytes in a binary WebSocket message. Little-endian,
/// so the page reads it with a DataView and no library.
/// </summary>
internal readonly record struct DashboardFrameHeader(uint StreamId, uint Sequence, ushort Width, ushort Height, long Timestamp)
{
    public const int Size = 20;

    public void Write(Span<byte> destination)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination, StreamId);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], Sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[8..], Width);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[10..], Height);
        BinaryPrimitives.WriteInt64LittleEndian(destination[12..], Timestamp);
    }

    public static bool TryRead(ReadOnlySpan<byte> source, out DashboardFrameHeader header)
    {
        if (source.Length < Size)
        {
            header = default;
            return false;
        }

        header = new DashboardFrameHeader(
            BinaryPrimitives.ReadUInt32LittleEndian(source),
            BinaryPrimitives.ReadUInt32LittleEndian(source[4..]),
            BinaryPrimitives.ReadUInt16LittleEndian(source[8..]),
            BinaryPrimitives.ReadUInt16LittleEndian(source[10..]),
            BinaryPrimitives.ReadInt64LittleEndian(source[12..]));
        return true;
    }

    /// <summary>One array, header then image: the message a run sends and the dashboard forwards unchanged.</summary>
    public static byte[] Encode(DashboardFrameHeader header, ReadOnlySpan<byte> jpeg)
    {
        var message = new byte[Size + jpeg.Length];
        header.Write(message);
        jpeg.CopyTo(message.AsSpan(Size));
        return message;
    }
}
```

In `WebSocketText.cs`, add the payload type and two methods. Rewrite `ReceiveAsync` on top of `ReceiveAnyAsync`. Its behaviour must not change: `null` for close, binary or oversize.

```csharp
/// <summary>One whole message, and whether it was text.</summary>
internal readonly record struct WebSocketPayload(bool IsText, byte[] Bytes);

// inside WebSocketText:
public static Task SendBinaryAsync(WebSocket socket, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
    socket.SendAsync(bytes, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken).AsTask();

/// <summary>
/// Reads one whole message of either kind. <see langword="null"/> when the peer closed the socket or
/// sent more than <paramref name="maxBytes"/>; either ends the conversation.
/// </summary>
public static async Task<WebSocketPayload?> ReceiveAnyAsync(WebSocket socket, int maxBytes, CancellationToken cancellationToken)
{
    var buffer = new ArrayBufferWriter<byte>(4096);

    while (true)
    {
        var result = await socket.ReceiveAsync(buffer.GetMemory(4096), cancellationToken).ConfigureAwait(false);
        if (result.MessageType == WebSocketMessageType.Close)
        {
            return null;
        }

        buffer.Advance(result.Count);
        if (buffer.WrittenCount > maxBytes)
        {
            return null;
        }

        if (result.EndOfMessage)
        {
            return new WebSocketPayload(result.MessageType == WebSocketMessageType.Text, buffer.WrittenSpan.ToArray());
        }
    }
}

public static async Task<byte[]?> ReceiveAsync(WebSocket socket, int maxBytes, CancellationToken cancellationToken) =>
    await ReceiveAnyAsync(socket, maxBytes, cancellationToken).ConfigureAwait(false) is { IsText: true } payload ? payload.Bytes : null;
```

- [ ] **Step 4: Run to verify they pass**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*Dashboard*"`
Expected: every Dashboard* test passes.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Core/Dashboard tests/Precept.Tests/DashboardProtocolTests.cs
git commit -m "feat: dashboard protocol carries watches, streams and binary frames"
```

---

### Task 2: The run's connection sends frames and reads commands

**Files:**
- Modify: `src/Precept.TestPlatform/Dashboard/IDashboardTransport.cs`
- Modify: `src/Precept.TestPlatform/Dashboard/DashboardConnection.cs`
- Modify: `tests/Precept.Tests/DashboardFakes.cs` (`FakeTransport`)
- Test: `tests/Precept.Tests/DashboardConnectionTests.cs`

**Interfaces:**
- Consumes: `DashboardFrameHeader`, `WebSocketText.SendBinaryAsync` (Task 1).
- Produces:
  - On `IDashboardTransport`: `Task SendFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken)` and `Task CloseAsync(CancellationToken)`.
  - `DashboardConnection.OfferFrame(uint streamId, byte[] frame) : Task`. It completes when that frame was sent, replaced by a newer one, dropped, or the connection closed. It never faults.
  - `DashboardConnection.DropFrames(uint streamId)`.
  - `DashboardConnection.StartReceiving(Action<DashboardMessage> onMessage)`. The feed calls it once, after it has connected the registry.
  - `FakeTransport.Frames : IReadOnlyList<byte[]>`, `FakeTransport.Closed : bool`, and `FakeTransport.BlockFrames()`, which makes frame sends wait until `Release()`.

**Why the close path changes:** once a receive loop is running, `WebSocketTransport.DisposeAsync` cannot drain the socket itself. Two concurrent receives on one `ClientWebSocket` throw. Cancelling a receive aborts the socket, which is the phase-1 lost-message bug. So `CompleteAsync` works in this order:

1. Drain the pump.
2. `CloseAsync` sends the close frame.
3. The receive loop reads the server's reply and ends.
4. Only then is the transport disposed. `DisposeAsync` drains only when the socket is still `Open`, which means no loop ever started (the handshake paths). In `CloseSent` it just disposes.

- [ ] **Step 1: Extend `FakeTransport`** (in `DashboardFakes.cs`)

```csharp
private readonly ConcurrentQueue<byte[]> _frames = new();
private TaskCompletionSource _frameGate = Open();

public IReadOnlyList<byte[]> Frames => [.. _frames];

public bool Closed { get; private set; }

/// <summary>Frame sends wait from now until <see cref="Release"/>; events are unaffected.</summary>
public void BlockFrames() => _frameGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

public async Task SendFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
{
    await _frameGate.Task.WaitAsync(cancellationToken);
    _frames.Enqueue(frame.ToArray());
}

// A real dashboard answers a close frame with its own, which is what ends the reader.
public Task CloseAsync(CancellationToken cancellationToken)
{
    Closed = true;
    _incoming.Writer.TryWrite(null);
    return Task.CompletedTask;
}
```

Change `Release()` so it releases both gates: `_gate.TrySetResult(); _frameGate.TrySetResult();`.

- [ ] **Step 2: Write the failing tests** (append to `DashboardConnectionTests`. It already has helpers to open a welcomed connection over a `FakeTransport`, so reuse whichever helper it uses. The examples below assume `OpenAsync(transport)` returns the `DashboardConnection`; adapt the name to the file.)

```csharp
[Test("A stream keeps only its newest unsent frame")]
public async Task FrameSlotKeepsLatest()
{
    var transport = Welcoming();
    var connection = await OpenAsync(transport);
    transport.BlockFrames();

    var first = connection.OfferFrame(1, [1]);           // taken by the pump, stuck in the send
    await Eventually.Until(() => !first.IsCompleted, "the pump is sending the first frame");
    var second = connection.OfferFrame(1, [2]);
    var third = connection.OfferFrame(1, [3]);

    await second.WaitAsync(TimeSpan.FromSeconds(5));
    Check.True(second.IsCompletedSuccessfully, "a replaced frame is let go, not faulted");

    transport.Release();
    await third.WaitAsync(TimeSpan.FromSeconds(5));
    Check.Equal("1,3", string.Join(",", transport.Frames.Select(f => f[0])), "the replaced frame was never sent");
    await connection.DisposeAsync();
}

[Test("Events waiting go out before a frame")]
public async Task EventsBeforeFrames()
{
    var transport = Welcoming();
    var connection = await OpenAsync(transport);
    transport.Block();
    transport.BlockFrames();

    connection.Post(new DroppedMessage { Count = 1 });  // the pump takes this and waits
    await Task.Delay(50);
    var frame = connection.OfferFrame(1, [9]);
    connection.Post(new DroppedMessage { Count = 2 });
    transport.Release();

    await frame.WaitAsync(TimeSpan.FromSeconds(5));
    await Eventually.Until(() => transport.Sent.Count >= 2, "both events went out");
    Check.Equal(2, transport.Sent.OfType<DroppedMessage>().Count(), "the queued event was not held behind the frame");
    await connection.DisposeAsync();
}

[Test("Dropping a stream's frames lets its waiting source go")]
public async Task DropFramesReleasesWaiter()
{
    var transport = Welcoming();
    var connection = await OpenAsync(transport);
    transport.BlockFrames();

    _ = connection.OfferFrame(1, [1]);
    await Task.Delay(50);
    var waiting = connection.OfferFrame(1, [2]);
    connection.DropFrames(1);

    await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    Check.True(waiting.IsCompletedSuccessfully, "the source is never left waiting on a stream nobody watches");
    transport.Release();
    await connection.DisposeAsync();
}

[Test("Commands from the dashboard reach the run once it starts listening")]
public async Task CommandsAreDelivered()
{
    var transport = Welcoming();
    var connection = await OpenAsync(transport);
    var received = new ConcurrentQueue<DashboardMessage>();

    transport.Reply(new WatchMessage { TestId = "a", Mode = DashboardStreamMode.Thumb });
    connection.StartReceiving(received.Enqueue);

    await Eventually.Until(() => received.Count == 1, "the watch arrived");
    Check.True(received.Single() is WatchMessage { TestId: "a" }, "as the message it was");
    await connection.DisposeAsync();
}

[Test("A dashboard that closes its side ends the connection")]
public async Task DashboardCloseEndsConnection()
{
    var transport = Welcoming();
    var connection = await OpenAsync(transport);
    connection.StartReceiving(_ => { });

    transport.Reply(null);

    await connection.Closed.WaitAsync(TimeSpan.FromSeconds(5));
    Check.True(connection.Closed.IsCompleted, "noticed without waiting for the next send");
}

[Test("Completing sends what is queued, then closes, then disposes")]
public async Task CompleteClosesInOrder()
{
    var transport = Welcoming();
    var connection = await OpenAsync(transport);
    connection.StartReceiving(_ => { });

    connection.Post(new RunFinishedMessage());
    await connection.CompleteAsync(TimeSpan.FromSeconds(2));

    Check.True(transport.Sent.Any(m => m is RunFinishedMessage), "the last message went out");
    Check.True(transport.Closed, "a close frame was sent");
    Check.True(transport.Disposed, "and the socket disposed");
}

[Test("A frame offered to a closed connection is let go at once")]
public async Task FrameAfterCloseCompletes()
{
    var transport = Welcoming();
    var connection = await OpenAsync(transport);
    await connection.DisposeAsync();

    var frame = connection.OfferFrame(1, [1]);

    Check.True(frame.IsCompletedSuccessfully, "a source must never wait on a connection that is gone");
}
```

- [ ] **Step 3: Run to verify they fail**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*DashboardConnectionTests"`
Expected: build error. `OfferFrame`, `StartReceiving`, `SendFrameAsync` and `CloseAsync` do not exist.

- [ ] **Step 4: Implement the transport** (`IDashboardTransport.cs`)

Add these to the interface:

```csharp
/// <summary>A frame: <see cref="DashboardFrameHeader"/> then JPEG, as one binary message.</summary>
Task SendFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken);

/// <summary>
/// Sends the close frame and returns. Whoever is reading sees the dashboard's reply as the end of
/// the conversation; the socket is disposed after that.
/// </summary>
Task CloseAsync(CancellationToken cancellationToken);
```

In `WebSocketTransport`:

```csharp
public Task SendFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
    frame.Length > DashboardProtocol.MaxMessageBytes
        ? Task.CompletedTask
        : WebSocketText.SendBinaryAsync(_socket, frame, cancellationToken);

public async Task CloseAsync(CancellationToken cancellationToken)
{
    try
    {
        if (_socket.State == WebSocketState.Open)
        {
            await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "run finished", cancellationToken).ConfigureAwait(false);
        }
    }
    catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
    {
    }
}
```

`DisposeAsync` keeps its full close-and-drain path. It now runs only when `_socket.State == WebSocketState.Open`, which means nobody is reading. Put this comment on that condition: `// Open means no reader was ever started (a failed handshake). Once CloseAsync has run, a connection's own reader is draining the reply, and a second reader here would throw.` When the state is `CloseSent` or anything else, go straight to `_socket.Dispose()`.

- [ ] **Step 5: Implement the connection** (`DashboardConnection.cs`)

Replace the constructor, `CompleteAsync`, `DisposeAsync` and `PumpAsync`. Add the frame slot and the receive loop. `OpenAsync`, `Post` and `ReportDropsAsync` stay as they are, except that `Post` also wakes the pump.

```csharp
public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

private readonly Lock _framesGate = new();
private readonly Dictionary<uint, PendingFrame> _frames = [];
private readonly Queue<uint> _frameOrder = new();

// One wake-up signal for both kinds of work, so the pump waits on exactly one thing and a write can
// never be missed: every producer writes its item first and the signal second, and the pump consumes
// the signal before it looks for work.
private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
    new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });

private Task _receive = Task.CompletedTask;
private bool _framesClosed;

private sealed record PendingFrame(byte[] Bytes, TaskCompletionSource Sent);

private DashboardConnection(IDashboardTransport transport)
{
    _transport = transport;
    _pump = Task.Run(PumpAsync);
}

public bool Post(DashboardMessage message)
{
    if (_queue.Writer.TryWrite(message))
    {
        _wake.Writer.TryWrite(true);
        return true;
    }

    Interlocked.Increment(ref _droppedSinceReported);
    Interlocked.Increment(ref _droppedTotal);
    return false;
}

/// <summary>
/// Puts <paramref name="frame"/> in its stream's slot, replacing an unsent one. The task completes
/// once the frame is sent, replaced, dropped, or the connection is gone — never faulted, because a
/// frame source awaits it before asking for the next frame.
/// </summary>
public Task OfferFrame(uint streamId, byte[] frame)
{
    var pending = new PendingFrame(frame, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    lock (_framesGate)
    {
        if (_framesClosed)
        {
            return Task.CompletedTask;
        }

        if (_frames.Remove(streamId, out var replaced))
        {
            replaced.Sent.TrySetResult();
        }
        else
        {
            _frameOrder.Enqueue(streamId);
        }

        _frames[streamId] = pending;
    }

    _wake.Writer.TryWrite(true);
    return pending.Sent.Task;
}

public void DropFrames(uint streamId)
{
    lock (_framesGate)
    {
        if (_frames.Remove(streamId, out var dropped))
        {
            dropped.Sent.TrySetResult();
        }
    }
}

/// <summary>
/// Starts reading the dashboard's commands. Separate from the handshake so the feed can connect its
/// registry first: the dashboard sends the current watches right after welcome, and a watch read
/// before anyone can act on it would be lost.
/// </summary>
public void StartReceiving(Action<DashboardMessage> onMessage) => _receive = Task.Run(() => ReceiveAsync(onMessage));

public async Task CompleteAsync(TimeSpan grace)
{
    _queue.Writer.TryComplete();
    _wake.Writer.TryWrite(true);
    await Task.WhenAny(_pump, Task.Delay(grace)).ConfigureAwait(false);
    await _stop.CancelAsync().ConfigureAwait(false);
    await _pump.ConfigureAwait(false);

    using (var timeout = new CancellationTokenSource(CloseTimeout))
    {
        await _transport.CloseAsync(timeout.Token).ConfigureAwait(false);
    }

    await Task.WhenAny(_receive, Task.Delay(CloseTimeout)).ConfigureAwait(false);
    await _transport.DisposeAsync().ConfigureAwait(false);
}

private async Task ReceiveAsync(Action<DashboardMessage> onMessage)
{
    try
    {
        while (await _transport.ReceiveAsync(CancellationToken.None).ConfigureAwait(false) is { } message)
        {
            try
            {
                onMessage(message);
            }
            catch (Exception)
            {
                // A command the run cannot act on is not a reason to stop listening.
            }
        }
    }
    catch (Exception)
    {
        // The socket went away under the reader; the pump notices on its own.
    }

    // The dashboard closed its side, or answered ours: nothing more will be read, and nothing sent
    // would be read either.
    await _stop.CancelAsync().ConfigureAwait(false);
}

private async Task PumpAsync()
{
    try
    {
        while (true)
        {
            if (_queue.Reader.TryRead(out var message))
            {
                // Said before the next message rather than at the end, so the page can show the gap where it happened.
                await ReportDropsAsync().ConfigureAwait(false);
                await _transport.SendAsync(message, _stop.Token).ConfigureAwait(false);
                continue;
            }

            if (TryTakeFrame(out var frame))
            {
                try
                {
                    await _transport.SendFrameAsync(frame.Bytes, _stop.Token).ConfigureAwait(false);
                }
                finally
                {
                    frame.Sent.TrySetResult();
                }

                continue;
            }

            if (_queue.Reader.Completion.IsCompleted)
            {
                break;
            }

            await _wake.Reader.WaitToReadAsync(_stop.Token).ConfigureAwait(false);
            _wake.Reader.TryRead(out _);
        }

        await ReportDropsAsync().ConfigureAwait(false);
    }
    catch (Exception)
    {
        // The dashboard went away or the grace period ran out. Either way the run carries on.
    }
    finally
    {
        _queue.Writer.TryComplete();
        CloseFrames();
    }
}

private bool TryTakeFrame([NotNullWhen(true)] out PendingFrame? frame)
{
    lock (_framesGate)
    {
        // Round robin, so one busy stream cannot starve the others.
        while (_frameOrder.TryDequeue(out var streamId))
        {
            if (_frames.Remove(streamId, out frame))
            {
                return true;
            }
        }
    }

    frame = null;
    return false;
}

private void CloseFrames()
{
    lock (_framesGate)
    {
        _framesClosed = true;
        foreach (var pending in _frames.Values)
        {
            pending.Sent.TrySetResult();
        }

        _frames.Clear();
        _frameOrder.Clear();
    }
}
```

Add `using System.Diagnostics.CodeAnalysis;`. The queue's `SingleReader = true` stays: the pump is still its only reader. `DisposeAsync` stays `CompleteAsync(TimeSpan.Zero)`.

There is a subtle case: a replaced frame's stream id is still in `_frameOrder` once. Its new frame is in `_frames`, so only one entry is needed. Enqueue only when the id was not already present. The code above does that.

- [ ] **Step 6: Run the connection and feed tests**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*Dashboard*"`
Expected: all pass, the phase-1 tests included. If a phase-1 test replied `null` after welcome expecting nothing to happen, it now ends the connection only once `StartReceiving` is called. The feed does not call it until Task 3, so phase-1 feed tests are unaffected in this task.

- [ ] **Step 7: Commit**

```bash
git add src/Precept.TestPlatform/Dashboard tests/Precept.Tests/DashboardFakes.cs tests/Precept.Tests/DashboardConnectionTests.cs
git commit -m "feat: dashboard connection sends frames after events and reads commands"
```

---

### Task 3: The registry runs streams (and the attach race is fixed)

**Files:**
- Create: `src/Precept.TestPlatform/Dashboard/ILiveViewSink.cs`
- Create: `src/Precept.TestPlatform/Dashboard/LiveViewModes.cs`
- Rewrite: `src/Precept.TestPlatform/Dashboard/LiveViewRegistry.cs`
- Modify: `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs`
- Modify: `tests/Precept.Tests/DashboardFakes.cs` (add `FakeSink`, `FakeFrameSource`)
- Test: `tests/Precept.Tests/LiveViewRegistryTests.cs`, `tests/Precept.Tests/DashboardFeedTests.cs`

**Interfaces:**
- Consumes: `DashboardConnection.OfferFrame`, `DropFrames` and `StartReceiving` (Task 2). The messages and `DashboardFrameHeader` from Task 1.
- Produces:
  - `internal interface ILiveViewSink { void Post(DashboardMessage message); Task OfferFrame(uint streamId, byte[] frame); void DropFrames(uint streamId); void Warn(string message); }`
  - `LiveViewModes.RequestFor(string mode, string kind) : PreceptFrameRequest?`
  - `LiveViewRegistry`:
    - `LiveViewRegistry()` and `LiveViewRegistry(Func<TimeSpan, CancellationToken, Task> delay)`
    - `Connect(ILiveViewSink? sink)` and `Handle(DashboardMessage command)`
    - `Watch(string testId, string session, string mode)`, `Unwatch(string testId, string session)`, `UnwatchAll()`
    - `EndTest(string testId)`
    - `Attached : IReadOnlyList<DashboardLiveSession>`
  - `DashboardFeed.AttemptEnded` calls `_registry?.EndTest(context.TestId)`.

**Pacing rule (spec §5):** a source awaits `onFrame` before asking for its next frame. `onFrame` completes only when **both** of these are true:
- the frame has left the connection's slot (sent, replaced, or dropped);
- `1 / MaxFramesPerSecond` has passed since `onFrame` was called.

So every source gets the rate limit for free.

**Race fix:** the feed calls `_registry.Connect(sink)` inside `lock (_gate)`, *before* it builds the snapshot. The registry takes its own lock for the dictionary write and for `Connect`, and posts outside its lock. An attach therefore either sees the sink and posts, which happens after the snapshot because `Post` takes the feed's gate, or it happened before `Connect` and is in the snapshot. Lock order is always feed gate, then registry lock. The registry never calls into the feed while holding its own lock.

- [ ] **Step 1: Add fakes** (in `DashboardFakes.cs`)

```csharp
internal sealed class FakeSink : ILiveViewSink
{
    private readonly ConcurrentQueue<DashboardMessage> _posted = new();
    private readonly ConcurrentQueue<(uint Stream, byte[] Frame)> _frames = new();
    private readonly ConcurrentQueue<uint> _dropped = new();
    private readonly ConcurrentQueue<string> _warnings = new();

    public IReadOnlyList<DashboardMessage> Posted => [.. _posted];

    public IReadOnlyList<(uint Stream, byte[] Frame)> Frames => [.. _frames];

    public IReadOnlyList<uint> Dropped => [.. _dropped];

    public IReadOnlyList<string> Warnings => [.. _warnings];

    /// <summary>What <see cref="OfferFrame"/> returns; completed unless a test holds it open.</summary>
    public TaskCompletionSource Sent { get; set; } = Completed();

    public void Post(DashboardMessage message) => _posted.Enqueue(message);

    public Task OfferFrame(uint streamId, byte[] frame)
    {
        _frames.Enqueue((streamId, frame));
        return Sent.Task;
    }

    public void DropFrames(uint streamId) => _dropped.Enqueue(streamId);

    public void Warn(string message) => _warnings.Enqueue(message);

    private static TaskCompletionSource Completed()
    {
        var done = new TaskCompletionSource();
        done.SetResult();
        return done;
    }
}

internal sealed class FakeFrameSource : IPreceptFrameSource
{
    private int _starts;
    private int _stops;

    public int Starts => Volatile.Read(ref _starts);

    public int Stops => Volatile.Read(ref _stops);

    public PreceptFrameRequest? Request { get; private set; }

    public Func<PreceptFrame, ValueTask>? OnFrame { get; private set; }

    public CancellationToken Token { get; private set; }

    public Exception? FailStart { get; set; }

    public Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _starts);
        Request = request;
        OnFrame = onFrame;
        Token = cancellationToken;
        return FailStart is { } failure ? Task.FromException(failure) : Task.CompletedTask;
    }

    public Task StopAsync()
    {
        Interlocked.Increment(ref _stops);
        return Task.CompletedTask;
    }

    public static PreceptFrame Frame(byte marker = 1) => new(new byte[] { 0xFF, 0xD8, marker }, 320, 180, DateTimeOffset.UnixEpoch);
}
```

- [ ] **Step 2: Write the failing registry tests** (replace the body of `LiveViewRegistryTests`; keep the class attributes)

```csharp
private static (LiveViewRegistry Registry, FakeSink Sink) Connected(Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    var registry = delay is null ? new LiveViewRegistry(static (_, _) => Task.CompletedTask) : new LiveViewRegistry(delay);
    var sink = new FakeSink();
    registry.Connect(sink);
    return (registry, sink);
}

[Test("Attaching with nobody watching records the source and starts nothing")]
public void AttachIsQuietWhenUnwatched()
{
    var registry = new LiveViewRegistry();
    var source = new FakeFrameSource();

    using var handle = registry.Attach(Context("a"), "", "chromium", source);

    Check.Equal(1, registry.Attached.Count, "the source is remembered for a dashboard that joins later");
    Check.Equal(0, source.Starts, "no dashboard, no frames");
}

[Test("A connected dashboard is told when a source comes and goes")]
public void AttachAndDetachArePublished()
{
    var (registry, sink) = Connected();

    var handle = registry.Attach(Context("a"), "admin", "chromium", new FakeFrameSource());
    handle.Dispose();
    handle.Dispose();

    Check.True(sink.Posted[0] is LiveSessionAttachedMessage { TestId: "a", Session: "admin", Kind: "chromium" }, "attach is announced");
    Check.True(sink.Posted[1] is LiveSessionDetachedMessage { TestId: "a", Session: "admin" }, "detach is announced");
    Check.Equal(2, sink.Posted.Count, "disposing twice detaches once");
}

[Test("A thumbnail watch starts the source small and slow")]
public async Task ThumbWatchStartsSource()
{
    var (registry, sink) = Connected();
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);

    registry.Handle(new WatchMessage { TestId = "a", Session = "", Mode = DashboardStreamMode.Thumb });

    await Eventually.Until(() => source.Starts == 1, "the source was started");
    Check.Equal(new PreceptFrameRequest(320, 40, 1), source.Request!, "the spec's thumbnail mode");
    Check.True(sink.Posted.OfType<StreamStartedMessage>().Single() is { TestId: "a", Mode: "thumb", StreamId: > 0 }, "the stream is announced");
}

[Test("A full watch on Chromium asks for 1280 pixels at fifteen frames a second")]
public async Task FullWatchRequest()
{
    var (registry, _) = Connected();
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);

    registry.Watch("a", "", DashboardStreamMode.Full);

    await Eventually.Until(() => source.Starts == 1, "started");
    Check.Equal(new PreceptFrameRequest(1280, 70, 15), source.Request!, "the spec's full mode");
}

[Test("Thumbnails are not asked of engines that cannot screencast")]
public void NoThumbForFirefox()
{
    var (registry, sink) = Connected();
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "firefox", source);

    registry.Watch("a", "", DashboardStreamMode.Thumb);

    Check.Equal(0, source.Starts, "firefox has no cheap way to make a thumbnail");
    Check.False(sink.Posted.OfType<StreamStartedMessage>().Any(), "and no stream is announced");
}

[Test("Watching an unknown session, or in an unknown mode, is ignored")]
public void UnknownWatchIgnored()
{
    var (registry, sink) = Connected();
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);

    registry.Watch("b", "", DashboardStreamMode.Full);
    registry.Watch("a", "", "cinema");

    Check.Equal(0, source.Starts, "nothing started");
    Check.Equal(1, sink.Posted.Count, "only the attach was said");
}

[Test("Watching again in the same mode keeps the stream; a new mode restarts it")]
public async Task ModeChangeRestarts()
{
    var (registry, sink) = Connected();
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);

    registry.Watch("a", "", DashboardStreamMode.Thumb);
    registry.Watch("a", "", DashboardStreamMode.Thumb);
    await Eventually.Until(() => source.Starts == 1, "started once");

    registry.Watch("a", "", DashboardStreamMode.Full);

    await Eventually.Until(() => source.Starts == 2 && source.Stops == 1, "stopped, then started in the new mode");
    var started = sink.Posted.OfType<StreamStartedMessage>().ToArray();
    Check.Equal(2, started.Length, "two streams");
    Check.True(started[1].StreamId != started[0].StreamId, "each with its own id");
    Check.True(sink.Posted.OfType<StreamEndedMessage>().Single() is { Reason: "mode changed" }, "the first one ended with a reason");
}

[Test("Unwatching stops the source and drops its unsent frame")]
public async Task UnwatchStops()
{
    var (registry, sink) = Connected();
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);
    registry.Watch("a", "", DashboardStreamMode.Full);
    await Eventually.Until(() => source.Starts == 1, "started");
    var id = sink.Posted.OfType<StreamStartedMessage>().Single().StreamId;

    registry.Handle(new UnwatchMessage { TestId = "a", Session = "" });

    await Eventually.Until(() => source.Stops == 1, "stopped");
    Check.True(source.Token.IsCancellationRequested, "a start still in progress is told to give up");
    Check.Equal(id, sink.Dropped.Single(), "the slot is emptied");
    Check.True(sink.Posted.OfType<StreamEndedMessage>().Single() is { Reason: "unwatched" }, "the page is told why");
}

[Test("Unwatching everything stops every stream")]
public async Task UnwatchAllStops()
{
    var (registry, _) = Connected();
    var one = new FakeFrameSource();
    var two = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", one);
    registry.Attach(Context("b"), "", "chromium", two);
    registry.Watch("a", "", DashboardStreamMode.Thumb);
    registry.Watch("b", "", DashboardStreamMode.Thumb);
    await Eventually.Until(() => one.Starts == 1 && two.Starts == 1, "both started");

    registry.Handle(new UnwatchMessage { All = true });

    await Eventually.Until(() => one.Stops == 1 && two.Stops == 1, "both stopped");
}

[Test("A session closed while watched ends its stream")]
public async Task DetachEndsStream()
{
    var (registry, sink) = Connected();
    var source = new FakeFrameSource();
    var handle = registry.Attach(Context("a"), "", "chromium", source);
    registry.Watch("a", "", DashboardStreamMode.Full);
    await Eventually.Until(() => source.Starts == 1, "started");

    handle.Dispose();

    await Eventually.Until(() => source.Stops == 1, "stopped without the test waiting on it");
    Check.True(sink.Posted.OfType<StreamEndedMessage>().Single() is { Reason: "session ended" }, "the page can say the session ended");
}

[Test("A test that ends takes its sessions and streams with it")]
public async Task EndTestCleansUp()
{
    var (registry, sink) = Connected();
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);
    registry.Attach(Context("b"), "", "chromium", new FakeFrameSource());
    registry.Watch("a", "", DashboardStreamMode.Thumb);
    await Eventually.Until(() => source.Starts == 1, "started");

    registry.EndTest("a");

    await Eventually.Until(() => source.Stops == 1, "stopped");
    Check.Equal("b", registry.Attached.Single().TestId, "only the other test's session is left");
    Check.True(sink.Posted.OfType<LiveSessionDetachedMessage>().Single() is { TestId: "a" }, "the page is told it went");
}

[Test("A lost dashboard stops every source")]
public async Task DisconnectStops()
{
    var (registry, _) = Connected();
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);
    registry.Watch("a", "", DashboardStreamMode.Thumb);
    await Eventually.Until(() => source.Starts == 1, "started");

    registry.Connect(null);

    await Eventually.Until(() => source.Stops == 1, "nobody can be watching any more");
    registry.Watch("a", "", DashboardStreamMode.Thumb);
    Check.Equal(1, source.Starts, "a watch with no dashboard does nothing");
}

[Test("A frame is acknowledged only after it was sent and the interval passed")]
public async Task FramePacing()
{
    var interval = new TaskCompletionSource();
    TimeSpan asked = default;
    var (registry, sink) = Connected((delay, _) => { asked = delay; return interval.Task; });
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);
    registry.Watch("a", "", DashboardStreamMode.Thumb);
    await Eventually.Until(() => source.OnFrame is not null, "started");
    sink.Sent = new TaskCompletionSource();

    var delivered = source.OnFrame!(FakeFrameSource.Frame()).AsTask();

    Check.Equal(TimeSpan.FromSeconds(1), asked, "one frame a second for a thumbnail");
    Check.False(delivered.IsCompleted, "waits for the send");
    sink.Sent.SetResult();
    await Task.Delay(20);
    Check.False(delivered.IsCompleted, "and still for the interval");
    interval.SetResult();
    await delivered.WaitAsync(TimeSpan.FromSeconds(5));

    var (stream, frame) = sink.Frames.Single();
    Check.True(DashboardFrameHeader.TryRead(frame, out var header), "the frame carries a header");
    Check.Equal(stream, header.StreamId, "for its stream");
    Check.Equal(1u, header.Sequence, "numbered from one");
    Check.Equal((ushort)320, header.Width, "with its size");
}

[Test("Frames after a stream stopped are not sent")]
public async Task FramesAfterStopIgnored()
{
    var (registry, sink) = Connected();
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);
    registry.Watch("a", "", DashboardStreamMode.Thumb);
    await Eventually.Until(() => source.OnFrame is not null, "started");

    registry.Unwatch("a", "");
    await source.OnFrame!(FakeFrameSource.Frame());

    Check.Equal(0, sink.Frames.Count, "a late frame from a stopped source goes nowhere");
}

[Test("A source that fails ends its stream, is reported once, and nothing else")]
public async Task SourceFailureContained()
{
    var (registry, sink) = Connected();
    var one = new FakeFrameSource { FailStart = new InvalidOperationException("CDP said no") };
    var two = new FakeFrameSource { FailStart = new InvalidOperationException("CDP said no again") };
    registry.Attach(Context("a"), "", "chromium", one);
    registry.Attach(Context("b"), "", "chromium", two);

    registry.Watch("a", "", DashboardStreamMode.Thumb);
    registry.Watch("b", "", DashboardStreamMode.Thumb);

    await Eventually.Until(() => sink.Posted.OfType<StreamEndedMessage>().Count() == 2, "both streams ended");
    Check.True(sink.Posted.OfType<StreamEndedMessage>().All(m => m.Reason.StartsWith("error: ", StringComparison.Ordinal)), "with the error as the reason");
    Check.Equal(1, sink.Warnings.Count, "the run's output gets one line, not one per stream");
}
```

- [ ] **Step 3: Run to verify they fail**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*LiveViewRegistryTests"`
Expected: build error. `ILiveViewSink`, `Handle`, `Watch` and `EndTest` do not exist.

- [ ] **Step 4: Implement `ILiveViewSink` and `LiveViewModes`**

```csharp
// ILiveViewSink.cs
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>What the registry needs from a connected dashboard. The feed provides it; tests fake it.</summary>
internal interface ILiveViewSink
{
    void Post(DashboardMessage message);

    Task OfferFrame(uint streamId, byte[] frame);

    void DropFrames(uint streamId);

    /// <summary>One line for the run's output. Never throws.</summary>
    void Warn(string message);
}
```

```csharp
// LiveViewModes.cs
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>The spec's stream modes: what a watch in each mode asks of a source of each kind.</summary>
internal static class LiveViewModes
{
    /// <summary>
    /// <see langword="null"/> when this kind cannot serve this mode. Only Chromium screencasts cheaply
    /// enough for thumbnails; the other engines take a screenshot per frame, which a grid of them
    /// would turn into a constant tax on every running test.
    /// </summary>
    public static PreceptFrameRequest? RequestFor(string mode, string kind) => (mode, kind) switch
    {
        (DashboardStreamMode.Thumb, "chromium") => new PreceptFrameRequest(320, 40, 1),
        (DashboardStreamMode.Thumb, _) => null,
        (DashboardStreamMode.Full, "chromium") => new PreceptFrameRequest(1280, 70, 15),
        (DashboardStreamMode.Full, _) => new PreceptFrameRequest(1280, 70, 2),
        _ => null,
    };
}
```

- [ ] **Step 5: Implement `LiveViewRegistry`** (full replacement)

```csharp
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// The runner's <see cref="IPreceptLiveView"/>. It remembers what is attached, tells a connected
/// dashboard, and starts a source only while the dashboard is watching it.
/// </summary>
/// <remarks>
/// Its lock is never held while calling out — not into the sink, which takes the feed's gate, and not
/// into a source. The feed takes its gate and then this lock (in <see cref="Connect"/> and
/// <see cref="Attached"/>), so calling the sink with this lock held could deadlock.
/// </remarks>
internal sealed class LiveViewRegistry : IPreceptLiveView
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(string TestId, string Name), Attachment> _attached = [];
    private readonly Dictionary<(string TestId, string Name), Stream> _streams = [];
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private ILiveViewSink? _sink;
    private uint _nextStreamId;
    private int _warned;

    public LiveViewRegistry()
        : this(Task.Delay)
    {
    }

    internal LiveViewRegistry(Func<TimeSpan, CancellationToken, Task> delay) => _delay = delay;

    public IDisposable Attach(PreceptTestContext test, string name, string kind, IPreceptFrameSource source)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(source);

        var attachment = new Attachment(this, test.TestId, name ?? "", kind ?? "", source);
        ILiveViewSink? sink;
        lock (_gate)
        {
            _attached[(attachment.TestId, attachment.Name)] = attachment;
            sink = _sink;
        }

        sink?.Post(new LiveSessionAttachedMessage { TestId = attachment.TestId, Session = attachment.Name, Kind = attachment.Kind });
        return attachment;
    }

    internal IReadOnlyList<DashboardLiveSession> Attached
    {
        get
        {
            lock (_gate)
            {
                return [.. _attached.Values.Select(a => new DashboardLiveSession { TestId = a.TestId, Session = a.Name, Kind = a.Kind })];
            }
        }
    }

    /// <summary>
    /// Where to announce attachments and send frames from now on; <see langword="null"/> when the
    /// dashboard went away, which stops every stream — nobody is left to watch them.
    /// </summary>
    internal void Connect(ILiveViewSink? sink)
    {
        List<Stream> stopped;
        lock (_gate)
        {
            _sink = sink;
            stopped = [.. _streams.Values];
            _streams.Clear();
        }

        foreach (var stream in stopped)
        {
            Halt(stream);
        }
    }

    /// <summary>A command from the dashboard. Unknown ones are ignored, as the protocol says.</summary>
    internal void Handle(DashboardMessage command)
    {
        switch (command)
        {
            case WatchMessage watch:
                Watch(watch.TestId, watch.Session, watch.Mode);
                break;
            case UnwatchMessage { All: true }:
                UnwatchAll();
                break;
            case UnwatchMessage unwatch:
                Unwatch(unwatch.TestId, unwatch.Session);
                break;
        }
    }

    internal void Watch(string testId, string session, string mode)
    {
        Stream? started = null;
        Stream? replaced = null;
        ILiveViewSink? sink;

        lock (_gate)
        {
            sink = _sink;
            var key = (testId ?? "", session ?? "");
            if (sink is null || !_attached.TryGetValue(key, out var attachment) || LiveViewModes.RequestFor(mode, attachment.Kind) is not { } request)
            {
                return;
            }

            if (_streams.TryGetValue(key, out var current))
            {
                if (current.Mode == mode)
                {
                    return;
                }

                replaced = current;
            }

            started = new Stream(++_nextStreamId, attachment, mode, request, sink);
            _streams[key] = started;
        }

        if (replaced is not null)
        {
            End(replaced, "mode changed");
        }

        sink.Post(new StreamStartedMessage { StreamId = started.Id, TestId = started.Attachment.TestId, Session = started.Attachment.Name, Mode = mode });
        _ = RunAsync(started);
    }

    internal void Unwatch(string testId, string session)
    {
        Stream? stream;
        lock (_gate)
        {
            _streams.Remove((testId ?? "", session ?? ""), out stream);
        }

        if (stream is not null)
        {
            End(stream, "unwatched");
        }
    }

    internal void UnwatchAll()
    {
        List<Stream> streams;
        lock (_gate)
        {
            streams = [.. _streams.Values];
            _streams.Clear();
        }

        foreach (var stream in streams)
        {
            End(stream, "unwatched");
        }
    }

    /// <summary>
    /// Called when an attempt ends. A module disposes its attachment itself; this catches one that did
    /// not, so a finished test's page is never left streaming or listed as live.
    /// </summary>
    internal void EndTest(string testId)
    {
        List<Attachment> detached;
        List<Stream> ended = [];
        ILiveViewSink? sink;

        lock (_gate)
        {
            sink = _sink;
            detached = [.. _attached.Values.Where(a => a.TestId == testId)];
            foreach (var attachment in detached)
            {
                _attached.Remove((attachment.TestId, attachment.Name));
                if (_streams.Remove((attachment.TestId, attachment.Name), out var stream))
                {
                    ended.Add(stream);
                }
            }
        }

        foreach (var stream in ended)
        {
            End(stream, "test ended");
        }

        foreach (var attachment in detached)
        {
            sink?.Post(new LiveSessionDetachedMessage { TestId = attachment.TestId, Session = attachment.Name });
        }
    }

    private void Detach(Attachment attachment)
    {
        var key = (attachment.TestId, attachment.Name);
        Stream? stream = null;
        ILiveViewSink? sink;

        lock (_gate)
        {
            sink = _sink;
            if (!_attached.TryGetValue(key, out var current) || current != attachment)
            {
                return;
            }

            _attached.Remove(key);
            if (_streams.TryGetValue(key, out var watched) && watched.Attachment == attachment)
            {
                _streams.Remove(key);
                stream = watched;
            }
        }

        if (stream is not null)
        {
            End(stream, "session ended");
        }

        sink?.Post(new LiveSessionDetachedMessage { TestId = attachment.TestId, Session = attachment.Name });
    }

    /// <summary>Stops a stream the dashboard should hear about.</summary>
    private void End(Stream stream, string reason)
    {
        Halt(stream);
        stream.Sink.Post(new StreamEndedMessage { StreamId = stream.Id, TestId = stream.Attachment.TestId, Session = stream.Attachment.Name, Reason = reason });
    }

    /// <summary>
    /// Stops a stream without a word: cancels its start, empties its slot, and stops the source in the
    /// background. Never awaited by the caller — a test disposing its session must not wait on CDP.
    /// </summary>
    private static void Halt(Stream stream)
    {
        if (!stream.TryStop())
        {
            return;
        }

        stream.Sink.DropFrames(stream.Id);
        _ = StopSourceAsync(stream.Attachment.Source);
    }

    private static async Task StopSourceAsync(IPreceptFrameSource source)
    {
        try
        {
            await source.StopAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The page is closing or closed; there is nothing left to stop.
        }
    }

    private async Task RunAsync(Stream stream)
    {
        try
        {
            await Task.Yield();
            await stream.Attachment.Source.StartAsync(stream.Request, frame => OnFrameAsync(stream, frame), stream.Stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stream.Stopping.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            bool current;
            lock (_gate)
            {
                var key = (stream.Attachment.TestId, stream.Attachment.Name);
                current = _streams.TryGetValue(key, out var s) && s == stream && _streams.Remove(key);
            }

            if (current)
            {
                End(stream, $"error: {ex.Message}");
            }

            if (Interlocked.Exchange(ref _warned, 1) == 0)
            {
                stream.Sink.Warn($"[Precept] A live view for the dashboard failed and was stopped: {ex.Message}");
            }
        }
    }

    private async ValueTask OnFrameAsync(Stream stream, PreceptFrame frame)
    {
        if (stream.Stopping.IsCancellationRequested)
        {
            return;
        }

        var header = new DashboardFrameHeader(
            stream.Id,
            stream.NextSequence(),
            (ushort)Math.Clamp(frame.Width, 0, ushort.MaxValue),
            (ushort)Math.Clamp(frame.Height, 0, ushort.MaxValue),
            frame.Timestamp.ToUnixTimeMilliseconds());

        try
        {
            await Task.WhenAll(
                stream.Sink.OfferFrame(stream.Id, DashboardFrameHeader.Encode(header, frame.Jpeg.Span)),
                _delay(stream.Interval, stream.Stopping)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped while pacing; the source learns it from StopAsync, not from here.
        }
    }

    private sealed class Attachment(LiveViewRegistry registry, string testId, string name, string kind, IPreceptFrameSource source) : IDisposable
    {
        public string TestId { get; } = testId;

        public string Name { get; } = name;

        public string Kind { get; } = kind;

        public IPreceptFrameSource Source { get; } = source;

        public void Dispose() => registry.Detach(this);
    }

    private sealed class Stream(uint id, Attachment attachment, string mode, PreceptFrameRequest request, ILiveViewSink sink)
    {
        private readonly CancellationTokenSource _stop = new();
        private int _stopped;
        private uint _sequence;

        public uint Id { get; } = id;

        public Attachment Attachment { get; } = attachment;

        public string Mode { get; } = mode;

        public PreceptFrameRequest Request { get; } = request;

        public ILiveViewSink Sink { get; } = sink;

        public TimeSpan Interval { get; } = TimeSpan.FromSeconds(1 / Math.Max(0.1, request.MaxFramesPerSecond));

        public CancellationToken Stopping => _stop.Token;

        public uint NextSequence() => Interlocked.Increment(ref _sequence);

        public bool TryStop()
        {
            if (Interlocked.Exchange(ref _stopped, 1) != 0)
            {
                return false;
            }

            _stop.Cancel();
            return true;
        }
    }
}
```

- [ ] **Step 6: Wire the feed** (`DashboardFeed.cs`)

1. Add a nested sink and a warning helper:

```csharp
/// <summary>The registry's view of the current connection: events through the feed's gate, frames straight to the socket's slots.</summary>
private sealed class LiveViewSink(DashboardFeed feed, DashboardConnection connection) : ILiveViewSink
{
    public void Post(DashboardMessage message) => feed.Post(message);

    public Task OfferFrame(uint streamId, byte[] frame) => connection.OfferFrame(streamId, frame);

    public void DropFrames(uint streamId) => connection.DropFrames(streamId);

    public void Warn(string message) => _ = feed.WarnAsync(message);
}

private async Task WarnAsync(string message)
{
    try
    {
        await _diagnostic(message, PreceptReportSeverity.Warning, CancellationToken.None).ConfigureAwait(false);
    }
    catch (Exception)
    {
        // A broken diagnostic sink must not take a frame source down with it.
    }
}
```

2. In `ConnectAsync`, replace the block that sets `_connection`, posts the snapshot, and then calls `_registry?.Connect(Post)` after the lock:

```csharp
// Under the gate so no test event lands between the snapshot and the connection going live: the
// page must never see a test finish before it has seen it start. The registry is connected first,
// inside the same gate: an Attach that runs concurrently either saw no sink yet — and is in the
// snapshot built below — or saw this one and posts through the gate, after the snapshot.
lock (_gate)
{
    _connection = connection;
    _registry?.Connect(new LiveViewSink(this, connection));
    foreach (var chunk in BuildSnapshot())
    {
        connection.Post(chunk);
    }
}

// Only now: the dashboard sends the current watches right after welcome, and the registry must be
// connected to act on them.
connection.StartReceiving(message => _registry?.Handle(message));
```

3. In `AttemptEnded`, make the registry call first, before the `_broken` check. It must happen whether the feed is healthy or not:

```csharp
public void AttemptEnded(PreceptTestContext context)
{
    try
    {
        _registry?.EndTest(context.TestId);
    }
    catch (Exception)
    {
        // The registry never throws by design; this keeps a bug in it away from the executor.
    }

    if (_broken)
    {
        return;
    }
    // …existing body unchanged…
}
```

The existing `_registry?.Connect(null)` calls in `CompleteAsync`, `TickAsync` and `EndConnectionAsync` stay as they are. They now stop every stream.

The feed is created only when a dashboard might be used. On CI, where it is `null`, a module's attachment is still removed by its own `Dispose`. Nothing more is needed there.

- [ ] **Step 7: Write the failing feed tests** (append to `DashboardFeedTests`. `Harness`'s constructor takes `params FakeTransport[]`, so add a second constructor, `Harness(LiveViewRegistry registry, params FakeTransport[] transports)`, and have both call one private initialiser that passes the registry, or `null`, through to `DashboardFeed`'s `registry` argument.)

```csharp
[Test("A watch from the dashboard starts the source, and its frames go to the socket")]
public async Task WatchStreamsFrames()
{
    var registry = new LiveViewRegistry();
    var harness = new Harness(registry);
    var source = new FakeFrameSource();
    registry.Attach(Context("a"), "", "chromium", source);
    await harness.ConnectAsync();

    harness.Current.Reply(new WatchMessage { TestId = "a", Session = "", Mode = DashboardStreamMode.Full });
    await Eventually.Until(() => source.OnFrame is not null, "the source started");
    await source.OnFrame!(FakeFrameSource.Frame(7));

    await Eventually.Until(() => harness.Current.Frames.Count == 1, "the frame was sent");
    Check.Equal((byte)7, harness.Current.Frames[0][^1], "the image followed the header");
    Check.True(harness.Current.Sent.OfType<SnapshotMessage>().First().Sessions.Single() is { TestId: "a", Kind: "chromium" }, "the snapshot listed the session");
    await harness.Feed.CompleteAsync();
    Check.Equal(1, source.Stops, "the run's end stops the source");
}

[Test("An attach racing the connect is never lost")]
public async Task AttachRaceIsClosed()
{
    for (var round = 0; round < 200; round++)
    {
        var registry = new LiveViewRegistry();
        var harness = new Harness(registry);
        harness.Announce();

        var attach = Task.Run(() => registry.Attach(Context("a"), "", "chromium", new FakeFrameSource()));
        await harness.Feed.TickAsync();
        await attach;
        await Eventually.Until(() => harness.Current.Sent.Count > 0, "the snapshot went out");

        var seen = harness.Current.Sent.OfType<SnapshotMessage>().Any(s => s.Sessions.Any(x => x.TestId == "a"))
            || harness.Current.Sent.OfType<LiveSessionAttachedMessage>().Any(m => m.TestId == "a");
        Check.True(seen, $"round {round}: the session reached the dashboard one way or the other");
        await harness.Feed.CompleteAsync();
    }
}

[Test("An attempt that ends takes its live sessions with it")]
public async Task AttemptEndedDetaches()
{
    var registry = new LiveViewRegistry();
    var harness = new Harness(registry);
    var context = Context("a");
    registry.Attach(context, "", "chromium", new FakeFrameSource());

    harness.Feed.AttemptStarted(context);
    harness.Feed.AttemptEnded(context);

    Check.Equal(0, registry.Attached.Count, "nothing is left for a finished attempt");
}
```

`AttachRaceIsClosed` has to observe the posts that follow the snapshot. `harness.Current.Sent` fills from the pump. Wait with `Eventually.Until` on the specific message where a race is possible: poll for up to 5 s until either condition is true, instead of checking once. The check above is fine as long as its condition is the one being waited on.

- [ ] **Step 8: Run to verify everything passes**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*Dashboard*"`, then `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*LiveView*"`
Expected: all pass.

- [ ] **Step 9: Commit**

```bash
git add src/Precept.TestPlatform/Dashboard tests/Precept.Tests
git commit -m "feat: live view registry starts, paces and stops frame sources on the dashboard's watch"
```

---

### Task 4: Chromium frame source in Precept.Web

**Files:**
- Create: `src/Precept.Web/JpegSize.cs`
- Create: `src/Precept.Web/ChromiumFrameSource.cs`
- Modify: `src/Precept.Web/BrowserSession.cs`
- Test: `tests/Precept.Tests/ChromiumLiveViewTests.cs` (new)

**Interfaces:**
- Consumes: `IPreceptLiveView`, `IPreceptFrameSource`, `PreceptFrameRequest` and `PreceptFrame` (Core, phase 1).
- Produces:
  - `internal static class JpegSize { static bool TryRead(ReadOnlySpan<byte> jpeg, out int width, out int height); }`
  - `internal sealed class ChromiumFrameSource(IBrowserContext context, IPage page) : IPreceptFrameSource`
  - `BrowserSession` attaches when the session has a test and the browser is Chromium (`browser.BrowserType.Name == "chromium"`, which covers Chrome and Edge channels). The name is the session's name and the kind is `"chromium"`.

- [ ] **Step 1: Write the failing tests** (`ChromiumLiveViewTests.cs`)

```csharp
using System.Threading.Channels;
using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Tests;

[TestSuite("Chromium live view")]
[TestCategory("unit")]
public class ChromiumLiveViewTests
{
    [Test("A JPEG's size is read from its frame header")]
    public void JpegSizeIsRead()
    {
        // SOI, an APP0 segment of 16 bytes, then SOF0 with height 180 and width 320.
        byte[] jpeg =
        [
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
            0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0xB4, 0x01, 0x40, 0x03,
        ];

        Check.True(JpegSize.TryRead(jpeg, out var width, out var height), "a baseline JPEG");
        Check.Equal(320, width, "width");
        Check.Equal(180, height, "height");
        Check.False(JpegSize.TryRead([0x89, 0x50, 0x4E, 0x47], out _, out _), "a PNG is not a JPEG");
        Check.False(JpegSize.TryRead([0xFF, 0xD8, 0xFF, 0xE0, 0x00], out _, out _), "a cut-off one is not read past its end");
    }

    [Test("A watched Chromium page streams JPEG frames, one at a time")]
    public async Task ChromiumStreams()
    {
        using var playwright = await Playwright.CreateAsync();
        IBrowser browser;
        try
        {
            browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
        {
            throw new PreceptIgnoreException("Chromium is not installed on this machine. `pwsh tests/Precept.Tests/bin/Debug/net10.0/playwright.ps1 install chromium` installs it.");
        }

        await using (browser)
        {
            var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 800, Height = 600 } });
            var page = await context.NewPageAsync();
            await page.SetContentAsync("<body style='background:#6667AB'><h1 id='n'>0</h1><script>let i=0;setInterval(()=>n.textContent=++i,50)</script></body>");

            var source = new ChromiumFrameSource(context, page);
            var frames = Channel.CreateUnbounded<PreceptFrame>();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            await source.StartAsync(new PreceptFrameRequest(320, 40, 1), async frame =>
            {
                frames.Writer.TryWrite(frame);
                await release.Task;
            }, CancellationToken.None);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var first = await frames.Reader.ReadAsync(timeout.Token);

            Check.Equal((byte)0xFF, first.Jpeg.Span[0], "a JPEG");
            Check.Equal((byte)0xD8, first.Jpeg.Span[1], "from its first two bytes");
            Check.True(first.Width is > 0 and <= 320, $"scaled to the requested width, got {first.Width}");

            await Task.Delay(700);
            Check.False(frames.Reader.TryPeek(out _), "no second frame until the first is let go");

            release.SetResult();
            await frames.Reader.ReadAsync(timeout.Token);

            await source.StopAsync();
            await source.StopAsync();
            await context.CloseAsync();
        }
    }
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*ChromiumLiveViewTests"`
Expected: build error. `JpegSize` and `ChromiumFrameSource` do not exist.

- [ ] **Step 3: Implement `JpegSize`**

```csharp
using System.Buffers.Binary;

namespace Precept.Web;

/// <summary>
/// A JPEG's pixel size, from its start-of-frame marker. The screencast reports the page's size, not
/// the image's, and the image is scaled to whatever the watcher asked for.
/// </summary>
internal static class JpegSize
{
    public static bool TryRead(ReadOnlySpan<byte> jpeg, out int width, out int height)
    {
        width = height = 0;
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return false;
        }

        var at = 2;
        while (at + 4 <= jpeg.Length)
        {
            if (jpeg[at] != 0xFF)
            {
                return false;
            }

            var marker = jpeg[at + 1];
            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 2)..]);

            // Every SOFn except DHT (C4), JPG (C8) and DAC (CC), which share the range.
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                if (at + 9 > jpeg.Length)
                {
                    return false;
                }

                height = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 5)..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(at + 7)..]);
                return true;
            }

            at += 2 + length;
        }

        return false;
    }
}
```

- [ ] **Step 4: Implement `ChromiumFrameSource`**

```csharp
using System.Text.Json;
using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// Streams a Chromium page through the DevTools screencast. Chrome sends the next frame only after
/// the last one is acknowledged, and the acknowledgement waits for <c>onFrame</c> — which the runner
/// completes once the frame is on its way and the rate limit allows another. So Chrome never encodes
/// faster than frames can be shipped, and a page nobody watches costs nothing: there is no CDP session
/// until the first watch.
/// </summary>
internal sealed class ChromiumFrameSource(IBrowserContext context, IPage page) : IPreceptFrameSource
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ICDPSession? _cdp;
    private ICDPSessionEvent? _frames;
    private EventHandler<JsonElement?>? _handler;

    public async Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cdp is not null)
            {
                return;
            }

            var cdp = await context.NewCDPSessionAsync(page).ConfigureAwait(false);
            var frames = cdp.Event("Page.screencastFrame");
            EventHandler<JsonElement?> handler = (_, payload) =>
            {
                if (payload is { } frame)
                {
                    _ = DeliverAsync(cdp, frame, onFrame);
                }
            };

            frames.OnEvent += handler;
            (_cdp, _frames, _handler) = (cdp, frames, handler);

            await cdp.SendAsync("Page.startScreencast", new Dictionary<string, object>
            {
                ["format"] = "jpeg",
                ["quality"] = request.Quality,
                ["maxWidth"] = request.MaxWidth,

                // Square bounds: a landscape page is limited by its width, a phone-shaped one by its
                // height, and neither comes out larger than the watcher asked for.
                ["maxHeight"] = request.MaxWidth,
            }).ConfigureAwait(false);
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
            if (_cdp is not { } cdp)
            {
                return;
            }

            _frames!.OnEvent -= _handler;
            (_cdp, _frames, _handler) = (null, null, null);

            try
            {
                await cdp.SendAsync("Page.stopScreencast").ConfigureAwait(false);
                await cdp.DetachAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The page or its context is already closing, which stops the screencast anyway.
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task DeliverAsync(ICDPSession cdp, JsonElement frame, Func<PreceptFrame, ValueTask> onFrame)
    {
        try
        {
            var jpeg = Convert.FromBase64String(frame.GetProperty("data").GetString() ?? "");
            JpegSize.TryRead(jpeg, out var width, out var height);

            var timestamp = frame.TryGetProperty("metadata", out var metadata) && metadata.TryGetProperty("timestamp", out var seconds)
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds.GetDouble() * 1000))
                : DateTimeOffset.UtcNow;

            await onFrame(new PreceptFrame(jpeg, width, height, timestamp)).ConfigureAwait(false);
            await cdp.SendAsync("Page.screencastFrameAck", new Dictionary<string, object>
            {
                ["sessionId"] = frame.GetProperty("sessionId").GetInt32(),
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A frame that arrives as the page closes or the screencast stops has nowhere to go.
        }
    }
}
```

- [ ] **Step 5: Attach in `BrowserSession`**

1. Add the field `private readonly IDisposable? _liveView;` and a trailing constructor parameter `IDisposable? liveView`, assigned in the constructor.
2. In `CreateAsync`, replace the last three lines (`var session = new BrowserSession(...)`, `session.Watch()` and `return session`):

```csharp
var session = new BrowserSession(factory, test, name, context, page, tracePath, harPath, Offer(test, name, browser, context, page));
session.Watch();
return session;
```

and add:

```csharp
/// <summary>
/// Offers the page to the dashboard, if the runner has a live view. Free while nobody watches: the
/// runner records the source and starts nothing. Only Chromium for now — the other engines need a
/// screenshot loop, which arrives in a later release.
/// </summary>
private static IDisposable? Offer(PreceptTestContext? test, string name, IBrowser browser, IBrowserContext context, IPage page)
{
    if (test is null || browser.BrowserType.Name != "chromium" || test.Services.GetService(typeof(IPreceptLiveView)) is not IPreceptLiveView liveView)
    {
        return null;
    }

    try
    {
        return liveView.Attach(test, name, "chromium", new ChromiumFrameSource(context, page));
    }
    catch (Exception)
    {
        // Watching is a convenience; it must never cost a test its browser.
        return null;
    }
}
```

3. In `DisposeAsync`, right after `_disposed = true;`, before the screenshot:

```csharp
// First, before diagnostics: the stream stops in the background, so capturing the failure screenshot
// and closing the context never wait on the dashboard.
try
{
    _liveView?.Dispose();
}
catch (Exception)
{
}
```

- [ ] **Step 6: Run to verify they pass**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*ChromiumLiveViewTests"`
Expected: `JpegSizeIsRead` passes. `ChromiumStreams` passes where Chromium is installed and is skipped where it is not. Check that it really *ran* on this machine: install with `pwsh tests/Precept.Tests/bin/Debug/net10.0/playwright.ps1 install chromium` if it was skipped, then rerun.

- [ ] **Step 7: Run the whole suite**

Run: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`
Expected: all pass.

- [ ] **Step 8: Commit**

```bash
git add src/Precept.Web tests/Precept.Tests/ChromiumLiveViewTests.cs
git commit -m "feat: Chromium sessions offer a CDP screencast to the dashboard"
```

---

### Task 5: `WatchBoard`, what every page is watching

**Files:**
- Create: `src/Precept.Dashboard/WatchBoard.cs`
- Test: `tests/Precept.Tests/WatchBoardTests.cs` (new)

**Interfaces:**
- Consumes: `DashboardStreamMode` (Task 1).
- Produces:
  - `internal readonly record struct WatchKey(string Run, string TestId, string Session)`
  - `internal readonly record struct WatchChange(WatchKey Key, string? Mode)`, where `Mode == null` means unwatch
  - `internal sealed class WatchBoard`, not thread-safe. Callers hold `SessionStore.Gate`. Members:
    - `MaxWatchesPerPage = 64`
    - `IReadOnlyList<WatchChange> Set(Guid page, WatchKey key, string? mode)`
    - `IReadOnlyList<WatchChange> Clear(Guid page)`, used both for `unwatchAll` and for a closed page
    - `IReadOnlyList<(WatchKey Key, string Mode)> ForRun(string run)`
    - `IReadOnlyList<Guid> Watchers(WatchKey key)`

- [ ] **Step 1: Write the failing tests**

```csharp
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Watch board")]
[TestCategory("unit")]
public class WatchBoardTests
{
    private static readonly WatchKey Key = new("run", "a", "");
    private static readonly Guid PageOne = Guid.NewGuid();
    private static readonly Guid PageTwo = Guid.NewGuid();

    [Test("The first watch reaches the run; the same watch again does not")]
    public void FirstWatchChanges()
    {
        var board = new WatchBoard();

        Check.Equal(new WatchChange(Key, "thumb"), board.Set(PageOne, Key, "thumb").Single(), "the run is told");
        Check.Equal(0, board.Set(PageOne, Key, "thumb").Count, "and not told twice");
    }

    [Test("The run streams the closest any page is watching")]
    public void HighestModeWins()
    {
        var board = new WatchBoard();
        board.Set(PageOne, Key, "thumb");

        Check.Equal(new WatchChange(Key, "full"), board.Set(PageTwo, Key, "full").Single(), "full beats thumb");
        Check.Equal(new WatchChange(Key, "thumb"), board.Clear(PageTwo).Single(), "back to thumb when the full page leaves");
        Check.Equal(new WatchChange(Key, null), board.Clear(PageOne).Single(), "and stopped when nobody watches");
    }

    [Test("A page stepping down does not step down a session another page watches closely")]
    public void OtherPageKeepsFull()
    {
        var board = new WatchBoard();
        board.Set(PageOne, Key, "full");
        board.Set(PageTwo, Key, "full");

        Check.Equal(0, board.Set(PageOne, Key, null).Count, "page two still watches in full");
        Check.Equal(new[] { PageTwo }, board.Watchers(Key).ToArray(), "and is the only one sent frames");
    }

    [Test("An unknown mode is ignored")]
    public void UnknownModeIgnored()
    {
        var board = new WatchBoard();

        Check.Equal(0, board.Set(PageOne, Key, "cinema").Count, "nothing to tell the run");
        Check.Equal(0, board.Watchers(Key).Count, "and nobody is watching");
    }

    [Test("A page cannot hold more than its share of watches")]
    public void WatchCap()
    {
        var board = new WatchBoard();
        for (var i = 0; i < WatchBoard.MaxWatchesPerPage; i++)
        {
            board.Set(PageOne, new WatchKey("run", $"t{i}", ""), "thumb");
        }

        Check.Equal(0, board.Set(PageOne, new WatchKey("run", "one-too-many", ""), "thumb").Count, "a runaway page cannot make every test stream");
    }

    [Test("A reconnecting run is sent what is watched in it, and only that")]
    public void ForRunListsCurrent()
    {
        var board = new WatchBoard();
        board.Set(PageOne, Key, "thumb");
        board.Set(PageTwo, Key, "full");
        board.Set(PageOne, new WatchKey("other-run", "a", ""), "thumb");

        Check.Equal((Key, "full"), board.ForRun("run").Single(), "the effective mode for this run's sessions");
    }
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*WatchBoardTests"`
Expected: build error. `WatchBoard` does not exist.

- [ ] **Step 3: Implement**

```csharp
namespace Precept.Dashboard;

internal readonly record struct WatchKey(string Run, string TestId, string Session);

/// <summary>What a run should now do for one session: stream in <see cref="Mode"/>, or stop when it is null.</summary>
internal readonly record struct WatchChange(WatchKey Key, string? Mode);

/// <summary>
/// Every open page's watches, merged into one mode per session. A run is told only when the merged
/// mode changes, so two pages watching the same test cost the run one stream, at the closer of the two.
/// </summary>
/// <remarks>Not thread-safe: the hub calls it with <see cref="SessionStore.Gate"/> held.</remarks>
internal sealed class WatchBoard
{
    /// <summary>A page has no business watching more than a screenful; this bounds what a broken one can start.</summary>
    public const int MaxWatchesPerPage = 64;

    private readonly Dictionary<Guid, Dictionary<WatchKey, string>> _pages = [];
    private readonly Dictionary<WatchKey, string> _effective = [];

    public IReadOnlyList<WatchChange> Set(Guid page, WatchKey key, string? mode)
    {
        if (mode is not null && !DashboardStreamMode.IsKnown(mode))
        {
            return [];
        }

        if (!_pages.TryGetValue(page, out var watches))
        {
            if (mode is null)
            {
                return [];
            }

            _pages[page] = watches = [];
        }

        if (mode is null)
        {
            watches.Remove(key);
        }
        else if (watches.ContainsKey(key) || watches.Count < MaxWatchesPerPage)
        {
            watches[key] = mode;
        }
        else
        {
            return [];
        }

        return Recompute([key]);
    }

    public IReadOnlyList<WatchChange> Clear(Guid page)
    {
        if (!_pages.Remove(page, out var watches))
        {
            return [];
        }

        return Recompute([.. watches.Keys]);
    }

    public IReadOnlyList<(WatchKey Key, string Mode)> ForRun(string run) =>
        [.. _effective.Where(e => e.Key.Run == run).Select(e => (e.Key, e.Value))];

    public IReadOnlyList<Guid> Watchers(WatchKey key) =>
        [.. _pages.Where(p => p.Value.ContainsKey(key)).Select(p => p.Key)];

    private List<WatchChange> Recompute(IEnumerable<WatchKey> keys)
    {
        var changes = new List<WatchChange>();
        foreach (var key in keys)
        {
            string? merged = null;
            foreach (var watches in _pages.Values)
            {
                if (watches.TryGetValue(key, out var mode) && (merged is null || mode == DashboardStreamMode.Full))
                {
                    merged = mode;
                }
            }

            _effective.TryGetValue(key, out var before);
            if (merged == before)
            {
                continue;
            }

            if (merged is null)
            {
                _effective.Remove(key);
            }
            else
            {
                _effective[key] = merged;
            }

            changes.Add(new WatchChange(key, merged));
        }

        return changes;
    }
}
```

- [ ] **Step 4: Run to verify they pass**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*WatchBoardTests"`
Expected: 6 pass.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Dashboard/WatchBoard.cs tests/Precept.Tests/WatchBoardTests.cs
git commit -m "feat: dashboard merges every page's watches into one mode per session"
```

---

### Task 6: The dashboard routes watches to runs and frames to pages

**Files:**
- Create: `src/Precept.Dashboard/RunLink.cs`
- Modify: `src/Precept.Dashboard/RunEndpoint.cs`
- Modify: `src/Precept.Dashboard/UiHub.cs`
- Modify: `src/Precept.Dashboard/UiMessages.cs`
- Test: `tests/Precept.Tests/DashboardLiveViewServerTests.cs` (new)

**Interfaces:**
- Consumes: `WatchBoard`, `WatchKey` and `WatchChange` (Task 5); the messages, `DashboardFrameHeader` and `WebSocketText.ReceiveAnyAsync`/`SendBinaryAsync` (Task 1); the feed and registry (Task 3) in tests.
- Produces:
  - Page commands. JSON text from the page, 4 KiB at most:
    - `{"kind":"watch","run":"<runId>","testId":"…","name":"…","mode":"thumb|full"}`
    - `{"kind":"unwatch","run":"…","testId":"…","name":"…"}`
    - `{"kind":"unwatchAll"}`
  - `UiMessages.Frame(string run, string testId, string session, byte[] runFrame) : byte[]`. It is a binary message to the page: `uint32 LE jsonLength`, then the UTF-8 JSON `{"run":…,"testId":…,"name":…}`, then the run's frame bytes unchanged (20-byte header, then JPEG).
  - `UiHub.RunConnected(string run, RunLink link)`, `UiHub.RunDisconnected(string run, RunLink link)`, and `UiHub.ForwardFrame(RunLink link, byte[] frame)`.

**Rules:**
- **Locking.** `WatchBoard`, the run links, and every run's stream map are touched only under `store.Gate`, the same lock that orders broadcasts.
- **Frames are not stored.** They go only to pages that watch that `(run, test, session)`.
- **Sending to a run.** Once the run is welcomed, `RunLink` owns every send to it. Its outgoing queue is bounded at 256, and `TryWrite` drops when it is full; commands are tiny and rare. At the end of the connection the endpoint completes the queue, waits up to 1 s for the sender, and only then answers the close. A close sent while the sender is mid-send would be two concurrent sends on one socket.
- **Reconnects.** When a run connects, it is sent `WatchMessage` for every `WatchBoard.ForRun(runId)` entry. A newer link for the same run id replaces the older one.
- **Page backpressure.** Each page has a latest-frame slot per `(run, streamId)`, and its pump sends text first. The existing `MaxBacklog` rule still applies to text only.

- [ ] **Step 1: Write the failing integration tests** (`DashboardLiveViewServerTests.cs`)

```csharp
using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

/// <summary>The real tool, a real feed with a fake frame source, and a page socket playing the browser.</summary>
[TestSuite("Dashboard live view")]
[TestCategory("unit")]
public class DashboardLiveViewServerTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-live").FullName, "dashboard.json");

    private static DashboardFeed Feed(string file, LiveViewRegistry registry, string runId = "run-1") =>
        new(
            new HelloMessage { RunId = runId, Assembly = "Acme.Tests", Protocol = DashboardProtocol.Version },
            new DashboardLocator(file),
            WebSocketTransport.ConnectAsync,
            (_, _, _) => Task.CompletedTask,
            registry);

    private static async Task<ClientWebSocket> OpenPageAsync(DashboardServer server)
    {
        var page = new ClientWebSocket();
        page.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Address.Port}");
        await page.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Address.Port}/ui"), CancellationToken.None);
        return page;
    }

    private static Task SendAsync(ClientWebSocket page, object command) =>
        WebSocketText.SendAsync(page, JsonSerializer.SerializeToUtf8Bytes(command), CancellationToken.None);

    /// <summary>Reads until a binary message arrives, skipping the text replay.</summary>
    private static async Task<byte[]> NextFrameAsync(ClientWebSocket page)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var payload = await WebSocketText.ReceiveAnyAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token)
                ?? throw new PreceptAssertionException("the page socket closed before a frame arrived");
            if (!payload.IsText)
            {
                return payload.Bytes;
            }
        }
    }

    [Test("A page's watch starts the run's source, and its frames reach the page")]
    public async Task WatchRoundTrip()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await OpenPageAsync(server);
        var registry = new LiveViewRegistry();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        var feed = Feed(file, registry);
        feed.Start();
        await Eventually.Until(() => feed.IsConnected, "the run connected");

        await SendAsync(page, new { kind = "watch", run = "run-1", testId = "a", name = "", mode = "full" });

        await Eventually.Until(() => source.OnFrame is not null, "the run was told to stream");
        Check.Equal(new PreceptFrameRequest(1280, 70, 15), source.Request!, "in full");
        await source.OnFrame!(FakeFrameSource.Frame(42));

        var message = await NextFrameAsync(page);
        var jsonLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(message);
        using var meta = JsonDocument.Parse(message.AsMemory(4, jsonLength));
        Check.Equal("run-1", meta.RootElement.GetProperty("run").GetString()!, "the page knows whose frame it is");
        Check.Equal("a", meta.RootElement.GetProperty("testId").GetString()!, "which test");
        Check.True(DashboardFrameHeader.TryRead(message.AsSpan(4 + jsonLength), out var header), "the run's header follows");
        Check.Equal((byte)42, message[^1], "then the image, untouched");
        Check.True(header.Sequence == 1, "the first frame of the stream");

        await feed.CompleteAsync();
    }

    [Test("Closing the page stops the run's source")]
    public async Task PageCloseStops()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var page = await OpenPageAsync(server);
        var registry = new LiveViewRegistry();
        var source = new FakeFrameSource();
        registry.Attach(Context("a"), "", "chromium", source);
        var feed = Feed(file, registry);
        feed.Start();
        await Eventually.Until(() => feed.IsConnected, "the run connected");
        await SendAsync(page, new { kind = "watch", run = "run-1", testId = "a", name = "", mode = "thumb" });
        await Eventually.Until(() => source.Starts == 1, "started");

        await page.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        page.Dispose();

        await Eventually.Until(() => source.Stops == 1, "a page that went away is not watching any more");
        await feed.CompleteAsync();
    }

    [Test("A run that reconnects is sent what the pages are still watching")]
    public async Task ReconnectGetsWatches()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await OpenPageAsync(server);

        var first = new LiveViewRegistry();
        var firstSource = new FakeFrameSource();
        first.Attach(Context("a"), "", "chromium", firstSource);
        var feed = Feed(file, first);
        feed.Start();
        await Eventually.Until(() => feed.IsConnected, "connected");
        await SendAsync(page, new { kind = "watch", run = "run-1", testId = "a", name = "", mode = "thumb" });
        await Eventually.Until(() => firstSource.Starts == 1, "started");
        await feed.CompleteAsync();

        var second = new LiveViewRegistry();
        var secondSource = new FakeFrameSource();
        second.Attach(Context("a"), "", "chromium", secondSource);
        var again = Feed(file, second);
        again.Start();

        await Eventually.Until(() => secondSource.Starts == 1, "the watch was replayed to the new connection");
        await again.CompleteAsync();
    }

    [Test("A page command that is too large closes only that page")]
    public async Task OversizeCommandClosesPage()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var page = await OpenPageAsync(server);

        await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes(new string('x', 8192)), CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (await WebSocketText.ReceiveAnyAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token) is not null)
        {
        }

        using var other = await OpenPageAsync(server);
        Check.Equal(WebSocketState.Open, other.State, "the dashboard is fine");
    }

    [Test("Nonsense from a page is ignored")]
    public async Task NonsenseIgnored()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        using var page = await OpenPageAsync(server);

        await WebSocketText.SendAsync(page, Encoding.UTF8.GetBytes("not json"), CancellationToken.None);
        await SendAsync(page, new { kind = "watch", run = "nope", testId = "a", name = "", mode = "full" });
        await SendAsync(page, new { kind = "dance" });

        var registry = new LiveViewRegistry();
        var feed = Feed(file, registry);
        feed.Start();
        await Eventually.Until(() => feed.IsConnected, "a run still connects afterwards");
        Check.Equal(WebSocketState.Open, page.State, "and the page stayed open");
        await feed.CompleteAsync();
    }
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*DashboardLiveViewServerTests"`
Expected: `WatchRoundTrip`, `PageCloseStops` and `ReconnectGetsWatches` fail with "Timed out waiting". The dashboard ignores page messages and never sends a watch. `OversizeCommandClosesPage` may already pass, because the phase-1 close watcher reads with a 1 KiB buffer.

- [ ] **Step 3: `RunLink`**

```csharp
using System.Net.WebSockets;
using System.Threading.Channels;

namespace Precept.Dashboard;

/// <summary>
/// The dashboard's side of one run connection once it is welcomed: the only thing that sends to it,
/// and the map from its stream ids to the sessions they show.
/// </summary>
internal sealed class RunLink(string run)
{
    private readonly Channel<DashboardMessage> _outgoing = Channel.CreateBounded<DashboardMessage>(
        new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });

    public string Run { get; } = run;

    /// <summary>Stream id to session, from the run's streamStarted and streamEnded. Read and written under the store's gate.</summary>
    public Dictionary<uint, (string TestId, string Session)> Streams { get; } = [];

    public void Send(DashboardMessage message) => _outgoing.Writer.TryWrite(message);

    public async Task SendLoopAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync(cancellationToken))
            {
                await WebSocketText.SendAsync(socket, DashboardProtocol.Serialize(message), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
        }
    }

    public void Complete() => _outgoing.Writer.TryComplete();
}
```

- [ ] **Step 4: `RunEndpoint`**

After the welcome is sent and the session opened (`var running = session!;`), create the link and start the sender:

```csharp
var link = new RunLink(running.Id);
hub.RunConnected(running.Id, link);
var sender = link.SendLoopAsync(socket, lifetime.Token);
```

Replace the receive loop with:

```csharp
while (await WebSocketText.ReceiveAnyAsync(socket, DashboardProtocol.MaxMessageBytes, lifetime.Token) is { } payload)
{
    if (!payload.IsText)
    {
        // Frames are not stored: a page opening later wants the next one, not a backlog.
        hub.ForwardFrame(link, payload.Bytes);
        continue;
    }

    var bytes = payload.Bytes;

    // Only what parses is stored: the page embeds it verbatim, so it must be JSON.
    if (DashboardProtocol.Deserialize(bytes) is not { } message)
    {
        continue;
    }

    lock (store.Gate)
    {
        switch (message)
        {
            case StreamStartedMessage started:
                link.Streams[started.StreamId] = (started.TestId, started.Session);
                break;
            case StreamEndedMessage ended:
                link.Streams.Remove(ended.StreamId);
                break;
        }

        if (store.Append(running, bytes, message is LogMessage))
        {
            hub.Broadcast(UiMessages.Session(running.View()));
        }

        hub.Broadcast(UiMessages.Message(running.Id, bytes));

        if (message is RunFinishedMessage)
        {
            store.Finish(running);
            hub.Broadcast(UiMessages.Session(running.View()));
        }
    }
}

// The run closed its side. Everything queued for it is abandoned — it is not listening any more —
// and the sender is stopped before the close is answered, because the close is a send too.
link.Complete();
await Task.WhenAny(sender, Task.Delay(CloseTimeout));
hub.RunDisconnected(running.Id, link);
await CloseGracefullyAsync(socket);
```

Declare `RunLink? link = null;` and `Task? sender = null;` above the `try`, next to `session`, and assign them inside it. In `finally`, when `link` is not null, call `link.Complete()` and `hub.RunDisconnected(link.Run, link)`. Both calls are safe to repeat. That way an exception or cancellation also unregisters the link.

- [ ] **Step 5: `UiMessages.Frame`**

```csharp
/// <summary>
/// A frame for the page: a little-endian length, a small JSON saying whose frame it is, then the
/// run's frame exactly as it arrived. The page needs no stream bookkeeping of its own.
/// </summary>
public static byte[] Frame(string run, string testId, string session, byte[] runFrame)
{
    var meta = JsonSerializer.SerializeToUtf8Bytes(new { run, testId, name = session }, DashboardProtocol.Json);
    var message = new byte[4 + meta.Length + runFrame.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(message, (uint)meta.Length);
    meta.CopyTo(message, 4);
    runFrame.CopyTo(message, 4 + meta.Length);
    return message;
}
```

Add `using System.Buffers.Binary;`.

- [ ] **Step 6: `UiHub`**

Add the fields, the run hooks and frame forwarding to the hub:

```csharp
public const int MaxCommandBytes = 4096;

private readonly WatchBoard _board = new();
private readonly Dictionary<string, RunLink> _runs = new(StringComparer.Ordinal);

/// <summary>A run is live: remember how to reach it, and tell it what the pages already watch in it.</summary>
public void RunConnected(string run, RunLink link)
{
    lock (store.Gate)
    {
        _runs[run] = link;
        foreach (var (key, mode) in _board.ForRun(run))
        {
            link.Send(new WatchMessage { TestId = key.TestId, Session = key.Session, Mode = mode });
        }
    }
}

public void RunDisconnected(string run, RunLink link)
{
    lock (store.Gate)
    {
        // A newer connection under the same run id owns the entry now.
        if (_runs.TryGetValue(run, out var current) && current == link)
        {
            _runs.Remove(run);
        }
    }
}

/// <summary>Sends a run's frame to the pages watching its session. A frame for an unknown stream is dropped.</summary>
public void ForwardFrame(RunLink link, byte[] frame)
{
    if (!DashboardFrameHeader.TryRead(frame, out var header))
    {
        return;
    }

    lock (store.Gate)
    {
        if (!link.Streams.TryGetValue(header.StreamId, out var target))
        {
            return;
        }

        var watchers = _board.Watchers(new WatchKey(link.Run, target.TestId, target.Session));
        if (watchers.Count == 0)
        {
            return;
        }

        var payload = UiMessages.Frame(link.Run, target.TestId, target.Session, frame);
        foreach (var id in watchers)
        {
            if (_clients.TryGetValue(id, out var client))
            {
                client.OfferFrame(link.Run, header.StreamId, payload);
            }
        }
    }
}

private void Apply(IReadOnlyList<WatchChange> changes)
{
    // Called with the gate held.
    foreach (var change in changes)
    {
        if (!_runs.TryGetValue(change.Key.Run, out var link))
        {
            continue;
        }

        link.Send(change.Mode is { } mode
            ? new WatchMessage { TestId = change.Key.TestId, Session = change.Key.Session, Mode = mode }
            : new UnwatchMessage { TestId = change.Key.TestId, Session = change.Key.Session });
    }
}

private void Command(Guid page, byte[] json)
{
    UiCommand? command;
    try
    {
        command = JsonSerializer.Deserialize<UiCommand>(json, DashboardProtocol.Json);
    }
    catch (JsonException)
    {
        return;
    }

    if (command is null)
    {
        return;
    }

    lock (store.Gate)
    {
        var key = new WatchKey(command.Run ?? "", command.TestId ?? "", command.Name ?? "");
        Apply(command.Kind switch
        {
            "watch" => _board.Set(page, key, command.Mode),
            "unwatch" => _board.Set(page, key, null),
            "unwatchAll" => _board.Clear(page),
            _ => [],
        });
    }
}

private sealed record UiCommand(string? Kind, string? Run, string? TestId, string? Name, string? Mode);
```

Also change these in `HandleAsync`:
- Construct the client with `new UiClient(socket, this)`.
- In the `finally`, after `_clients.TryRemove`, add `lock (store.Gate) { Apply(_board.Clear(client.Id)); }`.

Rewrite `UiClient`:

```csharp
private sealed class UiClient(WebSocket socket, UiHub hub)
{
    // Not SingleReader, although there is one reader: that variant cannot count, and Enqueue
    // reads Count to find a page that has fallen behind. It threw NotSupportedException inside
    // every broadcast, so a run that connected while a page was open never got past its hello.
    private readonly Channel<byte[]> _queue = Channel.CreateUnbounded<byte[]>();
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly Lock _framesGate = new();

    // One slot per stream: a page that reads slowly sees fewer frames, never older ones, and never
    // makes the dashboard hold more than one frame per stream for it.
    private readonly Dictionary<(string Run, uint Stream), byte[]> _frames = [];
    private readonly Queue<(string Run, uint Stream)> _frameOrder = new();
    private readonly CancellationTokenSource _abandon = new();
    private int _replayed;

    public Guid Id { get; } = Guid.NewGuid();

    public void Replay(byte[] payload)
    {
        _replayed++;
        _queue.Writer.TryWrite(payload);
        _wake.Writer.TryWrite(true);
    }

    public void Enqueue(byte[] payload)
    {
        // A page this far behind is closed rather than buffered without limit. It reconnects on
        // its own and is replayed from the store, which is cheaper than what it was about to read.
        if (_queue.Reader.Count > _replayed + MaxBacklog)
        {
            _abandon.Cancel();
            return;
        }

        _queue.Writer.TryWrite(payload);
        _wake.Writer.TryWrite(true);
    }

    public void OfferFrame(string run, uint stream, byte[] payload)
    {
        lock (_framesGate)
        {
            if (!_frames.ContainsKey((run, stream)))
            {
                _frameOrder.Enqueue((run, stream));
            }

            _frames[(run, stream)] = payload;
        }

        _wake.Writer.TryWrite(true);
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _abandon.Token);
        var reader = ReadCommandsAsync(linked);

        try
        {
            while (true)
            {
                if (_queue.Reader.TryRead(out var payload))
                {
                    await WebSocketText.SendAsync(socket, payload, linked.Token);
                    if (_replayed > 0)
                    {
                        _replayed--;
                    }

                    continue;
                }

                if (TryTakeFrame(out var frame))
                {
                    await WebSocketText.SendBinaryAsync(socket, frame, linked.Token);
                    continue;
                }

                await _wake.Reader.WaitToReadAsync(linked.Token);
                _wake.Reader.TryRead(out _);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ChannelClosedException)
        {
            // The page closed, fell behind, or the dashboard is stopping.
        }
        finally
        {
            await linked.CancelAsync();
            await reader;
        }
    }

    private bool TryTakeFrame([NotNullWhen(true)] out byte[]? frame)
    {
        lock (_framesGate)
        {
            while (_frameOrder.TryDequeue(out var key))
            {
                if (_frames.Remove(key, out frame))
                {
                    return true;
                }
            }
        }

        frame = null;
        return false;
    }

    // The page's watch commands, and the only way to learn the page closed. Anything over
    // MaxCommandBytes, or binary, is a broken page: it is closed and reconnects.
    private async Task ReadCommandsAsync(CancellationTokenSource linked)
    {
        try
        {
            while (await WebSocketText.ReceiveAsync(socket, MaxCommandBytes, linked.Token) is { } command)
            {
                hub.Command(Id, command);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
        }
        finally
        {
            await linked.CancelAsync();
        }
    }
}
```

Add the usings `System.Diagnostics.CodeAnalysis` and `System.Text.Json`. Make `Command` reachable from the nested class: it is `private`, and nested types can call private members of their container.

- [ ] **Step 7: Run to verify they pass**

Run: `dotnet run --project tests/Precept.Tests -- --precept-filter "class:*Dashboard*"`
Expected: all pass, the phase-1 `DashboardServerTests` included.

- [ ] **Step 8: Commit**

```bash
git add src/Precept.Dashboard tests/Precept.Tests/DashboardLiveViewServerTests.cs
git commit -m "feat: dashboard routes page watches to runs and their frames back to the pages"
```

---

### Task 7: The page shows thumbnails and a full view

**Files:**
- Modify: `src/Precept.Dashboard/wwwroot/app.js`
- Modify: `src/Precept.Dashboard/wwwroot/app.css`

**Interfaces:**
- Consumes:
  - the page commands and the binary frame format from Task 6;
  - `streamEnded`, `liveSessionAttached` (with `kind`), `liveSessionDetached`, and the snapshot's `sessions`.

**Behaviour:**
- **Thumbnails.** For the selected run only, every running test that has a live session shows a thumbnail. The thumbnail shows its default session, or its first session when it has no default one.
- **Full view.** In the detail pane, a running test with live sessions shows a full view above its log. When the test has more than one session, there is one tab per session.
- **When the page is hidden.** Watching happens only while the page is visible. Hiding it sends `unwatchAll`, and showing it again sends the watches again.
- **Sending watches.** The page works out the set it wants after every render, sends only the differences, and forgets what it sent when the socket drops.
- **Frame updates.** A frame updates the matching `<img data-frame>` elements directly. It never bumps a test's `version`, so the detail pane is not rebuilt at 15 fps and the reader's text selection survives.
- **Object URLs.** A replaced frame's object URL is revoked. When a test finishes, its frames are revoked and forgotten.

- [ ] **Step 1: State and helpers** (in `app.js`)

1. Change `state` to include `selectedBrowser: null` and `frames: new Map()`. The frames map is keyed by `frameKey`, and each value is `{ streamId, seq, url }`.
2. In `test(...)`, create `browsers: new Map()` (name to kind) instead of `new Set()`.
3. Update `apply`:
   - `snapshot`: `for (const live of m.sessions || []) test(s, live.testId).browsers.set(live.session, live.kind);`
   - `liveSessionAttached`: `test(s, m.testId).browsers.set(m.session, m.kind);`
   - `liveSessionDetached`: `test(s, m.testId).browsers.delete(m.session);` (the version bump re-renders the detail pane)
   - `testFinished`: after the existing assignment, call `forgetFrames(sessionIdOf(s), m.testId)`. `apply` gets the run id as a new third parameter: change `onMessage` to call `apply(session(m.session), m.message, m.session)` and the signature to `apply(s, m, runId)`.
4. Add:

```js
// A string that names one browser session across runs; also the img's data-frame value.
function frameKey(runId, testId, name) { return JSON.stringify([runId, testId, name]); }

function forgetFrames(runId, testId) {
  for (const [key, frame] of state.frames) {
    const [r, t] = JSON.parse(key);
    if (r === runId && (testId === undefined || t === testId)) { URL.revokeObjectURL(frame.url); state.frames.delete(key); }
  }
}

// The session a thumbnail shows: the default one if the test has it, else the first it opened.
function thumbSession(t) { return t.browsers.has("") ? "" : t.browsers.keys().next().value; }

function selectedBrowser(t) {
  return state.selectedBrowser !== null && t.browsers.has(state.selectedBrowser) ? state.selectedBrowser : thumbSession(t);
}

function frameImg(cls, runId, testId, name) {
  const key = frameKey(runId, testId, name);
  const props = { class: cls, "data-frame": key, alt: "" };
  const frame = state.frames.get(key);
  if (frame) props.src = frame.url;
  return el("img", props);
}

const decoder = new TextDecoder();

function onFrame(buffer) {
  const view = new DataView(buffer);
  const metaLength = view.getUint32(0, true);
  const meta = JSON.parse(decoder.decode(new Uint8Array(buffer, 4, metaLength)));
  const at = 4 + metaLength;
  const streamId = view.getUint32(at, true);
  const seq = view.getUint32(at + 4, true);
  const key = frameKey(meta.run, meta.testId, meta.name);
  const previous = state.frames.get(key);
  // Older than what is shown: a frame that overtook it, or a stream that has since restarted.
  if (previous && previous.streamId === streamId && seq <= previous.seq) return;

  const url = URL.createObjectURL(new Blob([new Uint8Array(buffer, at + 20)], { type: "image/jpeg" }));
  state.frames.set(key, { streamId, seq, url });
  for (const img of document.querySelectorAll("img[data-frame]")) {
    if (img.dataset.frame === key) img.src = url;
  }
  if (previous) URL.revokeObjectURL(previous.url);
}
```

`sessionIdOf(s)` is not needed once `runId` is passed. Use `runId` directly in `testFinished`: `forgetFrames(runId, m.testId)`.

- [ ] **Step 2: Watches**

```js
let socket = null;
const sentWatches = new Map(); // frameKey -> mode

function desiredWatches() {
  const want = new Map();
  if (document.visibilityState !== "visible" || socket?.readyState !== WebSocket.OPEN) return want;
  const runId = state.selectedSession;
  const s = state.sessions.get(runId);
  if (!s) return want;
  for (const t of s.tests.values()) {
    if (t.state === "running" && t.browsers.size > 0) want.set(frameKey(runId, t.id, thumbSession(t)), "thumb");
  }
  const t = s.tests.get(state.selectedTest);
  if (t && t.state === "running" && t.browsers.size > 0) want.set(frameKey(runId, t.id, selectedBrowser(t)), "full");
  return want;
}

function syncWatches() {
  const want = desiredWatches();
  for (const [key, mode] of want) {
    if (sentWatches.get(key) === mode) continue;
    const [run, testId, name] = JSON.parse(key);
    socket.send(JSON.stringify({ kind: "watch", run, testId, name, mode }));
    sentWatches.set(key, mode);
  }
  for (const key of [...sentWatches.keys()]) {
    if (want.has(key)) continue;
    const [run, testId, name] = JSON.parse(key);
    if (socket?.readyState === WebSocket.OPEN) socket.send(JSON.stringify({ kind: "unwatch", run, testId, name }));
    sentWatches.delete(key);
  }
}

// A hidden tab watches nothing: every source in every run stops until it is shown again.
document.addEventListener("visibilitychange", () => {
  if (document.visibilityState !== "visible" && socket?.readyState === WebSocket.OPEN) {
    socket.send(JSON.stringify({ kind: "unwatchAll" }));
    sentWatches.clear();
  }
  queueRender();
});
```

In `queueRender`'s frame callback, call `syncWatches()` after `restoreFocus(focusedKey)`.

In `connect()`:
- Assign the module-level `socket` instead of a local `const socket`.
- Set `socket.binaryType = "arraybuffer"`.
- Use `socket.onmessage = e => (typeof e.data === "string" ? onMessage(e.data) : onFrame(e.data));`.
- In `onopen`, call `queueRender()` so the watches are sent.
- In `onclose`, call `sentWatches.clear()` and `forgetFrames` for every run before `state.sessions.clear()`. Clear everything with: `for (const f of state.frames.values()) URL.revokeObjectURL(f.url); state.frames.clear();`.

When a session is removed (the `removed` kind), call `forgetFrames(m.id)`.

- [ ] **Step 3: Thumbnails in the test list**

`row(t, showLastLine)` needs the run id. Change the calls to `row(t, true, state.selectedSession)` and the signature to `row(t, showLastLine, runId)`. Inside the button, after the last-line div:

```js
showLastLine && t.browsers.size > 0 ? frameImg("thumb", runId, t.id, thumbSession(t)) : null
```

- [ ] **Step 4: Full view in the detail pane**

Add these to `renderDetail`:

1. Put the selected browser into the version key so a tab switch rebuilds:
   `` const key = `${state.selectedSession}|${state.selectedTest}|${t?.version ?? "none"}|${state.selectedBrowser}`; ``
2. After the attempt line and before the failure block:

```js
if (t.state === "running" && t.browsers.size > 0) {
  const shown = selectedBrowser(t);
  nodes.push(el("h4", {}, "Browser"));
  if (t.browsers.size > 1) {
    nodes.push(el("div", { class: "tabs", role: "tablist" }, [...t.browsers.keys()].map(name =>
      el("button", { type: "button", role: "tab", "aria-selected": name === shown ? "true" : "false",
          class: name === shown ? "selected" : "", "data-key": `browser:${name}`,
          onclick: () => { state.selectedBrowser = name; queueRender(); } },
        name === "" ? "default" : name))));
  }
  nodes.push(frameImg("full", state.selectedSession, t.id, shown));
  nodes.push(el("p", { class: "faint small" }, "Live. Shows whatever the application shows, test credentials included."));
} else if (t.state === "running" && [...state.frames.keys()].some(k => { const [r, id] = JSON.parse(k); return r === state.selectedSession && id === t.id; })) {
  nodes.push(el("h4", {}, "Browser"));
  nodes.push(el("p", { class: "faint" }, "The browser session ended."));
}
```

3. When a different test is selected (the test row `onclick`), also set `state.selectedBrowser = null`.

- [ ] **Step 5: CSS** (append to `app.css`)

```css
.thumb { display: block; width: 176px; aspect-ratio: 16 / 10; object-fit: contain; margin-top: 6px; border-radius: 6px; background: var(--bg-code); border: 1px solid var(--line); }
.full { display: block; width: 100%; max-height: 70vh; object-fit: contain; border-radius: 8px; background: var(--bg-code); border: 1px solid var(--line); }
.tabs { display: flex; gap: 6px; margin: 4px 0 8px; flex-wrap: wrap; }
.tabs .selected { border-color: var(--brand); color: var(--text); }
.small { font-size: 12px; }
```

An `<img>` with no `src` must not show a broken-image icon. The `alt=""` plus the background makes it an empty box, so nothing more is needed.

- [ ] **Step 6: Check it by hand in the browser pane**

1. `dotnet build Precept.slnx`.
2. Start the dashboard: `dotnet run --project src/Precept.Dashboard -- --no-browser --port 5391`. Run it in the background and note the pid.
3. Open `http://127.0.0.1:5391` in the browser pane.
4. Run the sample: `dotnet run --project samples/Precept.Sample.Tests`. Its web scenarios need Chromium; the first launch installs it.
5. Check each of these, with a screenshot where it helps:
   - (a) Running web scenarios show a thumbnail that updates about once a second.
   - (b) Clicking a running web scenario shows a full view that updates smoothly.
   - (c) A test with two named sessions shows tabs, and switching tabs switches the stream.
   - (d) When the scenario finishes, the full view is gone and the log is shown.
   - (e) `read_console_messages` shows no errors.
   - (f) Hiding the tab or opening a new tab stops the frames. Check with `read_network_requests`, or by pausing and watching the dashboard.
   - (g) In dark mode (`resize_window` `colorScheme: "dark"`) the images sit on the code background and nothing is unreadable.
6. Stop the dashboard with `kill <pid>`, and check that `~/.precept/dashboard.json` is gone.

If a sample scenario finishes too fast to watch, temporarily raise `slowMo` or add a `Task.Delay` in a local copy. Do not commit that.

- [ ] **Step 7: Commit**

```bash
git add src/Precept.Dashboard/wwwroot
git commit -m "feat: dashboard page shows live thumbnails and a full browser view"
```

---

### Task 8: The acceptance benchmark

**Files:**
- Create: `eng/dashboard-benchmark/Benchmark.Tests/Benchmark.Tests.csproj`
- Create: `eng/dashboard-benchmark/Benchmark.Tests/BenchmarkStartup.cs`
- Create: `eng/dashboard-benchmark/Benchmark.Tests/Browsing.cs`
- Create: `eng/dashboard-benchmark/Benchmark.Tests/precept.json`
- Create: `eng/dashboard-benchmark/Viewer/Viewer.csproj`
- Create: `eng/dashboard-benchmark/Viewer/Program.cs`
- Create: `eng/dashboard-benchmark.sh`

**Interfaces:**
- Consumes: the whole feature, through the real runner and the real tool.
- Produces: a script that prints the median wall time for each condition, the slowdown against the baseline, and PASS or FAIL against the spec's limits. It is not run on CI, and neither project is added to `Precept.slnx`.

The spec's conditions and limits:
- Dashboard not running: ≤ 1% slower.
- Dashboard running, no page: ≤ 2%.
- Thumbnail grid visible and one test in full view: ≤ 5%.

Each is compared with `Dashboard:Enabled: false`, and each condition runs five times.

- [ ] **Step 1: The benchmark suite**

`Benchmark.Tests.csproj`. Copy the shape of `samples/Precept.Sample.Tests/Precept.Sample.Tests.csproj` without anything Reqnroll, and without the environment `PropertyGroup` and its `RuntimeHostConfigurationOption`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <IsPackable>false</IsPackable>
    <GenerateDocumentationFile>false</GenerateDocumentationFile>
  </PropertyGroup>

  <ItemGroup>
    <None Update="precept*.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="../../../src/Precept.Core/Precept.Core.csproj" />
    <ProjectReference Include="../../../src/Precept.TestPlatform/Precept.TestPlatform.csproj" />
    <ProjectReference Include="../../../src/Precept.Web/Precept.Web.csproj" />
  </ItemGroup>

  <!-- Written out because a ProjectReference does not flow the package's build/ props. -->
  <ItemGroup>
    <TestingPlatformBuilderHook Include="0F3A6C24-9C21-4E7B-9E1E-2A0D3C7B5A11">
      <DisplayName>Precept</DisplayName>
      <TypeFullName>Precept.TestPlatform.TestingPlatformBuilderHook</TypeFullName>
    </TestingPlatformBuilderHook>
  </ItemGroup>

</Project>
```

`precept.json`:

```json
{
  "MaxParallelism": 8,
  "ParallelScope": "Test",
  "Reporting": { "Enabled": false },
  "Web": { "Headless": true, "Screenshot": "Never", "Trace": "Never", "Video": "Never" }
}
```

Check the three capture values against `PreceptCapture` in `src/Precept.Web` before committing. `Reporting:Enabled` is a real key, and turning it off keeps the reporters out of the timing.

`BenchmarkStartup.cs`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Precept.Web;

namespace Precept.DashboardBenchmark;

public sealed class BenchmarkStartup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings) => services.AddPreceptWeb();
}
```

`Browsing.cs`. Eight tests, each about 15 s of steady page activity, so a screencast always has something to encode:

```csharp
using Microsoft.Playwright;
using Precept.Web;

namespace Precept.DashboardBenchmark;

[TestSuite("Dashboard benchmark")]
public class Browsing
{
    // A page that changes every frame: the worst case for a screencast, which sends only on change.
    private const string Busy = """
        <body style="margin:0;font:32px sans-serif">
          <div id="box" style="width:200px;height:200px;background:#6667AB"></div>
          <input id="field"><ol id="list"></ol>
          <script>
            let t = 0;
            (function spin() { box.style.transform = `translateX(${(t++ % 600)}px) rotate(${t}deg)`; requestAnimationFrame(spin); })();
          </script>
        </body>
        """;

    private static async Task WorkAsync()
    {
        var page = await Browser.PageAsync();
        await page.SetContentAsync(Busy);
        for (var i = 0; i < 60; i++)
        {
            await page.FillAsync("#field", $"step {i}");
            await page.EvaluateAsync("n => { const li = document.createElement('li'); li.textContent = n; list.prepend(li); }", i);
            await page.WaitForTimeoutAsync(250);
        }
    }

    [Test] public Task One() => WorkAsync();
    [Test] public Task Two() => WorkAsync();
    [Test] public Task Three() => WorkAsync();
    [Test] public Task Four() => WorkAsync();
    [Test] public Task Five() => WorkAsync();
    [Test] public Task Six() => WorkAsync();
    [Test] public Task Seven() => WorkAsync();
    [Test] public Task Eight() => WorkAsync();
}
```

Check `Browser.PageAsync()` against `src/Precept.Web/Browser.cs`. It exists (`public static async Task<IPage> PageAsync(string? session = null)`).

- [ ] **Step 2: The viewer** (stands in for an open dashboard tab)

`Viewer.csproj`: a console app (`OutputType Exe`, `net10.0`) with no package references and no project references. It speaks the page protocol with plain `System.Net.WebSockets`, like a browser would.

`Program.cs`:

```csharp
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

// Plays an open dashboard tab: watches every live session as a thumbnail and the first one in full,
// the way the page does with a run selected and one test open. Runs until killed.
var port = int.Parse(args[0]);
using var socket = new ClientWebSocket();
socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{port}");
await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ui"), CancellationToken.None);

var buffer = new byte[1 << 20];
var frames = 0;
string? full = null;

while (socket.State == WebSocketState.Open)
{
    using var message = new MemoryStream();
    WebSocketReceiveResult result;
    do
    {
        result = await socket.ReceiveAsync(buffer, CancellationToken.None);
        message.Write(buffer, 0, result.Count);
    }
    while (!result.EndOfMessage);

    if (result.MessageType == WebSocketMessageType.Binary)
    {
        if (++frames % 100 == 0)
        {
            Console.Error.WriteLine($"viewer: {frames} frames");
        }

        continue;
    }

    using var doc = JsonDocument.Parse(message.ToArray());
    var root = doc.RootElement;
    if (root.GetProperty("kind").GetString() != "message" || root.GetProperty("message").GetProperty("type").GetString() != "liveSessionAttached")
    {
        continue;
    }

    var run = root.GetProperty("session").GetString();
    var inner = root.GetProperty("message");
    var testId = inner.GetProperty("testId").GetString();
    var name = inner.GetProperty("session").GetString();
    var mode = full is null || full == testId ? "full" : "thumb";
    full ??= testId;

    // The page asks for a thumbnail of every running session; the open test's session goes full.
    var command = JsonSerializer.Serialize(new { kind = "watch", run, testId, name, mode });
    await socket.SendAsync(Encoding.UTF8.GetBytes(command), WebSocketMessageType.Text, true, CancellationToken.None);
}
```

- [ ] **Step 3: The script** (`eng/dashboard-benchmark.sh`, `chmod +x`)

```bash
#!/usr/bin/env bash
# The dashboard's acceptance check (spec: Performance requirements). Not on CI: timing on shared
# agents is noise. Runs the 8-browser suite five times per condition and compares medians against
# the dashboard switched off.
set -euo pipefail
cd "$(dirname "$0")/.."

RUNS="${RUNS:-5}"
PORT="${PORT:-5399}"
root="eng/dashboard-benchmark"
work="$(mktemp -d)"
export PRECEPT_DASHBOARD_FILE="$work/dashboard.json"

dotnet build "$root/Benchmark.Tests/Benchmark.Tests.csproj" -c Release -v q -nologo
dotnet build "$root/Viewer/Viewer.csproj" -c Release -v q -nologo
dotnet build src/Precept.Dashboard/Precept.Dashboard.csproj -c Release -v q -nologo
suite="$root/Benchmark.Tests/bin/Release/net10.0/Benchmark.Tests"
viewer="$root/Viewer/bin/Release/net10.0/Viewer"
# The apphost is named after the assembly, not the tool command, so run the dll.
dashboard=(dotnet src/Precept.Dashboard/bin/Release/net10.0/Precept.Dashboard.dll)

# One untimed run: installs the browser if needed and warms the disk cache.
PRECEPT_DASHBOARD__ENABLED=false "$suite" >/dev/null || true

now() { python3 -c 'import time; print(time.time())'; }

# time_runs <label> -> prints the median seconds of RUNS runs
time_runs() {
  local times=()
  for _ in $(seq "$RUNS"); do
    local start end
    start=$(now)
    "$suite" >/dev/null
    end=$(now)
    times+=("$(python3 -c "print($end - $start)")")
  done
  printf '%s\n' "${times[@]}" | sort -n | sed -n "$(( (RUNS + 1) / 2 ))p"
}

pids=()
cleanup() { for p in "${pids[@]:-}"; do kill "$p" 2>/dev/null || true; done; rm -rf "$work"; }
trap cleanup EXIT

echo "baseline: dashboard switched off"
base=$(PRECEPT_DASHBOARD__ENABLED=false time_runs)

echo "condition 1: dashboard not running"
idle=$(time_runs)

echo "condition 2: dashboard running, no page"
"${dashboard[@]}" --no-browser --port "$PORT" >/dev/null & pids+=($!)
sleep 2
open_=$(time_runs)

echo "condition 3: thumbnails and one full view"
"$viewer" "$PORT" 2>"$work/viewer.log" & pids+=($!)
sleep 1
watched=$(time_runs)

report() { # label median limit%
  python3 - "$1" "$2" "$base" "$3" <<'EOF'
import sys
label, median, base, limit = sys.argv[1], float(sys.argv[2]), float(sys.argv[3]), float(sys.argv[4])
slow = (median / base - 1) * 100
print(f"{label:<40} {median:7.2f}s  {slow:+6.2f}%  (limit {limit:.0f}%)  {'PASS' if slow <= limit else 'FAIL'}")
EOF
}

echo
printf '%-40s %7.2fs\n' "switched off (baseline)" "$base"
report "not running" "$idle" 1
report "running, no page" "$open_" 2
report "thumbnails + one full view" "$watched" 5
echo "viewer: $(tail -n 1 "$work/viewer.log" 2>/dev/null || echo 'no frames reported')"
```

- [ ] **Step 4: Run it once**

Run: `eng/dashboard-benchmark.sh`
Expected: four timing lines and three PASS or FAIL verdicts. The viewer's last line should report frames. If it reports none, condition 3 measured nothing, and that is a bug to fix before the numbers mean anything.

Record the output in the task report. A FAIL is reported, not hidden. If condition 3 misses its 5%, try these in order: check that the thumbnails really run at 1 fps (count frames in the viewer), then that frames are acked only after sending. Say which one was the cause.

- [ ] **Step 5: Commit**

```bash
git add eng/dashboard-benchmark eng/dashboard-benchmark.sh
git commit -m "test: dashboard performance acceptance benchmark"
```

---

### Task 9: Documentation

**Files:**
- Modify: `docs/site/dashboard.md`
- Modify: `docs/packages/Precept.Dashboard.md`
- Modify: `docs/superpowers/specs/2026-09-22-live-dashboard-design.md` (status line only)
- Modify: `.claude/CLAUDE.md` (the "dashboard feed is not a reporter" bullet)
- Modify: `.github/skills/precept-running/SKILL.md`
- Modify: `docs/site/web.md`, or whichever `docs/site` page documents `Precept.Web` sessions (`grep -l "BrowserSession\|Browser.StartAsync" docs/site/*.md`)

- [ ] **Step 1: `docs/site/dashboard.md`**

Keep the headings as they are.
- Rewrite the first paragraph: the page now shows the browsers too.
- Under **What you see**, add a bullet:

  > **Browsers.** A running test that drives Chromium shows a small live picture of its page. Open the test to watch it at full size. A test with several browser sessions gets a tab for each. Firefox and WebKit are not shown yet.

- Under **What it costs a run**, add:

  > **Watching:** frames only for the pages you are looking at. Thumbnails update once a second and the open test up to 15 times a second. A hidden or closed tab stops every stream.
  >
  > Nothing is recorded. For a lasting record use the Web module's trace and video settings.

- Under **Security**, change the last paragraph to:

  > The page shows whatever your tests log, and whatever the application under test shows on screen, including any test credentials it displays.

- Add a row to **When a run does not appear**:

  > | A running test has no picture | The test is not using Chromium, the session was opened outside a test, or the dashboard tab is hidden. |

- Use short, plain sentences, and no em-dash chains.

- [ ] **Step 2: The Web module's page**

Add one sentence where browser sessions are described, linking to the dashboard page's `#what-you-see` anchor: "While [the dashboard](dashboard.md#what-you-see) is open, you can watch any running Chromium session live, headless ones included."

- [ ] **Step 3: The package README** (`docs/packages/Precept.Dashboard.md`)

Change its one-line description to mention the live browser view. Keep all behaviour detail on the site page. Links use the full site address, like the existing links in that file.

- [ ] **Step 4: Spec status line**

Change it to: `Status: Phases 1 (tool and events) and 2 (Chromium live view) built; phases 3–4 not yet built. Date: 2026-09-23.`

- [ ] **Step 5: `.claude/CLAUDE.md`**

Append this to the "dashboard feed is not a reporter" bullet:

> Frames go the other way from events: a page tells the dashboard what it watches, `WatchBoard` merges every page's watches into one mode per session, and the run's `LiveViewRegistry` starts an `IPreceptFrameSource` only on a `watch`. Both hops keep one latest-frame slot per stream and send events before frames. A source awaits `onFrame`, which completes only once the frame has left the slot *and* the mode's interval has passed; the Chromium source acknowledges the screencast frame after that, so Chrome never encodes faster than frames can be shipped. Once a run's connection starts its receive loop, only that loop may read the socket: `CompleteAsync` sends the close frame and lets the loop read the reply, because a second reader throws and cancelling a receive aborts the socket.

- [ ] **Step 6: The `precept-running` skill**

Add one sentence to its dashboard section: running Chromium pages can be watched live from the dashboard, and nothing about the test project changes.

- [ ] **Step 7: Build the docs and check links**

Run: `dotnet run --project eng/DocsBuilder`
Expected: build succeeds (a broken anchor fails it).

- [ ] **Step 8: Commit**

```bash
git add docs .claude/CLAUDE.md .github/skills/precept-running/SKILL.md
git commit -m "docs: dashboard live browser view"
```

---

## Finishing

After Task 9:
1. Full suite: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`.
2. `eng/schema.sh --check`, `eng/set-version.sh --check`, `eng/release-notes.sh --check`. No settings changed, so each should be clean.
3. `eng/verify-packages.sh`. It installs the tool and runs `--version`.
4. `git push -u origin feat/dashboard-live-view`. Do not open a PR.
