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
