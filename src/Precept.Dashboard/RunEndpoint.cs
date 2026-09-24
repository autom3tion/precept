using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>One test run's connection: handshake, then every message it sends, stored and broadcast.</summary>
internal static class RunEndpoint
{
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

    public static async Task HandleAsync(
        HttpContext context, string token, SessionStore store, UiHub hub, ProjectsHub projects, CancellationToken stopping)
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
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping);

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

        // Everything from the first Open on is guarded: a session left Running by an exception
        // would show a run that is not streaming as live until the dashboard stops.
        DashboardSession? session = null;
        long generation = 0;
        var detail = "The run stopped streaming before it finished.";
        RunLink? link = null;
        Task? sender = null;
        try
        {
            if (hello.Protocol != DashboardProtocol.Version)
            {
                var fix = hello.Protocol > DashboardProtocol.Version
                    ? "Update the tool: dotnet tool update --global Precept.Dashboard."
                    : "Update the project's Precept packages.";

                Open(store, hub, hello with { Token = "" }, SessionStatus.Rejected,
                    $"This run speaks dashboard protocol {hello.Protocol} and this dashboard speaks {DashboardProtocol.Version}. {fix}",
                    ref session, ref generation);
                await RejectAsync(socket, new RejectedMessage { Reason = "protocol", Protocol = DashboardProtocol.Version }, lifetime.Token);
                return;
            }

            await WebSocketText.SendAsync(socket, DashboardProtocol.Serialize(new WelcomeMessage { Protocol = DashboardProtocol.Version }), lifetime.Token);
            Open(store, hub, hello with { Token = "" }, SessionStatus.Running, null, ref session, ref generation);
            var running = session!;

            // The catalog's own project, not the session's: a run that never opens a page still
            // teaches the dashboard where its project lives.
            projects.OnHello(hello);

            link = new RunLink(running.Id);
            hub.RunConnected(running.Id, link);
            sender = link.SendLoopAsync(socket, lifetime.Token);

            while (await WebSocketText.ReceiveAnyAsync(socket, DashboardProtocol.MaxMessageBytes, lifetime.Token) is { } payload)
            {
                if (!payload.IsText)
                {
                    // Frames are not stored: a page opening later wants the next one, not a backlog.
                    hub.ForwardFrame(link, payload.Bytes);
                    continue;
                }

                var bytes = payload.Bytes;

                // Only what parses is stored: the page embeds it verbatim, so it must be JSON.
                if (DashboardProtocol.Deserialize(bytes) is not { } message)
                {
                    continue;
                }

                lock (store.Gate)
                {
                    switch (message)
                    {
                        case StreamStartedMessage started:
                            link.Streams[started.StreamId] = (started.TestId, started.Session);
                            break;
                        case StreamEndedMessage ended:
                            link.Streams.Remove(ended.StreamId);
                            break;
                        case TestFinishedMessage finishedTest:
                            // Whether or not the store keeps the message: a run trimmed later still has
                            // pages that showed this test live, and their rows must keep working.
                            running.ArtifactPaths.UnionWith(finishedTest.Artifacts.Select(a => a.Path));
                            break;
                    }

                    if (store.Append(running, bytes, message is LogMessage))
                    {
                        hub.Broadcast(UiMessages.Session(running.View()));
                    }

                    hub.Broadcast(UiMessages.Message(running.Id, bytes));

                    if (message is RunFinishedMessage finished)
                    {
                        store.Finish(running);
                        hub.Broadcast(UiMessages.Session(running.View()));
                        projects.OnRunFinished(hello, finished);
                    }
                }
            }

            // The run closed its side. Completing the link accepts nothing new but lets the sender
            // drain what is already queued, for up to CloseTimeout. The close is answered only after
            // that, because the close is a send too and two concurrent sends on one socket are illegal.
            link.Complete();
            await Task.WhenAny(sender, Task.Delay(CloseTimeout));
            hub.RunDisconnected(running.Id, link);

            // The run closed its side cleanly. A WebSocket close is a handshake, not a hang-up: this
            // side must answer before the socket is disposed, or the peer sees an abortive reset that
            // can discard whatever it already sent but had not yet read back an acknowledgement for.
            await CloseGracefullyAsync(socket);
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            // The run exited, crashed, or the dashboard is stopping.
        }
        catch (Exception ex)
        {
            detail = ex.Message;
        }
        finally
        {
            if (link is not null)
            {
                // Safe to repeat: an exception or cancellation reaches here after the normal path
                // already completed and unregistered the link, and each call is idempotent.
                link.Complete();
                hub.RunDisconnected(link.Run, link);
            }

            if (session is not null)
            {
                lock (store.Gate)
                {
                    // A newer connection under the same run id owns the session now; this one's
                    // end says nothing about whether the run is still streaming.
                    if (session.Generation == generation && session.Status == SessionStatus.Running)
                    {
                        session.Status = SessionStatus.Disconnected;
                        session.Detail = detail;
                        hub.Broadcast(UiMessages.Session(session.View()));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Opens the session and hands it back through <paramref name="opened"/> before broadcasting, so
    /// a broadcast that throws still leaves the handler holding the session it must close.
    /// </summary>
    private static void Open(
        SessionStore store, UiHub hub, HelloMessage hello, SessionStatus status, string? detail,
        ref DashboardSession? opened, ref long generation)
    {
        lock (store.Gate)
        {
            var evicted = new List<string>();
            opened = store.Open(hello, status, detail, evicted);
            generation = opened.Generation;

            foreach (var id in evicted)
            {
                hub.Broadcast(UiMessages.Removed(id));
            }

            hub.Broadcast(UiMessages.Session(opened.View()));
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
