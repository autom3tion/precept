using System.Net.Sockets;
using System.IO.Pipes;
using System.Security.Cryptography;

namespace Precept.TestPlatform.Dashboard;

/// <summary>
/// The pipe a run holds open so a tool on the same machine, under the same account, can follow it.
/// Idle until something connects: the run sends and captures nothing for a pipe nobody is on.
/// </summary>
/// <remarks>
/// The name is random and short, never the run id. .NET puts a pipe at
/// <c>&lt;temp&gt;/CoreFxPipe_&lt;name&gt;</c> on Unix, macOS allows 104 characters for that path
/// and its per-user temp folder already takes 49, so a 32-character id does not fit. The run's
/// record carries the name, which is how a tool finds it.
/// </remarks>
internal sealed class RunPipe : IRunListener
{
    private static readonly Task<NamedPipeServerStream?> Never = new TaskCompletionSource<NamedPipeServerStream?>().Task;

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private Task<NamedPipeServerStream?> _pending;
    private bool _closed;

    private RunPipe(string name, NamedPipeServerStream first)
    {
        Name = name;
        _pending = WaitAsync(first);
    }

    public string Name { get; }

    public Task Waiting
    {
        get
        {
            lock (_gate)
            {
                return _pending;
            }
        }
    }

    /// <summary>Opens a pipe, or returns <see langword="null"/> and says why. Never throws for the system refusing one.</summary>
    public static RunPipe? TryOpen(out string? error) =>
        TryOpen("precept-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)), out error);

    /// <summary>The same under a given name, so a test can name a place no pipe can be made.</summary>
    internal static RunPipe? TryOpen(string name, out string? error)
    {
        try
        {
            error = null;
            return new RunPipe(name, Create(name));
        }
        // SocketException too: on Unix the pipe is a socket, and a temp folder that is missing or not
        // writable fails the bind with one. It is not an IOException, and uncaught it left the run's
        // request, which the platform takes for a crash.
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            error = ex.Message;
            return null;
        }
    }

    public IDashboardTransport? TryTake()
    {
        lock (_gate)
        {
            if (_closed || !_pending.IsCompleted)
            {
                return null;
            }

            // Null when the wait itself failed, which a client that connects and is gone before it is
            // accepted can cause. The pipe listens again all the same: a task left completed and empty
            // would say "someone is waiting" for the rest of the run, to a run nobody could reach.
            var connected = _pending.IsCompletedSuccessfully ? _pending.Result : null;

            // Listening again at once, so a tool that restarts finds the run however this
            // conversation ends. If the system refuses another instance the run simply stops being
            // reachable; nothing waits on a task that would then never be worth waking for.
            try
            {
                _pending = WaitAsync(Create(Name));
            }
            catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException)
            {
                _pending = Never;
            }

            return connected is null ? null : new PipeTransport(connected);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Task<NamedPipeServerStream?> pending;
        lock (_gate)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            pending = _pending;
        }

        await _stop.CancelAsync().ConfigureAwait(false);

        // Never is exactly that; anything else ends promptly once the wait is cancelled.
        if (pending != Never && await pending.ConfigureAwait(false) is { } unclaimed)
        {
            await unclaimed.DisposeAsync().ConfigureAwait(false);
        }

        _stop.Dispose();
    }

    // More than one instance may exist at a time: the one a tool is on, and the one waiting for the next.
    private static NamedPipeServerStream Create(string name) => new(
        name,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task<NamedPipeServerStream?> WaitAsync(NamedPipeServerStream server)
    {
        try
        {
            await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
            return server;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            await server.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }
}
