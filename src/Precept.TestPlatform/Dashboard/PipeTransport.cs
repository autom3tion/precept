using System.IO.Pipes;
using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>The run's end of a pipe a tool connected to, as the feed's transport.</summary>
internal sealed class PipeTransport(Stream stream) : IDashboardTransport
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(1);

    private int _disposed;

    public Task SendAsync(DashboardMessage message, CancellationToken cancellationToken)
    {
        var bytes = DashboardProtocol.Serialize(message);

        // The same safety net the socket had: better to drop one oversized message than to send what
        // the reader will take as a broken peer and hang up on.
        return bytes.Length > DashboardProtocol.MaxMessageBytes
            ? Task.CompletedTask
            : PipeFrames.WriteAsync(stream, isText: true, bytes, cancellationToken);
    }

    public Task SendFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
        frame.Length > DashboardProtocol.MaxMessageBytes
            ? Task.CompletedTask
            : PipeFrames.WriteAsync(stream, isText: false, frame, cancellationToken);

    public async Task<DashboardMessage?> ReceiveAsync(CancellationToken cancellationToken)
    {
        PipePayload? payload;
        try
        {
            payload = await PipeFrames.ReadAsync(stream, DashboardProtocol.MaxMessageBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The tool went away, or this end was closed under the reader. Both are the end.
            return null;
        }

        if (payload is not { } read)
        {
            return null;
        }

        // Not text, or not a message: something this side cannot read, which is the same as one it does not know.
        return read.IsText ? DashboardProtocol.Deserialize(read.Bytes) ?? new DashboardMessage() : new DashboardMessage();
    }

    /// <summary>
    /// A pipe has no close frame: the other end learns the conversation is over when the stream ends.
    /// So closing is disposing, and whoever is reading this end sees its read end with it.
    /// </summary>
    public async Task CloseAsync(CancellationToken cancellationToken) => await DisposeAsync().ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            // On Windows the bytes still in the pipe go when the server end closes, so the run's last
            // message would be lost to its own goodbye. A Unix socket keeps them for the reader.
            if (OperatingSystem.IsWindows() && stream is NamedPipeServerStream { IsConnected: true } pipe)
            {
                await Task.Run(pipe.WaitForPipeDrain).WaitAsync(DrainTimeout).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or TimeoutException or InvalidOperationException)
        {
            // The tool stopped reading or is gone. The run's end waits no longer for it than this.
        }

        await stream.DisposeAsync().ConfigureAwait(false);
    }
}
