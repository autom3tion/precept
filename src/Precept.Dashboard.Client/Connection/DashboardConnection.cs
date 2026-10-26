using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Precept.Dashboard.Client.Wire;

namespace Precept.Dashboard.Client.Connection;

/// <summary>A frame received for a stream: which stream, the run's header, and the JPEG bytes.</summary>
internal delegate void FrameHandler(FrameMeta meta, DashboardFrameHeader header, ReadOnlySpan<byte> jpeg);

public enum ConnectionState
{
    Connecting,
    Live,
    Reconnecting,

    /// <summary>
    /// The dashboard refused this page's key: it restarted with a new one. Retrying would only say
    /// "reconnecting" for ever, so the page waits for the new link to be opened instead.
    /// </summary>
    Locked,
}

/// <summary>
/// The page's socket to the dashboard (<c>/ui</c>): opens it with the key, reads messages and frames
/// off it, sends commands, and reconnects when it drops.
/// </summary>
/// <remarks>
/// It knows nothing about what the messages mean. Whoever does subscribes to
/// <see cref="MessageReceived"/> and <see cref="FrameReceived"/>, which keeps this class free of the
/// page's state and the state free of sockets.
/// </remarks>
internal sealed class DashboardConnection(NavigationManager navigation, PageKey key, HttpClient http) : ICommandChannel
{
    // The dashboard replays everything it holds on connect, which can be tens of thousands of
    // messages that arrive faster than they are read. Every so many, the loop gives the browser a
    // turn, or the tab would not paint or answer a click until the replay ended.
    private const int MessagesBetweenYields = 256;

    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(1);

    private readonly Queue<byte[]> _outbox = new();
    private ClientWebSocket? _socket;
    private bool _sending;
    private TaskCompletionSource? _keyArrived;

    public event Action<UiMessage>? MessageReceived;

    public event FrameHandler? FrameReceived;

    /// <summary>
    /// The socket closed. Everything the page built from it is stale: the dashboard replays it all on
    /// the next connection, so the page throws its view away rather than merging.
    /// </summary>
    public event Action? Closed;

    public event Action? StateChanged;

    public ConnectionState State { get; private set; } = ConnectionState.Connecting;

    public bool IsOpen => _socket?.State == WebSocketState.Open;

    /// <summary>Counts the connections opened so far: what a request remembers to know whether its answer can still come.</summary>
    public int Generation { get; private set; }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        key.Arrived += () => _keyArrived?.TrySetResult();

        while (!cancellationToken.IsCancellationRequested)
        {
            // Nothing awaits this loop: an exception that left it would end the page's connection for
            // good, with the page still saying "live". Whatever goes wrong, it reconnects instead.
            try
            {
                if (key.Current is null)
                {
                    SetState(ConnectionState.Locked);
                    await WaitForKeyAsync(cancellationToken);
                    continue;
                }

                await ReceiveUntilClosedAsync(key.Current, cancellationToken);
                _outbox.Clear();
                Closed?.Invoke();

                if (await KeyRefusedAsync(key.Current, cancellationToken))
                {
                    // Another tab may have stored a newer key while the check was in flight.
                    if (key.Stored() is { } stored && stored != key.Current)
                    {
                        key.Use(stored);
                        continue;
                    }

                    key.ForgetRefused();
                    continue;
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                Report("The connection to the dashboard failed and is being opened again", exception);
            }

            SetState(ConnectionState.Reconnecting);
            await Task.Delay(ReconnectDelay, cancellationToken);
        }
    }

    /// <summary>Sends a command if the socket is open. False when it is not: the command is lost, not queued.</summary>
    public bool Send(UiCommand command)
    {
        if (!IsOpen)
        {
            return false;
        }

        _outbox.Enqueue(JsonSerializer.SerializeToUtf8Bytes(command, WireJson.Default.UiCommand));
        if (!_sending)
        {
            _ = PumpOutboxAsync(_socket!);
        }

        return true;
    }

    // A WebSocket allows one send at a time; commands queue behind the one in flight.
    private async Task PumpOutboxAsync(ClientWebSocket socket)
    {
        _sending = true;
        try
        {
            while (_outbox.TryDequeue(out var payload) && socket.State == WebSocketState.Open)
            {
                await socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
            }
        }
        catch (WebSocketException)
        {
            // The receive loop sees the same failure and reconnects.
        }
        finally
        {
            _sending = false;
        }
    }

    private async Task ReceiveUntilClosedAsync(string pageKey, CancellationToken cancellationToken)
    {
        using var socket = new ClientWebSocket();
        var address = new UriBuilder(navigation.BaseUri) { Scheme = "ws", Path = "/ui", Query = "key=" + Uri.EscapeDataString(pageKey) }.Uri;
        try
        {
            await socket.ConnectAsync(address, cancellationToken);
        }
        catch (WebSocketException)
        {
            return;
        }

        _socket = socket;
        Generation++;
        SetState(ConnectionState.Live);

        var buffer = new ArrayBufferWriter<byte>(64 * 1024);
        var sinceYield = 0;
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                buffer.ResetWrittenCount();
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer.GetMemory(16 * 1024), cancellationToken);
                    buffer.Advance(result.Count);
                }
                while (!result.EndOfMessage && result.MessageType != WebSocketMessageType.Close);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                Deliver(result.MessageType, buffer.WrittenSpan);

                if (++sinceYield >= MessagesBetweenYields)
                {
                    sinceYield = 0;
                    await Task.Yield();
                }
            }
        }
        catch (WebSocketException)
        {
            // A dropped connection; the caller reconnects.
        }
        finally
        {
            _socket = null;
        }
    }

    // One message the page fails to apply is skipped, like one it cannot read: the view may miss that
    // change, but the next message may be fine, and a reconnect would replay the same message into
    // the same failure every second.
    private void Deliver(WebSocketMessageType type, ReadOnlySpan<byte> data)
    {
        try
        {
            if (type == WebSocketMessageType.Text)
            {
                OnText(data);
            }
            else
            {
                OnFrame(data);
            }
        }
        catch (Exception exception)
        {
            Report("The page skipped a message it could not apply", exception);
        }
    }

    // In the browser this is the developer console, which is where a page's own failure belongs.
    private static void Report(string what, Exception exception) =>
        Console.Error.WriteLine($"[Precept] {what}: {exception}");

    private void OnText(ReadOnlySpan<byte> json)
    {
        // One unreadable message is skipped; the next one may be fine.
        if (PageMessages.Read(json) is { } message)
        {
            MessageReceived?.Invoke(message);
        }
    }

    // [metaLength uint32 LE][meta JSON][run's frame header][jpeg]
    private void OnFrame(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
        {
            return;
        }

        var metaLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (metaLength < 0 || data.Length < 4 + metaLength + DashboardFrameHeader.Size)
        {
            return;
        }

        FrameMeta? meta;
        try
        {
            meta = JsonSerializer.Deserialize(data.Slice(4, metaLength), WireJson.Default.FrameMeta);
        }
        catch (JsonException)
        {
            return;
        }

        var rest = data[(4 + metaLength)..];
        if (meta is not null && DashboardFrameHeader.TryRead(rest, out var header))
        {
            FrameReceived?.Invoke(meta, header, rest[DashboardFrameHeader.Size..]);
        }
    }

    // A browser does not say why a socket would not open. A dashboard that is down fails this request
    // too and is retried; one that answers 401 has a different key, because it restarted on the same port.
    private async Task<bool> KeyRefusedAsync(string pageKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/key");
        request.Headers.Add("X-Precept-Key", pageKey);
        request.SetBrowserRequestCache(BrowserRequestCache.NoStore);
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            return response.StatusCode == HttpStatusCode.Unauthorized;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    private async Task WaitForKeyAsync(CancellationToken cancellationToken)
    {
        _keyArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => _keyArrived.TrySetCanceled());
        if (key.Current is null)
        {
            await _keyArrived.Task;
        }
    }

    private void SetState(ConnectionState state)
    {
        if (State != state)
        {
            State = state;
            StateChanged?.Invoke();
        }
    }
}
