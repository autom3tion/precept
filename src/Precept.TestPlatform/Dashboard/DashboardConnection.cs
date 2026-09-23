using System.Diagnostics.CodeAnalysis;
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

    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

    private readonly IDashboardTransport _transport;
    private readonly Channel<DashboardMessage> _queue = Channel.CreateBounded<DashboardMessage>(
        new BoundedChannelOptions(QueueCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;

    private readonly Lock _framesGate = new();
    private readonly Dictionary<uint, PendingFrame> _frames = [];
    private readonly Queue<uint> _frameOrder = new();

    // One wake-up signal for both kinds of work, so the pump waits on exactly one thing and a write can
    // never be missed: every producer writes its item first and the signal second, and the pump consumes
    // the signal before it looks for work.
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });

    private int _droppedSinceReported;
    private int _droppedTotal;
    private Task _receive = Task.CompletedTask;
    private bool _receiveStarted;
    private bool _framesClosed;

    private sealed record PendingFrame(byte[] Bytes, TaskCompletionSource Sent);

    private DashboardConnection(IDashboardTransport transport)
    {
        _transport = transport;
        _pump = Task.Run(PumpAsync);
    }

    /// <summary>Messages that did not fit, over the connection's life.</summary>
    public int Dropped => Volatile.Read(ref _droppedTotal);

    /// <summary>
    /// Completes once nothing more can be sent: the dashboard went away, or the run ended. A lost
    /// dashboard is noticed on the next send, not the moment its socket drops.
    /// </summary>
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

            while (true)
            {
                var message = await transport.ReceiveAsync(linked.Token).ConfigureAwait(false);

                if (message is null)
                {
                    break;
                }

                if (message is WelcomeMessage)
                {
                    return new DashboardHandshake(new DashboardConnection(transport), null);
                }

                if (message is RejectedMessage rejected)
                {
                    await transport.DisposeAsync().ConfigureAwait(false);
                    return new DashboardHandshake(null, rejected);
                }

                // Anything else is a message from a newer protocol this side does not know yet; the
                // compatibility rule is to ignore it, not to give up on the handshake.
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
    public void StartReceiving(Action<DashboardMessage> onMessage)
    {
        _receiveStarted = true;
        _receive = Task.Run(() => ReceiveAsync(onMessage));
    }

    /// <summary>
    /// Sends what is queued, for at most <paramref name="grace"/>, then closes the socket. When
    /// receiving was started, the close takes up to two more <see cref="CloseTimeout"/>s: one to send
    /// the close frame and one for the reader to see the reply. Without a reader, the transport's own
    /// disposal bounds its close to one second. A run's end waits no longer than that for a dashboard,
    /// however slowly it is reading.
    /// </summary>
    public async Task CompleteAsync(TimeSpan grace)
    {
        _queue.Writer.TryComplete();
        _wake.Writer.TryWrite(true);
        await Task.WhenAny(_pump, Task.Delay(grace)).ConfigureAwait(false);
        await _stop.CancelAsync().ConfigureAwait(false);
        await _pump.ConfigureAwait(false);

        if (_receiveStarted)
        {
            // The reader already running has to be the one that drains the dashboard's close reply:
            // two concurrent receives on one socket throw, and cancelling a receive aborts it (the
            // phase-1 lost-message bug). Without a reader, nobody would drain that reply and disposal
            // would abort a socket left in CloseSent, so that path skips CloseAsync and lets the
            // transport's DisposeAsync run its own close-and-drain on the still-Open socket.
            using (var timeout = new CancellationTokenSource(CloseTimeout))
            {
                await _transport.CloseAsync(timeout.Token).ConfigureAwait(false);
            }

            await Task.WhenAny(_receive, Task.Delay(CloseTimeout)).ConfigureAwait(false);
        }

        await _transport.DisposeAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await CompleteAsync(TimeSpan.Zero).ConfigureAwait(false);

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

    private async Task ReportDropsAsync()
    {
        var dropped = Interlocked.Exchange(ref _droppedSinceReported, 0);
        if (dropped > 0)
        {
            await _transport.SendAsync(new DroppedMessage { Count = dropped }, _stop.Token).ConfigureAwait(false);
        }
    }
}
