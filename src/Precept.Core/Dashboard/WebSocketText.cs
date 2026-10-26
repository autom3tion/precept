using System.Buffers;
using System.Net.WebSockets;

namespace Precept.Dashboard;

/// <summary>One whole message, and whether it was text.</summary>
internal readonly record struct WebSocketPayload(bool IsText, byte[] Bytes);

/// <summary>Whole messages over a WebSocket, which hands them over in fragments.</summary>
internal static class WebSocketText
{
    public static Task SendAsync(WebSocket socket, ReadOnlyMemory<byte> utf8, CancellationToken cancellationToken) =>
        socket.SendAsync(utf8, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).AsTask();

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

    /// <summary>
    /// Reads one whole text message. <see langword="null"/> when the peer closed the socket, sent
    /// binary, or sent more than <paramref name="maxBytes"/>; each of those ends the conversation.
    /// </summary>
    public static async Task<byte[]?> ReceiveAsync(WebSocket socket, int maxBytes, CancellationToken cancellationToken) =>
        await ReceiveAnyAsync(socket, maxBytes, cancellationToken).ConfigureAwait(false) is { IsText: true } payload ? payload.Bytes : null;
}
