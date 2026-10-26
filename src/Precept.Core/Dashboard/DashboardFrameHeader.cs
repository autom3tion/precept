using System.Buffers.Binary;

namespace Precept.Dashboard;

/// <summary>
/// The fixed header in front of every frame's JPEG bytes in a binary WebSocket message. Little-endian,
/// so the page reads it with a DataView and no library.
/// </summary>
internal readonly record struct DashboardFrameHeader(uint StreamId, uint Sequence, ushort Width, ushort Height, long Timestamp)
{
    public const int Size = 20;

    public void Write(Span<byte> destination)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(destination, StreamId);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], Sequence);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[8..], Width);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[10..], Height);
        BinaryPrimitives.WriteInt64LittleEndian(destination[12..], Timestamp);
    }

    public static bool TryRead(ReadOnlySpan<byte> source, out DashboardFrameHeader header)
    {
        if (source.Length < Size)
        {
            header = default;
            return false;
        }

        header = new DashboardFrameHeader(
            BinaryPrimitives.ReadUInt32LittleEndian(source),
            BinaryPrimitives.ReadUInt32LittleEndian(source[4..]),
            BinaryPrimitives.ReadUInt16LittleEndian(source[8..]),
            BinaryPrimitives.ReadUInt16LittleEndian(source[10..]),
            BinaryPrimitives.ReadInt64LittleEndian(source[12..]));
        return true;
    }

    /// <summary>One array, header then image: the message a run sends and the dashboard forwards unchanged.</summary>
    public static byte[] Encode(DashboardFrameHeader header, ReadOnlySpan<byte> jpeg)
    {
        var message = new byte[Size + jpeg.Length];
        header.Write(message);
        jpeg.CopyTo(message.AsSpan(Size));
        return message;
    }
}
