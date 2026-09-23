using System.Net.WebSockets;
using System.Threading.Channels;

namespace Precept.Dashboard;

/// <summary>
/// The dashboard's side of one run connection once it is welcomed: the only thing that sends to it,
/// and the map from its stream ids to the sessions they show.
/// </summary>
internal sealed class RunLink(string run)
{
    private readonly Channel<DashboardMessage> _outgoing = Channel.CreateBounded<DashboardMessage>(
        new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });

    public string Run { get; } = run;

    /// <summary>Stream id to session, from the run's streamStarted and streamEnded. Read and written under the store's gate.</summary>
    public Dictionary<uint, (string TestId, string Session)> Streams { get; } = [];

    public void Send(DashboardMessage message) => _outgoing.Writer.TryWrite(message);

    public async Task SendLoopAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in _outgoing.Reader.ReadAllAsync(cancellationToken))
            {
                await WebSocketText.SendAsync(socket, DashboardProtocol.Serialize(message), cancellationToken);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
        }
    }

    public void Complete() => _outgoing.Writer.TryComplete();
}
