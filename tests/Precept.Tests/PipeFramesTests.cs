using System.Text;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Pipe frames")]
[TestCategory("unit")]
public class PipeFramesTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<MemoryStream> Written(params (bool IsText, byte[] Bytes)[] frames)
    {
        var stream = new MemoryStream();
        foreach (var (isText, bytes) in frames)
        {
            await PipeFrames.WriteAsync(stream, isText, bytes, None);
        }

        stream.Position = 0;
        return stream;
    }

    [Test("A text frame written is the text frame read")]
    public async Task ATextFrameRoundTrips()
    {
        var stream = await Written((true, Encoding.UTF8.GetBytes("{\"type\":\"hello\"}")));

        var read = await PipeFrames.ReadAsync(stream, 1024, None);

        Check.True(read is { IsText: true }, "it is still text");
        Check.Equal("{\"type\":\"hello\"}", Encoding.UTF8.GetString(read!.Value.Bytes), "with the same bytes");
    }

    [Test("A binary frame keeps its bytes and is not mistaken for text")]
    public async Task ABinaryFrameRoundTrips()
    {
        byte[] jpeg = [0xFF, 0xD8, 0x00, 0x0A, 0xFF];
        var stream = await Written((false, jpeg));

        var read = await PipeFrames.ReadAsync(stream, 1024, None);

        Check.True(read is { IsText: false }, "a frame of a browser picture is binary");
        Check.Equal(Convert.ToHexString(jpeg), Convert.ToHexString(read!.Value.Bytes), "byte for byte, a newline byte included");
    }

    [Test("Frames written one after another are read one after another")]
    public async Task FramesKeepTheirBoundaries()
    {
        var stream = await Written((true, "one"u8.ToArray()), (false, [1, 2]), (true, []), (true, "four"u8.ToArray()));

        var first = await PipeFrames.ReadAsync(stream, 1024, None);
        var second = await PipeFrames.ReadAsync(stream, 1024, None);
        var third = await PipeFrames.ReadAsync(stream, 1024, None);
        var fourth = await PipeFrames.ReadAsync(stream, 1024, None);

        Check.Equal("one", Encoding.UTF8.GetString(first!.Value.Bytes), "the first");
        Check.Equal(2, second!.Value.Bytes.Length, "the second");
        Check.Equal(0, third!.Value.Bytes.Length, "an empty frame is a frame");
        Check.Equal("four", Encoding.UTF8.GetString(fourth!.Value.Bytes), "and the last");
    }

    [Test("The end of the stream reads as closed")]
    public async Task TheEndOfTheStreamIsClosed()
    {
        var stream = await Written((true, "one"u8.ToArray()));
        await PipeFrames.ReadAsync(stream, 1024, None);

        Check.True(await PipeFrames.ReadAsync(stream, 1024, None) is null, "nothing more is coming");
    }

    [Test("A stream that ends inside a frame reads as closed")]
    public async Task ACutFrameIsClosed()
    {
        var whole = (await Written((true, "a longer message"u8.ToArray()))).ToArray();
        var cutInHeader = new MemoryStream(whole[..3]);
        var cutInBody = new MemoryStream(whole[..(PipeFrames.HeaderSize + 4)]);

        Check.True(await PipeFrames.ReadAsync(cutInHeader, 1024, None) is null, "a peer that died mid-header");
        Check.True(await PipeFrames.ReadAsync(cutInBody, 1024, None) is null, "or mid-message");
    }

    [Test("A frame larger than the limit ends the stream instead of being read")]
    public async Task AnOversizedFrameEndsTheStream()
    {
        var stream = await Written((true, new byte[2048]));

        Check.True(await PipeFrames.ReadAsync(stream, 1024, None) is null, "a peer that sends this is broken, and is treated as gone");
    }

    [Test("A frame of an unknown kind, or with a negative length, ends the stream")]
    public async Task AnUnknownKindEndsTheStream()
    {
        byte[] unknownKind = [9, 1, 0, 0, 0, 65];
        byte[] negativeLength = [1, 0xFF, 0xFF, 0xFF, 0xFF];

        Check.True(await PipeFrames.ReadAsync(new MemoryStream(unknownKind), 1024, None) is null, "whatever wrote this does not speak the protocol");
        Check.True(await PipeFrames.ReadAsync(new MemoryStream(negativeLength), 1024, None) is null, "and neither does this");
    }

    [Test("A frame is one write, so two writers cannot interleave inside it")]
    public async Task AFrameIsOneWrite()
    {
        var stream = new CountingStream();

        await PipeFrames.WriteAsync(stream, true, "payload"u8.ToArray(), None);

        Check.Equal(1, stream.Writes, "header and payload leave together");
    }

    private sealed class CountingStream : MemoryStream
    {
        public int Writes { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writes++;
            return base.WriteAsync(buffer, cancellationToken);
        }
    }
}
