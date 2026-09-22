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
        // Not SingleReader, although there is one reader: that variant cannot count, and Enqueue
        // reads Count to find a page that has fallen behind. It threw NotSupportedException inside
        // every broadcast, so a run that connected while a page was open never got past its hello.
        private readonly Channel<byte[]> _queue = Channel.CreateUnbounded<byte[]>();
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
