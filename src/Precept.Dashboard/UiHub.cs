using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Precept.Dashboard.History;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>The open dashboard pages, and the one broadcast every run's messages go through.</summary>
internal sealed class UiHub(SessionStore store, CancellationToken stopping)
{
    /// <summary>How far a page may fall behind live traffic before it is closed and left to reconnect.</summary>
    public const int MaxBacklog = 20_000;

    /// <summary>
    /// A page's own commands are small; anything past this is a broken page, closed to reconnect. The
    /// largest is a run of picked tests, whose ids are full method names and can run to a few hundred each.
    /// </summary>
    public const int MaxCommandBytes = UiCommand.MaxBytes;

    private readonly ConcurrentDictionary<Guid, UiClient> _clients = new();
    private readonly WatchBoard _board = new();
    private readonly Dictionary<string, RunLink> _runs = new(StringComparer.Ordinal);

    /// <summary>
    /// Set once, by <see cref="DashboardServer.StartAsync"/>, after the catalog it wraps is built.
    /// Null only in a test that has no use for the project catalog.
    /// </summary>
    public ProjectsHub? Projects { get; set; }

    /// <summary>Set once, by <see cref="DashboardServer.StartAsync"/>. Null only in a test with no use for history.</summary>
    public HistoryHub? History { get; set; }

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
        var client = new UiClient(socket, this);

        // Replay and registration under the gate: a run's next message is either in the replay or
        // in the broadcast, never both and never neither.
        lock (store.Gate)
        {
            if (Projects is { } projects)
            {
                foreach (var payload in projects.Replay())
                {
                    client.Replay(payload);
                }
            }

            foreach (var session in store.Sessions)
            {
                client.Replay(UiMessages.Session(session.View()));
                foreach (var (_, json) in session.Messages)
                {
                    client.Replay(UiMessages.Message(session.Id, json));
                }
            }

            if (History is { } settings)
            {
                client.Replay(settings.Settings());
            }

            client.Replay(UiMessages.Replayed());

            _clients[client.Id] = client;
        }

        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);
            await client.RunAsync(linked.Token);

            // Both of the client's loops have stopped by now, so answering the close is a single send
            // on the socket. After an oversize command ReceiveAnyAsync returns null with the socket
            // still Open, and this close normally succeeds. It fails, and is swallowed, only when a
            // cancelled pump send aborted the socket first; the page then sees an abrupt disconnect
            // instead of a clean close, and reconnects either way.
            await CloseGracefullyAsync(socket);
        }
        finally
        {
            _clients.TryRemove(client.Id, out _);
            lock (store.Gate)
            {
                Apply(_board.Clear(client.Id));
            }

            // After the watches are cleared: PageClosed never throws, but a page's cleanup must not
            // depend on that promise holding forever.
            Projects?.PageClosed(client.Id);
        }
    }

    private static async Task CloseGracefullyAsync(WebSocket socket)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or TimeoutException)
        {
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

        if (command.Kind is "watch" or "unwatch" or "unwatchAll")
        {
            lock (store.Gate)
            {
                var key = new WatchKey(command.Run ?? "", command.TestId ?? "", command.Name ?? "");
                Apply(command.Kind switch
                {
                    "watch" => _board.Set(page, key, command.Mode),
                    "unwatch" => _board.Set(page, key, null),
                    _ => _board.Clear(page),
                });
            }

            return;
        }

        if (History is { } history && history.Handles(command.Kind))
        {
            // Off the page's read loop: a past run can be thousands of results read from disk.
            _ = Task.Run(() => history.Handle(command, payload => SendAsked(page, payload)));
            return;
        }

        // Everything else is the catalog's, which ignores a kind it does not know. A folder scan, an
        // MSBuild inspection or a build can run for seconds or minutes; started here rather than
        // awaited, so the read loop that called this keeps reading and still notices a page that
        // went away while its command was still running.
        if (Projects is { } projects)
        {
            _ = RunProjectCommandAsync(projects, command, new UiPage(page, payload => Send(page, payload)));
        }
    }

    private async Task RunProjectCommandAsync(ProjectsHub projects, UiCommand command, UiPage page)
    {
        // Everything a handler does before its first await would otherwise run on the page's read loop.
        await Task.Yield();

        try
        {
            await projects.HandleAsync(command, page, stopping);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The page's own read loop already moved on; nowhere else to report a broken command.
            await Console.Error.WriteLineAsync($"[Precept] The project command '{command.Kind}' failed: {ex.Message}");
        }
    }

    /// <summary>A reply meant for the page that asked; every other message goes to every page.</summary>
    private void Send(Guid page, byte[] payload)
    {
        if (_clients.TryGetValue(page, out var client))
        {
            client.Enqueue(payload);
        }
    }

    /// <summary>
    /// A reply the page asked for and is waiting on, such as a past run in full. Counted like the
    /// replay, not against the backlog: closing a page for falling behind on what it asked for only
    /// makes it reconnect and ask again.
    /// </summary>
    private void SendAsked(Guid page, byte[] payload)
    {
        if (_clients.TryGetValue(page, out var client))
        {
            client.Replay(payload);
        }
    }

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
            Interlocked.Increment(ref _replayed);
            _queue.Writer.TryWrite(payload);
            _wake.Writer.TryWrite(true);
        }

        public void Enqueue(byte[] payload)
        {
            // A page this far behind is closed rather than buffered without limit. It reconnects on
            // its own and is replayed from the store, which is cheaper than what it was about to read.
            if (_queue.Reader.Count > Volatile.Read(ref _replayed) + MaxBacklog)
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
                        // Not below zero: replayed payloads and live ones share the queue, and this
                        // only needs to be right about how many of the first kind are still in it.
                        if (Volatile.Read(ref _replayed) > 0)
                        {
                            Interlocked.Decrement(ref _replayed);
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
}
