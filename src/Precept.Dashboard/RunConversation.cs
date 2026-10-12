using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>
/// One run's connection, whoever opened it: the handshake, then every message it sends, stored and
/// broadcast, then how it ended.
/// </summary>
internal static class RunConversation
{
    private static readonly TimeSpan HelloTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(1);

    /// <param name="channel">The connection. The caller owns it and disposes it.</param>
    /// <param name="token">What the run's hello must present, or null for a channel that needs none: a pipe only its owner can open.</param>
    /// <param name="store">Where the run's session is kept.</param>
    /// <param name="hub">The open pages.</param>
    /// <param name="projects">The catalog, told of the run and of its end.</param>
    /// <param name="stopping">The dashboard's own shutdown.</param>
    /// <param name="catchUp">
    /// The tests the run finished before this connection, read from its record: the run's own snapshot
    /// carries rows, not the logs and failures behind them. Asked on every connection, and only the
    /// tests the session does not hold yet are added, so a dashboard that lost a run for a moment and
    /// found it again is not left with rows that have nothing behind them.
    /// </param>
    /// <param name="expectedRunId">
    /// The run a record said would answer, or null when anyone may. A record is a file: it can name a
    /// pipe that some other run holds, and what was read from that record must not be shown as theirs.
    /// </param>
    public static async Task ServeAsync(
        IRunChannel channel,
        string? token,
        SessionStore store,
        UiHub hub,
        ProjectsHub projects,
        CancellationToken stopping,
        Func<IReadOnlyList<TestFinishedMessage>>? catchUp = null,
        string? expectedRunId = null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stopping);

        HelloMessage hello;
        try
        {
            using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            helloTimeout.CancelAfter(HelloTimeout);

            var first = await channel.ReceiveAsync(DashboardProtocol.MaxMessageBytes, helloTimeout.Token).ConfigureAwait(false);
            if (first is not { IsText: true } payload || DashboardProtocol.Deserialize(payload.Bytes) is not HelloMessage received)
            {
                return;
            }

            hello = received;
        }
        catch (Exception ex) when (IsTheEnd(ex))
        {
            return;
        }

        if (token is not null && !TokenMatches(hello.Token, token))
        {
            await RejectAsync(channel, new RejectedMessage { Reason = "token", Protocol = DashboardProtocol.Version }, lifetime.Token).ConfigureAwait(false);
            return;
        }

        if (expectedRunId is not null && !string.Equals(hello.RunId, expectedRunId, StringComparison.Ordinal))
        {
            await RejectAsync(channel, new RejectedMessage { Reason = "run", Protocol = DashboardProtocol.Version }, lifetime.Token).ConfigureAwait(false);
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
                await RejectAsync(channel, new RejectedMessage { Reason = "protocol", Protocol = DashboardProtocol.Version }, lifetime.Token).ConfigureAwait(false);
                return;
            }

            await channel.SendAsync(new WelcomeMessage { Protocol = DashboardProtocol.Version }, lifetime.Token).ConfigureAwait(false);
            Open(store, hub, hello with { Token = "" }, SessionStatus.Running, null, ref session, ref generation);
            var running = session!;

            if (catchUp is not null)
            {
                IReadOnlyList<TestFinishedMessage> earlier;
                try
                {
                    earlier = catchUp();
                }
                catch (Exception)
                {
                    // The record could not be read just now. The live connection is worth having without it.
                    earlier = [];
                }

                lock (store.Gate)
                {
                    foreach (var finishedEarlier in earlier)
                    {
                        if (!running.FinishedTests.Add(finishedEarlier.TestId))
                        {
                            continue;
                        }

                        var bytes = DashboardProtocol.Serialize(finishedEarlier);
                        running.ArtifactPaths.UnionWith(finishedEarlier.Artifacts.Select(a => a.Path));
                        store.Append(running, bytes, isLog: false);
                        hub.Broadcast(UiMessages.Message(running.Id, bytes));
                    }
                }
            }

            // The catalog's own project, not the session's: a run that never opens a page still
            // teaches the dashboard where its project lives.
            projects.OnHello(hello);

            link = new RunLink(running.Id);
            hub.RunConnected(running.Id, link);
            sender = link.SendLoopAsync(channel, lifetime.Token);

            while (await channel.ReceiveAsync(DashboardProtocol.MaxMessageBytes, lifetime.Token).ConfigureAwait(false) is { } payload)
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
                            running.FinishedTests.Add(finishedTest.TestId);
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
            // drain what is already queued, for up to CloseTimeout. The close comes only after that,
            // because on a socket the close is a send too and two concurrent sends are illegal.
            link.Complete();
            await Task.WhenAny(sender, Task.Delay(CloseTimeout)).ConfigureAwait(false);
            hub.RunDisconnected(running.Id, link);
            await channel.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTheEnd(ex))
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
    /// a broadcast that throws still leaves the caller holding the session it must close.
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

    private static bool IsTheEnd(Exception ex) =>
        ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException;

    private static bool TokenMatches(string presented, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(expected));

    /// <summary>Says why, then closes: a refused run gets one message and nothing more.</summary>
    private static async Task RejectAsync(IRunChannel channel, DashboardMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await channel.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTheEnd(ex))
        {
        }

        await channel.CloseAsync().ConfigureAwait(false);
    }
}
