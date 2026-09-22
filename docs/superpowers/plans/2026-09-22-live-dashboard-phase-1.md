# Live dashboard, phase 1 (tool and events): implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ship `precept-dashboard`, a .NET global tool that serves a localhost page. Every local Precept run finds it and streams its tests, outcomes, retries and live log lines to it. Browser frames are not part of this phase.

**Architecture:** The tool listens on `127.0.0.1` and announces itself in `~/.precept/dashboard.json` (port, token, protocol, pid). The runner checks that file every 2 s. When it finds a live dashboard, it opens one WebSocket, sends a `hello`, and streams JSON messages through a bounded, non-blocking queue. The protocol types live in `Precept.Core` (internal) so both sides compile against the same records. The tool keeps the last 20 runs in memory and replays them to any page that opens.

**Tech Stack:** .NET 10, ASP.NET Core (Kestrel, WebSockets) through `FrameworkReference Microsoft.AspNetCore.App`, `System.Net.WebSockets.ClientWebSocket`, `System.Text.Json` polymorphism, `System.Threading.Channels`. Plain HTML, CSS and JS for the page. No new NuGet packages.

**Spec:** `docs/superpowers/specs/2026-09-22-live-dashboard-design.md`. Read it first. This plan implements its "Delivery" phase 1.

## Global Constraints

- Test project needs no setup: the runner connects on its own, never on CI (`PreceptSettings.IsContinuousIntegration`), and never when `Dashboard:Enabled` is `false`.
- With no dashboard running, a run spends one file timestamp read every 2 s. It opens no socket and starts no timer beyond that loop.
- A test never waits on the dashboard. Every send from a test thread is a `TryWrite` into a bounded queue of 1,024 messages; overflow is counted and reported as a `dropped` message.
- No exception from dashboard code may change a test's outcome, timeout or artifacts.
- Loopback only. A run presents the token from the address file. `/ui` accepts only its own `Origin`; `/runs` refuses anything that carries an `Origin`.
- The address file is written owner-only (`0600` on Unix).
- `DashboardProtocol.Version` is `1`. Unknown message types and unknown fields are ignored.
- The dashboard keeps at most 20 sessions and never drops a running one.
- Central package management: no package versions in a `.csproj`. `TreatWarningsAsErrors` is on repo-wide.
- The framework's own tests use the `Check` helper (`tests/Precept.Tests/Assert.cs`), never Precept's assertions.
- Consumer-facing types go in the root `Precept` namespace; runner internals under `Precept.TestPlatform.*`.
- Comments explain *why*, never restate the code.
- Docs pages under `docs/site` are plain English, short sentences, rule first then reason.
- The PR title is `feat: live dashboard for local runs` (squash merge makes it the version input). No breaking-change marker.

## Review Focus

1. **A crashed dashboard leaves its address file behind, and its pid can be reused by another process.** `precept-dashboard` must still start (it probes the port, not only the pid), and a run must fail to connect quietly. Test in Task 11.
2. **A test that logs very long lines, or thousands of lines in half a second.** The run must keep streaming, and no message may exceed `DashboardProtocol.MaxMessageBytes`, or the dashboard would close the connection. Test in Task 7.
3. **A home directory where `~/.precept` cannot be written.** The tool must say what failed and name `PRECEPT_DASHBOARD_FILE`, not crash with a stack trace. Test in Task 11.
4. **Test names, log lines or failure messages that contain HTML.** The page must show them as text. Rule and manual check in Task 12.
5. **The dashboard stops reading while a run is finishing.** The run must end within the 2 s grace period and report nothing as failed. Test in Task 7.

---

## File Structure

**Core (`src/Precept.Core`)**
- `Configuration/PreceptDashboardSettings.cs` (new, public): the `Dashboard` settings section.
- `Configuration/PreceptSettings.cs` (modify): adds the `Dashboard` property.
- `Execution/IPreceptLiveView.cs` (new, public): the live-view seam and its two records.
- `Execution/PreceptTestContext.cs` (modify): adds internal `MessageCount`.
- `Dashboard/DashboardMessages.cs` (new, internal): every protocol message record.
- `Dashboard/DashboardProtocol.cs` (new, internal): version, size limit, JSON options.
- `Dashboard/DashboardAddress.cs` (new, internal): the address record and the address file.
- `Dashboard/WebSocketText.cs` (new, internal): send and receive one whole text message.
- `AssemblyInfo.cs` (modify): `InternalsVisibleTo("Precept.Dashboard")`.

**Runner (`src/Precept.TestPlatform`)**
- `Execution/ITestAttemptObserver.cs` (new): told when an attempt starts and ends.
- `Execution/PreceptTestExecutor.cs` (modify): calls the observer.
- `Dashboard/IDashboardTransport.cs` (new): the transport interface and the WebSocket transport.
- `Dashboard/DashboardConnection.cs` (new): handshake, bounded queue, pump.
- `Dashboard/DashboardLocator.cs` (new): notices the address file.
- `Dashboard/DashboardFeed.cs` (new): the run's side, fed by the framework and the executor.
- `Dashboard/LiveViewRegistry.cs` (new): the runner's `IPreceptLiveView`.
- `PreceptTestFramework.cs` (modify): starts, feeds and completes the feed.
- `PreceptTestApplication.cs` (modify): registers `LiveViewRegistry`.

**Tool (`src/Precept.Dashboard`, new project)**
- `Precept.Dashboard.csproj`, `AssemblyInfo.cs`, `Program.cs`
- `DashboardCommand.cs`: command line.
- `DashboardServer.cs`: Kestrel host, endpoints, address file.
- `SessionStore.cs`: sessions and their raw messages.
- `RunEndpoint.cs`: `/runs`.
- `UiHub.cs`: `/ui` and the broadcast.
- `UiMessages.cs`, `DashboardOrigin.cs`, `StaticAssets.cs`
- `wwwroot/index.html`, `wwwroot/app.css`, `wwwroot/app.js`

**Tests (`tests/Precept.Tests`)**
- `DashboardSettingsTests.cs`, `DashboardProtocolTests.cs`, `DashboardAddressFileTests.cs`, `DashboardConnectionTests.cs`, `DashboardLocatorTests.cs`, `DashboardFeedTests.cs`, `LiveViewRegistryTests.cs`, `DashboardServerTests.cs`, `DashboardCommandTests.cs`, `DashboardFakes.cs`
- `ExecutionTests.cs` (modify): observer test.
- `Precept.Tests.csproj` (modify): references `Precept.Dashboard`.

**Repository**
- `Precept.slnx`, `eng/verify-packages.sh`, `docs/site/dashboard.md`, `docs/site/nav.json`, `docs/site/running.md`, `docs/packages/Precept.Dashboard.md`, both templates' `precept.json`, `.github/skills/precept-running/SKILL.md`, `.claude/CLAUDE.md`, the generated schema and settings reference.

Run a single test class with:

```bash
dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardProtocolTests/*"
```

---

### Task 1: Settings and the live-view seam

**Files:**
- Create: `src/Precept.Core/Configuration/PreceptDashboardSettings.cs`
- Modify: `src/Precept.Core/Configuration/PreceptSettings.cs` (after the `Reporting` property, around line 101)
- Create: `src/Precept.Core/Execution/IPreceptLiveView.cs`
- Test: `tests/Precept.Tests/DashboardSettingsTests.cs`

**Interfaces:**
- Produces: `PreceptSettings.Dashboard` (`PreceptDashboardSettings`, `bool Enabled = true`); `IPreceptLiveView.Attach(PreceptTestContext test, string name, string kind, IPreceptFrameSource source) : IDisposable`; `IPreceptFrameSource`; `PreceptFrameRequest`; `PreceptFrame`.

- [ ] **Step 1: Write the failing test**

`tests/Precept.Tests/DashboardSettingsTests.cs`:

```csharp
namespace Precept.Tests;

[TestSuite("Dashboard settings")]
[TestCategory("unit")]
public class DashboardSettingsTests
{
    [Test("The dashboard is on unless a settings file says otherwise")]
    public void EnabledByDefault() =>
        Check.True(new PreceptSettings().Dashboard.Enabled, "a fresh settings object streams to a dashboard");

    [Test("precept.json can switch the dashboard off")]
    public async Task BindsFromTheSettingsFile()
    {
        var directory = Directory.CreateTempSubdirectory("precept-dashboard-settings").FullName;
        await File.WriteAllTextAsync(Path.Combine(directory, "precept.json"), """{ "Dashboard": { "Enabled": false } }""");

        var settings = PreceptSettings.Load(directory, "local");

        Check.False(settings.Dashboard.Enabled, "the Dashboard section binds onto PreceptSettings.Dashboard");
    }
}
```

- [ ] **Step 2: Run it and watch it fail**

Run: `dotnet build tests/Precept.Tests`
Expected: build error `'PreceptSettings' does not contain a definition for 'Dashboard'`.

- [ ] **Step 3: Add the settings class**

`src/Precept.Core/Configuration/PreceptDashboardSettings.cs`:

```csharp
namespace Precept;

/// <summary>
/// Whether a local run streams itself to a running <c>precept-dashboard</c>, bound from the
/// <c>Dashboard</c> section of <c>precept.json</c>.
/// </summary>
/// <remarks>
/// A run on a build agent never looks for a dashboard, whatever this says. The tool is for a
/// developer's machine, and <see cref="PreceptSettings.IsContinuousIntegration"/> decides which
/// machine this is.
/// </remarks>
public sealed class PreceptDashboardSettings
{
    /// <summary>
    /// Looks for a running dashboard and streams the run to it. With no dashboard running, looking
    /// costs one file check every two seconds.
    /// </summary>
    public bool Enabled { get; set; } = true;
}
```

In `src/Precept.Core/Configuration/PreceptSettings.cs`, directly after the `Reporting` property:

```csharp
    /// <summary>
    /// Whether a local run streams itself to a running dashboard. See
    /// <see cref="PreceptDashboardSettings"/>.
    /// </summary>
    public PreceptDashboardSettings Dashboard { get; set; } = new();
```

- [ ] **Step 4: Add the seam**

`src/Precept.Core/Execution/IPreceptLiveView.cs`:

```csharp
namespace Precept;

/// <summary>
/// Where a module offers something a person might want to watch while a test runs — a browser
/// page, chiefly. Registered by the runner; resolve it from <see cref="PreceptTestContext.Services"/>.
/// </summary>
/// <remarks>
/// Attaching is free when nobody is watching: the runner records the source and does nothing else
/// until a dashboard asks for it. A module attaches when it creates the thing and disposes the
/// returned handle when it tears it down.
/// </remarks>
public interface IPreceptLiveView
{
    /// <summary>Offers <paramref name="source"/> for <paramref name="test"/>, under <paramref name="name"/>.</summary>
    /// <param name="test">The test the source belongs to.</param>
    /// <param name="name">
    /// What distinguishes it from the test's other sources — a browser session's name, empty for
    /// the default one.
    /// </param>
    /// <param name="kind">What it is, for the page to label it: <c>chromium</c>, <c>firefox</c>, <c>webkit</c>.</param>
    /// <param name="source">What produces the frames.</param>
    /// <returns>A handle that withdraws the source when disposed.</returns>
    IDisposable Attach(PreceptTestContext test, string name, string kind, IPreceptFrameSource source);
}

/// <summary>Produces frames of something being watched, only while it is asked to.</summary>
public interface IPreceptFrameSource
{
    /// <summary>
    /// Starts producing frames and hands each to <paramref name="onFrame"/>. Waiting for that call to
    /// complete is how a source learns it is producing faster than the frames can be sent.
    /// </summary>
    Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken);

    /// <summary>Stops producing frames. Called when nobody is watching any more.</summary>
    Task StopAsync();
}

/// <summary>How a watcher wants its frames.</summary>
/// <param name="MaxWidth">Widest frame wanted, in pixels; a source scales down to it.</param>
/// <param name="Quality">JPEG quality, 1–100.</param>
/// <param name="MaxFramesPerSecond">The most frames a second worth producing.</param>
public sealed record PreceptFrameRequest(int MaxWidth, int Quality, double MaxFramesPerSecond);

/// <summary>One JPEG frame.</summary>
public sealed record PreceptFrame(ReadOnlyMemory<byte> Jpeg, int Width, int Height, DateTimeOffset Timestamp);
```

- [ ] **Step 5: Run the tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardSettingsTests/*"`
Expected: 2 passed.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.Core tests/Precept.Tests/DashboardSettingsTests.cs
git commit -m "feat: Dashboard settings section and the live-view seam"
```

---

### Task 2: Protocol messages

**Files:**
- Create: `src/Precept.Core/Dashboard/DashboardMessages.cs`
- Create: `src/Precept.Core/Dashboard/DashboardProtocol.cs`
- Modify: `src/Precept.Core/AssemblyInfo.cs`
- Test: `tests/Precept.Tests/DashboardProtocolTests.cs`

**Interfaces:**
- Produces (namespace `Precept.Dashboard`, all `internal`): `DashboardMessage` and every derived record below; `DashboardTestState`; `DashboardTestRow`; `DashboardLogEntry`; `DashboardLiveSession`; `DashboardFailure`; `DashboardArtifact`; `DashboardProtocol.Version` (`1`), `DashboardProtocol.MaxMessageBytes` (4 MiB), `DashboardProtocol.Json`, `DashboardProtocol.Serialize(DashboardMessage) : byte[]`, `DashboardProtocol.Deserialize(ReadOnlySpan<byte>) : DashboardMessage?`.

- [ ] **Step 1: Write the failing tests**

`tests/Precept.Tests/DashboardProtocolTests.cs`:

```csharp
using System.Text;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard protocol")]
[TestCategory("unit")]
public class DashboardProtocolTests
{
    private static string Json(DashboardMessage message) => Encoding.UTF8.GetString(DashboardProtocol.Serialize(message));

    [Test("Every message survives a round trip as its own type")]
    public void RoundTrips()
    {
        DashboardMessage[] messages =
        [
            new HelloMessage { Token = "t", Protocol = 1, RunId = "r", TestCount = 3, StartTime = DateTimeOffset.UnixEpoch },
            new WelcomeMessage { Protocol = 1 },
            new RejectedMessage { Reason = "token", Protocol = 1 },
            new SnapshotMessage
            {
                Tests = [new DashboardTestRow { TestId = "a", State = DashboardTestState.Running, MaxAttempts = 2 }],
                Logs = [new DashboardLogEntry { TestId = "a", Lines = ["one"] }],
                Sessions = [new DashboardLiveSession { TestId = "a", Session = "", Kind = "chromium" }],
            },
            new TestStartingMessage { TestId = "a", MaxAttempts = 2, Categories = ["smoke"] },
            new AttemptStartingMessage { TestId = "a", Attempt = 2 },
            new LogMessage { Entries = [new DashboardLogEntry { TestId = "a", Attempt = 2, Lines = ["x", "y"] }] },
            new TestFinishedMessage
            {
                TestId = "a",
                Outcome = PreceptOutcome.Failed,
                Failure = new DashboardFailure { Type = "T", Message = "m" },
                Artifacts = [new DashboardArtifact { Path = "/tmp/a.png", Description = "a" }],
            },
            new LiveSessionAttachedMessage { TestId = "a", Session = "admin", Kind = "chromium" },
            new LiveSessionDetachedMessage { TestId = "a", Session = "admin" },
            new DroppedMessage { Count = 4 },
            new RunFinishedMessage { Passed = 1, Failed = 2 },
        ];

        foreach (var message in messages)
        {
            var back = DashboardProtocol.Deserialize(DashboardProtocol.Serialize(message));

            Check.Equal(message.GetType(), back?.GetType(), $"{message.GetType().Name} comes back as itself");
            Check.Equal(Json(message), Json(back!), $"{message.GetType().Name} keeps every field");
        }
    }

    [Test("The type is written as a camel-case discriminator")]
    public void WritesTheDiscriminator() =>
        Check.Contains("\"type\":\"testStarting\"", Json(new TestStartingMessage { TestId = "a" }), "the page and the run switch on this field");

    [Test("Outcomes are written as words")]
    public void OutcomesAreWords() =>
        Check.Contains("\"outcome\":\"failed\"", Json(new TestFinishedMessage { Outcome = PreceptOutcome.Failed }), "a number would tie the page to the enum's order");

    [Test("An unknown message type is read as a plain message, not an error")]
    public void UnknownTypesAreIgnored()
    {
        var back = DashboardProtocol.Deserialize("""{"type":"somethingNew","x":1}"""u8);

        Check.True(back is not null && back.GetType() == typeof(DashboardMessage), "a newer peer's message must not break an older one");
    }

    [Test("Unknown fields are ignored and the type may come after them")]
    public void UnknownFieldsAreIgnored()
    {
        var back = DashboardProtocol.Deserialize("""{"count":3,"future":true,"type":"dropped"}"""u8) as DroppedMessage;

        Check.Equal(3, back?.Count, "fields are read whatever their order and whatever else is present");
    }

    [Test("Malformed JSON is read as nothing rather than thrown")]
    public void MalformedIsNull() =>
        Check.True(DashboardProtocol.Deserialize("{not json"u8) is null, "a broken peer costs one message, not the connection's reader");
}
```

- [ ] **Step 2: Run it and watch it fail**

Run: `dotnet build tests/Precept.Tests`
Expected: build error, `The type or namespace name 'Dashboard' does not exist in the namespace 'Precept'`.

- [ ] **Step 3: Write the messages**

`src/Precept.Core/Dashboard/DashboardMessages.cs`:

```csharp
using System.Text.Json.Serialization;

namespace Precept.Dashboard;

/// <summary>
/// One message between a run and the dashboard. A type the receiver does not know is read as this
/// base record and ignored, which is what lets either side add a message without a version bump.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", IgnoreUnrecognizedTypeDiscriminators = true)]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(WelcomeMessage), "welcome")]
[JsonDerivedType(typeof(RejectedMessage), "rejected")]
[JsonDerivedType(typeof(SnapshotMessage), "snapshot")]
[JsonDerivedType(typeof(TestStartingMessage), "testStarting")]
[JsonDerivedType(typeof(AttemptStartingMessage), "attemptStarting")]
[JsonDerivedType(typeof(LogMessage), "log")]
[JsonDerivedType(typeof(TestFinishedMessage), "testFinished")]
[JsonDerivedType(typeof(LiveSessionAttachedMessage), "liveSessionAttached")]
[JsonDerivedType(typeof(LiveSessionDetachedMessage), "liveSessionDetached")]
[JsonDerivedType(typeof(DroppedMessage), "dropped")]
[JsonDerivedType(typeof(RunFinishedMessage), "runFinished")]
internal record DashboardMessage;

/// <summary>The first thing a run says. The token is the only credential in the protocol.</summary>
internal sealed record HelloMessage : DashboardMessage
{
    public string Token { get; init; } = "";

    public int Protocol { get; init; }

    public string PreceptVersion { get; init; } = "";

    public string RunId { get; init; } = "";

    public string Assembly { get; init; } = "";

    public string Environment { get; init; } = "";

    public int Pid { get; init; }

    public int TestCount { get; init; }

    public int MaxParallelism { get; init; }

    public DateTimeOffset StartTime { get; init; }
}

internal sealed record WelcomeMessage : DashboardMessage
{
    public int Protocol { get; init; }
}

/// <summary>Why the dashboard will not take a run: <c>token</c> or <c>protocol</c>.</summary>
internal sealed record RejectedMessage : DashboardMessage
{
    public string Reason { get; init; } = "";

    /// <summary>The protocol the dashboard speaks, so the run can say which side is older.</summary>
    public int Protocol { get; init; }
}

internal enum DashboardTestState
{
    Running,
    Finished,
}

internal sealed record DashboardTestRow
{
    public string TestId { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string ClassName { get; init; } = "";

    public DashboardTestState State { get; init; }

    public PreceptOutcome? Outcome { get; init; }

    public long DurationMs { get; init; }

    public int Attempt { get; init; } = 1;

    public int MaxAttempts { get; init; } = 1;
}

internal sealed record DashboardLogEntry
{
    public string TestId { get; init; } = "";

    public int Attempt { get; init; } = 1;

    public IReadOnlyList<string> Lines { get; init; } = [];
}

internal sealed record DashboardLiveSession
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public string Kind { get; init; } = "";
}

/// <summary>What a dashboard that joined late has missed: every test so far, and the running ones' logs.</summary>
internal sealed record SnapshotMessage : DashboardMessage
{
    public IReadOnlyList<DashboardTestRow> Tests { get; init; } = [];

    public IReadOnlyList<DashboardLogEntry> Logs { get; init; } = [];

    public IReadOnlyList<DashboardLiveSession> Sessions { get; init; } = [];
}

internal sealed record TestStartingMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string ClassName { get; init; } = "";

    public string SuiteName { get; init; } = "";

    public DateTimeOffset StartTime { get; init; }

    public IReadOnlyList<string> Categories { get; init; } = [];

    public int MaxAttempts { get; init; } = 1;
}

/// <summary>A retry has begun. Without it the page could not say "attempt 2 of 3" until the test ended.</summary>
internal sealed record AttemptStartingMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public int Attempt { get; init; }
}

internal sealed record LogMessage : DashboardMessage
{
    public IReadOnlyList<DashboardLogEntry> Entries { get; init; } = [];
}

internal sealed record DashboardFailure
{
    public string Type { get; init; } = "";

    public string Message { get; init; } = "";

    public string? StackTrace { get; init; }
}

internal sealed record DashboardArtifact
{
    public string Path { get; init; } = "";

    public string Description { get; init; } = "";
}

/// <summary>A verdict, with the test's whole log: it replaces whatever live lines the page had.</summary>
internal sealed record TestFinishedMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string ClassName { get; init; } = "";

    public PreceptOutcome Outcome { get; init; }

    public DateTimeOffset StartTime { get; init; }

    public DateTimeOffset EndTime { get; init; }

    public long DurationMs { get; init; }

    public int Attempts { get; init; } = 1;

    public int MaxAttempts { get; init; } = 1;

    public string? SkipReason { get; init; }

    public DashboardFailure? Failure { get; init; }

    public IReadOnlyList<string> Messages { get; init; } = [];

    public IReadOnlyList<DashboardArtifact> Artifacts { get; init; } = [];
}

internal sealed record LiveSessionAttachedMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";

    public string Kind { get; init; } = "";
}

internal sealed record LiveSessionDetachedMessage : DashboardMessage
{
    public string TestId { get; init; } = "";

    public string Session { get; init; } = "";
}

/// <summary>Messages the run could not queue since it last said so.</summary>
internal sealed record DroppedMessage : DashboardMessage
{
    public int Count { get; init; }
}

internal sealed record RunFinishedMessage : DashboardMessage
{
    public DateTimeOffset EndTime { get; init; }

    public int Passed { get; init; }

    public int Failed { get; init; }

    public int Skipped { get; init; }

    public int Inconclusive { get; init; }
}
```

`src/Precept.Core/Dashboard/DashboardProtocol.cs`:

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Precept.Dashboard;

internal static class DashboardProtocol
{
    /// <summary>
    /// Raised only for a change an older receiver would misread. A new message or a new field is not
    /// such a change: both are ignored by a receiver that does not know them.
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// The largest text message either side accepts. The runner trims logs to stay well under it, so
    /// a message this large means a broken peer, and the receiver closes the connection.
    /// </summary>
    public const int MaxMessageBytes = 4 * 1024 * 1024;

    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        // Not every writer puts "type" first; a hand-written peer or a future one may not.
        AllowOutOfOrderMetadataProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static byte[] Serialize(DashboardMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Json);

    public static DashboardMessage? Deserialize(ReadOnlySpan<byte> utf8)
    {
        try
        {
            return JsonSerializer.Deserialize<DashboardMessage>(utf8, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
```

In `src/Precept.Core/AssemblyInfo.cs`, add after the existing attributes:

```csharp
// The dashboard tool compiles against the same protocol records as the runner, so the two cannot
// drift apart; the protocol is not part of the API a test author sees.
[assembly: InternalsVisibleTo("Precept.Dashboard")]
```

- [ ] **Step 4: Run the tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardProtocolTests/*"`
Expected: 6 passed.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Core tests/Precept.Tests/DashboardProtocolTests.cs
git commit -m "feat: dashboard protocol messages"
```

---

### Task 3: The address file and WebSocket text helper

**Files:**
- Create: `src/Precept.Core/Dashboard/DashboardAddress.cs`
- Create: `src/Precept.Core/Dashboard/WebSocketText.cs`
- Test: `tests/Precept.Tests/DashboardAddressFileTests.cs`

**Interfaces:**
- Consumes: `DashboardProtocol.Json` (Task 2).
- Produces: `DashboardAddress(int Port, string Token, int Protocol, int Pid, string Version)` with `Uri RunsUri`, `string PageUrl`; `DashboardAddressFile.PathVariable` (`"PRECEPT_DASHBOARD_FILE"`), `ResolvePath(Func<string, string?>? environment = null) : string`, `TryRead(string path, Func<int, bool>? isAlive = null) : DashboardAddress?`, `Write(string path, DashboardAddress address)`, `Delete(string path, int pid)`, `IsProcessAlive(int pid) : bool`; `WebSocketText.SendAsync(WebSocket, ReadOnlyMemory<byte>, CancellationToken) : Task`, `WebSocketText.ReceiveAsync(WebSocket, int maxBytes, CancellationToken) : Task<byte[]?>`.

- [ ] **Step 1: Write the failing tests**

`tests/Precept.Tests/DashboardAddressFileTests.cs`:

```csharp
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard address file")]
[TestCategory("unit")]
public class DashboardAddressFileTests
{
    private static readonly DashboardAddress Address =
        new(5391, "secret", DashboardProtocol.Version, System.Environment.ProcessId, "1.0.0");

    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-dashboard").FullName, "nested", "dashboard.json");

    [Test("An address written by the dashboard is read back by a run")]
    public void RoundTrips()
    {
        var path = TempFile();

        DashboardAddressFile.Write(path, Address);

        Check.Equal(Address, DashboardAddressFile.TryRead(path), "the run sees what the dashboard wrote, and the folder is created");
    }

    [Test("Only its owner can read the address file")]
    public void OwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var path = TempFile();
        DashboardAddressFile.Write(path, Address);

        Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path), "the token in it is a credential");
    }

    [Test("A file left by a dashboard that is no longer running counts as absent")]
    public void DeadPidIsAbsent()
    {
        var path = TempFile();
        DashboardAddressFile.Write(path, Address);

        Check.True(DashboardAddressFile.TryRead(path, _ => false) is null, "a crashed dashboard must not leave runs connecting to nothing");
    }

    [Test("A missing, malformed or empty file counts as absent")]
    public async Task BrokenFilesAreAbsent()
    {
        var path = TempFile();
        Check.True(DashboardAddressFile.TryRead(path) is null, "missing");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "{ nope");
        Check.True(DashboardAddressFile.TryRead(path) is null, "malformed");

        await File.WriteAllTextAsync(path, """{"port":0}""");
        Check.True(DashboardAddressFile.TryRead(path) is null, "no port and no token");
    }

    [Test("A dashboard only deletes its own address file")]
    public void DeletesOnlyItsOwn()
    {
        var path = TempFile();
        DashboardAddressFile.Write(path, Address with { Pid = 1 });

        DashboardAddressFile.Delete(path, System.Environment.ProcessId);
        Check.True(File.Exists(path), "another dashboard's file is left alone");

        DashboardAddressFile.Delete(path, 1);
        Check.False(File.Exists(path), "its own file is removed");
    }

    [Test("PRECEPT_DASHBOARD_FILE moves the address file")]
    public void PathCanBeOverridden()
    {
        Check.Equal(
            "/elsewhere/dashboard.json",
            DashboardAddressFile.ResolvePath(name => name == DashboardAddressFile.PathVariable ? "/elsewhere/dashboard.json" : null),
            "the variable wins");

        Check.True(
            DashboardAddressFile.ResolvePath(_ => null).EndsWith(Path.Combine(".precept", "dashboard.json"), StringComparison.Ordinal),
            "the default is under the home directory");
    }
}
```

- [ ] **Step 2: Run it and watch it fail**

Run: `dotnet build tests/Precept.Tests`
Expected: build error, `The type or namespace name 'DashboardAddress' could not be found`.

- [ ] **Step 3: Implement the address file**

`src/Precept.Core/Dashboard/DashboardAddress.cs`:

```csharp
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Precept.Dashboard;

/// <summary>Where a running dashboard listens, and the token a run must present to it.</summary>
internal sealed record DashboardAddress(int Port, string Token, int Protocol, int Pid, string Version)
{
    [JsonIgnore]
    public Uri RunsUri => new($"ws://127.0.0.1:{Port}/runs");

    [JsonIgnore]
    public string PageUrl => $"http://127.0.0.1:{Port}/";
}

/// <summary>
/// The file a running dashboard announces itself in. Runs find the dashboard by reading it, so no
/// test process ever has to listen on a port.
/// </summary>
internal static class DashboardAddressFile
{
    public const string PathVariable = "PRECEPT_DASHBOARD_FILE";

    public static string ResolvePath(Func<string, string?>? environment = null)
    {
        var overridden = (environment ?? System.Environment.GetEnvironmentVariable)(PathVariable);

        return string.IsNullOrWhiteSpace(overridden)
            ? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".precept", "dashboard.json")
            : overridden;
    }

    /// <summary>
    /// The address in <paramref name="path"/>, or <see langword="null"/> when the file is missing,
    /// unreadable or malformed, or was left by a dashboard that is no longer running.
    /// </summary>
    public static DashboardAddress? TryRead(string path, Func<int, bool>? isAlive = null)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var address = JsonSerializer.Deserialize<DashboardAddress>(File.ReadAllBytes(path), DashboardProtocol.Json);
            if (address is null || address.Port <= 0 || string.IsNullOrEmpty(address.Token))
            {
                return null;
            }

            return (isAlive ?? IsProcessAlive)(address.Pid) ? address : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void Write(string path, DashboardAddress address)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        // Written beside and moved into place, so a run polling the file never reads half of it.
        // Deleted first because a create mode applies only to a file that does not exist yet.
        var temporary = path + ".tmp";
        File.Delete(temporary);

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        {
            JsonSerializer.Serialize(stream, address, DashboardProtocol.Json);
        }

        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    /// Removes the file if it still names <paramref name="pid"/>. A second dashboard may have
    /// replaced it since, and its file is not this one's to delete.
    /// </summary>
    public static void Delete(string path, int pid)
    {
        try
        {
            if (TryRead(path, _ => true) is { } address && address.Pid == pid)
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leaving it is harmless: its pid is dead once this process exits, and dead means absent.
        }
    }

    internal static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }
}
```

`src/Precept.Core/Dashboard/WebSocketText.cs`:

```csharp
using System.Buffers;
using System.Net.WebSockets;

namespace Precept.Dashboard;

/// <summary>Whole text messages over a WebSocket, which hands them over in fragments.</summary>
internal static class WebSocketText
{
    public static Task SendAsync(WebSocket socket, ReadOnlyMemory<byte> utf8, CancellationToken cancellationToken) =>
        socket.SendAsync(utf8, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).AsTask();

    /// <summary>
    /// Reads one whole text message. <see langword="null"/> when the peer closed the socket, sent
    /// binary, or sent more than <paramref name="maxBytes"/>; each of those ends the conversation.
    /// </summary>
    public static async Task<byte[]?> ReceiveAsync(WebSocket socket, int maxBytes, CancellationToken cancellationToken)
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
                return result.MessageType == WebSocketMessageType.Text ? buffer.WrittenSpan.ToArray() : null;
            }
        }
    }
}
```

- [ ] **Step 4: Run the tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardAddressFileTests/*"`
Expected: 6 passed.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.Core/Dashboard tests/Precept.Tests/DashboardAddressFileTests.cs
git commit -m "feat: the dashboard address file"
```

---

### Task 4: Transport and connection

**Files:**
- Create: `src/Precept.TestPlatform/Dashboard/IDashboardTransport.cs`
- Create: `src/Precept.TestPlatform/Dashboard/DashboardConnection.cs`
- Create: `tests/Precept.Tests/DashboardFakes.cs`
- Test: `tests/Precept.Tests/DashboardConnectionTests.cs`

**Interfaces:**
- Consumes: messages and `DashboardProtocol` (Task 2); `DashboardAddress`, `WebSocketText` (Task 3).
- Produces: `IDashboardTransport { Task SendAsync(DashboardMessage, CancellationToken); Task<DashboardMessage?> ReceiveAsync(CancellationToken); ValueTask DisposeAsync(); }`; `WebSocketTransport.ConnectAsync(DashboardAddress, CancellationToken) : Task<IDashboardTransport>`; `DashboardHandshake(DashboardConnection? Connection, RejectedMessage? Rejection)`; `DashboardConnection.QueueCapacity` (1024), `OpenAsync(IDashboardTransport, HelloMessage, TimeSpan timeout, CancellationToken) : Task<DashboardHandshake>`, `Post(DashboardMessage) : bool`, `int Dropped`, `Task Closed`, `CompleteAsync(TimeSpan grace) : Task`, `DisposeAsync()`. Test helpers: `FakeTransport`, `DashboardTestData.Starting(id)`, `DashboardTestData.Report(id, outcome)`, `DashboardTestData.Context(id, attempt)`, `Eventually.Until(Func<bool>, string)`.

- [ ] **Step 1: Write the test fakes**

`tests/Precept.Tests/DashboardFakes.cs`:

```csharp
using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

/// <summary>A dashboard connection with no socket: replies are scripted and sends are recorded.</summary>
internal sealed class FakeTransport : IDashboardTransport
{
    private readonly Channel<DashboardMessage?> _incoming = Channel.CreateUnbounded<DashboardMessage?>();
    private readonly ConcurrentQueue<DashboardMessage> _sent = new();
    private TaskCompletionSource _gate = Open();

    public IReadOnlyList<DashboardMessage> Sent => [.. _sent];

    public bool Disposed { get; private set; }

    /// <summary>Every send after this throws, the way a socket to a dashboard that exited does.</summary>
    public bool FailSends { get; set; }

    public void Reply(DashboardMessage? message) => _incoming.Writer.TryWrite(message);

    /// <summary>Every send after this waits, the way a dashboard that stopped reading looks.</summary>
    public void Block() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _gate.TrySetResult();

    public async Task SendAsync(DashboardMessage message, CancellationToken cancellationToken)
    {
        await _gate.Task.WaitAsync(cancellationToken);

        if (FailSends)
        {
            throw new IOException("the dashboard went away");
        }

        _sent.Enqueue(message);
    }

    public async Task<DashboardMessage?> ReceiveAsync(CancellationToken cancellationToken) =>
        await _incoming.Reader.ReadAsync(cancellationToken);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    private static TaskCompletionSource Open()
    {
        var gate = new TaskCompletionSource();
        gate.SetResult();
        return gate;
    }
}

internal static class Eventually
{
    /// <summary>Waits up to five seconds for a pump on another thread to catch up.</summary>
    public static async Task Until(Func<bool> condition, string because)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new PreceptAssertionException($"Timed out waiting: {because}");
            }

            await Task.Delay(10);
        }
    }
}

internal static class DashboardTestData
{
    private static readonly IServiceProvider Services = new ServiceCollection().BuildServiceProvider();

    public static PreceptTestStarting Starting(string id) => new()
    {
        TestId = id,
        DisplayName = id,
        ClassName = "Acme.Tests.Checkout",
        SuiteName = "Checkout",
        StartTime = DateTimeOffset.UtcNow,
    };

    public static PreceptTestReport Report(string id, PreceptOutcome outcome, IReadOnlyList<string>? messages = null)
    {
        var now = DateTimeOffset.UtcNow;

        return new PreceptTestReport
        {
            TestId = id,
            DisplayName = id,
            ClassName = "Acme.Tests.Checkout",
            SuiteName = "Checkout",
            MethodName = id,
            Outcome = outcome,
            StartTime = now,
            EndTime = now,
            Duration = TimeSpan.FromMilliseconds(12),
            Messages = messages ?? [],
            Failure = outcome is PreceptOutcome.Failed ? new PreceptAssertionException("expected 2 but got 3") : null,
        };
    }

    public static PreceptTestContext Context(string id, int attempt = 1) =>
        new(id, id, "Acme.Tests.Checkout", id, [], Services, CancellationToken.None) { Attempt = attempt };
}
```

- [ ] **Step 2: Write the failing tests**

`tests/Precept.Tests/DashboardConnectionTests.cs`:

```csharp
using System.Diagnostics;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard connection")]
[TestCategory("unit")]
public class DashboardConnectionTests
{
    private static readonly HelloMessage Hello = new() { Token = "t", Protocol = DashboardProtocol.Version, RunId = "run" };
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2);

    private static async Task<(DashboardConnection Connection, FakeTransport Transport)> WelcomedAsync()
    {
        var transport = new FakeTransport();
        transport.Reply(new WelcomeMessage { Protocol = DashboardProtocol.Version });

        var handshake = await DashboardConnection.OpenAsync(transport, Hello, Timeout, CancellationToken.None);
        return (handshake.Connection!, transport);
    }

    [Test("A welcomed run gets a connection, and introduced itself first")]
    public async Task Welcome()
    {
        var (connection, transport) = await WelcomedAsync();

        Check.True(transport.Sent[0] is HelloMessage { Token: "t" }, "the hello, with the token, goes before anything else");
        await connection.DisposeAsync();
    }

    [Test("A rejected run is told why and holds no connection")]
    public async Task Rejected()
    {
        var transport = new FakeTransport();
        transport.Reply(new RejectedMessage { Reason = "protocol", Protocol = 2 });

        var handshake = await DashboardConnection.OpenAsync(transport, Hello, Timeout, CancellationToken.None);

        Check.True(handshake.Connection is null, "a refused run streams nothing");
        Check.Equal("protocol", handshake.Rejection?.Reason, "the reason reaches the run");
        Check.True(transport.Disposed, "the socket is closed");
    }

    [Test("A dashboard that never answers costs the handshake timeout and no more")]
    public async Task NoAnswer()
    {
        var transport = new FakeTransport();
        var stopwatch = Stopwatch.StartNew();

        var handshake = await DashboardConnection.OpenAsync(transport, Hello, TimeSpan.FromMilliseconds(200), CancellationToken.None);

        Check.True(handshake.Connection is null && handshake.Rejection is null, "no connection and no reason");
        Check.True(stopwatch.ElapsedMilliseconds < 2_000, $"gave up after {stopwatch.ElapsedMilliseconds} ms");
    }

    [Test("Posting never waits for a dashboard that has stopped reading")]
    public async Task PostingNeverBlocks()
    {
        var (connection, transport) = await WelcomedAsync();
        transport.Block();

        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 5_000; i++)
        {
            connection.Post(new AttemptStartingMessage { TestId = $"t{i}", Attempt = 2 });
        }

        stopwatch.Stop();

        Check.True(stopwatch.ElapsedMilliseconds < 1_000, $"5000 posts took {stopwatch.ElapsedMilliseconds} ms against a stuck dashboard");
        Check.True(connection.Dropped >= 5_000 - DashboardConnection.QueueCapacity - 1, $"overflow is counted ({connection.Dropped})");

        transport.Release();
        await connection.CompleteAsync(Timeout);
    }

    [Test("Dropped messages are reported to the dashboard")]
    public async Task DropsAreReported()
    {
        var (connection, transport) = await WelcomedAsync();
        transport.Block();

        for (var i = 0; i < DashboardConnection.QueueCapacity + 10; i++)
        {
            connection.Post(new AttemptStartingMessage { TestId = $"t{i}", Attempt = 2 });
        }

        transport.Release();
        await connection.CompleteAsync(Timeout);

        Check.True(connection.Dropped > 0, "the queue overflowed");
        Check.Equal(connection.Dropped, transport.Sent.OfType<DroppedMessage>().Sum(d => d.Count), "every dropped message is accounted for");
    }

    [Test("A dashboard that goes away closes the connection")]
    public async Task TransportFailureCloses()
    {
        var (connection, transport) = await WelcomedAsync();
        transport.FailSends = true;

        connection.Post(new DroppedMessage { Count = 1 });

        await connection.Closed.WaitAsync(Timeout);
        Check.True(connection.Closed.IsCompleted, "the feed can see the connection is gone");
        await connection.DisposeAsync();
    }
}
```

- [ ] **Step 3: Run them and watch them fail**

Run: `dotnet build tests/Precept.Tests`
Expected: build error, `The type or namespace name 'IDashboardTransport' could not be found`.

- [ ] **Step 4: Implement the transport**

`src/Precept.TestPlatform/Dashboard/IDashboardTransport.cs`:

```csharp
using System.Net.WebSockets;
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>A connection to a dashboard, as the feed sees it. An interface so it can be tested with no socket.</summary>
internal interface IDashboardTransport : IAsyncDisposable
{
    Task SendAsync(DashboardMessage message, CancellationToken cancellationToken);

    /// <summary>The next message, or <see langword="null"/> once the dashboard has closed the connection.</summary>
    Task<DashboardMessage?> ReceiveAsync(CancellationToken cancellationToken);
}

internal sealed class WebSocketTransport : IDashboardTransport
{
    private readonly ClientWebSocket _socket;

    private WebSocketTransport(ClientWebSocket socket) => _socket = socket;

    public static async Task<IDashboardTransport> ConnectAsync(DashboardAddress address, CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        try
        {
            await socket.ConnectAsync(address.RunsUri, cancellationToken).ConfigureAwait(false);
            return new WebSocketTransport(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public Task SendAsync(DashboardMessage message, CancellationToken cancellationToken) =>
        WebSocketText.SendAsync(_socket, DashboardProtocol.Serialize(message), cancellationToken);

    public async Task<DashboardMessage?> ReceiveAsync(CancellationToken cancellationToken)
    {
        var bytes = await WebSocketText.ReceiveAsync(_socket, DashboardProtocol.MaxMessageBytes, cancellationToken).ConfigureAwait(false);

        // Malformed is not closed: it is a message this side cannot read, which is the same as one it does not know.
        return bytes is null ? null : DashboardProtocol.Deserialize(bytes) ?? new DashboardMessage();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "run finished", timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // The dashboard is already gone; there is nobody to say goodbye to.
        }
        finally
        {
            _socket.Dispose();
        }
    }
}
```

`src/Precept.TestPlatform/Dashboard/DashboardConnection.cs`:

```csharp
using System.Threading.Channels;
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

internal sealed record DashboardHandshake(DashboardConnection? Connection, RejectedMessage? Rejection);

/// <summary>
/// One accepted connection to a dashboard. Posting is a non-blocking write into a bounded queue and
/// a single pump owns the socket, so a dashboard that stops reading costs a test nothing.
/// </summary>
/// <remarks>
/// Overflow is counted rather than waited on, for the same reason the reporting pipeline counts
/// it: waiting here would be a test thread waiting on a browser tab.
/// </remarks>
internal sealed class DashboardConnection : IAsyncDisposable
{
    public const int QueueCapacity = 1024;

    private readonly IDashboardTransport _transport;
    private readonly Channel<DashboardMessage> _queue = Channel.CreateBounded<DashboardMessage>(
        new BoundedChannelOptions(QueueCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;

    private int _droppedSinceReported;
    private int _droppedTotal;

    private DashboardConnection(IDashboardTransport transport)
    {
        _transport = transport;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Messages that did not fit, over the connection's life.</summary>
    public int Dropped => Volatile.Read(ref _droppedTotal);

    /// <summary>Completes once nothing more can be sent: the dashboard went away, or the run ended.</summary>
    public Task Closed => _pump;

    public static async Task<DashboardHandshake> OpenAsync(
        IDashboardTransport transport,
        HelloMessage hello,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        try
        {
            await transport.SendAsync(hello, linked.Token).ConfigureAwait(false);

            switch (await transport.ReceiveAsync(linked.Token).ConfigureAwait(false))
            {
                case WelcomeMessage:
                    return new DashboardHandshake(new DashboardConnection(transport), null);

                case RejectedMessage rejected:
                    await transport.DisposeAsync().ConfigureAwait(false);
                    return new DashboardHandshake(null, rejected);
            }
        }
        catch (Exception)
        {
            // A dashboard mid-start, mid-exit, or not a dashboard at all. The run carries on without one.
        }

        await transport.DisposeAsync().ConfigureAwait(false);
        return new DashboardHandshake(null, null);
    }

    public bool Post(DashboardMessage message)
    {
        if (_queue.Writer.TryWrite(message))
        {
            return true;
        }

        Interlocked.Increment(ref _droppedSinceReported);
        Interlocked.Increment(ref _droppedTotal);
        return false;
    }

    /// <summary>
    /// Sends what is queued, for at most <paramref name="grace"/>, then closes. A run's end waits no
    /// longer than that for a dashboard, however slowly it is reading.
    /// </summary>
    public async Task CompleteAsync(TimeSpan grace)
    {
        _queue.Writer.TryComplete();
        await Task.WhenAny(_pump, Task.Delay(grace)).ConfigureAwait(false);
        await _stop.CancelAsync().ConfigureAwait(false);
        await _pump.ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await CompleteAsync(TimeSpan.Zero).ConfigureAwait(false);

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var message in _queue.Reader.ReadAllAsync(_stop.Token).ConfigureAwait(false))
            {
                // Said before the next message rather than at the end, so the page can show the gap where it happened.
                await ReportDropsAsync().ConfigureAwait(false);
                await _transport.SendAsync(message, _stop.Token).ConfigureAwait(false);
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
        }
    }

    private async Task ReportDropsAsync()
    {
        var dropped = Interlocked.Exchange(ref _droppedSinceReported, 0);
        if (dropped > 0)
        {
            await _transport.SendAsync(new DroppedMessage { Count = dropped }, _stop.Token).ConfigureAwait(false);
        }
    }
}
```

- [ ] **Step 5: Run the tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardConnectionTests/*"`
Expected: 6 passed.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.TestPlatform/Dashboard tests/Precept.Tests/DashboardFakes.cs tests/Precept.Tests/DashboardConnectionTests.cs
git commit -m "feat: dashboard connection with a non-blocking queue"
```

---

### Task 5: The locator

**Files:**
- Create: `src/Precept.TestPlatform/Dashboard/DashboardLocator.cs`
- Test: `tests/Precept.Tests/DashboardLocatorTests.cs`

**Interfaces:**
- Consumes: `DashboardAddressFile` (Task 3).
- Produces: `DashboardLocator(string path, Func<int, bool>? isAlive = null)` with `Poll() : DashboardAddress?` and `Forget()`.

- [ ] **Step 1: Write the failing tests**

`tests/Precept.Tests/DashboardLocatorTests.cs`:

```csharp
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard locator")]
[TestCategory("unit")]
public class DashboardLocatorTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-locator").FullName, "dashboard.json");

    private static DashboardAddress Address(int pid) => new(4321, "secret", DashboardProtocol.Version, pid, "test");

    [Test("A dashboard that starts after the run is noticed, once")]
    public void NoticesAppearance()
    {
        var path = TempFile();
        var locator = new DashboardLocator(path);

        Check.True(locator.Poll() is null, "nothing is running yet");

        DashboardAddressFile.Write(path, Address(System.Environment.ProcessId));
        Check.Equal(4321, locator.Poll()?.Port, "the new file is read");
        Check.True(locator.Poll() is null, "an unchanged file is not offered again");

        locator.Forget();
        Check.Equal(4321, locator.Poll()?.Port, "after a lost connection the same file is offered again");
    }

    [Test("A stale file is read once, not on every poll")]
    public void StaleFileIsReadOnce()
    {
        var path = TempFile();
        DashboardAddressFile.Write(path, Address(pid: 1));

        var reads = 0;
        var locator = new DashboardLocator(path, _ => { reads++; return false; });

        locator.Poll();
        locator.Poll();
        locator.Poll();

        Check.Equal(1, reads, "a run with a dead dashboard's file pays for one read, then only timestamps");
    }
}
```

- [ ] **Step 2: Run them and watch them fail**

Run: `dotnet build tests/Precept.Tests`
Expected: build error, `The type or namespace name 'DashboardLocator' could not be found`.

- [ ] **Step 3: Implement the locator**

`src/Precept.TestPlatform/Dashboard/DashboardLocator.cs`:

```csharp
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// Notices a dashboard appearing. Each check reads one timestamp, and the file itself is parsed only
/// when that timestamp moves, so a run with no dashboard pays almost nothing for looking.
/// </summary>
internal sealed class DashboardLocator(string path, Func<int, bool>? isAlive = null)
{
    private DateTime _lastSeen = DateTime.MinValue;

    public DashboardAddress? Poll()
    {
        DateTime stamp;
        try
        {
            // A missing file reports 1601-01-01 rather than throwing, which is a timestamp like any other.
            stamp = File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (stamp == _lastSeen)
        {
            return null;
        }

        _lastSeen = stamp;
        return DashboardAddressFile.TryRead(path, isAlive);
    }

    /// <summary>Makes the next poll read the file even if it has not changed: a connection to it was lost.</summary>
    public void Forget() => _lastSeen = DateTime.MinValue;
}
```

- [ ] **Step 4: Run the tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardLocatorTests/*"`
Expected: 2 passed.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.TestPlatform/Dashboard/DashboardLocator.cs tests/Precept.Tests/DashboardLocatorTests.cs
git commit -m "feat: notice a dashboard starting mid-run"
```

---

### Task 6: The attempt observer

**Files:**
- Create: `src/Precept.TestPlatform/Execution/ITestAttemptObserver.cs`
- Modify: `src/Precept.TestPlatform/Execution/PreceptTestExecutor.cs` (constructor at lines 37–55; `RunAttemptAsync` after `using var scope = PreceptTestContext.Enter(context);` and before its final `return new PreceptTestResult`)
- Modify: `src/Precept.Core/Execution/PreceptTestContext.cs` (after `Messages`, line 117)
- Test: `tests/Precept.Tests/ExecutionTests.cs`

**Interfaces:**
- Produces: `ITestAttemptObserver { void AttemptStarted(PreceptTestContext); void AttemptEnded(PreceptTestContext); }`; `PreceptTestExecutor(IServiceProvider services, PreceptRunDeadline? deadline = null, Func<bool>? debuggerAttached = null, ITestAttemptObserver? observer = null)`; `PreceptTestContext.MessageCount` (internal `int`).

- [ ] **Step 1: Write the failing test**

Add to `tests/Precept.Tests/ExecutionTests.cs`, inside the class:

```csharp
    [Test("An observer is told about every attempt, in order")]
    public async Task ObserverSeesEveryAttempt()
    {
        RetryFixture.Attempts = 0;
        var observer = new RecordingAttemptObserver();

        await new PreceptTestExecutor(Services, observer: observer)
            .RunAsync(Case<RetryFixture>(nameof(RetryFixture.EventuallyPasses)), CancellationToken.None);

        Check.Equal("start 1,end 1,start 2,end 2,start 3,end 3", string.Join(",", observer.Events), "each attempt is bracketed, with its own number");
        Check.True(observer.MessageCounts.All(count => count >= 1), "each attempt's own log is readable while it is live");
    }

    private sealed class RecordingAttemptObserver : ITestAttemptObserver
    {
        public List<string> Events { get; } = [];

        public List<int> MessageCounts { get; } = [];

        public void AttemptStarted(PreceptTestContext context) => Events.Add($"start {context.Attempt}");

        public void AttemptEnded(PreceptTestContext context)
        {
            Events.Add($"end {context.Attempt}");
            MessageCounts.Add(context.MessageCount);
        }
    }
```

- [ ] **Step 2: Run it and watch it fail**

Run: `dotnet build tests/Precept.Tests`
Expected: build error, `The type or namespace name 'ITestAttemptObserver' could not be found`.

- [ ] **Step 3: Implement**

`src/Precept.TestPlatform/Execution/ITestAttemptObserver.cs`:

```csharp
namespace Precept.TestPlatform.Execution;

/// <summary>
/// Told when each attempt of a test starts and ends, on the test's own flow. It is on the execution
/// path, so an implementation must not block and must not throw.
/// </summary>
internal interface ITestAttemptObserver
{
    void AttemptStarted(PreceptTestContext context);

    void AttemptEnded(PreceptTestContext context);
}
```

In `PreceptTestExecutor.cs` add the field and constructor parameter:

```csharp
    private readonly ITestAttemptObserver? _observer;
```

```csharp
    /// <param name="observer">Told about each attempt as it starts and ends — the dashboard feed, when there is one.</param>
    public PreceptTestExecutor(
        IServiceProvider services,
        PreceptRunDeadline? deadline = null,
        Func<bool>? debuggerAttached = null,
        ITestAttemptObserver? observer = null)
    {
        _services = services;
        _deadline = deadline;
        _debuggerAttached = debuggerAttached ?? (static () => Debugger.IsAttached);
        _observer = observer;
    }
```

In `RunAttemptAsync`, directly after `using var scope = PreceptTestContext.Enter(context);`:

```csharp
        _observer?.AttemptStarted(context);
```

and directly before the method's final `return new PreceptTestResult`, after `context.DiscardEmptyArtifactDirectory();`:

```csharp
        _observer?.AttemptEnded(context);
```

In `src/Precept.Core/Execution/PreceptTestContext.cs`, after the `Messages` property:

```csharp
    /// <summary>
    /// How many lines have been logged, without copying them. The dashboard feed reads a running
    /// test's log twice a second and copies it only when this has moved.
    /// </summary>
    internal int MessageCount => _messages.Count;
```

- [ ] **Step 4: Run the execution tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/ExecutionTests/*"`
Expected: all pass, including the new one.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.TestPlatform/Execution src/Precept.Core/Execution/PreceptTestContext.cs tests/Precept.Tests/ExecutionTests.cs
git commit -m "feat: let the runner observe each test attempt"
```

---

### Task 7: The feed

**Files:**
- Create: `src/Precept.TestPlatform/Dashboard/DashboardFeed.cs`
- Create: `src/Precept.TestPlatform/Dashboard/LiveViewRegistry.cs`
- Test: `tests/Precept.Tests/DashboardFeedTests.cs`, `tests/Precept.Tests/LiveViewRegistryTests.cs`

**Interfaces:**
- Consumes: `DashboardConnection`, `IDashboardTransport`, `WebSocketTransport` (Task 4); `DashboardLocator` (Task 5); `ITestAttemptObserver`, `MessageCount` (Task 6); `PreceptReportDiagnostic` and `PreceptReportSeverity` (existing, `Precept.TestPlatform.Reporting`).
- Produces: `delegate Task<IDashboardTransport> DashboardConnector(DashboardAddress, CancellationToken)`; `DashboardFeed.Create(PreceptSettings, string assemblyName, int testCount, PreceptReportDiagnostic, LiveViewRegistry?) : DashboardFeed?`; `internal DashboardFeed(HelloMessage, DashboardLocator, DashboardConnector, PreceptReportDiagnostic, LiveViewRegistry? = null)`; `Start()`, `internal Task TickAsync()`, `bool IsConnected`, `TestStarting(PreceptTestStarting, int maxAttempts)`, `TestFinished(PreceptTestReport, int maxAttempts)`, `AttemptStarted/AttemptEnded(PreceptTestContext)`, `CompleteAsync() : Task`; constants `MaxLogLines` (5000), `MaxLineLength` (4000), `MaxLinesPerTick` (1000), `MaxLogChars` (1,000,000), `ShutdownGrace` (2 s). `LiveViewRegistry : IPreceptLiveView` with `internal IReadOnlyList<DashboardLiveSession> Attached` and `internal void Connect(Action<DashboardMessage>? publish)`.

- [ ] **Step 1: Write the failing tests**

`tests/Precept.Tests/DashboardFeedTests.cs`:

```csharp
using System.Diagnostics;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using Precept.TestPlatform.Reporting;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

[TestSuite("Dashboard feed")]
[TestCategory("unit")]
public class DashboardFeedTests
{
    private sealed class Harness
    {
        public Harness(params FakeTransport[] transports)
        {
            Path = System.IO.Path.Combine(Directory.CreateTempSubdirectory("precept-feed").FullName, "dashboard.json");
            Transports = new Queue<FakeTransport>(transports.Length == 0 ? [Welcoming()] : transports);

            Feed = new DashboardFeed(
                new HelloMessage { RunId = "run", Protocol = DashboardProtocol.Version },
                new DashboardLocator(Path),
                (_, _) =>
                {
                    Connects++;
                    Current = Transports.Dequeue();
                    return Task.FromResult<IDashboardTransport>(Current);
                },
                (line, _, _) =>
                {
                    lock (Lines)
                    {
                        Lines.Add(line);
                    }

                    return Task.CompletedTask;
                });
        }

        public string Path { get; }

        public Queue<FakeTransport> Transports { get; }

        public FakeTransport Current { get; private set; } = null!;

        public DashboardFeed Feed { get; }

        public int Connects { get; private set; }

        public List<string> Lines { get; } = [];

        public void Announce(string token = "secret") =>
            DashboardAddressFile.Write(Path, new DashboardAddress(1234, token, DashboardProtocol.Version, System.Environment.ProcessId, "test"));

        public async Task ConnectAsync()
        {
            Announce();
            await Feed.TickAsync();
            Check.True(Feed.IsConnected, "the feed joined the announced dashboard");
        }

        public static FakeTransport Welcoming()
        {
            var transport = new FakeTransport();
            transport.Reply(new WelcomeMessage { Protocol = DashboardProtocol.Version });
            return transport;
        }
    }

    [Test("A run on CI, or with the dashboard switched off, never looks for one")]
    public void GatedOnSettings()
    {
        static DashboardFeed? Create(PreceptSettings settings) =>
            DashboardFeed.Create(settings, "Acme.Tests", 1, (_, _, _) => Task.CompletedTask, registry: null);

        Check.True(Create(new PreceptSettings { IsContinuousIntegration = true }) is null, "CI never looks");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = false, Dashboard = { Enabled = false } }) is null, "switched off never looks");
        Check.True(Create(new PreceptSettings { IsContinuousIntegration = false }) is not null, "a local run looks");
    }

    [Test("With no dashboard running, nothing is connected and nothing is said")]
    public async Task NoDashboard()
    {
        var harness = new Harness();

        await harness.Feed.TickAsync();

        Check.False(harness.Feed.IsConnected, "nothing to connect to");
        Check.Equal(0, harness.Connects, "no connection was attempted");
        Check.Equal(0, harness.Lines.Count, "a run with no dashboard prints nothing about one");
    }

    [Test("A dashboard that appears is joined with its token, and the run says where")]
    public async Task JoinsWithTheToken()
    {
        var harness = new Harness();

        await harness.ConnectAsync();

        Check.True(harness.Current.Sent[0] is HelloMessage { Token: "secret", RunId: "run" }, "the token from the file is presented");
        Check.True(harness.Lines.Any(l => l.Contains("http://127.0.0.1:1234/", StringComparison.Ordinal)), "the console says where to look");
        await harness.Feed.CompleteAsync();
    }

    [Test("Joining late sends what has happened so far")]
    public async Task LateJoinSendsASnapshot()
    {
        var harness = new Harness();
        var running = Context("b");

        harness.Feed.TestStarting(Starting("a"), maxAttempts: 1);
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), maxAttempts: 1);
        harness.Feed.TestStarting(Starting("b"), maxAttempts: 3);
        harness.Feed.AttemptStarted(running);
        running.Log("step one");

        await harness.ConnectAsync();
        await Eventually.Until(() => harness.Current.Sent.OfType<SnapshotMessage>().Any(), "the snapshot is sent");

        var snapshot = harness.Current.Sent.OfType<SnapshotMessage>().Single();
        Check.Equal(2, snapshot.Tests.Count, "both tests are in it");
        Check.True(snapshot.Tests.Any(t => t is { TestId: "a", State: DashboardTestState.Finished, Outcome: PreceptOutcome.Passed }), "the finished one with its verdict");
        Check.True(snapshot.Tests.Any(t => t is { TestId: "b", State: DashboardTestState.Running, MaxAttempts: 3 }), "the running one");
        Check.Equal("step one", string.Join("|", snapshot.Logs.Single(l => l.TestId == "b").Lines), "the running test's log so far");
        await harness.Feed.CompleteAsync();
    }

    [Test("Log lines are sent once each, as they are written")]
    public async Task LogLinesAreSentOnce()
    {
        var harness = new Harness();
        var context = Context("a");
        harness.Feed.AttemptStarted(context);
        await harness.ConnectAsync();

        context.Log("one");
        await harness.Feed.TickAsync();
        context.Log("two");
        await harness.Feed.TickAsync();
        await harness.Feed.TickAsync();
        await harness.Feed.CompleteAsync();

        var lines = harness.Current.Sent.OfType<LogMessage>().SelectMany(m => m.Entries).SelectMany(e => e.Lines);
        Check.Equal("one|two", string.Join("|", lines), "each line once, in order, and an idle tick sends nothing");
    }

    [Test("A test that logs too much is trimmed, not dropped from the dashboard")]
    public async Task RunawayLogsAreTrimmed()
    {
        var harness = new Harness();
        var context = Context("a");
        harness.Feed.AttemptStarted(context);
        await harness.ConnectAsync();

        var longLine = new string('x', 10_000);
        for (var i = 0; i < 3_000; i++)
        {
            context.Log(longLine);
        }

        await harness.Feed.TickAsync();
        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed, [.. Enumerable.Repeat(longLine, 6_000)]), maxAttempts: 1);
        await harness.Feed.CompleteAsync();

        var batch = harness.Current.Sent.OfType<LogMessage>().First().Entries.Single();
        Check.True(batch.Lines.Count <= DashboardFeed.MaxLinesPerTick, $"one tick sends at most {DashboardFeed.MaxLinesPerTick} lines ({batch.Lines.Count})");
        Check.True(batch.Lines.All(l => l.Length <= DashboardFeed.MaxLineLength + 1), "each line is cut to the limit");

        var finished = harness.Current.Sent.OfType<TestFinishedMessage>().Single();
        Check.True(DashboardProtocol.Serialize(finished).Length < DashboardProtocol.MaxMessageBytes, "the verdict fits in one message");
        Check.True(finished.Messages[0].Contains("trimmed", StringComparison.Ordinal), "the page is told the log was cut");
    }

    [Test("A refused run says why once and stops looking")]
    public async Task RefusalIsFinal()
    {
        var refusing = new FakeTransport();
        refusing.Reply(new RejectedMessage { Reason = "protocol", Protocol = 7 });
        var harness = new Harness(refusing);

        harness.Announce();
        await harness.Feed.TickAsync();
        File.SetLastWriteTimeUtc(harness.Path, DateTime.UtcNow.AddMinutes(1));
        await harness.Feed.TickAsync();

        Check.False(harness.Feed.IsConnected, "a refused run streams nothing");
        Check.Equal(1, harness.Connects, "and does not ask again");
        Check.Equal(1, harness.Lines.Count(l => l.Contains("protocol 7", StringComparison.Ordinal)), "the console says which versions disagree, once");
    }

    [Test("A retry is announced as it starts")]
    public async Task RetriesAreAnnounced()
    {
        var harness = new Harness();
        await harness.ConnectAsync();

        harness.Feed.TestStarting(Starting("a"), maxAttempts: 2);
        harness.Feed.AttemptStarted(Context("a", attempt: 1));
        harness.Feed.AttemptEnded(Context("a", attempt: 1));
        harness.Feed.AttemptStarted(Context("a", attempt: 2));
        await harness.Feed.CompleteAsync();

        Check.True(harness.Current.Sent.OfType<AttemptStartingMessage>().Single() is { TestId: "a", Attempt: 2 }, "only the rerun is announced");
    }

    [Test("The run's end is sent with its counts, and the connection closed")]
    public async Task RunFinishedCarriesCounts()
    {
        var harness = new Harness();
        await harness.ConnectAsync();

        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), 1);
        harness.Feed.TestFinished(Report("b", PreceptOutcome.Failed), 1);
        harness.Feed.TestFinished(Report("c", PreceptOutcome.Skipped), 1);
        await harness.Feed.CompleteAsync();

        var finished = harness.Current.Sent.OfType<RunFinishedMessage>().Single();
        Check.Equal("1,1,1", $"{finished.Passed},{finished.Failed},{finished.Skipped}", "the counts add up");
        Check.True(harness.Current.Disposed, "the socket is closed");
    }

    [Test("A dashboard that stops reading holds the run's end for the grace period only")]
    public async Task StuckDashboardDoesNotHoldTheRun()
    {
        var harness = new Harness();
        await harness.ConnectAsync();
        harness.Current.Block();

        harness.Feed.TestFinished(Report("a", PreceptOutcome.Passed), 1);
        var stopwatch = Stopwatch.StartNew();
        await harness.Feed.CompleteAsync();

        Check.True(stopwatch.Elapsed < DashboardFeed.ShutdownGrace + TimeSpan.FromSeconds(1), $"the run ended after {stopwatch.ElapsedMilliseconds} ms");
    }

    [Test("A lost dashboard is looked for again")]
    public async Task ReconnectsAfterALoss()
    {
        var harness = new Harness(Harness.Welcoming(), Harness.Welcoming());
        var context = Context("a");
        harness.Feed.AttemptStarted(context);
        await harness.ConnectAsync();

        harness.Current.FailSends = true;
        context.Log("into the void");

        // The first tick sends the line and the send fails. A later tick notices the closed
        // connection and, in the same pass, reads the unchanged file again and reconnects.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (harness.Connects < 2 && DateTime.UtcNow < deadline)
        {
            await harness.Feed.TickAsync();
            await Task.Delay(10);
        }

        Check.Equal(2, harness.Connects, "the same dashboard file is tried again after a loss");
        Check.True(harness.Feed.IsConnected, "and the run is streaming again");
        await harness.Feed.CompleteAsync();
    }
}
```

`tests/Precept.Tests/LiveViewRegistryTests.cs`:

```csharp
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

[TestSuite("Live view registry")]
[TestCategory("unit")]
public class LiveViewRegistryTests
{
    private sealed class NoFrames : IPreceptFrameSource
    {
        public Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync() => Task.CompletedTask;
    }

    [Test("Attaching with nobody watching records the source and says nothing")]
    public void AttachIsQuietWhenUnwatched()
    {
        var registry = new LiveViewRegistry();

        using var handle = registry.Attach(Context("a"), "", "chromium", new NoFrames());

        Check.Equal(1, registry.Attached.Count, "the source is remembered for a dashboard that joins later");
    }

    [Test("A connected dashboard is told when a source comes and goes")]
    public void AttachAndDetachArePublished()
    {
        var registry = new LiveViewRegistry();
        var published = new List<DashboardMessage>();
        registry.Connect(published.Add);

        var handle = registry.Attach(Context("a"), "admin", "chromium", new NoFrames());
        handle.Dispose();
        handle.Dispose();

        Check.True(published[0] is LiveSessionAttachedMessage { TestId: "a", Session: "admin", Kind: "chromium" }, "attach is announced");
        Check.True(published[1] is LiveSessionDetachedMessage { TestId: "a", Session: "admin" }, "detach is announced");
        Check.Equal(2, published.Count, "disposing twice detaches once");
        Check.Equal(0, registry.Attached.Count, "nothing is left behind");
    }
}
```

- [ ] **Step 2: Run them and watch them fail**

Run: `dotnet build tests/Precept.Tests`
Expected: build error, `The type or namespace name 'DashboardFeed' could not be found`.

- [ ] **Step 3: Implement the registry**

`src/Precept.TestPlatform/Dashboard/LiveViewRegistry.cs`:

```csharp
using System.Collections.Concurrent;
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// The runner's <see cref="IPreceptLiveView"/>. It remembers what is attached and tells a connected
/// dashboard. Starting and stopping sources arrives with the first frame source, in the phase after this one.
/// </summary>
internal sealed class LiveViewRegistry : IPreceptLiveView
{
    private readonly ConcurrentDictionary<(string TestId, string Name), Attachment> _attached = new();
    private volatile Action<DashboardMessage>? _publish;

    public IDisposable Attach(PreceptTestContext test, string name, string kind, IPreceptFrameSource source)
    {
        ArgumentNullException.ThrowIfNull(test);
        ArgumentNullException.ThrowIfNull(source);

        var attachment = new Attachment(this, test.TestId, name ?? "", kind ?? "", source);
        _attached[(attachment.TestId, attachment.Name)] = attachment;
        _publish?.Invoke(new LiveSessionAttachedMessage { TestId = attachment.TestId, Session = attachment.Name, Kind = attachment.Kind });

        return attachment;
    }

    internal IReadOnlyList<DashboardLiveSession> Attached =>
        [.. _attached.Values.Select(a => new DashboardLiveSession { TestId = a.TestId, Session = a.Name, Kind = a.Kind })];

    /// <summary>Where to announce attachments from now on; <see langword="null"/> when no dashboard is connected.</summary>
    internal void Connect(Action<DashboardMessage>? publish) => _publish = publish;

    private void Detach(Attachment attachment)
    {
        if (_attached.TryRemove(KeyValuePair.Create((attachment.TestId, attachment.Name), attachment)))
        {
            _publish?.Invoke(new LiveSessionDetachedMessage { TestId = attachment.TestId, Session = attachment.Name });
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
}
```

- [ ] **Step 4: Implement the feed**

`src/Precept.TestPlatform/Dashboard/DashboardFeed.cs`:

```csharp
using System.Collections.Concurrent;
using System.Reflection;
using Precept.Dashboard;
using Precept.TestPlatform.Execution;
using Precept.TestPlatform.Reporting;

namespace Precept.TestPlatform.Dashboard;

internal delegate Task<IDashboardTransport> DashboardConnector(DashboardAddress address, CancellationToken cancellationToken);

/// <summary>
/// Streams one run to a local dashboard, if one is running. The framework and the executor call it
/// on test threads; every such call is a dictionary update and a non-blocking write. One background
/// loop does the rest: looking for the dashboard, and sending new log lines twice a second.
/// </summary>
/// <remarks>
/// Deliberately not an <see cref="IPreceptReporter"/>. The reporting pipeline does not exist when
/// <c>Reporting:Enabled</c> is false, which would switch this off with it; a reporter's events do not
/// carry the <see cref="PreceptTestContext"/> the live log is read from; and every event would be
/// queued twice.
/// </remarks>
internal sealed class DashboardFeed : ITestAttemptObserver
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan LogInterval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan ShutdownGrace = TimeSpan.FromSeconds(2);

    // The limits keep every message far below DashboardProtocol.MaxMessageBytes, which the dashboard
    // treats as a broken peer. A test that logs faster than the live view can carry falls behind in
    // it, and its verdict still arrives with the log's end.
    public const int MaxLogLines = 5_000;
    public const int MaxLineLength = 4_000;
    public const int MaxLinesPerTick = 1_000;
    public const int MaxLogChars = 1_000_000;

    private readonly Lock _gate = new();
    private readonly HelloMessage _hello;
    private readonly DashboardLocator _locator;
    private readonly DashboardConnector _connect;
    private readonly PreceptReportDiagnostic _diagnostic;
    private readonly LiveViewRegistry? _registry;
    private readonly Dictionary<string, DashboardTestRow> _tests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RunningAttempt> _running = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    private DashboardConnection? _connection;
    private Task? _loop;
    private bool _refused;
    private int _passed;
    private int _failed;
    private int _skipped;
    private int _inconclusive;

    internal DashboardFeed(
        HelloMessage hello,
        DashboardLocator locator,
        DashboardConnector connect,
        PreceptReportDiagnostic diagnostic,
        LiveViewRegistry? registry = null)
    {
        _hello = hello;
        _locator = locator;
        _connect = connect;
        _diagnostic = diagnostic;
        _registry = registry;
    }

    /// <summary>A feed for this run, or <see langword="null"/> on a build agent or when switched off.</summary>
    public static DashboardFeed? Create(
        PreceptSettings settings,
        string assemblyName,
        int testCount,
        PreceptReportDiagnostic diagnostic,
        LiveViewRegistry? registry)
    {
        if (settings.IsContinuousIntegration || !settings.Dashboard.Enabled)
        {
            return null;
        }

        var hello = new HelloMessage
        {
            Protocol = DashboardProtocol.Version,
            PreceptVersion = typeof(DashboardFeed).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "",
            RunId = Guid.NewGuid().ToString("N"),
            Assembly = assemblyName,
            Environment = settings.Environment,
            Pid = System.Environment.ProcessId,
            TestCount = testCount,
            MaxParallelism = settings.MaxParallelism > 0 ? settings.MaxParallelism : System.Environment.ProcessorCount,
            StartTime = DateTimeOffset.UtcNow,
        };

        return new DashboardFeed(
            hello,
            new DashboardLocator(DashboardAddressFile.ResolvePath()),
            WebSocketTransport.ConnectAsync,
            diagnostic,
            registry);
    }

    public bool IsConnected => Volatile.Read(ref _connection) is not null;

    public void Start() => _loop = Task.Run(LoopAsync);

    public void TestStarting(PreceptTestStarting test, int maxAttempts)
    {
        var row = new DashboardTestRow
        {
            TestId = test.TestId,
            DisplayName = test.DisplayName,
            ClassName = test.ClassName,
            State = DashboardTestState.Running,
            MaxAttempts = maxAttempts,
        };

        Publish(row, new TestStartingMessage
        {
            TestId = test.TestId,
            DisplayName = test.DisplayName,
            ClassName = test.ClassName,
            SuiteName = test.SuiteName,
            StartTime = test.StartTime,
            Categories = test.Categories,
            MaxAttempts = maxAttempts,
        });
    }

    public void AttemptStarted(PreceptTestContext context)
    {
        _running[context.TestId] = new RunningAttempt(context);

        if (context.Attempt == 1)
        {
            return;
        }

        lock (_gate)
        {
            if (_tests.TryGetValue(context.TestId, out var row))
            {
                _tests[context.TestId] = row with { Attempt = context.Attempt };
            }

            _connection?.Post(new AttemptStartingMessage { TestId = context.TestId, Attempt = context.Attempt });
        }
    }

    // The attempt's last lines reach the page in testFinished, which carries the whole merged log;
    // reading them here would race the loop over the same attempt.
    public void AttemptEnded(PreceptTestContext context) => _running.TryRemove(context.TestId, out _);

    public void TestFinished(PreceptTestReport report, int maxAttempts)
    {
        _running.TryRemove(report.TestId, out _);

        switch (report.Outcome)
        {
            case PreceptOutcome.Passed:
                Interlocked.Increment(ref _passed);
                break;
            case PreceptOutcome.Skipped:
                Interlocked.Increment(ref _skipped);
                break;
            case PreceptOutcome.Inconclusive:
                Interlocked.Increment(ref _inconclusive);
                break;
            default:
                Interlocked.Increment(ref _failed);
                break;
        }

        var durationMs = (long)report.Duration.TotalMilliseconds;
        var row = new DashboardTestRow
        {
            TestId = report.TestId,
            DisplayName = report.DisplayName,
            ClassName = report.ClassName,
            State = DashboardTestState.Finished,
            Outcome = report.Outcome,
            DurationMs = durationMs,
            Attempt = report.Attempts,
            MaxAttempts = maxAttempts,
        };

        Publish(row, new TestFinishedMessage
        {
            TestId = report.TestId,
            DisplayName = report.DisplayName,
            ClassName = report.ClassName,
            Outcome = report.Outcome,
            StartTime = report.StartTime,
            EndTime = report.EndTime,
            DurationMs = durationMs,
            Attempts = report.Attempts,
            MaxAttempts = maxAttempts,
            SkipReason = report.SkipReason,
            Failure = report.Failure is { } failure
                ? new DashboardFailure { Type = failure.GetType().FullName ?? failure.GetType().Name, Message = failure.Message, StackTrace = failure.StackTrace }
                : null,
            Messages = Trim(report.Messages),
            Artifacts = [.. report.Artifacts.Select(a => new DashboardArtifact { Path = Path.GetFullPath(a.Path), Description = a.Description })],
        });
    }

    public async Task CompleteAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        DashboardConnection? connection;
        lock (_gate)
        {
            connection = _connection;
            _connection = null;
        }

        _registry?.Connect(null);

        if (connection is null)
        {
            return;
        }

        FlushLogs(connection);
        connection.Post(new RunFinishedMessage
        {
            EndTime = DateTimeOffset.UtcNow,
            Passed = _passed,
            Failed = _failed,
            Skipped = _skipped,
            Inconclusive = _inconclusive,
        });

        await connection.CompleteAsync(ShutdownGrace).ConfigureAwait(false);
    }

    /// <summary>
    /// One pass of the loop: notice a lost connection, look for a dashboard, or send new log lines.
    /// Internal so the tests can drive it without waiting on the clock.
    /// </summary>
    internal async Task TickAsync()
    {
        try
        {
            var connection = Volatile.Read(ref _connection);

            if (connection is { Closed.IsCompleted: true })
            {
                lock (_gate)
                {
                    _connection = null;
                }

                _registry?.Connect(null);
                _locator.Forget();
                await connection.DisposeAsync().ConfigureAwait(false);
                connection = null;
            }

            if (connection is not null)
            {
                FlushLogs(connection);
                return;
            }

            if (!_refused && _locator.Poll() is { } address)
            {
                await ConnectAsync(address).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Nothing the dashboard does may reach a test. Say so once and stop looking.
            _refused = true;
            await _diagnostic($"[Precept] Stopped streaming to the dashboard: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            await TickAsync().ConfigureAwait(false);

            try
            {
                await Task.Delay(IsConnected ? LogInterval : PollInterval, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ConnectAsync(DashboardAddress address)
    {
        IDashboardTransport transport;
        try
        {
            transport = await _connect(address, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Announced but not answering: a dashboard starting up or shutting down. The file changes
            // when the next one starts, and that is when to try again.
            return;
        }

        var handshake = await DashboardConnection
            .OpenAsync(transport, _hello with { Token = address.Token }, HandshakeTimeout, _stop.Token)
            .ConfigureAwait(false);

        if (handshake.Rejection is { } rejection)
        {
            _refused = true;
            await _diagnostic(Refusal(address, rejection), PreceptReportSeverity.Warning, CancellationToken.None).ConfigureAwait(false);
            return;
        }

        if (handshake.Connection is not { } connection)
        {
            return;
        }

        // Under the gate so no test event lands between the snapshot and the connection going live:
        // the page must never see a test finish before it has seen it start.
        lock (_gate)
        {
            _connection = connection;
            connection.Post(BuildSnapshot());
        }

        _registry?.Connect(Post);

        await _diagnostic($"[Precept] Streaming this run to the dashboard at {address.PageUrl}", PreceptReportSeverity.Information, CancellationToken.None)
            .ConfigureAwait(false);
    }

    private string Refusal(DashboardAddress address, RejectedMessage rejection)
    {
        if (rejection.Reason != "protocol")
        {
            return $"[Precept] The dashboard at {address.PageUrl} refused this run ({rejection.Reason}). The run carries on without it.";
        }

        var fix = rejection.Protocol < _hello.Protocol
            ? "Update the tool: dotnet tool update --global Precept.Dashboard."
            : "Update this project's Precept packages.";

        return $"[Precept] The dashboard at {address.PageUrl} speaks protocol {rejection.Protocol} and this run speaks {_hello.Protocol}. " +
               $"{fix} The run carries on without it.";
    }

    private void Post(DashboardMessage message)
    {
        lock (_gate)
        {
            _connection?.Post(message);
        }
    }

    private void Publish(DashboardTestRow row, DashboardMessage message)
    {
        lock (_gate)
        {
            _tests[row.TestId] = row;
            _connection?.Post(message);
        }
    }

    /// <summary>Called with the gate held, from the loop.</summary>
    private SnapshotMessage BuildSnapshot()
    {
        var logs = new List<DashboardLogEntry>();
        foreach (var attempt in _running.Values)
        {
            // A new dashboard has seen none of it.
            attempt.Sent = 0;
            if (attempt.Take() is { } entry)
            {
                logs.Add(entry);
            }
        }

        return new SnapshotMessage
        {
            Tests = [.. _tests.Values],
            Logs = logs,
            Sessions = _registry?.Attached ?? [],
        };
    }

    private void FlushLogs(DashboardConnection connection)
    {
        List<DashboardLogEntry>? entries = null;
        foreach (var attempt in _running.Values)
        {
            if (attempt.Take() is { } entry)
            {
                (entries ??= []).Add(entry);
            }
        }

        if (entries is not null)
        {
            connection.Post(new LogMessage { Entries = entries });
        }
    }

    internal static string Cut(string line) =>
        line.Length <= MaxLineLength ? line : string.Concat(line.AsSpan(0, MaxLineLength), "…");

    /// <summary>The end of a log, within the limits, with a first line saying what was left out.</summary>
    private static IReadOnlyList<string> Trim(IReadOnlyList<string> messages)
    {
        var kept = new List<string>();
        var chars = 0;

        for (var i = messages.Count - 1; i >= 0 && kept.Count < MaxLogLines; i--)
        {
            var line = Cut(messages[i]);
            if (chars + line.Length > MaxLogChars)
            {
                break;
            }

            chars += line.Length;
            kept.Add(line);
        }

        kept.Reverse();

        if (kept.Count < messages.Count)
        {
            kept.Insert(0, $"[Precept] The first {messages.Count - kept.Count} lines were trimmed for the dashboard. The TRX has the whole log.");
        }

        return kept;
    }

    private sealed class RunningAttempt(PreceptTestContext context)
    {
        /// <summary>Only ever touched from the loop.</summary>
        public int Sent;

        public DashboardLogEntry? Take()
        {
            if (context.MessageCount <= Sent)
            {
                return null;
            }

            var lines = context.Messages.Skip(Sent).Take(MaxLinesPerTick).ToArray();
            Sent += lines.Length;

            return lines.Length == 0
                ? null
                : new DashboardLogEntry { TestId = context.TestId, Attempt = context.Attempt, Lines = [.. lines.Select(Cut)] };
        }
    }
}
```

- [ ] **Step 5: Run the tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardFeedTests/*"`
Expected: 11 passed.

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/LiveViewRegistryTests/*"`
Expected: 2 passed.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.TestPlatform/Dashboard tests/Precept.Tests/DashboardFeedTests.cs tests/Precept.Tests/LiveViewRegistryTests.cs
git commit -m "feat: stream a run to a local dashboard"
```

---

### Task 8: Wire the feed into the runner

**Files:**
- Modify: `src/Precept.TestPlatform/PreceptTestFramework.cs` (`RunAsync` at lines 357–426, `PublishResultAsync` ending at line 475)
- Modify: `src/Precept.TestPlatform/PreceptTestApplication.cs` (the factory, after `services.AddSingleton(new PreceptRunLinks());`)

**Interfaces:**
- Consumes: `DashboardFeed`, `LiveViewRegistry` (Task 7); executor `observer` parameter (Task 6).
- Produces: `IPreceptLiveView` resolvable from every test's services; one `DashboardFeed` per run request.

There is no in-process test of `PreceptTestFramework`: it needs the platform's request context. The feed's behaviour is covered by Task 7. This task is checked end to end in Task 10 (server with a real feed) and Task 14 (a real run against the real tool).

- [ ] **Step 1: Register the registry**

In `PreceptTestApplication.cs`, add `using Precept.TestPlatform.Dashboard;` and, after `services.AddSingleton(new PreceptRunLinks());`:

```csharp
                // Registered before the project's own services so a module can resolve it from its
                // AddPrecept* call; the feed that uses it is created per run request.
                services.AddSingleton<LiveViewRegistry>();
                services.AddSingleton<IPreceptLiveView>(provider => provider.GetRequiredService<LiveViewRegistry>());
```

- [ ] **Step 2: Start and complete the feed in `RunAsync`**

In `PreceptTestFramework.cs`, add `using Precept.TestPlatform.Dashboard;` and the field beside `_reports`:

```csharp
    private DashboardFeed? _dashboard;
```

Replace the start of `RunAsync` up to the startup-failure branch so the run looks like this. The executor is built after the feed so it can observe attempts, and everything after the feed starts is inside `try`/`finally`:

```csharp
    private async Task RunAsync(
        ExecuteRequestContext context,
        IReadOnlyList<PreceptTestClass> classes,
        RunTestExecutionRequest request)
    {
        var sessionUid = request.Session.SessionUid;

        // The run's one clock. Every test runs under its token, so a run that is out of time cuts
        // off what is in flight and reports the rest as not run instead of holding the agent.
        using var deadline = new PreceptRunDeadline(_settings, context.CancellationToken, Debugger.IsAttached);

        // Materialised because the reporters are told up front how many tests are coming, and a
        // filter chain enumerated twice would discover them twice.
        var selected = Filter(classes, request.Filter).ToArray();

        _dashboard = StartDashboard(selected.Length);
        var executor = new PreceptTestExecutor(_services, deadline, observer: _dashboard);

        try
        {
            // ... the existing body, unchanged from "var startupFailure = ..." to the end of the
            // deadline.HasExpired block, with the two TestStarting calls changed as in Step 3 ...
        }
        finally
        {
            // Here and not at session close: the platform may send several run requests in one
            // session, and each is a run of its own on the dashboard.
            await CompleteDashboardAsync().ConfigureAwait(false);
        }
    }
```

Add the two helpers next to `StartReportingAsync`:

```csharp
    /// <summary>
    /// Starts looking for a local dashboard, for a run and never for a discovery request. A run on a
    /// build agent, or with <c>Dashboard:Enabled</c> false, gets no feed at all.
    /// </summary>
    private DashboardFeed? StartDashboard(int testCount)
    {
        var feed = DashboardFeed.Create(
            _settings,
            _testAssembly.GetName().Name ?? "tests",
            testCount,
            ReportAsync,
            _services.GetService<LiveViewRegistry>());

        feed?.Start();
        return feed;
    }

    private async Task CompleteDashboardAsync()
    {
        if (_dashboard is not { } feed)
        {
            return;
        }

        _dashboard = null;

        try
        {
            await feed.CompleteAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await ReportAsync($"[Precept] Closing the dashboard feed failed: {ex.Message}", PreceptReportSeverity.Warning, CancellationToken.None)
                .ConfigureAwait(false);
        }
    }
```

`GetService<T>` needs `using Microsoft.Extensions.DependencyInjection;` in this file if it is not already there.

- [ ] **Step 3: Feed the test events**

Both places that read `_reports?.TestStarting(Starting(test));` become:

```csharp
                var starting = Starting(test);
                _reports?.TestStarting(starting);
                _dashboard?.TestStarting(starting, test.MaxAttempts);
```

At the end of `PublishResultAsync`, replace `_reports?.TestFinished(BuildReport(test, result));` with:

```csharp
        if (_reports is not null || _dashboard is not null)
        {
            var report = BuildReport(test, result);
            _reports?.TestFinished(report);
            _dashboard?.TestFinished(report, test.MaxAttempts);
        }
```

- [ ] **Step 4: Build and run the whole suite**

Run: `dotnet build Precept.slnx`
Expected: `Build succeeded`, 0 warnings.

Run: `dotnet run --project tests/Precept.Tests`
Expected: every test passes, the same count as before this plan plus the new ones.

- [ ] **Step 5: Commit**

```bash
git add src/Precept.TestPlatform
git commit -m "feat: runs find and stream to a local dashboard"
```

---

### Task 9: The tool project and its session store

**Files:**
- Create: `src/Precept.Dashboard/Precept.Dashboard.csproj`
- Create: `src/Precept.Dashboard/AssemblyInfo.cs`
- Create: `src/Precept.Dashboard/Program.cs`
- Create: `src/Precept.Dashboard/DashboardCommand.cs` (placeholder, completed in Task 11)
- Create: `src/Precept.Dashboard/SessionStore.cs`
- Modify: `Precept.slnx`
- Modify: `tests/Precept.Tests/Precept.Tests.csproj`
- Test: `tests/Precept.Tests/SessionStoreTests.cs`

**Interfaces:**
- Consumes: `HelloMessage` (Task 2).
- Produces: `SessionStatus { Running, Finished, Disconnected, Rejected }`; `SessionView` record; `DashboardSession` (`Id`, `Hello`, `Status`, `Detail`, `Truncated`, `Messages : List<(bool IsLog, byte[] Json)>`, `View()`); `SessionStore` (`MaxSessions` = 20, `MaxMessagesPerSession` = 50,000, `Lock Gate`, `Sessions`, `Open(HelloMessage, SessionStatus, string?, List<string> evicted) : DashboardSession`, `Append(DashboardSession, byte[], bool isLog) : bool`). Callers hold `Gate` for every member except `Gate` itself.

- [ ] **Step 1: Create the project**

`src/Precept.Dashboard/Precept.Dashboard.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <RootNamespace>Precept.Dashboard</RootNamespace>

    <IsPackable>true</IsPackable>
    <PackageId>Precept.Dashboard</PackageId>
    <Description>A local dashboard for Precept runs: every test as it starts and finishes, and its log as it is written. Start it with `precept-dashboard`; local runs find it on their own.</Description>

    <!--
      A tool package, like Precept.Mcp: nothing in a test project references it. It runs on the
      machine next to the suite and the suite finds it, so installing it globally is the whole setup.
    -->
    <PackAsTool>true</PackAsTool>
    <ToolCommandName>precept-dashboard</ToolCommandName>

    <PackageTags>$(PackageTags);dashboard;live;monitoring</PackageTags>
  </PropertyGroup>

  <ItemGroup>
    <!-- Kestrel and WebSockets come with the shared framework every .NET SDK installs; no package needed. -->
    <FrameworkReference Include="Microsoft.AspNetCore.App" />
  </ItemGroup>

  <ItemGroup>
    <ProjectReference Include="../Precept.Core/Precept.Core.csproj" />
  </ItemGroup>

  <ItemGroup>
    <!-- Embedded rather than copied, so the tool is one assembly and cannot serve a stale page from disk. -->
    <EmbeddedResource Include="wwwroot/*" LogicalName="wwwroot/%(Filename)%(Extension)" />
  </ItemGroup>

</Project>
```

`src/Precept.Dashboard/AssemblyInfo.cs`:

```csharp
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Precept.Tests")]
```

`src/Precept.Dashboard/Program.cs`:

```csharp
namespace Precept.Dashboard;

// A class rather than top-level statements: the test project references this assembly and
// Precept.Mcp, and two global Program types would be ambiguous there.
internal static class Program
{
    public static Task<int> Main(string[] args) => DashboardCommand.RunAsync(args, Console.Out, addressFile: null, CancellationToken.None);
}
```

`src/Precept.Dashboard/DashboardCommand.cs` (replaced in Task 11):

```csharp
namespace Precept.Dashboard;

internal static class DashboardCommand
{
    public static Task<int> RunAsync(string[] args, TextWriter output, string? addressFile, CancellationToken cancellationToken) =>
        Task.FromResult(0);
}
```

Create a placeholder `src/Precept.Dashboard/wwwroot/index.html` containing `<!doctype html><title>Precept dashboard</title><script src="/app.js" defer></script>`. It gives the embedded-resource glob something to match and satisfies the package check in Task 11. Task 12 replaces it.

In `Precept.slnx`, inside `<Folder Name="/src/">`, after `Precept.Core`:

```xml
    <Project Path="src/Precept.Dashboard/Precept.Dashboard.csproj" />
```

In `tests/Precept.Tests/Precept.Tests.csproj`, after the `Precept.Data` reference:

```xml
    <ProjectReference Include="../../src/Precept.Dashboard/Precept.Dashboard.csproj" />
```

- [ ] **Step 2: Write the failing tests**

`tests/Precept.Tests/SessionStoreTests.cs`:

```csharp
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard session store")]
[TestCategory("unit")]
public class SessionStoreTests
{
    private static HelloMessage Hello(int i) => new() { RunId = $"run-{i}", Assembly = "Acme.Tests", Protocol = DashboardProtocol.Version };

    [Test("The dashboard remembers at most twenty finished runs, oldest out first")]
    public void EvictsTheOldestFinished()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            for (var i = 0; i < 25; i++)
            {
                store.Open(Hello(i), SessionStatus.Finished, null, evicted);
            }

            Check.Equal(SessionStore.MaxSessions, store.Sessions.Count, "capped at twenty");
            Check.Equal("run-0,run-1,run-2,run-3,run-4", string.Join(",", evicted), "the oldest went first");
        }
    }

    [Test("A running run is never evicted")]
    public void KeepsRunningRuns()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            for (var i = 0; i < 25; i++)
            {
                store.Open(Hello(i), SessionStatus.Running, null, evicted);
            }

            Check.Equal(25, store.Sessions.Count, "all still running, all kept");
            Check.Equal(0, evicted.Count, "nothing evicted");
        }
    }

    [Test("A run that reconnects gets its own session back")]
    public void ReconnectReusesTheSession()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            var first = store.Open(Hello(1), SessionStatus.Running, null, evicted);
            first.Status = SessionStatus.Disconnected;
            var again = store.Open(Hello(1), SessionStatus.Running, null, evicted);

            Check.True(ReferenceEquals(first, again), "the same run id is the same session");
            Check.Equal(SessionStatus.Running, again.Status, "and it is running again");
        }
    }

    [Test("A session that grows too large drops live log batches first")]
    public void TrimsLogsFirst()
    {
        var store = new SessionStore();
        var evicted = new List<string>();

        lock (store.Gate)
        {
            var session = store.Open(Hello(1), SessionStatus.Running, null, evicted);
            store.Append(session, "\"start\""u8.ToArray(), isLog: false);

            var trimmed = false;
            for (var i = 0; i < SessionStore.MaxMessagesPerSession; i++)
            {
                trimmed |= store.Append(session, "\"log\""u8.ToArray(), isLog: true);
            }

            Check.True(trimmed, "the append that crossed the limit says so");
            Check.True(session.Truncated, "the page is told");
            Check.True(session.Messages.All(m => !m.IsLog), "only the live log was dropped");
            Check.Equal(1, session.Messages.Count, "the test events survive");
        }
    }
}
```

- [ ] **Step 3: Run them and watch them fail**

Run: `dotnet build tests/Precept.Tests`
Expected: build error, `The type or namespace name 'SessionStore' could not be found`.

- [ ] **Step 4: Implement the store**

`src/Precept.Dashboard/SessionStore.cs`:

```csharp
namespace Precept.Dashboard;

internal enum SessionStatus
{
    Running,
    Finished,
    Disconnected,
    Rejected,
}

/// <summary>What the page is told about a run before it reads any of the run's messages.</summary>
internal sealed record SessionView(
    string Id,
    string Assembly,
    string Environment,
    string PreceptVersion,
    int Protocol,
    int TestCount,
    int MaxParallelism,
    DateTimeOffset StartTime,
    SessionStatus Status,
    string? Detail,
    bool Truncated);

internal sealed class DashboardSession(HelloMessage hello)
{
    public HelloMessage Hello { get; } = hello;

    public string Id => Hello.RunId;

    public SessionStatus Status { get; set; } = SessionStatus.Running;

    public string? Detail { get; set; }

    public bool Truncated { get; set; }

    /// <summary>The run's messages exactly as it sent them, replayed to a page that opens later.</summary>
    public List<(bool IsLog, byte[] Json)> Messages { get; } = [];

    public SessionView View() => new(
        Id,
        Hello.Assembly,
        Hello.Environment,
        Hello.PreceptVersion,
        Hello.Protocol,
        Hello.TestCount,
        Hello.MaxParallelism,
        Hello.StartTime,
        Status,
        Detail,
        Truncated);
}

/// <summary>
/// The runs the dashboard remembers, in memory only. The page interprets messages; the store keeps
/// them raw and replays them, so there is one interpretation of the protocol and it is the page's.
/// </summary>
/// <remarks>
/// One lock, <see cref="Gate"/>, covers the store and every broadcast to open pages. Holding it
/// across both is what guarantees a page opening mid-run neither misses a message nor sees one twice.
/// </remarks>
internal sealed class SessionStore
{
    public const int MaxSessions = 20;
    public const int MaxMessagesPerSession = 50_000;

    private readonly List<DashboardSession> _sessions = [];

    public Lock Gate { get; } = new();

    /// <summary>Oldest first. Read with <see cref="Gate"/> held.</summary>
    public IReadOnlyList<DashboardSession> Sessions => _sessions;

    /// <summary>
    /// Adds a run, or takes back one that reconnected under the same run id, and evicts the oldest
    /// finished runs beyond <see cref="MaxSessions"/> into <paramref name="evicted"/>.
    /// </summary>
    public DashboardSession Open(HelloMessage hello, SessionStatus status, string? detail, List<string> evicted)
    {
        var session = _sessions.Find(s => s.Id == hello.RunId);
        if (session is null)
        {
            session = new DashboardSession(hello);
            _sessions.Add(session);
        }

        session.Status = status;
        session.Detail = detail;

        while (_sessions.Count > MaxSessions && _sessions.FindIndex(s => s.Status != SessionStatus.Running) is var index and >= 0)
        {
            evicted.Add(_sessions[index].Id);
            _sessions.RemoveAt(index);
        }

        return session;
    }

    /// <summary>Records one message; <see langword="true"/> when this append trimmed the session.</summary>
    public bool Append(DashboardSession session, byte[] json, bool isLog)
    {
        session.Messages.Add((isLog, json));
        if (session.Messages.Count <= MaxMessagesPerSession)
        {
            return false;
        }

        // Live log batches go first: a finished test's message carries its whole log again, so what
        // is lost is only the running commentary of tests that have already ended.
        session.Messages.RemoveAll(m => m.IsLog);
        if (session.Messages.Count > MaxMessagesPerSession)
        {
            session.Messages.RemoveRange(0, session.Messages.Count - MaxMessagesPerSession);
        }

        session.Truncated = true;
        return true;
    }
}
```

- [ ] **Step 5: Run the tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/SessionStoreTests/*"`
Expected: 4 passed.

- [ ] **Step 6: Commit**

```bash
git add src/Precept.Dashboard Precept.slnx tests/Precept.Tests
git commit -m "feat: precept-dashboard project and its session store"
```

---

### Task 10: The server and its endpoints

**Files:**
- Create: `src/Precept.Dashboard/DashboardServer.cs`, `RunEndpoint.cs`, `UiHub.cs`, `UiMessages.cs`, `DashboardOrigin.cs`, `StaticAssets.cs`
- Test: `tests/Precept.Tests/DashboardServerTests.cs`

**Interfaces:**
- Consumes: `SessionStore` (Task 9); protocol, `DashboardAddressFile`, `WebSocketText` (Tasks 2–3); `DashboardFeed`, `DashboardLocator`, `WebSocketTransport` (Tasks 4–7) in the tests.
- Produces: `DashboardServer.StartAsync(int port, string addressFile, CancellationToken) : Task<DashboardServer>`, `DashboardServer.Version`, `Address`, `Store`, `WaitForShutdownAsync(CancellationToken)`, `DisposeAsync()`; endpoints `GET /`, `/app.css`, `/app.js`, `GET /api/sessions`, `WS /runs`, `WS /ui`. UI wire format: `{"kind":"session","session":SessionView}`, `{"kind":"removed","id":…}`, `{"kind":"message","session":…,"message":<the run's JSON>}`.

- [ ] **Step 1: Write the failing tests**

`tests/Precept.Tests/DashboardServerTests.cs`:

```csharp
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;
using static Precept.Tests.DashboardTestData;

namespace Precept.Tests;

/// <summary>The real tool, in process on a free port, with a real feed streaming to it.</summary>
[TestSuite("Dashboard server")]
[TestCategory("unit")]
public class DashboardServerTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-server").FullName, "dashboard.json");

    private static DashboardFeed Feed(string addressFile, List<string> lines, int protocol = DashboardProtocol.Version) =>
        new(
            new HelloMessage { RunId = Guid.NewGuid().ToString("N"), Assembly = "Acme.Tests", Protocol = protocol },
            new DashboardLocator(addressFile),
            WebSocketTransport.ConnectAsync,
            (line, _, _) =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }

                return Task.CompletedTask;
            });

    private static SessionView[] Views(DashboardServer server)
    {
        lock (server.Store.Gate)
        {
            return [.. server.Store.Sessions.Select(s => s.View())];
        }
    }

    [Test("The dashboard announces itself, and withdraws when it stops")]
    public async Task AnnouncesItself()
    {
        var file = TempFile();
        var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);

        Check.Equal(server.Address, DashboardAddressFile.TryRead(file), "the file names this dashboard");
        Check.True(server.Address.Port > 0, "a real port was bound");

        await server.DisposeAsync();
        Check.False(File.Exists(file), "a stopped dashboard leaves no file");
    }

    [Test("A run streams its tests to the dashboard")]
    public async Task RunStreams()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var feed = Feed(file, []);

        await feed.TickAsync();
        feed.TestStarting(Starting("a"), 1);
        feed.TestFinished(Report("a", PreceptOutcome.Failed), 1);
        await feed.CompleteAsync();

        await Eventually.Until(() => Views(server).Any(v => v.Status == SessionStatus.Finished), "the run is shown as finished");

        lock (server.Store.Gate)
        {
            var kinds = server.Store.Sessions.Single().Messages
                .Select(m => JsonDocument.Parse(m.Json).RootElement.GetProperty("type").GetString());
            Check.Equal("snapshot,testStarting,testFinished,runFinished", string.Join(",", kinds), "every message arrived, in order");
        }
    }

    [Test("A run with the wrong token is refused and not shown")]
    public async Task WrongTokenIsRefused()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);

        var forged = TempFile();
        DashboardAddressFile.Write(forged, server.Address with { Token = "guessed" });
        var lines = new List<string>();
        var feed = Feed(forged, lines);

        await feed.TickAsync();

        Check.False(feed.IsConnected, "no stream without the token");
        Check.True(lines.Any(l => l.Contains("refused", StringComparison.Ordinal)), "the run says it was refused");
        Check.Equal(0, Views(server).Length, "the page shows nothing for it");
    }

    [Test("A run speaking a newer protocol is refused, and the page says which side to update")]
    public async Task NewerProtocolIsShown()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var lines = new List<string>();
        var feed = Feed(file, lines, protocol: DashboardProtocol.Version + 1);

        await feed.TickAsync();

        var view = Views(server).Single();
        Check.Equal(SessionStatus.Rejected, view.Status, "the run is shown as refused");
        Check.Contains("dotnet tool update", view.Detail ?? "", "the page says to update the tool");
        Check.True(lines.Any(l => l.Contains("dotnet tool update", StringComparison.Ordinal)), "and so does the run's console");
    }

    [Test("Another site in the same browser cannot open the page socket")]
    public async Task ForeignOriginIsRefused()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "http://evil.example");

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Address.Port}/ui"), CancellationToken.None),
            "the stream shows whatever the application under test shows");
    }

    [Test("A browser page cannot pretend to be a run")]
    public async Task BrowserCannotBeARun()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Address.Port}");

        await Check.ThrowsAsync<WebSocketException>(
            () => socket.ConnectAsync(server.Address.RunsUri, CancellationToken.None),
            "runs never carry an Origin, browsers always do");
    }

    [Test("A page that opens late is replayed what it missed")]
    public async Task LatePageIsReplayed()
    {
        var file = TempFile();
        await using var server = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var feed = Feed(file, []);
        await feed.TickAsync();
        feed.TestFinished(Report("a", PreceptOutcome.Passed), 1);
        await feed.CompleteAsync();
        await Eventually.Until(() => Views(server).Any(v => v.Status == SessionStatus.Finished), "the run finished");

        using var page = new ClientWebSocket();
        page.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Address.Port}");
        await page.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Address.Port}/ui"), CancellationToken.None);

        var seen = new StringBuilder();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!seen.ToString().Contains("\"testFinished\"", StringComparison.Ordinal))
        {
            var message = await WebSocketText.ReceiveAsync(page, DashboardProtocol.MaxMessageBytes, timeout.Token);
            seen.Append(Encoding.UTF8.GetString(message!)).Append('\n');
        }

        Check.Contains("\"kind\":\"session\"", seen.ToString(), "the page learns about the run first");
        Check.Contains("\"kind\":\"message\"", seen.ToString(), "then gets its messages");
    }

    [Test("The sessions endpoint lists the runs")]
    public async Task SessionsEndpoint()
    {
        await using var server = await DashboardServer.StartAsync(0, TempFile(), CancellationToken.None);
        using var http = new HttpClient();

        var body = await http.GetStringAsync($"http://127.0.0.1:{server.Address.Port}/api/sessions");

        Check.Equal("[]", body, "no runs yet");
    }
}
```

- [ ] **Step 2: Run them and watch them fail**

Run: `dotnet build tests/Precept.Tests`
Expected: build error, `The type or namespace name 'DashboardServer' could not be found`.

- [ ] **Step 3: Implement the helpers**

`src/Precept.Dashboard/DashboardOrigin.cs`:

```csharp
namespace Precept.Dashboard;

internal static class DashboardOrigin
{
    /// <summary>
    /// Whether a page socket comes from the dashboard's own page. A request with no Origin is not a
    /// browser, and only browsers can be tricked into connecting by another site.
    /// </summary>
    public static bool IsOwn(string? origin, int port) =>
        string.IsNullOrEmpty(origin)
        || origin == $"http://127.0.0.1:{port}"
        || origin == $"http://localhost:{port}";
}
```

`src/Precept.Dashboard/UiMessages.cs`:

```csharp
using System.Text;
using System.Text.Json;

namespace Precept.Dashboard;

/// <summary>What the dashboard sends its own page.</summary>
internal static class UiMessages
{
    public static byte[] Session(SessionView view) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "session", session = view }, DashboardProtocol.Json);

    public static byte[] Removed(string id) =>
        JsonSerializer.SerializeToUtf8Bytes(new { kind = "removed", id }, DashboardProtocol.Json);

    /// <summary>
    /// A run's message, embedded as it arrived rather than re-serialized: the page reads exactly what
    /// the run wrote, including fields this build of the dashboard does not know.
    /// </summary>
    public static byte[] Message(string sessionId, byte[] message)
    {
        var prefix = Encoding.UTF8.GetBytes($$"""{"kind":"message","session":{{JsonSerializer.Serialize(sessionId)}},"message":""");
        return [.. prefix, .. message, (byte)'}'];
    }
}
```

`src/Precept.Dashboard/StaticAssets.cs`:

```csharp
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

internal static class StaticAssets
{
    private static readonly (string Route, string Resource, string ContentType)[] Files =
    [
        ("/", "wwwroot/index.html", "text/html; charset=utf-8"),
        ("/app.css", "wwwroot/app.css", "text/css; charset=utf-8"),
        ("/app.js", "wwwroot/app.js", "text/javascript; charset=utf-8"),
    ];

    // The page shows test output, which can contain anything. The policy is the second line of
    // defence behind the page writing text with textContent: no inline script, nothing from elsewhere.
    private const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' blob: data:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'";

    public static void Map(WebApplication app)
    {
        foreach (var (route, resource, contentType) in Files)
        {
            if (Read(resource) is not { } content)
            {
                continue;
            }

            app.MapGet(route, (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
                context.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.Bytes(content, contentType);
            });
        }
    }

    private static byte[]? Read(string resource)
    {
        using var stream = typeof(StaticAssets).Assembly.GetManifestResourceStream(resource);
        if (stream is null)
        {
            return null;
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
```

- [ ] **Step 4: Implement the page hub**

`src/Precept.Dashboard/UiHub.cs`:

```csharp
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

/// <summary>The open dashboard pages, and the one broadcast every run's messages go through.</summary>
internal sealed class UiHub(SessionStore store, CancellationToken stopping)
{
    /// <summary>How far a page may fall behind live traffic before it is closed and left to reconnect.</summary>
    public const int MaxBacklog = 20_000;

    private readonly ConcurrentDictionary<Guid, UiClient> _clients = new();

    public async Task HandleAsync(HttpContext context, int port)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!DashboardOrigin.IsOwn(context.Request.Headers.Origin.ToString(), port))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var client = new UiClient(socket);

        // Replay and registration under the gate: a run's next message is either in the replay or
        // in the broadcast, never both and never neither.
        lock (store.Gate)
        {
            foreach (var session in store.Sessions)
            {
                client.Replay(UiMessages.Session(session.View()));
                foreach (var (_, json) in session.Messages)
                {
                    client.Replay(UiMessages.Message(session.Id, json));
                }
            }

            _clients[client.Id] = client;
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
            await client.RunAsync(linked.Token);
        }
        finally
        {
            _clients.TryRemove(client.Id, out _);
        }
    }

    /// <summary>Hands a payload to every open page. Called with the store's gate held.</summary>
    public void Broadcast(byte[] payload)
    {
        foreach (var client in _clients.Values)
        {
            client.Enqueue(payload);
        }
    }

    private sealed class UiClient(WebSocket socket)
    {
        private readonly Channel<byte[]> _queue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
        private readonly CancellationTokenSource _abandon = new();
        private int _replayed;

        public Guid Id { get; } = Guid.NewGuid();

        public void Replay(byte[] payload)
        {
            _replayed++;
            _queue.Writer.TryWrite(payload);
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
        }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _abandon.Token);
            var watcher = WatchForCloseAsync(linked);

            try
            {
                await foreach (var payload in _queue.Reader.ReadAllAsync(linked.Token))
                {
                    await WebSocketText.SendAsync(socket, payload, linked.Token);
                    if (_replayed > 0)
                    {
                        _replayed--;
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
            {
                // The page closed, fell behind, or the dashboard is stopping.
            }
            finally
            {
                await linked.CancelAsync();
                await watcher;
            }
        }

        // The page sends nothing in this phase, but a socket nobody reads never sees the page close.
        private async Task WatchForCloseAsync(CancellationTokenSource linked)
        {
            var buffer = new byte[1024];
            try
            {
                while (socket.State == WebSocketState.Open)
                {
                    var result = await socket.ReceiveAsync(buffer, linked.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        break;
                    }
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
}
```

- [ ] **Step 5: Implement the run endpoint**

`src/Precept.Dashboard/RunEndpoint.cs`:

```csharp
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

/// <summary>One test run's connection: handshake, then every message it sends, stored and broadcast.</summary>
internal static class RunEndpoint
{
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);

    public static async Task HandleAsync(HttpContext context, string token, SessionStore store, UiHub hub, CancellationToken stopping)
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
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);

        HelloMessage hello;
        try
        {
            using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            helloTimeout.CancelAfter(HelloTimeout);

            var first = await WebSocketText.ReceiveAsync(socket, DashboardProtocol.MaxMessageBytes, helloTimeout.Token);
            if (first is null || DashboardProtocol.Deserialize(first) is not HelloMessage received)
            {
                return;
            }

            hello = received;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            return;
        }

        if (!TokenMatches(hello.Token, token))
        {
            await RejectAsync(socket, new RejectedMessage { Reason = "token", Protocol = DashboardProtocol.Version }, lifetime.Token);
            return;
        }

        if (hello.Protocol != DashboardProtocol.Version)
        {
            var fix = hello.Protocol > DashboardProtocol.Version
                ? "Update the tool: dotnet tool update --global Precept.Dashboard."
                : "Update the project's Precept packages.";

            Open(store, hub, hello with { Token = "" }, SessionStatus.Rejected,
                $"This run speaks dashboard protocol {hello.Protocol} and this dashboard speaks {DashboardProtocol.Version}. {fix}");
            await RejectAsync(socket, new RejectedMessage { Reason = "protocol", Protocol = DashboardProtocol.Version }, lifetime.Token);
            return;
        }

        await WebSocketText.SendAsync(socket, DashboardProtocol.Serialize(new WelcomeMessage { Protocol = DashboardProtocol.Version }), lifetime.Token);
        var session = Open(store, hub, hello with { Token = "" }, SessionStatus.Running, null);

        try
        {
            while (await WebSocketText.ReceiveAsync(socket, DashboardProtocol.MaxMessageBytes, lifetime.Token) is { } bytes)
            {
                // Only what parses is stored: the page embeds it verbatim, so it must be JSON.
                if (DashboardProtocol.Deserialize(bytes) is not { } message)
                {
                    continue;
                }

                lock (store.Gate)
                {
                    if (store.Append(session, bytes, message is LogMessage))
                    {
                        hub.Broadcast(UiMessages.Session(session.View()));
                    }

                    hub.Broadcast(UiMessages.Message(session.Id, bytes));

                    if (message is RunFinishedMessage)
                    {
                        session.Status = SessionStatus.Finished;
                        hub.Broadcast(UiMessages.Session(session.View()));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            // The run exited, crashed, or the dashboard is stopping.
        }
        finally
        {
            lock (store.Gate)
            {
                if (session.Status == SessionStatus.Running)
                {
                    session.Status = SessionStatus.Disconnected;
                    session.Detail = "The run stopped streaming before it finished.";
                    hub.Broadcast(UiMessages.Session(session.View()));
                }
            }
        }
    }

    private static DashboardSession Open(SessionStore store, UiHub hub, HelloMessage hello, SessionStatus status, string? detail)
    {
        lock (store.Gate)
        {
            var evicted = new List<string>();
            var session = store.Open(hello, status, detail, evicted);

            foreach (var id in evicted)
            {
                hub.Broadcast(UiMessages.Removed(id));
            }

            hub.Broadcast(UiMessages.Session(session.View()));
            return session;
        }
    }

    private static bool TokenMatches(string presented, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));

    /// <summary>Says why, then closes: a refused run gets one message and nothing more.</summary>
    private static async Task RejectAsync(WebSocket socket, DashboardMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await WebSocketText.SendAsync(socket, DashboardProtocol.Serialize(message), cancellationToken);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(1), cancellationToken);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or TimeoutException)
        {
        }
    }
}
```

- [ ] **Step 6: Implement the server**

`src/Precept.Dashboard/DashboardServer.cs`:

```csharp
using System.Buffers.Text;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Precept.Dashboard;

internal sealed class DashboardServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _addressFile;

    private DashboardServer(WebApplication app, DashboardAddress address, string addressFile, SessionStore store)
    {
        _app = app;
        _addressFile = addressFile;
        Address = address;
        Store = store;
    }

    public static string Version =>
        typeof(DashboardServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    public DashboardAddress Address { get; }

    public SessionStore Store { get; }

    /// <summary>Starts on <paramref name="port"/> (0 for any free one) and announces itself in <paramref name="addressFile"/>.</summary>
    public static async Task<DashboardServer> StartAsync(int port, string addressFile, CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, port));

        var app = builder.Build();
        var stopping = app.Lifetime.ApplicationStopping;
        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var store = new SessionStore();
        var hub = new UiHub(store, stopping);

        // Assigned once Kestrel has bound. Nothing can request /ui before then: the port is not
        // known to anyone until the address file below is written.
        var boundPort = 0;

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });
        app.Map("/runs", context => RunEndpoint.HandleAsync(context, token, store, hub, stopping));
        app.Map("/ui", context => hub.HandleAsync(context, boundPort));
        app.MapGet("/api/sessions", () =>
        {
            SessionView[] views;
            lock (store.Gate)
            {
                views = [.. store.Sessions.Select(s => s.View())];
            }

            return Results.Json(views, DashboardProtocol.Json);
        });
        StaticAssets.Map(app);

        await app.StartAsync(cancellationToken).ConfigureAwait(false);

        boundPort = new Uri(app.Services.GetRequiredService<IServer>().Features
            .GetRequiredFeature<IServerAddressesFeature>().Addresses.First()).Port;

        var address = new DashboardAddress(boundPort, token, DashboardProtocol.Version, Environment.ProcessId, Version);

        try
        {
            DashboardAddressFile.Write(addressFile, address);
        }
        catch
        {
            await app.StopAsync(CancellationToken.None).ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new DashboardServer(app, address, addressFile, store);
    }

    public Task WaitForShutdownAsync(CancellationToken cancellationToken) => _app.WaitForShutdownAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        // The file goes first, so no run tries to connect to a dashboard that is on its way out.
        DashboardAddressFile.Delete(_addressFile, Environment.ProcessId);

        // Open sockets are long requests; ApplicationStopping ends them, and the timeout bounds the rest.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await _app.StopAsync(timeout.Token).ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }
}
```

- [ ] **Step 7: Run the tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardServerTests/*"`
Expected: 8 passed.

- [ ] **Step 8: Commit**

```bash
git add src/Precept.Dashboard tests/Precept.Tests/DashboardServerTests.cs
git commit -m "feat: the dashboard server and its run and page sockets"
```

---

### Task 11: Command line and packaging

**Files:**
- Modify: `src/Precept.Dashboard/DashboardCommand.cs` (replace)
- Modify: `eng/verify-packages.sh` (after the Precept.Mcp gate, before its `rm -rf "$tool_path"`)
- Test: `tests/Precept.Tests/DashboardCommandTests.cs`

**Interfaces:**
- Consumes: `DashboardServer` (Task 10), `DashboardAddressFile` (Task 3).
- Produces: `DashboardCommand.RunAsync(string[] args, TextWriter output, string? addressFile, CancellationToken) : Task<int>`. Exit codes: 0 success, 1 cannot start, 2 bad arguments. Flags: `--port <n>`, `--no-browser`, `--version`, `-h|--help`.

- [ ] **Step 1: Write the failing tests**

`tests/Precept.Tests/DashboardCommandTests.cs`:

```csharp
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Dashboard command")]
[TestCategory("unit")]
public class DashboardCommandTests
{
    private static string TempFile() =>
        Path.Combine(Directory.CreateTempSubdirectory("precept-command").FullName, "dashboard.json");

    [Test("--version prints the version and exits")]
    public async Task Version()
    {
        var output = new StringWriter();

        var code = await DashboardCommand.RunAsync(["--version"], output, TempFile(), CancellationToken.None);

        Check.Equal(0, code, "a clean exit");
        Check.Equal(DashboardServer.Version, output.ToString().Trim(), "just the version");
    }

    [Test("An unknown argument is refused with the help text")]
    public async Task UnknownArgument()
    {
        var output = new StringWriter();

        var code = await DashboardCommand.RunAsync(["--frobnicate"], output, TempFile(), CancellationToken.None);

        Check.Equal(2, code, "a usage error");
        Check.Contains("--no-browser", output.ToString(), "the help is shown");
    }

    [Test("A second dashboard points at the first instead of starting")]
    public async Task SecondInstance()
    {
        var file = TempFile();
        await using var first = await DashboardServer.StartAsync(0, file, CancellationToken.None);
        var output = new StringWriter();

        var code = await DashboardCommand.RunAsync(["--no-browser"], output, file, CancellationToken.None);

        Check.Equal(0, code, "not an error");
        Check.Contains(first.Address.PageUrl, output.ToString(), "the running one's address is printed");
    }

    [Test("A file left by a crashed dashboard, whose pid is now someone else's, does not stop a new one")]
    public async Task StaleFileWithAReusedPid()
    {
        var file = TempFile();

        // Our own pid is certainly alive, and nothing listens on this port: exactly a reused pid.
        DashboardAddressFile.Write(file, new DashboardAddress(1, "old", DashboardProtocol.Version, System.Environment.ProcessId, "old"));

        using var stop = new CancellationTokenSource();
        var output = new StringWriter();
        var run = DashboardCommand.RunAsync(["--no-browser"], output, file, stop.Token);

        await Eventually.Until(() => DashboardAddressFile.TryRead(file) is { Port: > 1 }, "a new dashboard announced itself");
        await stop.CancelAsync();

        Check.Equal(0, await run, "it ran and stopped cleanly");
        Check.False(File.Exists(file), "and cleaned up after itself");
    }

    [Test("A dashboard that cannot write its address file says how to fix it")]
    public async Task UnwritableAddressFile()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var directory = Directory.CreateTempSubdirectory("precept-readonly").FullName;
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var output = new StringWriter();

        try
        {
            var code = await DashboardCommand.RunAsync(["--no-browser"], output, Path.Combine(directory, "dashboard.json"), CancellationToken.None);

            Check.Equal(1, code, "it cannot start");
            Check.Contains(DashboardAddressFile.PathVariable, output.ToString(), "the message names the variable that moves the file");
        }
        finally
        {
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
```

- [ ] **Step 2: Run them and watch them fail**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardCommandTests/*"`
Expected: failures. The placeholder returns 0 and prints nothing.

- [ ] **Step 3: Implement the command**

`src/Precept.Dashboard/DashboardCommand.cs`:

```csharp
using System.ComponentModel;
using System.Diagnostics;

namespace Precept.Dashboard;

internal static class DashboardCommand
{
    private const string Help = """
        Usage: precept-dashboard [options]

        Serves a live view of local Precept runs on http://127.0.0.1. Runs find it on their own.

        Options:
          --port <n>      Listen on this port instead of a free one.
          --no-browser    Do not open the page in a browser.
          --version       Print the version and exit.
          -h, --help      Print this help and exit.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter output, string? addressFile, CancellationToken cancellationToken)
    {
        var port = 0;
        var openBrowser = true;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--version":
                    await output.WriteLineAsync(DashboardServer.Version);
                    return 0;

                case "-h" or "--help":
                    await output.WriteLineAsync(Help);
                    return 0;

                case "--no-browser":
                    openBrowser = false;
                    break;

                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var requested) && requested is >= 0 and <= 65535:
                    port = requested;
                    i++;
                    break;

                default:
                    await output.WriteLineAsync($"Unknown or incomplete argument '{args[i]}'.{Environment.NewLine}{Environment.NewLine}{Help}");
                    return 2;
            }
        }

        var file = addressFile ?? DashboardAddressFile.ResolvePath();

        // The pid alone is not proof: a crashed dashboard's pid can belong to anything by now. A
        // dashboard that answers on its port is.
        if (DashboardAddressFile.TryRead(file) is { } running && await AnswersAsync(running, cancellationToken))
        {
            await output.WriteLineAsync($"A Precept dashboard is already running at {running.PageUrl}");
            if (openBrowser)
            {
                OpenBrowser(running.PageUrl);
            }

            return 0;
        }

        DashboardServer server;
        try
        {
            server = await DashboardServer.StartAsync(port, file, cancellationToken);
        }
        catch (IOException ex) when (port != 0 && ex.InnerException is System.Net.Sockets.SocketException)
        {
            await output.WriteLineAsync($"Port {port} is already in use. Leave out --port to use a free one.");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await output.WriteLineAsync(
                $"The dashboard could not write {file}: {ex.Message}{Environment.NewLine}" +
                $"Set {DashboardAddressFile.PathVariable} to a file you can write, in this shell and in the one that runs the tests.");
            return 1;
        }

        await using (server)
        {
            await output.WriteLineAsync($"Precept dashboard {DashboardServer.Version} is running at {server.Address.PageUrl}");
            await output.WriteLineAsync("Local Precept runs will find it on their own. Press Ctrl+C to stop.");

            if (openBrowser)
            {
                OpenBrowser(server.Address.PageUrl);
            }

            try
            {
                await server.WaitForShutdownAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
        }

        return 0;
    }

    private static async Task<bool> AnswersAsync(DashboardAddress address, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
        try
        {
            using var response = await http.GetAsync($"{address.PageUrl}api/sessions", cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private static void OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            // A machine with no browser to open. The address is printed above.
        }
    }
}
```

- [ ] **Step 4: Run the tests and see them pass**

Run: `dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/DashboardCommandTests/*"`
Expected: 5 passed.

- [ ] **Step 5: Add the package gate**

In `eng/verify-packages.sh`, directly before the Mcp gate's final `rm -rf "$tool_path"`:

```bash
# Precept.Dashboard is the second tool. Starting it and asking it for its sessions is the cheapest
# proof that the ASP.NET Core runtime, the embedded page and the command name survived packing.
echo
echo "==> Installing Precept.Dashboard as a tool"
dotnet tool install Precept.Dashboard \
	--tool-path "$tool_path" \
	--add-source "$repo_root/artifacts/packages" \
	${tool_args[@]+"${tool_args[@]}"}

echo
echo "==> Checking that the dashboard starts and answers"
dashboard_file="$tool_path/dashboard.json"
PRECEPT_DASHBOARD_FILE="$dashboard_file" "$tool_path/precept-dashboard" --no-browser >/dev/null &
dashboard_pid=$!

for _ in $(seq 1 50); do
	[[ -f "$dashboard_file" ]] && break
	sleep 0.2
done

if [[ ! -f "$dashboard_file" ]]; then
	echo "FAILED: precept-dashboard did not announce itself in $dashboard_file." >&2
	kill "$dashboard_pid" 2>/dev/null || true
	exit 1
fi

dashboard_port="$(sed -E 's/.*"port":([0-9]+).*/\1/' "$dashboard_file")"
sessions="$(curl -fsS "http://127.0.0.1:$dashboard_port/api/sessions" || true)"
page="$(curl -fsS "http://127.0.0.1:$dashboard_port/" || true)"
kill "$dashboard_pid" 2>/dev/null || true
wait "$dashboard_pid" 2>/dev/null || true

if [[ "$sessions" != "[]" ]]; then
	echo "FAILED: precept-dashboard did not answer /api/sessions (got: $sessions)." >&2
	exit 1
fi

if ! grep -q "app.js" <<<"$page"; then
	echo "FAILED: precept-dashboard did not serve its page; the embedded files are missing from the package." >&2
	exit 1
fi
```

- [ ] **Step 6: Run the package check**

Run: `eng/verify-packages.sh`
Expected: ends without `FAILED`, and the log shows `==> Checking that the dashboard starts and answers`.

- [ ] **Step 7: Commit**

```bash
git add src/Precept.Dashboard/DashboardCommand.cs eng/verify-packages.sh tests/Precept.Tests/DashboardCommandTests.cs
git commit -m "feat: precept-dashboard command line and package check"
```

---

### Task 12: The page

**Files:**
- Create: `src/Precept.Dashboard/wwwroot/index.html` (replace the placeholder), `app.css`, `app.js`

**Interfaces:**
- Consumes: the UI wire format from Task 10 and the run messages from Task 2.

The page is plain HTML, CSS and JS with no framework. It writes every piece of test output with `textContent` or `document.createTextNode` and never with `innerHTML`. That is the rule behind Review Focus item 4.

- [ ] **Step 1: Write the page**

`src/Precept.Dashboard/wwwroot/index.html`:

```html
<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>Precept dashboard</title>
  <link rel="stylesheet" href="/app.css">
  <script src="/app.js" defer></script>
</head>
<body>
  <header class="bar">
    <strong>Precept</strong> <span class="faint">dashboard</span>
    <span id="connection" class="pill">connecting…</span>
  </header>
  <main class="panes">
    <section class="pane" aria-label="Runs"><h2>Runs</h2><ol id="sessions" class="list"></ol></section>
    <section class="pane" aria-label="Tests"><h2 id="tests-title">Tests</h2><div id="tests"></div></section>
    <section class="pane detail" aria-label="Test detail"><div id="detail"><p class="faint">Pick a test to see its log.</p></div></section>
  </main>
</body>
</html>
```

`src/Precept.Dashboard/wwwroot/app.css`:

```css
:root {
  --brand: #6667AB; --bg: #ffffff; --bg-soft: #f7f7fa; --bg-code: #f6f6f9;
  --text: #23232b; --text-soft: #5c5c6b; --text-faint: #85858f; --line: #e4e4ec;
  --pass: #2d7d5a; --fail: #c0392b; --skip: #9a7b1f; --run: #1f6feb;
  --sans: ui-sans-serif, -apple-system, "Segoe UI", Roboto, Inter, Helvetica, Arial, sans-serif;
  --mono: ui-monospace, SFMono-Regular, "SF Mono", Menlo, Consolas, monospace;
}
@media (prefers-color-scheme: dark) {
  :root {
    --brand: #9c9dda; --bg: #16161c; --bg-soft: #1c1c24; --bg-code: #1e1e27;
    --text: #e5e5ec; --text-soft: #a8a8b8; --text-faint: #82828f; --line: #2c2c38;
    --pass: #86d0a4; --fail: #ff8a80; --skip: #f0c878; --run: #8ab4f8;
  }
}
* { box-sizing: border-box; }
body { margin: 0; background: var(--bg); color: var(--text); font: 14px/1.45 var(--sans); height: 100vh; display: flex; flex-direction: column; }
.bar { padding: 10px 16px; border-bottom: 1px solid var(--line); display: flex; gap: 8px; align-items: center; }
.bar strong { color: var(--brand); }
.faint { color: var(--text-faint); }
.pill { margin-left: auto; font-size: 12px; padding: 2px 8px; border-radius: 999px; border: 1px solid var(--line); color: var(--text-soft); }
.pill.live { color: var(--pass); border-color: var(--pass); }
.panes { flex: 1; display: grid; grid-template-columns: 260px minmax(280px, 1fr) minmax(320px, 1.4fr); min-height: 0; }
.pane { border-right: 1px solid var(--line); overflow: auto; padding: 12px 16px; min-height: 0; }
.pane h2 { font-size: 12px; text-transform: uppercase; letter-spacing: .06em; color: var(--text-faint); margin: 0 0 8px; }
.list { list-style: none; margin: 0; padding: 0; }
.item { padding: 8px 10px; border-radius: 8px; cursor: pointer; border: 1px solid transparent; }
.item:hover { background: var(--bg-soft); }
.item.selected { border-color: var(--brand); background: var(--bg-soft); }
.item .sub { color: var(--text-soft); font-size: 12px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.counts { display: flex; gap: 10px; font-size: 12px; }
.group { margin: 12px 0 4px; font-size: 12px; color: var(--text-faint); overflow-wrap: anywhere; }
.dot { display: inline-block; width: 8px; height: 8px; border-radius: 50%; margin-right: 6px; background: var(--text-faint); }
.dot.passed, .passed-text { background: var(--pass); color: var(--pass); }
.dot.failed, .failed-text { background: var(--fail); color: var(--fail); }
.dot.skipped, .dot.inconclusive, .skipped-text { background: var(--skip); color: var(--skip); }
.dot.running { background: var(--run); animation: pulse 1.2s infinite; }
.passed-text, .failed-text, .skipped-text { background: none; }
@keyframes pulse { 50% { opacity: .35; } }
@media (prefers-reduced-motion: reduce) { .dot.running { animation: none; } }
.notice { padding: 8px 10px; border-radius: 8px; background: var(--bg-soft); color: var(--text-soft); margin: 8px 0; font-size: 13px; }
.notice.bad { color: var(--fail); }
pre { background: var(--bg-code); padding: 10px 12px; border-radius: 8px; overflow: auto; font: 12.5px/1.5 var(--mono); white-space: pre-wrap; overflow-wrap: anywhere; }
.artifacts li { display: flex; gap: 8px; align-items: baseline; margin: 4px 0; }
.artifacts code { font: 12px var(--mono); overflow-wrap: anywhere; }
button { font: inherit; font-size: 12px; background: none; border: 1px solid var(--line); color: var(--text-soft); border-radius: 6px; padding: 1px 8px; cursor: pointer; }
@media (max-width: 900px) {
  .panes { grid-template-columns: 1fr; grid-auto-rows: minmax(200px, auto); }
  .pane { border-right: 0; border-bottom: 1px solid var(--line); }
}
```

`src/Precept.Dashboard/wwwroot/app.js`:

```js
// The dashboard page. Every string that came from a test is written with textContent: test names,
// logs and failures can contain markup, and this page must show it rather than run it.
"use strict";

const state = { sessions: new Map(), selectedSession: null, selectedTest: null };
let renderQueued = false;

function el(tag, props, ...children) {
  const node = document.createElement(tag);
  for (const [key, value] of Object.entries(props || {})) {
    if (key === "class") node.className = value;
    else if (key === "onclick") node.addEventListener("click", value);
    else node.setAttribute(key, value);
  }
  for (const child of children.flat()) {
    if (child == null) continue;
    node.append(typeof child === "string" ? document.createTextNode(child) : child);
  }
  return node;
}

function session(id) {
  let s = state.sessions.get(id);
  if (!s) {
    s = { view: null, tests: new Map(), dropped: 0, summary: null };
    state.sessions.set(id, s);
  }
  return s;
}

function test(s, id, fields) {
  let t = s.tests.get(id);
  if (!t) {
    t = { id, name: id, className: "", state: "running", outcome: null, attempt: 1, maxAttempts: 1, durationMs: 0, live: [], final: null, browsers: new Set() };
    s.tests.set(id, t);
  }
  return Object.assign(t, fields || {});
}

function apply(s, m) {
  switch (m.type) {
    case "snapshot":
      for (const row of m.tests || []) {
        test(s, row.testId, { name: row.displayName, className: row.className, state: row.state, outcome: row.outcome ?? null,
          attempt: row.attempt, maxAttempts: row.maxAttempts, durationMs: row.durationMs });
      }
      for (const entry of m.logs || []) addLines(s, entry);
      for (const live of m.sessions || []) test(s, live.testId).browsers.add(live.session);
      break;
    case "testStarting":
      test(s, m.testId, { name: m.displayName, className: m.className, state: "running", outcome: null, attempt: 1, maxAttempts: m.maxAttempts, live: [], final: null });
      break;
    case "attemptStarting":
      test(s, m.testId, { attempt: m.attempt });
      break;
    case "log":
      for (const entry of m.entries || []) addLines(s, entry);
      break;
    case "testFinished":
      test(s, m.testId, { name: m.displayName, className: m.className, state: "finished", outcome: m.outcome,
        attempt: m.attempts, maxAttempts: m.maxAttempts, durationMs: m.durationMs, final: m });
      break;
    case "liveSessionAttached":
      test(s, m.testId).browsers.add(m.session);
      break;
    case "liveSessionDetached":
      test(s, m.testId).browsers.delete(m.session);
      break;
    case "dropped":
      s.dropped += m.count;
      break;
    case "runFinished":
      s.summary = m;
      break;
    // Anything else is from a newer run; ignoring it is the protocol's rule.
  }
}

function addLines(s, entry) {
  const t = test(s, entry.testId);
  for (const line of entry.lines || []) t.live.push({ attempt: entry.attempt, line });
}

function onMessage(data) {
  const m = JSON.parse(data);
  if (m.kind === "session") {
    session(m.session.id).view = m.session;
    if (!state.selectedSession) state.selectedSession = m.session.id;
  } else if (m.kind === "removed") {
    state.sessions.delete(m.id);
    if (state.selectedSession === m.id) state.selectedSession = null;
  } else if (m.kind === "message") {
    apply(session(m.session), m.message);
  }
  queueRender();
}

function counts(s) {
  const c = { passed: 0, failed: 0, skipped: 0, running: 0 };
  for (const t of s.tests.values()) {
    if (t.state === "running") c.running++;
    else if (t.outcome === "passed") c.passed++;
    else if (t.outcome === "failed") c.failed++;
    else c.skipped++;
  }
  c.pending = Math.max(0, (s.view?.testCount ?? 0) - s.tests.size);
  return c;
}

function renderSessions() {
  const list = document.getElementById("sessions");
  const items = [...state.sessions.entries()].filter(([, s]) => s.view).reverse().map(([id, s]) => {
    const c = counts(s);
    return el("li", { class: "item" + (id === state.selectedSession ? " selected" : ""), onclick: () => { state.selectedSession = id; state.selectedTest = null; queueRender(); } },
      el("div", {}, s.view.assembly),
      el("div", { class: "sub" }, `${s.view.environment} · ${new Date(s.view.startTime).toLocaleTimeString()} · ${s.view.status}`),
      el("div", { class: "counts" },
        el("span", { class: "passed-text" }, `${c.passed} passed`),
        el("span", { class: "failed-text" }, `${c.failed} failed`),
        el("span", {}, `${c.running} running`),
        el("span", { class: "faint" }, `${c.pending} to go`)));
  });
  list.replaceChildren(...(items.length ? items : [el("li", { class: "faint" }, "No runs yet. Start a test run and it appears here.")]));
}

function renderTests() {
  const host = document.getElementById("tests");
  const s = state.sessions.get(state.selectedSession);
  if (!s) { host.replaceChildren(); return; }

  const nodes = [];
  if (s.view?.status === "rejected" || s.view?.status === "disconnected") nodes.push(el("div", { class: "notice bad" }, s.view.detail ?? ""));
  if (s.view?.truncated) nodes.push(el("div", { class: "notice" }, "This run was long, so earlier live log lines were trimmed. Finished tests still show their whole log."));
  if (s.dropped > 0) nodes.push(el("div", { class: "notice" }, `${s.dropped} events were missed because the dashboard fell behind.`));

  const all = [...s.tests.values()];
  const running = all.filter(t => t.state === "running");
  if (running.length) {
    nodes.push(el("div", { class: "group" }, "Running"));
    nodes.push(el("ol", { class: "list" }, running.map(t => row(t, true))));
  }
  const byClass = new Map();
  for (const t of all.filter(t => t.state !== "running")) {
    if (!byClass.has(t.className)) byClass.set(t.className, []);
    byClass.get(t.className).push(t);
  }
  for (const [className, tests] of byClass) {
    nodes.push(el("div", { class: "group" }, className));
    nodes.push(el("ol", { class: "list" }, tests.map(t => row(t, false))));
  }
  host.replaceChildren(...nodes);
}

function row(t, showLastLine) {
  const status = t.state === "running" ? "running" : (t.outcome ?? "skipped");
  const facts = [];
  if (t.maxAttempts > 1) facts.push(`attempt ${t.attempt} of ${t.maxAttempts}`);
  if (t.state === "finished") facts.push(`${t.durationMs} ms`);
  const last = showLastLine && t.live.length ? t.live[t.live.length - 1].line : null;
  return el("li", { class: "item" + (t.id === state.selectedTest ? " selected" : ""), onclick: () => { state.selectedTest = t.id; queueRender(); } },
    el("div", {}, el("span", { class: `dot ${status}` }), t.name),
    facts.length ? el("div", { class: "sub" }, facts.join(" · ")) : null,
    last ? el("div", { class: "sub" }, last) : null);
}

function renderDetail() {
  const host = document.getElementById("detail");
  const t = state.sessions.get(state.selectedSession)?.tests.get(state.selectedTest);
  if (!t) { host.replaceChildren(el("p", { class: "faint" }, "Pick a test to see its log.")); return; }

  const nodes = [el("h3", {}, t.name), el("div", { class: "faint" }, t.className)];
  if (t.maxAttempts > 1) nodes.push(el("div", {}, `Attempt ${t.attempt} of ${t.maxAttempts}`));

  const f = t.final;
  if (f?.failure) {
    nodes.push(el("h4", {}, "Failure"));
    nodes.push(el("pre", {}, `${f.failure.type}: ${f.failure.message}${f.failure.stackTrace ? "\n\n" + f.failure.stackTrace : ""}`));
  } else if (f?.skipReason) {
    nodes.push(el("div", { class: "notice" }, f.skipReason));
  }

  nodes.push(el("h4", {}, t.state === "running" ? "Log (live)" : "Log"));
  const lines = f ? f.messages : liveLog(t);
  nodes.push(el("pre", {}, lines.length ? lines.join("\n") : "Nothing logged yet."));

  if (f?.artifacts?.length) {
    nodes.push(el("h4", {}, "Artifacts"));
    nodes.push(el("ul", { class: "artifacts" }, f.artifacts.map(a =>
      el("li", {}, el("span", {}, a.description), el("code", {}, a.path),
        el("button", { onclick: () => navigator.clipboard?.writeText(a.path) }, "Copy path")))));
  }
  host.replaceChildren(...nodes);
}

// The same shape the finished log has, so a retried test reads the same before and after it ends.
function liveLog(t) {
  if (t.maxAttempts <= 1) return t.live.map(l => l.line);
  const out = [];
  let current = 0;
  for (const { attempt, line } of t.live) {
    if (attempt !== current) { out.push(`[Attempt ${attempt} of ${t.maxAttempts}]`); current = attempt; }
    out.push(line);
  }
  return out;
}

function queueRender() {
  if (renderQueued) return;
  renderQueued = true;
  requestAnimationFrame(() => { renderQueued = false; renderSessions(); renderTests(); renderDetail(); });
}

function connect() {
  const pill = document.getElementById("connection");
  const socket = new WebSocket(`ws://${location.host}/ui`);
  socket.onopen = () => { pill.textContent = "live"; pill.className = "pill live"; };
  socket.onmessage = e => onMessage(e.data);
  socket.onclose = () => {
    pill.textContent = "reconnecting…";
    pill.className = "pill";
    // The dashboard replays everything on connect, so the old view is thrown away rather than merged.
    state.sessions.clear();
    queueRender();
    setTimeout(connect, 1000);
  };
}

connect();
queueRender();
```

- [ ] **Step 2: Check it against a real run**

Start the dashboard from source with its own address file, and open the printed address in the browser pane:

```bash
PRECEPT_DASHBOARD_FILE=/tmp/precept-plan-dashboard.json dotnet run --project src/Precept.Dashboard -- --no-browser
```

In another terminal:

```bash
PRECEPT_DASHBOARD_FILE=/tmp/precept-plan-dashboard.json dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/ExecutionTests/*"
```

Expected on the page: one run under Runs with live counts; tests appear under Running and move into their class group; the retried fixtures show "attempt n of m"; failing fixtures show the failure and stack trace; a test with a log shows it.

Then check Review Focus item 4. In the browser pane's console run:

```js
onMessage(JSON.stringify({ kind: "message", session: state.selectedSession, message: { type: "testStarting", testId: "xss", displayName: "<img src=x onerror=alert(1)>", className: "<b>bold</b>", maxAttempts: 1 } }))
```

Expected: the row shows the literal text `<img src=x onerror=alert(1)>`, no image and no alert.

- [ ] **Step 3: Commit**

```bash
git add src/Precept.Dashboard/wwwroot
git commit -m "feat: the dashboard page"
```

---

### Task 13: Documentation, templates and schema

**Files:**
- Create: `docs/site/dashboard.md`
- Create: `docs/packages/Precept.Dashboard.md`
- Modify: `docs/site/nav.json`, `docs/site/running.md`
- Modify: `src/Precept.Templates/templates/precept-web/precept.json`, `src/Precept.Templates/templates/precept-web-reqnroll/precept.json`
- Modify: `.github/skills/precept-running/SKILL.md`
- Modify: `.claude/CLAUDE.md`
- Regenerate: `docs/site/precept.schema.json`, `docs/site/settings-reference.md` (through `eng/schema.sh`)

- [ ] **Step 1: Write the site page**

`docs/site/dashboard.md`:

````markdown
# Watching a run

`precept-dashboard` is a page on your own machine that shows local test runs as they happen. You can
run a large suite headless, so no browser windows take over your desktop, and still see what it is
doing.

The page shows each run's tests as they start and finish, their outcome and retries, and each
test's log as it is written.

## Install it

It is a .NET tool, installed once per machine:

```bash
dotnet tool install --global Precept.Dashboard
```

A team that wants everyone on the same version can pin it in a tool manifest instead:

```bash
dotnet new tool-manifest
dotnet tool install Precept.Dashboard
```

Then start it with `dotnet precept-dashboard`.

## Start it

```bash
precept-dashboard
```

It prints its address and opens it in your browser. Leave it running, then run your tests as usual.
Your test project needs no changes: a local run looks for the dashboard and connects to it.

A run that starts before the dashboard does is picked up within two seconds, and the page shows
what that run has done so far. Logs of tests that finished before it joined are not shown; the
TRX report has them.

| Option | What it does |
| --- | --- |
| `--port <n>` | Listen on this port instead of a free one. |
| `--no-browser` | Do not open the page. |
| `--version` | Print the version. |

Starting it a second time prints the address of the one already running.

## What you see

- **Runs.** One row per test run, with its environment and live counts. The dashboard keeps the last
  20 runs while it is open. Closing it forgets them.
- **Tests.** Running tests at the top, with their latest log line. Finished tests grouped by class.
  A retried test shows which attempt it is on.
- **Detail.** The selected test's log, live while it runs. Its failure and stack trace. The paths of
  its artifacts, with a button to copy each one.

## Switch it off for a project

A run never looks for the dashboard on a build agent. To stop a local run looking too, add this to
`precept.json` or an overlay:

```json
{
  "Dashboard": { "Enabled": false }
}
```

`PRECEPT_DASHBOARD__ENABLED=false` does the same for one shell.

## What it costs a run

- **No dashboard running:** one file check every two seconds.
- **Dashboard running:** the run's events and a batch of new log lines twice a second.

A test never waits for the dashboard. If the dashboard falls behind, the run drops events rather
than slowing down, and the page says how many it missed.

## Security

The dashboard listens on `127.0.0.1` only. When it starts it writes its port and a random token to
`~/.precept/dashboard.json`, which only you can read. A run must present that token. Other websites
open in your browser cannot connect to it.

The page shows whatever your tests log, including any test credentials they print.

To keep the file somewhere else, set `PRECEPT_DASHBOARD_FILE` to a path. Set it both where you start
the dashboard and where you run the tests.

## When a run does not appear

| The run prints | What to do |
| --- | --- |
| Nothing about the dashboard | The run is on CI, or `Dashboard:Enabled` is `false`, or the dashboard and the run use different `PRECEPT_DASHBOARD_FILE` values. |
| `speaks protocol N and this run speaks M` | Update whichever is older. The message says which: `dotnet tool update --global Precept.Dashboard`, or the project's Precept packages. |
| `refused this run (token)` | The address file changed under the run. Restart the dashboard, then the run. |
````

- [ ] **Step 2: Write the package README**

`docs/packages/Precept.Dashboard.md`:

````markdown
# Precept.Dashboard

A page on your own machine that shows local Precept runs as they happen: each test as it starts and
finishes, its retries, and its log as it is written. Run your suite headless and still watch it.

This is a **tool**, not a library. Nothing in your test code references it.

```bash
dotnet tool install --global Precept.Dashboard
precept-dashboard
```

Leave it running and run your tests as usual. Local runs find it on their own; runs on a build
agent never look for it.

See [Watching a run](https://autom3tion.github.io/precept-docs/dashboard.html) for what it shows,
what it costs a run, and how to switch it off.
````

- [ ] **Step 3: Link them**

In `docs/site/nav.json`, in the "Execution and results" group, after `"artifacts-and-logging.md",`:

```json
        "dashboard.md",
```

In the "Packages" group, after `"../packages/Precept.Mcp.md"` (add a comma to the line before):

```json
        "../packages/Precept.Dashboard.md"
```

At the end of `docs/site/running.md`, add:

```markdown
## Watching a run

To see tests start and finish, and read their logs while they run, start
[`precept-dashboard`](dashboard.md) before running the suite.
```

- [ ] **Step 4: Add the setting to the templates**

In both `src/Precept.Templates/templates/precept-web/precept.json` and `src/Precept.Templates/templates/precept-web-reqnroll/precept.json`, add before `"Filter"`:

```json
  "Dashboard": {
    "Enabled": true
  },

```

- [ ] **Step 5: Regenerate the schema and the settings reference**

Run: `eng/schema.sh`
Expected: `docs/site/precept.schema.json` and `docs/site/settings-reference.md` change, and the diff shows a `Dashboard` section with `Enabled` defaulting to `true`.

Run: `eng/schema.sh --check`
Expected: passes.

- [ ] **Step 6: Update the running skill**

In `.github/skills/precept-running/SKILL.md`, add before `## Rules`:

```markdown
## Watching a run

`dotnet tool install --global Precept.Dashboard`, then `precept-dashboard`, serves a page on
`127.0.0.1` that shows local runs live: tests as they start and finish, retries, and each test's
log as it is written. Runs connect on their own and never on CI. `"Dashboard": { "Enabled": false }`
in `precept.json` stops a project from looking. It needs no code in the test project.
```

- [ ] **Step 7: Record the load-bearing decision**

In `.claude/CLAUDE.md`, under "Load-bearing details", after the "Reporting never touches the execution path" bullet:

```markdown
- **The dashboard feed is not a reporter.** `DashboardFeed` is called by `PreceptTestFramework` beside the reporting dispatcher and by the executor through `ITestAttemptObserver`. It cannot be an `IPreceptReporter`: the dispatcher does not exist when `Reporting:Enabled` is false, which would switch the dashboard off with it; a reporter's events do not carry the `PreceptTestContext` whose `MessageCount` the live log polls; and every event would be queued twice. The run connects to the tool, never the reverse: `precept-dashboard` writes `~/.precept/dashboard.json` (port, token, protocol, pid, `0600`), a run checks its timestamp every two seconds, and a stale pid or a port that does not answer counts as no dashboard. The protocol records live in `Precept.Core` under `Precept.Dashboard`, internal with `InternalsVisibleTo` for the tool, so the two sides compile against one definition; `DashboardProtocol.Version` goes up only for a change an older peer would misread.
```

Also add `src/Precept.Dashboard` to the `## Commands` block:

```bash
dotnet run --project src/Precept.Dashboard -- --no-browser        # the dashboard, from source
```

- [ ] **Step 7b: Check the roadmap**

Run: `grep -n -i "dashboard\|live view" docs/site/roadmap.md`
If the roadmap lists a dashboard or live view as not yet built, remove that entry. Browser live view still belongs there until phase 2 ships, so reword such an entry to say only the browser view is still to come.

- [ ] **Step 8: Build the docs site**

Run: `dotnet run --project eng/DocsBuilder`
Expected: success, with no broken-link or missing-page errors.

Run: `eng/set-version.sh --check`
Expected: passes.

- [ ] **Step 9: Commit**

```bash
git add docs src/Precept.Templates .github/skills/precept-running/SKILL.md .claude/CLAUDE.md
git commit -m "docs: watching a run with precept-dashboard"
```

---

### Task 14: Verify the whole phase

**Files:** none new.

- [ ] **Step 1: Build clean**

Run: `dotnet build Precept.slnx`
Expected: `Build succeeded`, 0 warnings, 0 errors.

- [ ] **Step 2: Run the whole suite**

Run: `dotnet test --project tests/Precept.Tests/Precept.Tests.csproj`
Expected: all pass.

- [ ] **Step 3: Run the repository checks**

```bash
eng/schema.sh --check
```

```bash
eng/set-version.sh --check
```

```bash
eng/release-notes.sh --check
```

```bash
eng/verify-packages.sh
```

Expected: each passes.

- [ ] **Step 4: Smoke test with the real tool**

Start the tool from source and leave it running:

```bash
dotnet run --project src/Precept.Dashboard -- --no-browser
```

Open the printed address in the browser pane. Then in another terminal:

```bash
dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/ExecutionTests/*"
```

Check:
- the run's console prints `[Precept] Streaming this run to the dashboard at http://127.0.0.1:…/`;
- the page shows the run, its tests moving from Running to their class, and their logs;
- stopping the tool with Ctrl+C mid-run does not fail a test, and the run still exits normally;
- starting the tool again during a later run picks that run up within two seconds with its tests so far;
- `PRECEPT_DASHBOARD__ENABLED=false dotnet run --project tests/Precept.Tests -- --treenode-filter "/*/*/ExecutionTests/*"` prints nothing about the dashboard and does not appear on the page.

- [ ] **Step 5: Check the cost with no dashboard running**

Stop the tool. Time the same subset three times with the dashboard on and three times with it off:

```bash
for i in 1 2 3; do /usr/bin/time -p dotnet tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests.dll --treenode-filter "/*/*/ExecutionTests/*" > /dev/null; done
```

```bash
for i in 1 2 3; do PRECEPT_DASHBOARD__ENABLED=false /usr/bin/time -p dotnet tests/Precept.Tests/bin/Debug/net10.0/Precept.Tests.dll --treenode-filter "/*/*/ExecutionTests/*" > /dev/null; done
```

Expected: the medians of `real` are within noise of each other (the spec's limit is 1%). If they are not, stop and investigate before opening the PR. The full benchmark suite with parallel browsers arrives with phase 2.

- [ ] **Step 6: Open the pull request**

Title: `feat: live dashboard for local runs`. The body summarises the phase, links the spec and this plan, and lists what phase 2 adds (Chromium live view).
