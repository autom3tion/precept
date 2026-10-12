using System.IO.Pipes;

namespace Precept.Dashboard;

/// <summary>
/// A connection to one run, as the dashboard sees it: the pipe the dashboard connected to. An
/// interface so the conversation can be tested with no pipe.
/// </summary>
internal interface IRunChannel : IAsyncDisposable
{
    /// <summary>The next message or frame, or <see langword="null"/> once the run has closed its end.</summary>
    Task<PipePayload?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken);

    Task SendAsync(DashboardMessage message, CancellationToken cancellationToken);

    /// <summary>Ends the conversation from this side. Never throws: there may be nobody left to tell.</summary>
    Task CloseAsync();
}

internal sealed class PipeRunChannel : IRunChannel
{
    private readonly NamedPipeClientStream _pipe;
    private int _disposed;

    private PipeRunChannel(NamedPipeClientStream pipe) => _pipe = pipe;

    /// <summary>
    /// Connects to a run's pipe, or returns <see langword="null"/>. The timeout is the only thing that
    /// ends a connect to a run that has died: the system keeps the attempt waiting, it does not refuse it.
    /// </summary>
    public static async Task<PipeRunChannel?> ConnectAsync(string pipeName, TimeSpan timeout, CancellationToken cancellationToken)
    {
        NamedPipeClientStream? pipe = null;
        try
        {
            pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout, cancellationToken).ConfigureAwait(false);
            return new PipeRunChannel(pipe);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (pipe is not null)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }

            return null;
        }
    }

    public async Task<PipePayload?> ReceiveAsync(int maxBytes, CancellationToken cancellationToken)
    {
        try
        {
            return await PipeFrames.ReadAsync(_pipe, maxBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return null;
        }
    }

    public Task SendAsync(DashboardMessage message, CancellationToken cancellationToken) =>
        PipeFrames.WriteAsync(_pipe, isText: true, DashboardProtocol.Serialize(message), cancellationToken);

    // A pipe has no goodbye of its own: the run reads the end of the stream.
    public async Task CloseAsync() => await DisposeAsync().ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await _pipe.DisposeAsync().ConfigureAwait(false);
        }
    }
}
