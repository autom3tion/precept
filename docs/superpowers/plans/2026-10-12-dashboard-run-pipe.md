# Run Pipe Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A run can listen on a per-user pipe, and the dashboard can find a run from its record, connect to that pipe, and show the run, all proven by tests while the existing dial-in keeps working.

**Architecture:** The conversation between a run and the dashboard keeps its messages and its roles: the run says `hello`, the dashboard answers `welcome` or `rejected`. Only who connects changes. A small length-prefixed framing carries those messages over a byte stream. On the run side `RunPipe` listens and hands a connected client over as the `IDashboardTransport` the feed already speaks. On the dashboard side the body of `RunEndpoint` moves into `RunConversation`, written against an `IRunChannel` that a WebSocket or a pipe can both be, and a new `RunWatcher` scans `PreceptRuns` folders, follows runs in progress and shows finished or crashed ones from their record.

**Tech Stack:** .NET 10, System.IO.Pipes (`NamedPipeServerStream`, `NamedPipeClientStream`, `PipeOptions.CurrentUserOnly`), System.Text.Json, ASP.NET Core (existing).

**Spec:** `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md`. Read section 9's findings before Task 3: they set the pipe's name and the connect rules.

**This is plan 2 of 4 for that spec.** The pipe work was one plan in the first split and is two now, because flipping real runs over to the pipe rewrites the feed's connection handling and most dashboard server tests, and is easier to write once this plan's code exists.

| Plan | Covers | State |
|---|---|---|
| 1. Run record | The record, the option renames, the macOS spike | Done |
| 2. This one | Framing, the run's listener, the dashboard's channel, conversation and watcher. Additive. | Now |
| 3. The switch | The feed listens instead of dialling; the launcher matches by process id; `/runs`, the token, `Dashboard:Enabled`, `PRECEPT_DASHBOARD_LAUNCH` and "learned from a run" are removed | After plan 2 |
| 4. History | The run store, the Runs tab, the full rewrite of `docs/site/dashboard.md` | After plan 3 |

After this plan no real run opens a pipe yet. Real runs still dial in, and the dashboard still works exactly as before. The new path is exercised by tests that drive a run's side by hand.

## Global Constraints

- The pipe's name is `precept-` followed by 16 lowercase hexadecimal characters. Never derive it from the run id: a 32-character id overflows the 104-character socket path limit on macOS (spec section 9, finding 1).
- The pipe is opened with `PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly`. The dashboard's client uses the same options.
- A listener that cannot be opened costs the run one warning, never a failure.
- The dashboard checks the record's process id before connecting, and connects with a timeout of one second: a connect to a dead run does not fail by itself (finding 2).
- Protocol: the messages in `src/Precept.Core/Dashboard/DashboardMessages.cs` are unchanged. `DashboardProtocol.Version` stays 1. `DashboardProtocol.MaxMessageBytes` bounds every frame.
- Nothing is removed in this plan: `/runs`, `RunEndpoint`, `DashboardLocator`, the token and `Dashboard:Enabled` all stay and keep working.
- No new package. No new setting.
- The framework's own tests use `Check` from `tests/Precept.Tests/Assert.cs`, never Precept's assertions.
- Comments explain why. `TreatWarningsAsErrors` is on, and a partly documented method fails the build (CS1573): document every parameter or none.
- Run a subset of the suite with `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.Name"`. This app does not register `--treenode-filter`.
- Do not bump `VersionPrefix`. Commit messages follow Conventional Commits.

Three places where this plan does less than the spec says, each picked up by a later plan:

- **The watcher polls every two seconds and uses no file notifications.** The spec describes notifications with the rescan as a safety net. The rescan alone gives the behaviour the spec promises; notifications are an optimisation that can be added without changing anything else.
- **A project card's "latest run" is updated only by a run that ends while the dashboard is open.** Records of runs that ended earlier are shown as runs but do not rewrite the card. Plan 4's store replaces that summary altogether.
- **A record in a newer format is skipped silently**, not listed as "written by a newer Precept". Plan 4 adds the listing.

## Review Focus

1. **Garbage or an oversized frame arrives on the pipe.** Expected: the read ends as a closed connection; nothing throws out of the reader. Pinned in Task 2, `AnOversizedFrameEndsTheStream` and `AnUnknownKindEndsTheStream`.
2. **The run closes its end straight after its last message.** Expected: the message still arrives. Pinned in Task 3, `WhatWasSentBeforeClosingStillArrives` (on Windows this depends on the drain that Task 1 probes).
3. **A record says "running" but its process is gone, or its pipe never answers.** Expected: the run is shown as ended without finishing, or left alone, within one connect timeout and with no hang. Pinned in Task 5, `ADeadRunIsShownAsEndedWithoutFinishing` and `APipeNobodyAnswersCostsOneConnectTimeout`.
4. **A record names an artifact outside the run's artifact directory.** Expected: the dashboard never offers to serve it. Pinned in Task 5, `AnArtifactOutsideTheRunsFolderIsNotServed`.
5. **The dashboard stops while following a run.** Expected: its shutdown does not hang, and the run goes back to listening. Pinned in Task 5, `StoppingTheDashboardLetsTheRunBeFollowedAgain`.

---

## File Structure

| File | Responsibility |
|---|---|
| `src/Precept.Core/Dashboard/PipeFrames.cs` (new) | Length-prefixed frames over any `Stream`: text or binary, bounded in size. Shared by both ends. |
| `src/Precept.TestPlatform/Dashboard/IRunListener.cs` (new) | What the feed will ask of a listener: is a client waiting, hand it over. |
| `src/Precept.TestPlatform/Dashboard/RunPipe.cs` (new) | The run's pipe: opens it under a short random name, keeps one instance waiting, hands a connected client over as a transport. |
| `src/Precept.TestPlatform/Dashboard/PipeTransport.cs` (new) | `IDashboardTransport` over a pipe stream. |
| `src/Precept.Dashboard/IRunChannel.cs` (new) | The dashboard's view of a connection to a run, with its WebSocket and pipe implementations. |
| `src/Precept.Dashboard/RunConversation.cs` (new) | Handshake, storing, broadcasting, and the end of one run's connection. The body of today's `RunEndpoint`, over an `IRunChannel`. |
| `src/Precept.Dashboard/RunEndpoint.cs` (modify) | Shrinks to the HTTP checks and a call to `RunConversation`. |
| `src/Precept.Dashboard/RunLink.cs` (modify) | Sends over an `IRunChannel`. |
| `src/Precept.Dashboard/RecordSessions.cs` (new) | Turns a record's header and results into the `hello` and `testFinished` messages a session is made of. |
| `src/Precept.Dashboard/RunWatcher.cs` (new) | Scans run folders, follows runs in progress, shows finished and crashed ones from their record. |
| `src/Precept.Dashboard/DashboardServer.cs` (modify) | Creates and starts the watcher; exposes `Hub`, `Projects` and `Runs` to tests. |
| `src/Precept.Dashboard/Projects/ProjectCatalog.cs` (modify) | A `Listed` snapshot, so the watcher can derive run folders. |
| `tests/Precept.Tests/PipeFramesTests.cs`, `RunPipeTests.cs`, `RunConversationTests.cs`, `RunWatcherTests.cs` (new) | One per component. |
| `tests/Precept.Tests/DashboardFakes.cs` (modify) | `FakeRun`: a record on disk and a pipe, driven by hand. |

---

### Task 1: Probe the pipe on Windows and Linux (spike, throwaway)

This produces findings, not kept code. It does not block Tasks 2 to 5: do those first if the machines are not at hand, and say in the hand-off which cells are still "not run".

**Files:**
- Modify (outside the repository, not committed): the probe from plan 1, `<scratch>/pipe-probe/Program.cs`. If the scratch copy is gone, recreate it from Task 1 of `docs/superpowers/plans/2026-10-12-dashboard-run-record.md`.
- Modify: `docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md` (section 9, the findings table)

**Interfaces:**
- Consumes: nothing.
- Produces: filled Windows and Linux cells in the spec's findings table, and one new row about closing after the last message.

- [ ] **Step 1: Add a last-words check to the probe**

In `Program.cs`, replace the line `if (mode is "server" or "crash")` and everything down to the closing brace of that `if` block with:

```csharp
if (mode is "server" or "crash" or "last-words" or "last-words-drain")
{
    await using var server = new NamedPipeServerStream(
        name,
        PipeDirection.InOut,
        maxNumberOfServerInstances: 1,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    Console.WriteLine($"listening on {name} as {Environment.UserName}, temp {Path.GetTempPath()}");

    if (mode == "crash")
    {
        Environment.FailFast("crashed on purpose");
    }

    if (mode is "last-words" or "last-words-drain")
    {
        // Writes one line and closes at once, as a run does at its end.
        await server.WaitForConnectionAsync();
        var line = System.Text.Encoding.UTF8.GetBytes("the last words\n");
        await server.WriteAsync(line);
        await server.FlushAsync();
        if (mode == "last-words-drain" && OperatingSystem.IsWindows())
        {
            server.WaitForPipeDrain();
        }

        return;
    }

    while (true)
    {
        await server.WaitForConnectionAsync();
        Console.WriteLine("a client connected");
        await using (var writer = new StreamWriter(server, leaveOpen: true))
        {
            await writer.WriteLineAsync($"hello from {Environment.UserName}");
        }

        server.Disconnect();
    }
}
```

And replace the client part's `await client.ConnectAsync(2000);` with:

```csharp
    await client.ConnectAsync(2000);
    if (mode == "slow-client")
    {
        // Reads only after the server has closed, to see whether what it wrote survives.
        await Task.Delay(1500);
    }
```

Change the line that builds `options` so `slow-client` connects like `client`:

```csharp
var options = mode is "client" or "slow-client" ? PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly : PipeOptions.Asynchronous;
```

Run: `dotnet publish <scratch>/pipe-probe -c Release -o <scratch>/pipe-probe/out`
Expected: publishes without errors.

- [ ] **Step 2: Last words on this machine**

In one terminal: `dotnet <scratch>/pipe-probe/out/pipe-probe.dll last-words precept-probe-lw1`
In another: `dotnet <scratch>/pipe-probe/out/pipe-probe.dll slow-client precept-probe-lw1`
Expected on macOS: `CONNECTED as <you>: the last words`. Record what is printed.

- [ ] **Step 3: Linux, if Docker is available**

This needs the official .NET runtime image. Ask the person before pulling it. Then, with `<out>` the absolute path of the published `out` folder:

```bash
docker run --rm -v "<out>:/probe:ro" mcr.microsoft.com/dotnet/runtime:10.0 sh -c '
  useradd -m alice && useradd -m bob
  su alice -c "dotnet /probe/pipe-probe.dll server precept-probe-l1" &
  sleep 3
  echo "--- same account";  su alice -c "dotnet /probe/pipe-probe.dll client precept-probe-l1"
  echo "--- other account"; su bob   -c "dotnet /probe/pipe-probe.dll client-any precept-probe-l1"
  echo "--- socket file";   ls -la /tmp | grep CoreFxPipe
  echo "--- last words"
  su alice -c "dotnet /probe/pipe-probe.dll last-words precept-probe-l2" &
  sleep 3
  su alice -c "dotnet /probe/pipe-probe.dll slow-client precept-probe-l2"
'
```

Expected: `CONNECTED` for alice, `REFUSED` for bob, a `CoreFxPipe_precept-probe-l1` file in the shared `/tmp`, and `the last words` for the slow client. The "other account" line is the one the macOS run could not test: here the temp folder is shared, so only .NET's own check can refuse bob. If bob prints `CONNECTED`, stop and report it: the design's security rests on that refusal and the spec's fallback (a loopback port with a token in `run.json`) is then needed on Linux.

If Docker is not available, mark the Linux cells "not run" and say so.

- [ ] **Step 4: Windows (needs a person)**

Ask the person to run, on a Windows machine with the .NET 10 runtime, after copying the `out` folder there:

```powershell
dotnet out\pipe-probe.dll server precept-probe-w1
```

and in a second terminal:

```powershell
dotnet out\pipe-probe.dll client precept-probe-w1
dotnet out\pipe-probe.dll client precept-probe-w1
runas /user:OtherUser "cmd /k dotnet <full path>\out\pipe-probe.dll client-any precept-probe-w1"
dotnet out\pipe-probe.dll crash precept-probe-w2
dotnet out\pipe-probe.dll client precept-probe-w2
```

then the last-words pair, once without and once with the drain:

```powershell
dotnet out\pipe-probe.dll last-words precept-probe-w3        # terminal 1
dotnet out\pipe-probe.dll slow-client precept-probe-w3       # terminal 2
dotnet out\pipe-probe.dll last-words-drain precept-probe-w4  # terminal 1
dotnet out\pipe-probe.dll slow-client precept-probe-w4       # terminal 2
```

Expected: `CONNECTED` twice, `REFUSED` for the other user, `REFUSED` against the crashed server, and `the last words` at least for the drained pair. Whether the undrained pair loses the line is the finding.

- [ ] **Step 5: Write the findings into the spec**

In section 9's findings table, fill the Windows column from Step 4, add a Linux column from Step 3, and add this row:

```markdown
| What a run writes just before closing still arrives | <macOS result> | <Windows result, with and without the drain> | <Linux result> |
```

Rewrite the "Decision" line to say which systems are now confirmed. Leave "not run" in any cell whose step was not run; do not guess.

- [ ] **Step 6: Commit**

```bash
git add docs/superpowers/specs/2026-10-12-dashboard-connects-to-runs-design.md
git commit -m "docs: the run pipe probed on Windows and Linux"
```

---

### Task 2: Frames over a byte stream

**Files:**
- Create: `src/Precept.Core/Dashboard/PipeFrames.cs`
- Test: `tests/Precept.Tests/PipeFramesTests.cs`

**Interfaces:**
- Consumes: nothing.
- Produces, `internal` in namespace `Precept.Dashboard`:
  - `readonly record struct PipePayload(bool IsText, byte[] Bytes)`
  - `static class PipeFrames` with `const int HeaderSize = 5`, `Task WriteAsync(Stream stream, bool isText, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)`, `Task<PipePayload?> ReadAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)`

- [ ] **Step 1: Write the failing tests**

Create `tests/Precept.Tests/PipeFramesTests.cs`:

```csharp
using System.Text;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Pipe frames")]
[TestCategory("unit")]
public class PipeFramesTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<MemoryStream> Written(params (bool IsText, byte[] Bytes)[] frames)
    {
        var stream = new MemoryStream();
        foreach (var (isText, bytes) in frames)
        {
            await PipeFrames.WriteAsync(stream, isText, bytes, None);
        }

        stream.Position = 0;
        return stream;
    }

    [Test("A text frame written is the text frame read")]
    public async Task ATextFrameRoundTrips()
    {
        var stream = await Written((true, Encoding.UTF8.GetBytes("{\"type\":\"hello\"}")));

        var read = await PipeFrames.ReadAsync(stream, 1024, None);

        Check.True(read is { IsText: true }, "it is still text");
        Check.Equal("{\"type\":\"hello\"}", Encoding.UTF8.GetString(read!.Value.Bytes), "with the same bytes");
    }

    [Test("A binary frame keeps its bytes and is not mistaken for text")]
    public async Task ABinaryFrameRoundTrips()
    {
        byte[] jpeg = [0xFF, 0xD8, 0x00, 0x0A, 0xFF];
        var stream = await Written((false, jpeg));

        var read = await PipeFrames.ReadAsync(stream, 1024, None);

        Check.True(read is { IsText: false }, "a frame of a browser picture is binary");
        Check.Equal(Convert.ToHexString(jpeg), Convert.ToHexString(read!.Value.Bytes), "byte for byte, a newline byte included");
    }

    [Test("Frames written one after another are read one after another")]
    public async Task FramesKeepTheirBoundaries()
    {
        var stream = await Written((true, "one"u8.ToArray()), (false, [1, 2]), (true, []), (true, "four"u8.ToArray()));

        var first = await PipeFrames.ReadAsync(stream, 1024, None);
        var second = await PipeFrames.ReadAsync(stream, 1024, None);
        var third = await PipeFrames.ReadAsync(stream, 1024, None);
        var fourth = await PipeFrames.ReadAsync(stream, 1024, None);

        Check.Equal("one", Encoding.UTF8.GetString(first!.Value.Bytes), "the first");
        Check.Equal(2, second!.Value.Bytes.Length, "the second");
        Check.Equal(0, third!.Value.Bytes.Length, "an empty frame is a frame");
        Check.Equal("four", Encoding.UTF8.GetString(fourth!.Value.Bytes), "and the last");
    }

    [Test("The end of the stream reads as closed")]
    public async Task TheEndOfTheStreamIsClosed()
    {
        var stream = await Written((true, "one"u8.ToArray()));
        await PipeFrames.ReadAsync(stream, 1024, None);

        Check.True(await PipeFrames.ReadAsync(stream, 1024, None) is null, "nothing more is coming");
    }

    [Test("A stream that ends inside a frame reads as closed")]
    public async Task ACutFrameIsClosed()
    {
        var whole = (await Written((true, "a longer message"u8.ToArray()))).ToArray();
        var cutInHeader = new MemoryStream(whole[..3]);
        var cutInBody = new MemoryStream(whole[..(PipeFrames.HeaderSize + 4)]);

        Check.True(await PipeFrames.ReadAsync(cutInHeader, 1024, None) is null, "a peer that died mid-header");
        Check.True(await PipeFrames.ReadAsync(cutInBody, 1024, None) is null, "or mid-message");
    }

    [Test("A frame larger than the limit ends the stream instead of being read")]
    public async Task AnOversizedFrameEndsTheStream()
    {
        var stream = await Written((true, new byte[2048]));

        Check.True(await PipeFrames.ReadAsync(stream, 1024, None) is null, "a peer that sends this is broken, and is treated as gone");
    }

    [Test("A frame of an unknown kind, or with a negative length, ends the stream")]
    public async Task AnUnknownKindEndsTheStream()
    {
        byte[] unknownKind = [9, 1, 0, 0, 0, 65];
        byte[] negativeLength = [1, 0xFF, 0xFF, 0xFF, 0xFF];

        Check.True(await PipeFrames.ReadAsync(new MemoryStream(unknownKind), 1024, None) is null, "whatever wrote this does not speak the protocol");
        Check.True(await PipeFrames.ReadAsync(new MemoryStream(negativeLength), 1024, None) is null, "and neither does this");
    }

    [Test("A frame is one write, so two writers cannot interleave inside it")]
    public async Task AFrameIsOneWrite()
    {
        var stream = new CountingStream();

        await PipeFrames.WriteAsync(stream, true, "payload"u8.ToArray(), None);

        Check.Equal(1, stream.Writes, "header and payload leave together");
    }

    private sealed class CountingStream : MemoryStream
    {
        public int Writes { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes++;
            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `The name 'PipeFrames' does not exist in the current context`.

- [ ] **Step 3: Write the framing**

Create `src/Precept.Core/Dashboard/PipeFrames.cs`:

```csharp
using System.Buffers.Binary;

namespace Precept.Dashboard;

internal readonly record struct PipePayload(bool IsText, byte[] Bytes);

/// <summary>
/// Messages over a byte stream. A WebSocket marks where a message ends and whether it is text; a
/// pipe does neither, so each message goes out as one byte of kind, four of length, then the bytes.
/// </summary>
internal static class PipeFrames
{
    public const int HeaderSize = 5;

    private const byte Text = 1;
    private const byte Binary = 2;

    /// <summary>
    /// Writes one frame with a single call to the stream. A connection has one sender at a time by
    /// design, and one call is what keeps that true of the bytes as well.
    /// </summary>
    public static async Task WriteAsync(Stream stream, bool isText, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
    {
        var frame = new byte[HeaderSize + payload.Length];
        frame[0] = isText ? Text : Binary;
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(1), payload.Length);
        payload.CopyTo(frame.AsMemory(HeaderSize));

        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The next frame, or <see langword="null"/> when the stream has ended. A frame this side cannot
    /// accept, by its size or its kind, reads as the end too: whatever sent it is not a peer worth
    /// keeping, and the caller already knows what to do with a peer that is gone.
    /// </summary>
    public static async Task<PipePayload?> ReadAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        var header = new byte[HeaderSize];
        if (await stream.ReadAtLeastAsync(header, HeaderSize, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false) < HeaderSize)
        {
            return null;
        }

        var kind = header[0];
        var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
        if (kind is not (Text or Binary) || length < 0 || length > maxBytes)
        {
            return null;
        }

        var bytes = new byte[length];
        if (await stream.ReadAtLeastAsync(bytes, length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false) < length)
        {
            return null;
        }

        return new PipePayload(kind == Text, bytes);
    }
}
```

- [ ] **Step 4: Run the tests**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj && tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.PipeFramesTests"`
Expected: PASS, 8 tests.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Core/Dashboard/PipeFrames.cs tests/Precept.Tests/PipeFramesTests.cs
git commit -m "feat: frames for the run protocol over a byte stream"
```

---

### Task 3: The run's pipe

**Files:**
- Create: `src/Precept.TestPlatform/Dashboard/IRunListener.cs`
- Create: `src/Precept.TestPlatform/Dashboard/PipeTransport.cs`
- Create: `src/Precept.TestPlatform/Dashboard/RunPipe.cs`
- Test: `tests/Precept.Tests/RunPipeTests.cs`

**Interfaces:**
- Consumes: `PipeFrames`, `PipePayload` from Task 2; `IDashboardTransport` (`SendAsync`, `SendFrameAsync`, `ReceiveAsync`, `CloseAsync`, `DisposeAsync`), `DashboardProtocol.Serialize`, `DashboardProtocol.Deserialize`, `DashboardProtocol.MaxMessageBytes`.
- Produces, `internal` in namespace `Precept.TestPlatform.Dashboard`:
  - `interface IRunListener : IAsyncDisposable` with `Task Waiting { get; }` and `IDashboardTransport? TryTake()`
  - `sealed class PipeTransport(Stream stream) : IDashboardTransport`
  - `sealed class RunPipe : IRunListener` with `static RunPipe? TryOpen(out string? error)` and `string Name { get; }`

- [ ] **Step 1: Write the failing tests**

Create `tests/Precept.Tests/RunPipeTests.cs`:

```csharp
using System.IO.Pipes;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Run pipe")]
[TestCategory("unit")]
public class RunPipeTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    private static RunPipe Open() =>
        RunPipe.TryOpen(out var error) ?? throw new PreceptAssertionException($"the pipe could not be opened: {error}");

    private static async Task<NamedPipeClientStream> ConnectAsync(RunPipe pipe)
    {
        var client = new NamedPipeClientStream(".", pipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(Soon, None);
        return client;
    }

    private static async Task<IDashboardTransport> TakeAsync(RunPipe pipe)
    {
        await pipe.Waiting.WaitAsync(Soon);
        return pipe.TryTake() ?? throw new PreceptAssertionException("a connected client was not handed over");
    }

    [Test("A pipe's name is short enough to be a socket path on macOS")]
    public async Task TheNameIsShort()
    {
        await using var pipe = Open();

        Check.True(pipe.Name.StartsWith("precept-", StringComparison.Ordinal), "named for what it is");
        Check.Equal(24, pipe.Name.Length, "and sixteen characters of randomness, not a whole run id");
        Check.True(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + pipe.Name).Length <= 104, "which leaves the socket's path within what the system allows");
    }

    [Test("With nobody connected there is nothing to take")]
    public async Task NothingWaitingIsNothingTaken()
    {
        await using var pipe = Open();

        Check.False(pipe.Waiting.IsCompleted, "nobody is waiting");
        Check.True(pipe.TryTake() is null, "so there is nothing to hand over");
    }

    [Test("A client that connects is handed over once, and messages go both ways")]
    public async Task AClientIsHandedOverOnce()
    {
        await using var pipe = Open();
        await using var client = await ConnectAsync(pipe);

        await using var transport = await TakeAsync(pipe);
        Check.True(pipe.TryTake() is null, "one client is one hand-over");

        await transport.SendAsync(new HelloMessage { RunId = "run", Protocol = DashboardProtocol.Version }, None);
        var hello = await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None);
        Check.True(hello is { IsText: true }, "a message is a text frame");
        Check.True(DashboardProtocol.Deserialize(hello!.Value.Bytes) is HelloMessage { RunId: "run" }, "and the client reads what the run said");

        await PipeFrames.WriteAsync(client, true, DashboardProtocol.Serialize(new WelcomeMessage { Protocol = DashboardProtocol.Version }), None);
        Check.True(await transport.ReceiveAsync(None) is WelcomeMessage, "and the run reads the answer");
    }

    [Test("A browser frame goes out as binary")]
    public async Task AFrameIsBinary()
    {
        await using var pipe = Open();
        await using var client = await ConnectAsync(pipe);
        await using var transport = await TakeAsync(pipe);
        byte[] frame = [1, 2, 3, 0x0A, 5];

        await transport.SendFrameAsync(frame, None);
        var read = await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None);

        Check.True(read is { IsText: false }, "not a message");
        Check.Equal(Convert.ToHexString(frame), Convert.ToHexString(read!.Value.Bytes), "and unchanged");
    }

    [Test("Something on the pipe that is not a message reads as a message this side does not know")]
    public async Task ABinaryFrameFromTheDashboardIsIgnored()
    {
        await using var pipe = Open();
        await using var client = await ConnectAsync(pipe);
        await using var transport = await TakeAsync(pipe);

        await PipeFrames.WriteAsync(client, false, new byte[] { 1 }, None);
        await PipeFrames.WriteAsync(client, true, "{ not json"u8.ToArray(), None);

        Check.Equal(typeof(DashboardMessage), (await transport.ReceiveAsync(None))!.GetType(), "an unexpected binary frame is not the end of the conversation");
        Check.Equal(typeof(DashboardMessage), (await transport.ReceiveAsync(None))!.GetType(), "and neither is text that does not parse");
    }

    [Test("The dashboard closing its end reads as the end of the conversation")]
    public async Task ThePeerClosingIsTheEnd()
    {
        await using var pipe = Open();
        var client = await ConnectAsync(pipe);
        await using var transport = await TakeAsync(pipe);

        await client.DisposeAsync();

        Check.True(await transport.ReceiveAsync(None).WaitAsync(Soon) is null, "nothing more is coming");
    }

    [Test("What the run sent before it closed its end still arrives")]
    public async Task WhatWasSentBeforeClosingStillArrives()
    {
        await using var pipe = Open();
        await using var client = await ConnectAsync(pipe);
        var transport = await TakeAsync(pipe);

        await transport.SendAsync(new RunFinishedMessage { Passed = 3 }, None);
        await transport.CloseAsync(None);

        var last = await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None).WaitAsync(Soon);
        Check.True(last is not null && DashboardProtocol.Deserialize(last.Value.Bytes) is RunFinishedMessage { Passed: 3 }, "the run's end is not lost to its own close");
        Check.True(await PipeFrames.ReadAsync(client, DashboardProtocol.MaxMessageBytes, None).WaitAsync(Soon) is null, "and then the stream ends");
    }

    [Test("After one dashboard leaves, another can connect")]
    public async Task ASecondDashboardCanConnect()
    {
        await using var pipe = Open();
        var first = await ConnectAsync(pipe);
        var firstTransport = await TakeAsync(pipe);
        await first.DisposeAsync();
        await firstTransport.DisposeAsync();

        await using var second = await ConnectAsync(pipe);
        await using var secondTransport = await TakeAsync(pipe);

        await secondTransport.SendAsync(new HelloMessage { RunId = "again" }, None);
        var hello = await PipeFrames.ReadAsync(second, DashboardProtocol.MaxMessageBytes, None).WaitAsync(Soon);
        Check.True(hello is not null && DashboardProtocol.Deserialize(hello.Value.Bytes) is HelloMessage { RunId: "again" }, "a dashboard that restarts finds the run still listening");
    }

    [Test("A closed pipe answers nobody and leaves no socket file behind")]
    public async Task AClosedPipeIsGone()
    {
        var pipe = Open();
        var name = pipe.Name;

        await pipe.DisposeAsync();

        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Check.ThrowsAsync<TimeoutException>(() => client.ConnectAsync(TimeSpan.FromMilliseconds(300), None), "nothing is listening any more");
        if (!OperatingSystem.IsWindows())
        {
            Check.False(File.Exists(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + name)), "a run that ends cleanly clears up after itself");
        }
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `The name 'RunPipe' does not exist in the current context`.

- [ ] **Step 3: Write the listener interface**

Create `src/Precept.TestPlatform/Dashboard/IRunListener.cs`:

```csharp
namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// Where a tool reaches a run. The run never looks for anything: it holds this, and takes whoever
/// has connected when it next has a moment. An interface so the feed can be tested with no pipe.
/// </summary>
internal interface IRunListener : IAsyncDisposable
{
    /// <summary>Completes when <see cref="TryTake"/> has something to hand over.</summary>
    Task Waiting { get; }

    /// <summary>A client that has connected since the last call, or <see langword="null"/>.</summary>
    IDashboardTransport? TryTake();
}
```

- [ ] **Step 4: Write the transport**

Create `src/Precept.TestPlatform/Dashboard/PipeTransport.cs`:

```csharp
using System.IO.Pipes;
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>The run's end of a pipe a tool connected to, as the feed's transport.</summary>
internal sealed class PipeTransport(Stream stream) : IDashboardTransport
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(1);

    private int _disposed;

    public Task SendAsync(DashboardMessage message, CancellationToken cancellationToken)
    {
        var bytes = DashboardProtocol.Serialize(message);

        // The same safety net the socket had: better to drop one oversized message than to send what
        // the reader will take as a broken peer and hang up on.
        return bytes.Length > DashboardProtocol.MaxMessageBytes
            ? Task.CompletedTask
            : PipeFrames.WriteAsync(stream, isText: true, bytes, cancellationToken);
    }

    public Task SendFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
        frame.Length > DashboardProtocol.MaxMessageBytes
            ? Task.CompletedTask
            : PipeFrames.WriteAsync(stream, isText: false, frame, cancellationToken);

    public async Task<DashboardMessage?> ReceiveAsync(CancellationToken cancellationToken)
    {
        PipePayload? payload;
        try
        {
            payload = await PipeFrames.ReadAsync(stream, DashboardProtocol.MaxMessageBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The tool went away, or this end was closed under the reader. Both are the end.
            return null;
        }

        if (payload is not { } read)
        {
            return null;
        }

        // Not text, or not a message: something this side cannot read, which is the same as one it does not know.
        return read.IsText ? DashboardProtocol.Deserialize(read.Bytes) ?? new DashboardMessage() : new DashboardMessage();
    }

    /// <summary>
    /// A pipe has no close frame: the other end learns the conversation is over when the stream ends.
    /// So closing is disposing, and whoever is reading this end sees its read end with it.
    /// </summary>
    public async Task CloseAsync(CancellationToken cancellationToken) => await DisposeAsync().ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            // On Windows the bytes still in the pipe go when the server end closes, so the run's last
            // message would be lost to its own goodbye. A Unix socket keeps them for the reader.
            if (OperatingSystem.IsWindows() && stream is NamedPipeServerStream { IsConnected: true } pipe)
            {
                await Task.Run(pipe.WaitForPipeDrain).WaitAsync(DrainTimeout).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or InvalidOperationException)
        {
            // The tool stopped reading or is gone. The run's end waits no longer for it than this.
        }

        await stream.DisposeAsync().ConfigureAwait(false);
    }
}
```

- [ ] **Step 5: Write the pipe**

Create `src/Precept.TestPlatform/Dashboard/RunPipe.cs`:

```csharp
using System.IO.Pipes;
using System.Security.Cryptography;

namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// The pipe a run holds open so a tool on the same machine, under the same account, can follow it.
/// Idle until something connects: the run sends and captures nothing for a pipe nobody is on.
/// </summary>
/// <remarks>
/// The name is random and short, never the run id. .NET puts a pipe at
/// <c>&lt;temp&gt;/CoreFxPipe_&lt;name&gt;</c> on Unix, macOS allows 104 characters for that path
/// and its per-user temp folder already takes 49, so a 32-character id does not fit. The run's
/// record carries the name, which is how a tool finds it.
/// </remarks>
internal sealed class RunPipe : IRunListener
{
    private static readonly Task<NamedPipeServerStream?> Never = new TaskCompletionSource<NamedPipeServerStream?>().Task;

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private Task<NamedPipeServerStream?> _pending;
    private bool _closed;

    private RunPipe(string name, NamedPipeServerStream first)
    {
        Name = name;
        _pending = WaitAsync(first);
    }

    public string Name { get; }

    public Task Waiting
    {
        get
        {
            lock (_gate)
            {
                return _pending;
            }
        }
    }

    /// <summary>Opens a pipe, or returns <see langword="null"/> and says why. Never throws for the system refusing one.</summary>
    public static RunPipe? TryOpen(out string? error)
    {
        var name = "precept-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        try
        {
            error = null;
            return new RunPipe(name, Create(name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            error = ex.Message;
            return null;
        }
    }

    public IDashboardTransport? TryTake()
    {
        lock (_gate)
        {
            if (_closed || !_pending.IsCompletedSuccessfully || _pending.Result is not { } connected)
            {
                return null;
            }

            // Listening again at once, so a tool that restarts finds the run however this
            // conversation ends. If the system refuses another instance the run simply stops being
            // reachable; nothing waits on a task that would then never be worth waking for.
            try
            {
                _pending = WaitAsync(Create(Name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _pending = Never;
            }

            return new PipeTransport(connected);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task<NamedPipeServerStream?> pending;
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            pending = _pending;
        }

        await _stop.CancelAsync().ConfigureAwait(false);

        // Never is exactly that; anything else ends promptly once the wait is cancelled.
        if (pending != Never && await pending.ConfigureAwait(false) is { } unclaimed)
        {
            await unclaimed.DisposeAsync().ConfigureAwait(false);
        }

        _stop.Dispose();
    }

    // More than one instance may exist at a time: the one a tool is on, and the one waiting for the next.
    private static NamedPipeServerStream Create(string name) => new(
        name,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task<NamedPipeServerStream?> WaitAsync(NamedPipeServerStream server)
    {
        try
        {
            await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
            return server;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            await server.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }
}
```

- [ ] **Step 6: Run the tests**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj && tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunPipeTests"`
Expected: PASS, 9 tests.

If `AClosedPipeIsGone` fails only on its last check (the socket file is still there), .NET did not remove it. Then, in `RunPipe.DisposeAsync`, after `_stop.Dispose();`, delete it and record a ruling:

```csharp
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.Delete(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + Name));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left for the system's own clearing of the temp folder.
            }
        }
```

- [ ] **Step 7: Commit**

```bash
git add src/Precept.TestPlatform/Dashboard/IRunListener.cs src/Precept.TestPlatform/Dashboard/PipeTransport.cs src/Precept.TestPlatform/Dashboard/RunPipe.cs tests/Precept.Tests/RunPipeTests.cs
git commit -m "feat: a pipe a run can be reached on"
```

---

### Task 4: The dashboard talks to a run over any channel

**Files:**
- Create: `src/Precept.Dashboard/IRunChannel.cs`
- Create: `src/Precept.Dashboard/RunConversation.cs`
- Modify: `src/Precept.Dashboard/RunEndpoint.cs` (whole file)
- Modify: `src/Precept.Dashboard/RunLink.cs` (`SendLoopAsync`)
- Modify: `src/Precept.Dashboard/DashboardServer.cs` (constructor, two properties)
- Test: `tests/Precept.Tests/RunConversationTests.cs`

**Interfaces:**
- Consumes: `PipeFrames`, `PipePayload` (Task 2); `RunPipe`, `IDashboardTransport` (Task 3, tests only); `SessionStore`, `UiHub`, `ProjectsHub`, `UiMessages`, `WebSocketText`, `DashboardConnection.OpenAsync` (existing).
- Produces, `internal` in namespace `Precept.Dashboard`:
  - `interface IRunChannel : IAsyncDisposable` with `Task<PipePayload?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)`, `Task SendAsync(DashboardMessage message, CancellationToken cancellationToken)`, `Task CloseAsync()`
  - `sealed class WebSocketRunChannel(WebSocket socket) : IRunChannel`
  - `sealed class PipeRunChannel : IRunChannel` with `static Task<PipeRunChannel?> ConnectAsync(string pipeName, TimeSpan timeout, CancellationToken cancellationToken)`
  - `static class RunConversation` with `Task ServeAsync(IRunChannel channel, string? token, SessionStore store, UiHub hub, ProjectsHub projects, CancellationToken stopping, Func<IReadOnlyList<TestFinishedMessage>>? catchUp = null)`
  - `DashboardServer.Hub` (`UiHub`) and `DashboardServer.Projects` (`ProjectsHub`), internal, for tests and Task 5

- [ ] **Step 1: Write the failing tests**

Create `tests/Precept.Tests/RunConversationTests.cs`:

```csharp
using System.Text.Json;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Run conversation over a pipe")]
[TestCategory("unit")]
public class RunConversationTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(5);

    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-conversation").FullName, "dashboard.json");

    private static HelloMessage Hello(string runId, int protocol = DashboardProtocol.Version) =>
        new() { RunId = runId, Assembly = "Acme.Tests", Protocol = protocol };

    /// <summary>The dashboard connects to the pipe and serves it; the run's end is returned to be driven by hand.</summary>
    private static async Task<(IDashboardTransport Run, Task Served)> MeetAsync(
        DashboardServer server, RunPipe pipe, Func<IReadOnlyList<TestFinishedMessage>>? catchUp = null)
    {
        var channel = await PipeRunChannel.ConnectAsync(pipe.Name, Soon, None)
            ?? throw new PreceptAssertionException("the dashboard could not connect to the run's pipe");
        var served = Task.Run(async () =>
        {
            await using (channel)
            {
                await RunConversation.ServeAsync(channel, token: null, server.Store, server.Hub, server.Projects, None, catchUp);
            }
        });

        await pipe.Waiting.WaitAsync(Soon);
        return (pipe.TryTake() ?? throw new PreceptAssertionException("the run was not handed the dashboard"), served);
    }

    private static string Kinds(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return string.Join(",", server.Store.Sessions.Single(s => s.Id == runId).Messages
                .Select(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("type").GetString()));
        }
    }

    private static SessionStatus Status(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return server.Store.Sessions.Single(s => s.Id == runId).Status;
        }
    }

    [Test("A run reached over its pipe is welcomed, and what it sends is stored in order")]
    public async Task ARunOverAPipeIsWelcomed()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        var (run, served) = await MeetAsync(server, pipe);

        var handshake = await DashboardConnection.OpenAsync(run, Hello("piped"), Soon, None);
        Check.True(handshake.Connection is not null, "a run that needs no token is welcomed");

        var connection = handshake.Connection!;
        connection.Post(new TestStartingMessage { TestId = "a", DisplayName = "A", ClassName = "C" });
        connection.Post(new TestFinishedMessage { TestId = "a", DisplayName = "A", ClassName = "C", Outcome = PreceptOutcome.Passed });
        connection.Post(new RunFinishedMessage { Passed = 1 });
        await connection.CompleteAsync(Soon);
        await served.WaitAsync(Soon);

        Check.Equal("testStarting,testFinished,runFinished", Kinds(server, "piped"), "every message arrived, in order");
        Check.Equal(SessionStatus.Finished, Status(server, "piped"), "and the run is shown as finished");
    }

    [Test("A run that goes away without finishing is shown as no longer streaming")]
    public async Task ARunThatVanishesIsDisconnected()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        var (run, served) = await MeetAsync(server, pipe);
        var handshake = await DashboardConnection.OpenAsync(run, Hello("gone"), Soon, None);

        await handshake.Connection!.DisposeAsync();
        await served.WaitAsync(Soon);

        Check.Equal(SessionStatus.Disconnected, Status(server, "gone"), "its end of the pipe closed with no summary");
    }

    [Test("A run speaking another protocol is refused over the pipe, and shown with the reason")]
    public async Task AnotherProtocolIsRefused()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        var (run, served) = await MeetAsync(server, pipe);

        var handshake = await DashboardConnection.OpenAsync(run, Hello("newer", DashboardProtocol.Version + 1), Soon, None);
        await served.WaitAsync(Soon);

        Check.True(handshake.Connection is null, "no stream");
        Check.Equal("protocol", handshake.Rejection?.Reason, "the run is told why");
        Check.Equal(SessionStatus.Rejected, Status(server, "newer"), "and the page shows a refused run");
    }

    [Test("Results the run finished before the dashboard connected are shown first")]
    public async Task EarlierResultsAreCaughtUp()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        TestFinishedMessage[] earlier =
        [
            new() { TestId = "early", DisplayName = "Early", ClassName = "C", Outcome = PreceptOutcome.Failed, Messages = ["its log"] },
        ];
        var (run, served) = await MeetAsync(server, pipe, () => earlier);

        var handshake = await DashboardConnection.OpenAsync(run, Hello("late"), Soon, None);
        handshake.Connection!.Post(new RunFinishedMessage { Failed = 1 });
        await handshake.Connection.CompleteAsync(Soon);
        await served.WaitAsync(Soon);

        Check.Equal("testFinished,runFinished", Kinds(server, "late"), "the earlier result is there, before anything live");
        lock (server.Store.Gate)
        {
            var first = server.Store.Sessions.Single().Messages[0].Json;
            Check.Contains("its log", System.Text.Encoding.UTF8.GetString(first), "with its log");
        }
    }

    [Test("A watch the pages already hold is sent to the run as soon as it is welcomed")]
    public async Task WatchesReachTheRun()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var pipe = RunPipe.TryOpen(out _)!;
        using var page = await DashboardTestPage.OpenAsync(server);
        await WebSocketText.SendAsync(
            page,
            JsonSerializer.SerializeToUtf8Bytes(new { kind = "watch", run = "watched", testId = "a", name = "", mode = "full" }),
            None);
        await Task.Delay(200);

        var (run, served) = await MeetAsync(server, pipe);
        var handshake = await DashboardConnection.OpenAsync(run, Hello("watched"), Soon, None);
        var received = new TaskCompletionSource<DashboardMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        handshake.Connection!.StartReceiving(message => received.TrySetResult(message));

        Check.True(await received.Task.WaitAsync(Soon) is WatchMessage { TestId: "a", Mode: "full" }, "commands travel back down the same pipe");

        await handshake.Connection.CompleteAsync(Soon);
        await served.WaitAsync(Soon);
    }

    [Test("Connecting to a pipe nobody holds gives up within its timeout")]
    public async Task ConnectingToNothingGivesUp()
    {
        var started = DateTime.UtcNow;

        var channel = await PipeRunChannel.ConnectAsync("precept-0000000000000000", TimeSpan.FromMilliseconds(300), None);

        Check.True(channel is null, "there is no run there");
        Check.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3), "and finding that out is bounded");
    }
}
```

- [ ] **Step 2: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `The name 'PipeRunChannel' does not exist in the current context`.

- [ ] **Step 3: Write the channel and its two implementations**

Create `src/Precept.Dashboard/IRunChannel.cs`:

```csharp
using System.IO.Pipes;
using System.Net.WebSockets;

namespace Precept.Dashboard;

/// <summary>
/// A connection to one run, as the dashboard sees it: a socket the run dialled, or a pipe the
/// dashboard connected to. The conversation is the same over both.
/// </summary>
internal interface IRunChannel : IAsyncDisposable
{
    /// <summary>The next message or frame, or <see langword="null"/> once the run has closed its end.</summary>
    Task<PipePayload?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken);

    Task SendAsync(DashboardMessage message, CancellationToken cancellationToken);

    /// <summary>Ends the conversation from this side. Never throws: there may be nobody left to tell.</summary>
    Task CloseAsync();
}

internal sealed class WebSocketRunChannel(WebSocket socket) : IRunChannel
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

    public async Task<PipePayload?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken) =>
        await WebSocketText.ReceiveAnyAsync(socket, maxBytes, cancellationToken).ConfigureAwait(false) is { } payload
            ? new PipePayload(payload.IsText, payload.Bytes)
            : null;

    public Task SendAsync(DashboardMessage message, CancellationToken cancellationToken) =>
        WebSocketText.SendAsync(socket, DashboardProtocol.Serialize(message), cancellationToken);

    // A WebSocket close is a handshake, not a hang-up: this side must answer before the socket is
    // disposed, or the peer sees a reset that can discard what it sent and had not seen acknowledged.
    public async Task CloseAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(CloseTimeout);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or TimeoutException)
        {
        }
    }

    // The request that accepted the socket owns it.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class PipeRunChannel : IRunChannel
{
    private readonly NamedPipeClientStream _pipe;
    private int _disposed;

    private PipeRunChannel(NamedPipeClientStream pipe) => _pipe = pipe;

    /// <summary>
    /// Connects to a run's pipe, or returns <see langword="null"/>. The timeout is the only thing that
    /// ends a connect to a run that has died: the system keeps the attempt waiting, it does not refuse it.
    /// </summary>
    public static async Task<PipeRunChannel?> ConnectAsync(string pipeName, TimeSpan timeout, CancellationToken cancellationToken)
    {
        NamedPipeClientStream? pipe = null;
        try
        {
            pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout, cancellationToken).ConfigureAwait(false);
            return new PipeRunChannel(pipe);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            return null;
        }
    }

    public async Task<PipePayload?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)
    {
        try
        {
            return await PipeFrames.ReadAsync(_pipe, maxBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return null;
        }
    }

    public Task SendAsync(DashboardMessage message, CancellationToken cancellationToken) =>
        PipeFrames.WriteAsync(_pipe, isText: true, DashboardProtocol.Serialize(message), cancellationToken);

    // A pipe has no goodbye of its own: the run reads the end of the stream.
    public async Task CloseAsync() => await DisposeAsync().ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await _pipe.DisposeAsync().ConfigureAwait(false);
        }
    }
}
```

- [ ] **Step 4: Move the conversation out of the endpoint**

Create `src/Precept.Dashboard/RunConversation.cs`. It is the body of `RunEndpoint.HandleAsync` from the hello onward, with the socket replaced by the channel, the token check made optional, and the catch-up added:

```csharp
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>
/// One run's connection, whoever opened it: the handshake, then every message it sends, stored and
/// broadcast, then how it ended.
/// </summary>
internal static class RunConversation
{
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

    /// <param name="channel">The connection. The caller owns it and disposes it.</param>
    /// <param name="token">What the run's hello must present, or null for a channel that needs none: a pipe only its owner can open.</param>
    /// <param name="store">Where the run's session is kept.</param>
    /// <param name="hub">The open pages.</param>
    /// <param name="projects">The catalog, told of the run and of its end.</param>
    /// <param name="stopping">The dashboard's own shutdown.</param>
    /// <param name="catchUp">
    /// The tests the run finished before this connection, read from its record. Applied once, to a
    /// session that is new: the run's own snapshot carries rows, not the logs and failures behind them.
    /// </param>
    public static async Task ServeAsync(
        IRunChannel channel,
        string? token,
        SessionStore store,
        UiHub hub,
        ProjectsHub projects,
        CancellationToken stopping,
        Func<IReadOnlyList<TestFinishedMessage>>? catchUp = null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping);

        HelloMessage hello;
        try
        {
            using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            helloTimeout.CancelAfter(HelloTimeout);

            var first = await channel.ReceiveAsync(DashboardProtocol.MaxMessageBytes, helloTimeout.Token).ConfigureAwait(false);
            if (first is not { IsText: true } payload || DashboardProtocol.Deserialize(payload.Bytes) is not HelloMessage received)
            {
                return;
            }

            hello = received;
        }
        catch (Exception ex) when (IsTheEnd(ex))
        {
            return;
        }

        if (token is not null && !TokenMatches(hello.Token, token))
        {
            await RejectAsync(channel, new RejectedMessage { Reason = "token", Protocol = DashboardProtocol.Version }, lifetime.Token).ConfigureAwait(false);
            return;
        }

        // Everything from the first Open on is guarded: a session left Running by an exception
        // would show a run that is not streaming as live until the dashboard stops.
        DashboardSession? session = null;
        long generation = 0;
        var detail = "The run stopped streaming before it finished.";
        RunLink? link = null;
        Task? sender = null;
        try
        {
            if (hello.Protocol != DashboardProtocol.Version)
            {
                var fix = hello.Protocol > DashboardProtocol.Version
                    ? "Update the tool: dotnet tool update --global Precept.Dashboard."
                    : "Update the project's Precept packages.";

                Open(store, hub, hello with { Token = "" }, SessionStatus.Rejected,
                    $"This run speaks dashboard protocol {hello.Protocol} and this dashboard speaks {DashboardProtocol.Version}. {fix}",
                    ref session, ref generation);
                await RejectAsync(channel, new RejectedMessage { Reason = "protocol", Protocol = DashboardProtocol.Version }, lifetime.Token).ConfigureAwait(false);
                return;
            }

            await channel.SendAsync(new WelcomeMessage { Protocol = DashboardProtocol.Version }, lifetime.Token).ConfigureAwait(false);
            Open(store, hub, hello with { Token = "" }, SessionStatus.Running, null, ref session, ref generation);
            var running = session!;

            // Only a session that is new: one being reconnected to already holds these results, and
            // storing them twice would show every test twice to a page that opens later.
            if (catchUp is not null && generation == 1)
            {
                var earlier = catchUp();
                lock (store.Gate)
                {
                    foreach (var finishedEarlier in earlier)
                    {
                        var bytes = DashboardProtocol.Serialize(finishedEarlier);
                        running.ArtifactPaths.UnionWith(finishedEarlier.Artifacts.Select(a => a.Path));
                        store.Append(running, bytes, isLog: false);
                        hub.Broadcast(UiMessages.Message(running.Id, bytes));
                    }
                }
            }

            // The catalog's own project, not the session's: a run that never opens a page still
            // teaches the dashboard where its project lives.
            projects.OnHello(hello);

            link = new RunLink(running.Id);
            hub.RunConnected(running.Id, link);
            sender = link.SendLoopAsync(channel, lifetime.Token);

            while (await channel.ReceiveAsync(DashboardProtocol.MaxMessageBytes, lifetime.Token).ConfigureAwait(false) is { } payload)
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
                        case TestFinishedMessage finishedTest:
                            // Whether or not the store keeps the message: a run trimmed later still has
                            // pages that showed this test live, and their rows must keep working.
                            running.ArtifactPaths.UnionWith(finishedTest.Artifacts.Select(a => a.Path));
                            break;
                    }

                    if (store.Append(running, bytes, message is LogMessage))
                    {
                        hub.Broadcast(UiMessages.Session(running.View()));
                    }

                    hub.Broadcast(UiMessages.Message(running.Id, bytes));

                    if (message is RunFinishedMessage finished)
                    {
                        store.Finish(running);
                        hub.Broadcast(UiMessages.Session(running.View()));
                        projects.OnRunFinished(hello, finished);
                    }
                }
            }

            // The run closed its side. Completing the link accepts nothing new but lets the sender
            // drain what is already queued, for up to CloseTimeout. The close comes only after that,
            // because on a socket the close is a send too and two concurrent sends are illegal.
            link.Complete();
            await Task.WhenAny(sender, Task.Delay(CloseTimeout)).ConfigureAwait(false);
            hub.RunDisconnected(running.Id, link);
            await channel.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTheEnd(ex))
        {
            // The run exited, crashed, or the dashboard is stopping.
        }
        catch (Exception ex)
        {
            detail = ex.Message;
        }
        finally
        {
            if (link is not null)
            {
                // Safe to repeat: an exception or cancellation reaches here after the normal path
                // already completed and unregistered the link, and each call is idempotent.
                link.Complete();
                hub.RunDisconnected(link.Run, link);
            }

            if (session is not null)
            {
                lock (store.Gate)
                {
                    // A newer connection under the same run id owns the session now; this one's
                    // end says nothing about whether the run is still streaming.
                    if (session.Generation == generation && session.Status == SessionStatus.Running)
                    {
                        session.Status = SessionStatus.Disconnected;
                        session.Detail = detail;
                        hub.Broadcast(UiMessages.Session(session.View()));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Opens the session and hands it back through <paramref name="opened"/> before broadcasting, so
    /// a broadcast that throws still leaves the caller holding the session it must close.
    /// </summary>
    private static void Open(
        SessionStore store, UiHub hub, HelloMessage hello, SessionStatus status, string? detail,
        ref DashboardSession? opened, ref long generation)
    {
        lock (store.Gate)
        {
            var evicted = new List<string>();
            opened = store.Open(hello, status, detail, evicted);
            generation = opened.Generation;

            foreach (var id in evicted)
            {
                hub.Broadcast(UiMessages.Removed(id));
            }

            hub.Broadcast(UiMessages.Session(opened.View()));
        }
    }

    private static bool IsTheEnd(Exception ex) =>
        ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException;

    private static bool TokenMatches(string presented, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));

    /// <summary>Says why, then closes: a refused run gets one message and nothing more.</summary>
    private static async Task RejectAsync(IRunChannel channel, DashboardMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await channel.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTheEnd(ex))
        {
        }

        await channel.CloseAsync().ConfigureAwait(false);
    }
}
```

Replace the whole of `src/Precept.Dashboard/RunEndpoint.cs` with:

```csharp
using Microsoft.AspNetCore.Http;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>A run that dialled in: the checks only a socket needs, then the conversation every run has.</summary>
internal static class RunEndpoint
{
    public static async Task HandleAsync(
        HttpContext context, string token, SessionStore store, UiHub hub, ProjectsHub projects, CancellationToken stopping)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // A run is never a browser page. Refusing anything that carries an Origin means a site open
        // in the same browser cannot even reach the token check.
        if (!string.IsNullOrEmpty(context.Request.Headers.Origin.ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        await RunConversation.ServeAsync(new WebSocketRunChannel(socket), token, store, hub, projects, stopping);
    }
}
```

In `src/Precept.Dashboard/RunLink.cs`, replace `SendLoopAsync` with a version that sends over the channel, and drop the now unused `using System.Net.WebSockets;` only if nothing else in the file needs it (the `catch` below still does):

```csharp
    public async Task SendLoopAsync(IRunChannel channel, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync(cancellationToken))
            {
                await channel.SendAsync(message, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
        {
        }
    }
```

- [ ] **Step 5: Let tests reach the hub and the projects**

In `src/Precept.Dashboard/DashboardServer.cs`:

Change the constructor's signature and body to take and keep the hub:

```csharp
    private DashboardServer(WebApplication app, DashboardAddress address, string addressFile, SessionStore store, UiHub hub, ProjectsHub projects, int viewerPort, CancellationTokenSource stopping)
    {
        _app = app;
        _stopping = stopping;
        ViewerPort = viewerPort;
        _projects = projects;
        _addressFile = addressFile;
        Address = address;
        Store = store;
        Hub = hub;
        OpenFile = BrowserOpenFile.PathBeside(addressFile);
    }
```

Add two properties after `Store`:

```csharp
    /// <summary>The open pages, for whatever serves a run's connection.</summary>
    internal UiHub Hub { get; }

    internal ProjectsHub Projects => _projects;
```

And pass the hub where the server is created, at the end of `StartAsync`:

```csharp
        return new DashboardServer(app, address, addressFile, store, hub, projects, viewerPort, shutdown);
```

- [ ] **Step 6: Run the new tests and the ones that guard the socket path**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj && tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunConversationTests"`
Expected: PASS, 6 tests.

If only `WatchesReachTheRun` fails because the page's watch was dropped for a run the dashboard had not met yet, the page hub validates the run id. Then move the page's `watch` command to after the handshake in that test, keep the same check, and record a ruling: the behaviour under test is that commands travel down the pipe, not when the page may send one.

Run: `tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.DashboardServerTests or class:*.DashboardLiveViewServerTests or class:*.DashboardProjectsServerTests or class:*.DashboardUxServerTests"`
Expected: PASS, the same counts as before this task. These all still dial `/runs`, so they prove the move changed nothing for a socket.

- [ ] **Step 7: Commit**

```bash
git add src/Precept.Dashboard/IRunChannel.cs src/Precept.Dashboard/RunConversation.cs src/Precept.Dashboard/RunEndpoint.cs src/Precept.Dashboard/RunLink.cs src/Precept.Dashboard/DashboardServer.cs tests/Precept.Tests/RunConversationTests.cs
git commit -m "feat: the dashboard's conversation with a run, over a socket or a pipe"
```

---

### Task 5: The dashboard finds runs from their records

**Files:**
- Create: `src/Precept.Dashboard/RecordSessions.cs`
- Create: `src/Precept.Dashboard/RunWatcher.cs`
- Modify: `src/Precept.Dashboard/Projects/ProjectCatalog.cs` (one property, after `Find`)
- Modify: `src/Precept.Dashboard/DashboardServer.cs` (create, start and expose the watcher)
- Modify: `tests/Precept.Tests/DashboardFakes.cs` (add `FakeRun`)
- Test: `tests/Precept.Tests/RunWatcherTests.cs`

**Interfaces:**
- Consumes: `RunRecord`, `RunRecordHeader`, `RunRecordResult`, `RunRecordState` (plan 1, `Precept.Core`); `PipeRunChannel.ConnectAsync`, `RunConversation.ServeAsync` (Task 4); `RunPipe` (Task 3, tests only); `DashboardAddressFile.IsProcessAlive(int)`; `SessionStore`, `UiHub`, `ProjectsHub.OnRunFinished(HelloMessage, RunFinishedMessage)`.
- Produces, `internal` in namespace `Precept.Dashboard`:
  - `static class RecordSessions` with `HelloMessage Hello(RunRecordHeader header)`, `TestFinishedMessage Finished(RunRecordResult result, RunRecordHeader header)`, `RunFinishedMessage Summary(RunRecordHeader header)`, `bool IsUnder(string path, string directory)`
  - `sealed class RunWatcher` with `void Watch(string root)`, `void Scan()`, `Task RunAsync()`, `static IEnumerable<string> RootsOf(ProjectView project)`, `const string EndedWithoutFinishing`
  - `ProjectCatalog.Listed` (`IReadOnlyList<ProjectView>`)
  - `DashboardServer.Runs` (`RunWatcher`)

- [ ] **Step 1: Add the hand-driven run to the test fakes**

In `tests/Precept.Tests/DashboardFakes.cs`, add `using Precept.Dashboard;` and `using Precept.TestPlatform.Dashboard;` at the top if they are not already there, and add this class at the end of the file:

```csharp
/// <summary>
/// A run as the dashboard meets one: a record in a runs folder and, usually, a pipe. Nothing in it
/// runs by itself; a test writes results and answers the dashboard by hand.
/// </summary>
internal sealed class FakeRun : IAsyncDisposable
{
    private FakeRun(string root, RunRecordHeader header, RunPipe? pipe)
    {
        Root = root;
        Header = header;
        Pipe = pipe;
        Folder = Path.Combine(root, header.RunId);
    }

    /// <summary>The runs folder, <c>PreceptRuns</c>: what the watcher is pointed at.</summary>
    public string Root { get; }

    public string Folder { get; }

    public RunRecordHeader Header { get; private set; }

    public RunPipe? Pipe { get; }

    public static FakeRun Create(string runId, bool withPipe = true, int? pid = null, string? root = null, string? pipeName = null)
    {
        root ??= Path.Combine(Directory.CreateTempSubdirectory("precept-fake-run").FullName, RunRecord.FolderName);
        var pipe = withPipe && pipeName is null
            ? RunPipe.TryOpen(out var error) ?? throw new PreceptAssertionException($"the pipe could not be opened: {error}")
            : null;

        var header = new RunRecordHeader
        {
            RunId = runId,
            Pid = pid ?? System.Environment.ProcessId,
            Pipe = pipeName ?? pipe?.Name,
            PreceptVersion = "1.2.3",
            Assembly = "Acme.Tests",
            Environment = "local",
            TestCount = 2,
            MaxParallelism = 4,
            StartTime = DateTimeOffset.UtcNow,
            ArtifactDirectory = Path.Combine(root, "..", "PreceptArtifacts"),
        };

        var run = new FakeRun(root, header, pipe);
        Directory.CreateDirectory(run.Folder);
        RunRecord.WriteHeader(run.Folder, header);
        return run;
    }

    public static RunRecordResult Result(string id, PreceptOutcome outcome = PreceptOutcome.Passed, params DashboardArtifact[] artifacts) => new()
    {
        TestId = id,
        DisplayName = $"Test {id}",
        ClassName = "Acme.CheckoutTests",
        Suite = "Checkout",
        Outcome = outcome,
        StartTime = DateTimeOffset.UtcNow,
        EndTime = DateTimeOffset.UtcNow,
        DurationMs = 5,
        Messages = [$"log of {id}"],
        Artifacts = artifacts,
    };

    public void Append(params RunRecordResult[] results)
    {
        using var stream = new FileStream(Path.Combine(Folder, RunRecord.ResultsFile), FileMode.Append, FileAccess.Write, FileShare.Read);
        foreach (var result in results)
        {
            stream.Write(RunRecord.SerializeResult(result));
        }
    }

    public void Finish(int passed = 0, int failed = 0)
    {
        Header = Header with { State = RunRecordState.Finished, EndTime = DateTimeOffset.UtcNow, Passed = passed, Failed = failed };
        RunRecord.WriteHeader(Folder, Header);
    }

    public void Rewrite(Func<RunRecordHeader, RunRecordHeader> change)
    {
        Header = change(Header);
        RunRecord.WriteHeader(Folder, Header);
    }

    /// <summary>Waits for the dashboard to connect and answers its welcome, as the run's feed would.</summary>
    public async Task<DashboardConnection> AcceptAsync()
    {
        var pipe = Pipe ?? throw new PreceptAssertionException("this run has no pipe");
        await pipe.Waiting.WaitAsync(TimeSpan.FromSeconds(10));
        var transport = pipe.TryTake() ?? throw new PreceptAssertionException("the dashboard was not handed over");
        var hello = new HelloMessage { RunId = Header.RunId, Assembly = Header.Assembly, Protocol = DashboardProtocol.Version, Pid = Header.Pid };
        var handshake = await DashboardConnection.OpenAsync(transport, hello, TimeSpan.FromSeconds(10), CancellationToken.None);
        var connection = handshake.Connection ?? throw new PreceptAssertionException("the dashboard did not welcome the run");
        connection.StartReceiving(_ => { });
        return connection;
    }

    public async ValueTask DisposeAsync()
    {
        if (Pipe is not null)
        {
            await Pipe.DisposeAsync();
        }
    }
}
```

- [ ] **Step 2: Write the failing tests**

Create `tests/Precept.Tests/RunWatcherTests.cs`:

```csharp
using System.Text;
using System.Text.Json;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Run watcher")]
[TestCategory("unit")]
public class RunWatcherTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-watcher").FullName, "dashboard.json");

    private static DashboardSession? Session(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return server.Store.Sessions.FirstOrDefault(s => s.Id == runId);
        }
    }

    private static string Kinds(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return string.Join(",", server.Store.Sessions.Single(s => s.Id == runId).Messages
                .Select(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("type").GetString()));
        }
    }

    private static string Text(DashboardServer server, string runId)
    {
        lock (server.Store.Gate)
        {
            return string.Join("\n", server.Store.Sessions.Single(s => s.Id == runId).Messages.Select(m => Encoding.UTF8.GetString(m.Json)));
        }
    }

    [Test("A run in progress is connected to through the pipe its record names")]
    public async Task ARunInProgressIsFollowed()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("live");

        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        var connection = await run.AcceptAsync();
        connection.Post(new TestStartingMessage { TestId = "a", DisplayName = "A", ClassName = "C" });

        await Eventually.Until(() => Session(server, "live") is { Status: SessionStatus.Running } && Kinds(server, "live") == "testStarting", "the page sees the run live");
        await connection.CompleteAsync(TimeSpan.FromSeconds(2));
    }

    [Test("Tests that finished before the dashboard connected are shown with their logs")]
    public async Task EarlierResultsComeFromTheRecord()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("late");
        run.Append(FakeRun.Result("early", PreceptOutcome.Failed));

        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        var connection = await run.AcceptAsync();

        await Eventually.Until(() => Session(server, "late") is not null && Kinds(server, "late") == "testFinished", "the result on disk is in the session");
        Check.Contains("log of early", Text(server, "late"), "with the log the live snapshot does not carry");
        await connection.CompleteAsync(TimeSpan.FromSeconds(2));
    }

    [Test("A finished record is shown without any connection")]
    public async Task AFinishedRecordIsShown()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("done", withPipe: false);
        run.Append(FakeRun.Result("a"), FakeRun.Result("b", PreceptOutcome.Failed));
        run.Finish(passed: 1, failed: 1);

        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        Check.Equal(SessionStatus.Finished, Session(server, "done")?.Status, "a run that ended while nobody watched is still a run");
        Check.Equal("testFinished,testFinished,runFinished", Kinds(server, "done"), "with every result and its summary");
        Check.Contains("\"failed\":1", Text(server, "done"), "and the counts from the header");
    }

    [Test("A record is shown once, however often its folder is scanned")]
    public async Task ARecordIsShownOnce()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("once", withPipe: false);
        run.Append(FakeRun.Result("a"));
        run.Finish(passed: 1);
        server.Runs.Watch(run.Root);

        server.Runs.Scan();
        server.Runs.Scan();
        server.Runs.Scan();

        Check.Equal("testFinished,runFinished", Kinds(server, "once"), "three scans, one run");
    }

    [Test("A record still marked running whose process is gone is shown as ended without finishing")]
    public async Task ADeadRunIsShownAsEndedWithoutFinishing()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("crashed", withPipe: false, pid: int.MaxValue, pipeName: "precept-0000000000000001");
        run.Append(FakeRun.Result("a"));

        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        var session = Session(server, "crashed");
        Check.Equal(SessionStatus.Disconnected, session?.Status, "not running, and not finished");
        Check.Equal(RunWatcher.EndedWithoutFinishing, session?.Detail, "and the page says what happened");
        Check.Equal("testFinished", Kinds(server, "crashed"), "with the results it got to");
    }

    [Test("A record whose pipe nobody answers costs one connect timeout and shows nothing")]
    public async Task APipeNobodyAnswersCostsOneConnectTimeout()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("silent", withPipe: false, pipeName: "precept-0000000000000002");
        var started = DateTime.UtcNow;

        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        await Eventually.Until(() => !server.Runs.IsFollowing("silent"), "the attempt ends");

        Check.True(DateTime.UtcNow - started < RunWatcher.ConnectTimeout + TimeSpan.FromSeconds(3), "within its timeout");
        Check.True(Session(server, "silent") is null, "a run that could not be reached and has not ended is not shown yet");
    }

    [Test("A run that finished while it was being followed is not shown a second time from its record")]
    public async Task AFollowedRunIsNotImportedAgain()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("both");
        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        var connection = await run.AcceptAsync();
        connection.Post(new TestFinishedMessage { TestId = "a", DisplayName = "A", ClassName = "C", Outcome = PreceptOutcome.Passed });
        connection.Post(new RunFinishedMessage { Passed = 1 });
        await connection.CompleteAsync(TimeSpan.FromSeconds(2));
        await Eventually.Until(() => !server.Runs.IsFollowing("both"), "the conversation is over");

        run.Append(FakeRun.Result("a"));
        run.Finish(passed: 1);
        server.Runs.Scan();

        Check.Equal("testFinished,runFinished", Kinds(server, "both"), "what arrived live is what is shown");
    }

    [Test("A run that was being followed and then died is completed from its record")]
    public async Task AFollowedRunThatDiedIsCompletedFromItsRecord()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("died");
        server.Runs.Watch(run.Root);
        server.Runs.Scan();
        var connection = await run.AcceptAsync();
        await connection.DisposeAsync();
        await Eventually.Until(() => !server.Runs.IsFollowing("died"), "the conversation is over");

        run.Append(FakeRun.Result("a"), FakeRun.Result("b"));
        run.Rewrite(header => header with { Pid = int.MaxValue });
        server.Runs.Scan();

        Check.Equal(RunWatcher.EndedWithoutFinishing, Session(server, "died")?.Detail, "the page says the run did not finish");
        Check.Equal("testFinished,testFinished", Kinds(server, "died"), "and shows what its record holds");
    }

    [Test("A run the dashboard refused for its protocol is not asked again, and is still shown when it ends")]
    public async Task ARefusedRunIsNotAskedAgain()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("newer");
        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        await run.Pipe!.Waiting.WaitAsync(TimeSpan.FromSeconds(10));
        var transport = run.Pipe.TryTake()!;
        var hello = new HelloMessage { RunId = "newer", Assembly = "Acme.Tests", Protocol = DashboardProtocol.Version + 1 };
        var handshake = await Precept.TestPlatform.Dashboard.DashboardConnection.OpenAsync(transport, hello, TimeSpan.FromSeconds(10), None);
        Check.Equal("protocol", handshake.Rejection?.Reason, "the run is told why");
        await Eventually.Until(() => !server.Runs.IsFollowing("newer"), "the conversation is over");

        server.Runs.Scan();
        await Task.Delay(300);
        Check.False(run.Pipe.Waiting.IsCompleted, "nobody connects a second time");

        run.Append(FakeRun.Result("a"));
        run.Finish(passed: 1);
        server.Runs.Scan();
        Check.Equal(SessionStatus.Finished, Session(server, "newer")?.Status, "its record can still be read");
    }

    [Test("A record in a format newer than this dashboard knows is left alone")]
    public async Task ANewerFormatIsLeftAlone()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("future", withPipe: false);
        run.Rewrite(header => header with { Format = RunRecord.FormatVersion + 1, State = RunRecordState.Finished });

        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        Check.True(Session(server, "future") is null, "a record this dashboard might misread is not read");
    }

    [Test("An artifact outside the run's own artifact folder is not served")]
    public async Task AnArtifactOutsideTheRunsFolderIsNotServed()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        await using var run = FakeRun.Create("files", withPipe: false);
        var inside = Path.GetFullPath(Path.Combine(run.Header.ArtifactDirectory, "a", "shot.png"));
        var outside = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".ssh", "id_ed25519");
        var climbing = Path.Combine(run.Header.ArtifactDirectory, "..", "..", "secret.txt");
        run.Append(FakeRun.Result("a", PreceptOutcome.Passed,
            new DashboardArtifact { Path = inside, Description = "Screenshot" },
            new DashboardArtifact { Path = outside, Description = "Not the run's" },
            new DashboardArtifact { Path = climbing, Description = "Not the run's either" }));
        run.Finish(passed: 1);

        server.Runs.Watch(run.Root);
        server.Runs.Scan();

        string[] served;
        lock (server.Store.Gate)
        {
            served = [.. server.Store.Sessions.Single().ArtifactPaths];
        }

        Check.Equal(1, served.Length, "one file may be opened");
        Check.Equal(inside, served[0], "the one under the folder the run's header names");
        Check.False(Text(server, "files").Contains("id_ed25519", StringComparison.Ordinal), "and the others are not even offered to the page");
    }

    [Test("At its first look the dashboard shows only the newest runs a folder holds")]
    public async Task OnlyTheNewestRunsAreShownAtFirst()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), None);
        var root = Path.Combine(Directory.CreateTempSubdirectory("precept-many-runs").FullName, RunRecord.FolderName);
        var start = DateTimeOffset.UtcNow.AddHours(-1);
        for (var i = 0; i < SessionStore.MaxSessions + 5; i++)
        {
            var index = i;
            var run = FakeRun.Create($"run{i:00}", withPipe: false, root: root);
            run.Rewrite(header => header with { StartTime = start.AddMinutes(index) });
            run.Finish(passed: 1);
        }

        server.Runs.Watch(root);
        server.Runs.Scan();

        string[] shown;
        lock (server.Store.Gate)
        {
            shown = [.. server.Store.Sessions.Select(s => s.Id)];
        }

        Check.Equal(SessionStore.MaxSessions, shown.Length, "as many as the page keeps");
        Check.False(shown.Contains("run00"), "not the oldest");
        Check.True(shown.Contains($"run{SessionStore.MaxSessions + 4:00}"), "but the newest");
    }

    [Test("Stopping the dashboard ends its conversation, and the run can be followed again")]
    public async Task StoppingTheDashboardLetsTheRunBeFollowedAgain()
    {
        await using var run = FakeRun.Create("survivor");
        var first = await DashboardServer.StartAsync(0, TempFile(), None);
        first.Runs.Watch(run.Root);
        first.Runs.Scan();
        var connection = await run.AcceptAsync();

        await first.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await connection.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        await connection.DisposeAsync();

        await using var second = await DashboardServer.StartAsync(0, TempFile(), None);
        second.Runs.Watch(run.Root);
        second.Runs.Scan();
        var again = await run.AcceptAsync();

        await Eventually.Until(() => Session(second, "survivor") is { Status: SessionStatus.Running }, "a dashboard that restarts picks the run up");
        await again.CompleteAsync(TimeSpan.FromSeconds(2));
    }

    [Test("A project's run folders are the one MSBuild names and any under its bin")]
    public void RootsOfAProject()
    {
        var project = Directory.CreateTempSubdirectory("precept-roots");
        var csproj = Path.Combine(project.FullName, "Acme.Tests.csproj");
        File.WriteAllText(csproj, "<Project />");
        var debug = Path.Combine(project.FullName, "bin", "Debug", "net10.0");
        var release = Directory.CreateDirectory(Path.Combine(project.FullName, "bin", "Release", "net10.0", RunRecord.FolderName)).FullName;
        var facts = new ProjectFacts("Acme.Tests", "1.2.3", "local", "", [], Path.Combine(debug, "Acme.Tests.dll"), ["net10.0"]);
        var view = new ProjectView("id", csproj, ProjectSource.Folder, ProjectState.Ready, null, facts, null, null);

        string[] roots = [.. RunWatcher.RootsOf(view)];

        Check.True(roots.Contains(Path.Combine(debug, RunRecord.FolderName)), "where MSBuild says the app is built, even before a first run made the folder");
        Check.True(roots.Contains(release), "and a Release run started from a terminal");
    }
}
```

The last test builds a `ProjectFacts` and a `ProjectView` positionally. Before running, open `src/Precept.Dashboard.Shared/Projects/ProjectView.cs` and match the two constructor calls to the records' actual parameter lists (the facts need a `TargetPath` and `TargetFrameworks`; the view needs `Path` and `Facts`). Adjust the arguments, not the records.

- [ ] **Step 3: Run them to see them fail**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj`
Expected: FAIL, `'DashboardServer' does not contain a definition for 'Runs'` and `The name 'RunWatcher' does not exist in the current context`.

- [ ] **Step 4: Turn a record into what a session is made of**

Create `src/Precept.Dashboard/RecordSessions.cs`:

```csharp
namespace Precept.Dashboard;

/// <summary>
/// A run's record, as the messages a session holds. The page has one way of reading a run, the
/// protocol's, so a run that was never followed is shown by saying what it would have said.
/// </summary>
internal static class RecordSessions
{
    public static HelloMessage Hello(RunRecordHeader header) => new()
    {
        Protocol = DashboardProtocol.Version,
        PreceptVersion = header.PreceptVersion,
        RunId = header.RunId,
        Assembly = header.Assembly,
        Environment = header.Environment,
        Pid = header.Pid,
        TestCount = header.TestCount,
        MaxParallelism = header.MaxParallelism,
        StartTime = header.StartTime,
        ProjectPath = header.ProjectPath,
    };

    public static TestFinishedMessage Finished(RunRecordResult result, RunRecordHeader header) => new()
    {
        TestId = result.TestId,
        DisplayName = result.DisplayName,
        ClassName = result.ClassName,
        Outcome = result.Outcome,
        StartTime = result.StartTime,
        EndTime = result.EndTime,
        DurationMs = result.DurationMs,
        Attempts = result.Attempts,
        MaxAttempts = result.MaxAttempts,
        SkipReason = result.SkipReason,
        Failure = result.Failure,
        Messages = result.Messages,

        // A record is a file in a project folder, not a message from a process this account started:
        // it may name any path. Only what lies in the folder the run's own header gives for its
        // artifacts is passed on, so the page is never offered anything else to open.
        Artifacts = [.. result.Artifacts.Where(artifact => IsUnder(artifact.Path, header.ArtifactDirectory))],
    };

    public static RunFinishedMessage Summary(RunRecordHeader header) => new()
    {
        EndTime = header.EndTime ?? header.StartTime,
        Passed = header.Passed,
        Failed = header.Failed,
        Skipped = header.Skipped,
        Inconclusive = header.Inconclusive,
    };

    public static bool IsUnder(string path, string directory)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        try
        {
            // Both made absolute first, which is what folds a ".." back onto where it really points.
            var full = Path.GetFullPath(path);
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
            return full.StartsWith(root, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
```

- [ ] **Step 5: Write the watcher**

Create `src/Precept.Dashboard/RunWatcher.cs`:

```csharp
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>
/// Finds runs from the records they leave. A run never looks for the dashboard: it writes
/// <c>PreceptRuns/&lt;run id&gt;/run.json</c> beside its app and holds a pipe, and this is what goes
/// and looks. A record of a run in progress is connected to; one that has ended, or whose process
/// is gone, is shown from what it wrote.
/// </summary>
internal sealed class RunWatcher(
    SessionStore store,
    UiHub hub,
    ProjectsHub projects,
    Func<IReadOnlyList<string>> projectRoots,
    CancellationToken stopping,
    Func<int, bool>? isAlive = null)
{
    public const string EndedWithoutFinishing = "The run ended without finishing.";

    public static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(2);

    // Finding a project's run folders walks its bin, which a suite's artifacts can make large.
    public static readonly TimeSpan RootsInterval = TimeSpan.FromSeconds(30);

    // A connect to a run that died is not refused, it waits; this is what ends it.
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly HashSet<string> _watched = new(StringComparer.Ordinal);
    private readonly HashSet<string> _settled = new(StringComparer.Ordinal);
    private readonly HashSet<string> _following = new(StringComparer.Ordinal);
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    private readonly Func<int, bool> _isAlive = isAlive ?? DashboardAddressFile.IsProcessAlive;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    private IReadOnlyList<string> _projectRoots = [];
    private long _projectRootsAt = long.MinValue;
    private bool _looked;

    /// <summary>The run folders of a project: the one MSBuild names, and any other under its <c>bin</c>.</summary>
    public static IEnumerable<string> RootsOf(ProjectView project)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (project.Facts?.TargetPath is { Length: > 0 } target && Path.GetDirectoryName(target) is { Length: > 0 } output)
        {
            var named = Path.Combine(output, RunRecord.FolderName);
            seen.Add(named);
            yield return named;
        }

        if (Path.GetDirectoryName(project.Path) is not { Length: > 0 } folder)
        {
            yield break;
        }

        string[] found;
        try
        {
            var bin = Path.Combine(folder, "bin");

            // Deep enough for bin/<configuration>/<framework>/<runtime>/PreceptRuns, and no deeper:
            // a Release run or another framework started from a terminal writes there.
            found = Directory.Exists(bin)
                ? Directory.GetDirectories(bin, RunRecord.FolderName, new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    MaxRecursionDepth = 3,
                    IgnoreInaccessible = true,
                })
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            found = [];
        }

        foreach (var root in found)
        {
            if (seen.Add(root))
            {
                yield return root;
            }
        }
    }

    /// <summary>Adds a run folder to look in, beside those of the listed projects.</summary>
    public void Watch(string root)
    {
        lock (_gate)
        {
            _watched.Add(Path.GetFullPath(root));
        }
    }

    public bool IsFollowing(string runId)
    {
        lock (_gate)
        {
            return _following.Contains(runId);
        }
    }

    public async Task RunAsync()
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                Scan();
            }
            catch (Exception)
            {
                // A folder that vanished mid-scan, a record half replaced: the next pass sees it whole.
            }

            try
            {
                await Task.Delay(ScanInterval, stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One look at every run folder. Internal so a test need not wait for the clock.</summary>
    internal void Scan()
    {
        var found = new List<(string Folder, RunRecordHeader Header)>();
        foreach (var root in Roots())
        {
            string[] folders;
            try
            {
                folders = Directory.Exists(root) ? Directory.GetDirectories(root) : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var folder in folders)
            {
                // A format newer than this dashboard knows may mean something else by the same words.
                if (RunRecord.TryReadHeader(folder) is not { RunId.Length: > 0 } header || header.Format > RunRecord.FormatVersion)
                {
                    continue;
                }

                lock (_gate)
                {
                    if (_settled.Contains(header.RunId) || _following.Contains(header.RunId))
                    {
                        continue;
                    }
                }

                found.Add((folder, header));
            }
        }

        // Oldest first, so that when the store makes room it is the older runs that go.
        var ordered = found.OrderBy(run => run.Header.StartTime).ToList();

        if (!_looked)
        {
            _looked = true;

            // A folder can hold twenty runs per project. Reading every one to show the last twenty
            // overall would be wasted on the rest.
            var over = ordered.Where(run => IsOver(run.Header)).ToList();
            foreach (var skipped in over.Take(Math.Max(0, over.Count - SessionStore.MaxSessions)))
            {
                Settle(skipped.Header.RunId);
                ordered.Remove(skipped);
            }
        }

        foreach (var (folder, header) in ordered)
        {
            Handle(folder, header);
        }
    }

    private bool IsOver(RunRecordHeader header) => header.State == RunRecordState.Finished || !_isAlive(header.Pid);

    private void Handle(string folder, RunRecordHeader header)
    {
        if (header.State == RunRecordState.Finished)
        {
            Show(folder, header, finished: true);
            Settle(header.RunId);
            return;
        }

        if (!_isAlive(header.Pid))
        {
            Show(folder, header, finished: false);
            Settle(header.RunId);
            return;
        }

        if (header.Pipe is not { Length: > 0 } pipe)
        {
            return;
        }

        lock (_gate)
        {
            // Refused for its protocol: asking again every two seconds would only be refused again.
            // Its record is still read when it ends, which needs no protocol at all.
            if (_refused.Contains(header.RunId) || !_following.Add(header.RunId))
            {
                return;
            }
        }

        _ = FollowAsync(folder, header, pipe);
    }

    private async Task FollowAsync(string folder, RunRecordHeader header, string pipe)
    {
        try
        {
            var channel = await PipeRunChannel.ConnectAsync(pipe, ConnectTimeout, stopping).ConfigureAwait(false);
            if (channel is null)
            {
                return;
            }

            await using (channel)
            {
                await RunConversation.ServeAsync(
                    channel,
                    token: null,
                    store,
                    hub,
                    projects,
                    stopping,
                    () => [.. RunRecord.ReadResults(folder).Select(result => RecordSessions.Finished(result, header))]).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Nothing a run's connection does may take the watcher down; the next scan decides what the run is now.
        }
        finally
        {
            bool refused;
            lock (store.Gate)
            {
                refused = store.Sessions.FirstOrDefault(session => session.Id == header.RunId) is { Status: SessionStatus.Rejected };
            }

            lock (_gate)
            {
                if (refused)
                {
                    _refused.Add(header.RunId);
                }

                _following.Remove(header.RunId);
            }
        }
    }

    /// <summary>Shows a run that is over from its record, unless it was followed to its end already.</summary>
    private void Show(string folder, RunRecordHeader header, bool finished)
    {
        var results = RunRecord.ReadResults(folder);
        var hello = RecordSessions.Hello(header);
        var summary = RecordSessions.Summary(header);

        lock (store.Gate)
        {
            if (store.Sessions.FirstOrDefault(known => known.Id == header.RunId) is { Status: SessionStatus.Finished })
            {
                return;
            }

            var evicted = new List<string>();

            // Opened as running so the store, making room, cannot pick this very run to drop.
            var session = store.Open(hello, SessionStatus.Running, null, evicted);
            foreach (var id in evicted)
            {
                hub.Broadcast(UiMessages.Removed(id));
            }

            // Whatever a lost connection left is replaced: the record is the whole of what the run wrote.
            session.Messages.Clear();
            session.LogCount = 0;
            session.ArtifactPaths.Clear();
            hub.Broadcast(UiMessages.Session(session.View()));

            foreach (var result in results)
            {
                var message = RecordSessions.Finished(result, header);
                var bytes = DashboardProtocol.Serialize(message);
                session.ArtifactPaths.UnionWith(message.Artifacts.Select(artifact => artifact.Path));
                store.Append(session, bytes, isLog: false);
                hub.Broadcast(UiMessages.Message(session.Id, bytes));
            }

            if (finished)
            {
                var bytes = DashboardProtocol.Serialize(summary);
                store.Append(session, bytes, isLog: false);
                hub.Broadcast(UiMessages.Message(session.Id, bytes));
                store.Finish(session);
            }
            else
            {
                session.Status = SessionStatus.Disconnected;
                session.Detail = EndedWithoutFinishing;
            }

            hub.Broadcast(UiMessages.Session(session.View()));
        }

        // Only a run that ended while this dashboard was open: an older record must not put an older
        // run on a project's card than the one already there.
        if (finished && header.EndTime >= _startedAt)
        {
            projects.OnRunFinished(hello, summary);
        }
    }

    private void Settle(string runId)
    {
        lock (_gate)
        {
            _settled.Add(runId);
        }
    }

    private List<string> Roots()
    {
        var now = Environment.TickCount64;
        if (_projectRootsAt == long.MinValue || now - _projectRootsAt > (long)RootsInterval.TotalMilliseconds)
        {
            _projectRootsAt = now;
            try
            {
                _projectRoots = projectRoots();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _projectRoots = [];
            }
        }

        lock (_gate)
        {
            return [.. _watched.Concat(_projectRoots).Distinct(StringComparer.Ordinal)];
        }
    }
}
```

- [ ] **Step 6: Give the watcher the projects and start it**

In `src/Precept.Dashboard/Projects/ProjectCatalog.cs`, add after the `Find` method:

```csharp
    /// <summary>Every project on the list, as it is now.</summary>
    public IReadOnlyList<ProjectView> Listed
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Values.Where(e => e.Listed).Select(e => e.View())];
            }
        }
    }
```

In `src/Precept.Dashboard/DashboardServer.cs`:

After the line `hub.Projects = projects;` add:

```csharp
        var watcher = new RunWatcher(store, hub, projects, () => [.. catalog.Listed.SelectMany(RunWatcher.RootsOf)], stopping);
```

After the line `_ = StartCatalogAsync(catalog, stopping);` add:

```csharp
        // After the address file for the same reason the catalog is: nothing a first scan reads
        // should hold up a dashboard that is otherwise ready.
        _ = watcher.RunAsync();
```

Add a `RunWatcher runs` parameter to the private constructor after `ProjectsHub projects`, assign it, pass `watcher` in the `return new DashboardServer(...)` call, and add the property after `Projects`:

```csharp
    /// <summary>Finds runs from their records; see <see cref="RunWatcher"/>.</summary>
    internal RunWatcher Runs { get; }
```

The constructor now reads:

```csharp
    private DashboardServer(WebApplication app, DashboardAddress address, string addressFile, SessionStore store, UiHub hub, ProjectsHub projects, RunWatcher runs, int viewerPort, CancellationTokenSource stopping)
    {
        _app = app;
        _stopping = stopping;
        ViewerPort = viewerPort;
        _projects = projects;
        _addressFile = addressFile;
        Address = address;
        Store = store;
        Hub = hub;
        Runs = runs;
        OpenFile = BrowserOpenFile.PathBeside(addressFile);
    }
```

and the call at the end of `StartAsync`:

```csharp
        return new DashboardServer(app, address, addressFile, store, hub, projects, watcher, viewerPort, shutdown);
```

- [ ] **Step 7: Run the tests**

Run: `dotnet build tests/Precept.Tests/Precept.Tests.csproj && tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests --precept-filter "class:*.RunWatcherTests"`
Expected: PASS, 14 tests.

- [ ] **Step 8: Run the whole suite and the checks**

Run: `dotnet build Precept.slnx`
Expected: Build succeeded, 0 warnings.

Run: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`
Expected: PASS, no failures. The count is the count before this plan plus 37 (8 + 9 + 6 + 14).

Run: `eng/schema.sh --check`
Expected: exits 0. No setting changed.

- [ ] **Step 9: Note it for the next reader**

In `.claude/CLAUDE.md`, in the "Load-bearing details" list, add this bullet directly after the one that begins "**Every run leaves a record beside the app**":

```markdown
- **The dashboard can reach a run, as well as be reached by one, and both are the same conversation.** `RunConversation` is the handshake, storing and broadcasting that used to be `RunEndpoint`'s body, written against `IRunChannel`: `WebSocketRunChannel` for a run that dialled `/runs`, `PipeRunChannel` for one whose pipe the dashboard connected to. The roles do not move with the direction: the run still says `hello` and the dashboard still answers. `PipeFrames` (in `Precept.Core`) gives a byte stream the two things a WebSocket has and a pipe lacks, message boundaries and text-or-binary, and a frame it cannot accept reads as a closed stream. `RunPipe` names its pipe `precept-` plus sixteen hex characters and never the run id: .NET puts a pipe at `<temp>/CoreFxPipe_<name>`, macOS allows 104 characters for that path and its per-user temp folder takes 49. A pipe has no close frame, so closing is disposing, and on Windows `PipeTransport` waits for the pipe to drain first or the run's last message goes with its own goodbye. `RunWatcher` scans `PreceptRuns` folders every two seconds: a record of a live process with a pipe is followed, one that is finished or whose process is gone is shown from the record through `RecordSessions`, which passes on only artifacts under the folder the record's own header names, because a record is a file anyone who can write the project folder can write. A connect to a dead run is not refused, it waits, so the watcher checks the pid first and connects with a one-second timeout.
```

- [ ] **Step 10: Commit**

```bash
git add src/Precept.Dashboard tests/Precept.Tests/DashboardFakes.cs tests/Precept.Tests/RunWatcherTests.cs .claude/CLAUDE.md
git commit -m "feat: the dashboard finds runs from their records and follows them"
```
