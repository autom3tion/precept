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

    public Task SendAsync(DashboardMessage message, CancellationToken cancellationToken)
    {
        var bytes = DashboardProtocol.Serialize(message);

        // A safety net behind the feed's own budgets: better to silently drop one oversized message
        // than to send it and have the dashboard close the connection over it, which would only start
        // a reconnect-and-resend loop of the same message.
        return bytes.Length > DashboardProtocol.MaxMessageBytes
            ? Task.CompletedTask
            : WebSocketText.SendAsync(_socket, bytes, cancellationToken);
    }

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

                // Half-closing and disposing right away lets the OS tear down the connection before
                // the dashboard has read everything already handed to it: an abortive reset can still
                // discard bytes that SendAsync already reported as sent. Waiting for the dashboard's own
                // close frame means it has drained the socket first, so nothing already sent is lost.
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "run finished", timeout.Token).ConfigureAwait(false);

                var drain = new byte[256];
                while (_socket.State == WebSocketState.CloseSent)
                {
                    await _socket.ReceiveAsync(drain, timeout.Token).ConfigureAwait(false);
                }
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
