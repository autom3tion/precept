namespace Precept.Dashboard;

/// <summary>Closing one end of a pipe, so that the other end is always told.</summary>
internal static class PipeEnd
{
    /// <summary>
    /// Ends the conversation, then disposes the stream. On Unix a pipe is a socket, and disposing closes
    /// only this process's descriptor: the other end reads the end of the stream once every copy is
    /// closed. A process started while the socket was being made can hold one, because macOS cannot make
    /// a socket and keep it from children in one step. Shutting the socket down ends it for every holder,
    /// and what was already sent still arrives.
    /// </summary>
    public static async ValueTask CloseAsync(Stream stream)
    {
        if (!OperatingSystem.IsWindows() && stream is PipeStream { IsConnected: true } pipe)
        {
            try
            {
                // Borrowed, not owned: the pipe still closes its own descriptor below.
                using var socket = new Socket(new SafeSocketHandle(pipe.SafePipeHandle.DangerousGetHandle(), ownsHandle: false));
                socket.Shutdown(SocketShutdown.Both);
            }
            catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // The other end left first, so there is nobody to tell.
            }
        }

        await stream.DisposeAsync().ConfigureAwait(false);
    }
}
