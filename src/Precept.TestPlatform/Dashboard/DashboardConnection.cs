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
            return true;
        }

        Interlocked.Increment(ref _droppedSinceReported);
        Interlocked.Increment(ref _droppedTotal);
        return false;
    }

    /// <summary>
    /// Sends what is queued, for at most <paramref name="grace"/>, then closes the socket, which takes
    /// at most one more second. A run's end waits no longer than the two together for a dashboard,
    /// however slowly it is reading.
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
