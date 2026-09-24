namespace Precept.Dashboard.Client.Connection;

/// <summary>
/// Where the page's commands go: the dashboard's socket, as the classes that send them see it. An
/// interface so their rules can be tested with a recorder instead of a socket.
/// </summary>
internal interface ICommandChannel
{
    bool IsOpen { get; }

    /// <summary>Counts the connections opened so far: a request remembers it to tell whether its answer can still come.</summary>
    int Generation { get; }

    /// <summary>False when the socket is not open: the command is lost, not queued.</summary>
    bool Send(UiCommand command);
}
