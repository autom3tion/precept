using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Precept.Dashboard;
using Precept.TestPlatform.Dashboard;

namespace Precept.Tests;

/// <summary>Opens the dashboard the way a page that holds the key does.</summary>
internal static class DashboardTestPage
{
    public static async Task<ClientWebSocket> OpenAsync(DashboardServer server)
    {
        var page = new ClientWebSocket();
        page.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.Address.Port}");
        await page.ConnectAsync(UiUri(server), CancellationToken.None);
        return page;
    }

    /// <summary>The page socket's address, with the key as the page presents it.</summary>
    public static Uri UiUri(DashboardServer server, string? key = null) =>
        new($"ws://127.0.0.1:{server.Address.Port}/ui?key={Uri.EscapeDataString(key ?? server.Address.Key)}");

    public static HttpClient Http(DashboardServer server)
    {
        var http = new HttpClient();
        http.DefaultRequestHeaders.Add(PageKey.Header, server.Address.Key);
        return http;
    }
}

/// <summary>A dashboard connection with no socket: replies are scripted and sends are recorded.</summary>
internal sealed class FakeTransport : IDashboardTransport
{
    /// <summary>Stands in <see cref="Log"/> for a close frame sent.</summary>
    public const string CloseEntry = "close";

    /// <summary>Stands in <see cref="Log"/> for the socket disposed.</summary>
    public const string DisposeEntry = "dispose";

    private readonly Channel<DashboardMessage?> _incoming = Channel.CreateUnbounded<DashboardMessage?>();
    private readonly ConcurrentQueue<object> _log = new();
    private TaskCompletionSource _gate = Open();
    private TaskCompletionSource _frameGate = Open();
    private TaskCompletionSource _nextSend = Pending();
    private TaskCompletionSource _nextFrameSend = Pending();

    /// <summary>
    /// Everything that went out, in order: a <see cref="DashboardMessage"/> per event, a
    /// <see cref="byte"/> array per frame, then <see cref="CloseEntry"/> and <see cref="DisposeEntry"/>.
    /// </summary>
    public IReadOnlyList<object> Log => [.. _log];

    public IReadOnlyList<DashboardMessage> Sent => [.. _log.OfType<DashboardMessage>()];

    public IReadOnlyList<byte[]> Frames => [.. _log.OfType<byte[]>()];

    public bool Disposed { get; private set; }

    public bool Closed { get; private set; }

    /// <summary>Every send after this throws, the way a socket to a dashboard that exited does.</summary>
    public bool FailSends { get; set; }

    /// <summary>
    /// Completes when the pump next enters <see cref="SendAsync"/>, blocked or not. Read it before
    /// the post it waits for.
    /// </summary>
    public Task NextSend => Volatile.Read(ref _nextSend).Task;

    /// <summary>
    /// Completes when the pump next enters <see cref="SendFrameAsync"/>, which is the moment it has
    /// taken a frame out of its slot. Read it before the offer it waits for.
    /// </summary>
    public Task NextFrameSend => Volatile.Read(ref _nextFrameSend).Task;

    public void Reply(DashboardMessage? message) => _incoming.Writer.TryWrite(message);

    /// <summary>Every send after this waits, the way a dashboard that stopped reading looks.</summary>
    public void Block() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Frame sends wait from now until <see cref="Release"/>; events are unaffected.</summary>
    public void BlockFrames() => _frameGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release()
    {
        _gate.TrySetResult();
        _frameGate.TrySetResult();
    }

    public async Task SendAsync(DashboardMessage message, CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _nextSend, Pending()).TrySetResult();
        await _gate.Task.WaitAsync(cancellationToken);

        if (FailSends)
        {
            throw new IOException("the dashboard went away");
        }

        _log.Enqueue(message);
    }

    public async Task SendFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _nextFrameSend, Pending()).TrySetResult();
        await _frameGate.Task.WaitAsync(cancellationToken);
        _log.Enqueue(frame.ToArray());
    }

    // A real dashboard answers a close frame with its own, which is what ends the reader.
    public Task CloseAsync(CancellationToken cancellationToken)
    {
        Closed = true;
        _log.Enqueue(CloseEntry);
        _incoming.Writer.TryWrite(null);
        return Task.CompletedTask;
    }

    public async Task<DashboardMessage?> ReceiveAsync(CancellationToken cancellationToken) =>
        await _incoming.Reader.ReadAsync(cancellationToken);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        _log.Enqueue(DisposeEntry);
        return ValueTask.CompletedTask;
    }

    private static TaskCompletionSource Open()
    {
        var gate = new TaskCompletionSource();
        gate.SetResult();
        return gate;
    }

    // Continuations run asynchronously so a test resuming on the signal never runs inside the pump's send.
    private static TaskCompletionSource Pending() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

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

    /// <summary>When set, <see cref="StartAsync"/> does not return until this completes — a start still in flight.</summary>
    public TaskCompletionSource? StartGate { get; set; }

    public async Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _starts);
        Request = request;
        OnFrame = onFrame;
        Token = cancellationToken;

        if (StartGate is { } gate)
        {
            await gate.Task.ConfigureAwait(false);
        }

        if (FailStart is { } failure)
        {
            throw failure;
        }
    }

    /// <summary>When set, <see cref="StopAsync"/> does not return until this completes — a stop still in flight.</summary>
    public TaskCompletionSource? StopGate { get; set; }

    public async Task StopAsync()
    {
        Interlocked.Increment(ref _stops);

        if (StopGate is { } gate)
        {
            await gate.Task.ConfigureAwait(false);
        }
    }

    public static PreceptFrame Frame(byte marker = 1) => new(new byte[] { 0xFF, 0xD8, marker }, 320, 180, DateTimeOffset.UnixEpoch);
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
