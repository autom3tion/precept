using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

/// <summary>One test run's connection: handshake, then every message it sends, stored and broadcast.</summary>
internal static class RunEndpoint
{
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

    public static async Task HandleAsync(HttpContext context, string token, SessionStore store, UiHub hub, CancellationToken stopping)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // A run is never a browser page. Refusing anything that carries an Origin means a site open
        // in the same browser cannot even reach the token check.
        if (!string.IsNullOrEmpty(context.Request.Headers.Origin.ToString()))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, stopping);

        HelloMessage hello;
        try
        {
            using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            helloTimeout.CancelAfter(HelloTimeout);

            var first = await WebSocketText.ReceiveAsync(socket, DashboardProtocol.MaxMessageBytes, helloTimeout.Token);
            if (first is null || DashboardProtocol.Deserialize(first) is not HelloMessage received)
            {
                return;
            }

            hello = received;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            return;
        }

        if (!TokenMatches(hello.Token, token))
        {
            await RejectAsync(socket, new RejectedMessage { Reason = "token", Protocol = DashboardProtocol.Version }, lifetime.Token);
            return;
        }

        if (hello.Protocol != DashboardProtocol.Version)
        {
            var fix = hello.Protocol > DashboardProtocol.Version
                ? "Update the tool: dotnet tool update --global Precept.Dashboard."
                : "Update the project's Precept packages.";

            Open(store, hub, hello with { Token = "" }, SessionStatus.Rejected,
                $"This run speaks dashboard protocol {hello.Protocol} and this dashboard speaks {DashboardProtocol.Version}. {fix}");
            await RejectAsync(socket, new RejectedMessage { Reason = "protocol", Protocol = DashboardProtocol.Version }, lifetime.Token);
            return;
        }

        await WebSocketText.SendAsync(socket, DashboardProtocol.Serialize(new WelcomeMessage { Protocol = DashboardProtocol.Version }), lifetime.Token);
        var session = Open(store, hub, hello with { Token = "" }, SessionStatus.Running, null);

        try
        {
            while (await WebSocketText.ReceiveAsync(socket, DashboardProtocol.MaxMessageBytes, lifetime.Token) is { } bytes)
            {
                // Only what parses is stored: the page embeds it verbatim, so it must be JSON.
                if (DashboardProtocol.Deserialize(bytes) is not { } message)
                {
                    continue;
                }

                lock (store.Gate)
                {
                    if (store.Append(session, bytes, message is LogMessage))
                    {
                        hub.Broadcast(UiMessages.Session(session.View()));
                    }

                    hub.Broadcast(UiMessages.Message(session.Id, bytes));

                    if (message is RunFinishedMessage)
                    {
                        session.Status = SessionStatus.Finished;
                        hub.Broadcast(UiMessages.Session(session.View()));
                    }
                }
            }

            // The run closed its side cleanly. A WebSocket close is a handshake, not a hang-up: this
            // side must answer before the socket is disposed, or the peer sees an abortive reset that
            // can discard whatever it already sent but had not yet read back an acknowledgement for.
            await CloseGracefullyAsync(socket);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            // The run exited, crashed, or the dashboard is stopping.
        }
        finally
        {
            lock (store.Gate)
            {
                if (session.Status == SessionStatus.Running)
                {
                    session.Status = SessionStatus.Disconnected;
                    session.Detail = "The run stopped streaming before it finished.";
                    hub.Broadcast(UiMessages.Session(session.View()));
                }
            }
        }
    }

    private static DashboardSession Open(SessionStore store, UiHub hub, HelloMessage hello, SessionStatus status, string? detail)
    {
        lock (store.Gate)
        {
            var evicted = new List<string>();
            var session = store.Open(hello, status, detail, evicted);

            foreach (var id in evicted)
            {
                hub.Broadcast(UiMessages.Removed(id));
            }

            hub.Broadcast(UiMessages.Session(session.View()));
            return session;
        }
    }

    private static bool TokenMatches(string presented, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));

    /// <summary>Says why, then closes: a refused run gets one message and nothing more.</summary>
    private static async Task RejectAsync(WebSocket socket, DashboardMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await WebSocketText.SendAsync(socket, DashboardProtocol.Serialize(message), cancellationToken);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken)
                .WaitAsync(CloseTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or TimeoutException)
        {
        }
    }

    private static async Task CloseGracefullyAsync(WebSocket socket)
    {
        try
        {
            using var timeout = new CancellationTokenSource(CloseTimeout);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or TimeoutException)
        {
        }
    }
}
