using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>A connection to a tool following the run, as the feed sees it. An interface so it can be tested with no pipe.</summary>
internal interface IDashboardTransport : IAsyncDisposable
{
    Task SendAsync(DashboardMessage message, CancellationToken cancellationToken);

    /// <summary>A frame: <see cref="DashboardFrameHeader"/> then JPEG, as one binary message.</summary>
    Task SendFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken);

    /// <summary>The next message, or <see langword="null"/> once the dashboard has closed the connection.</summary>
    Task<DashboardMessage?> ReceiveAsync(CancellationToken cancellationToken);

    /// <summary>Ends the conversation from this side. Whoever is reading sees the stream end.</summary>
    Task CloseAsync(CancellationToken cancellationToken);
}
