using System.Text.Json;
using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// Streams a Chromium page through the DevTools screencast. Chrome keeps several frames in flight
/// continuously, not just at startup, so acknowledging each as it arrives would run several
/// <c>onFrame</c> calls at once and multiply the requested pace by however many Chrome had in
/// flight. Only one delivery is ever outstanding: a frame that arrives mid-delivery becomes the
/// single pending frame, replacing whatever was pending before it, and a superseded frame is never
/// acknowledged — which is what shrinks Chrome's in-flight window down to one. A page nobody watches
/// costs nothing: there is no CDP session until the first watch.
/// </summary>
/// <remarks>
/// The runner starts a source again only after the previous <see cref="StopAsync"/> on it has
/// completed: the live view registry makes every new stream on an attachment wait for the last
/// stream's stop, whether that stream was replaced, unwatched or dropped by a reconnect. A
/// <see cref="StartAsync"/> while already started therefore stays a defensive no-op here.
/// </remarks>
internal sealed class ChromiumFrameSource(IBrowserContext context, IPage page) : IPreceptFrameSource
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Session? _session;

    public async Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_session is not null)
            {
                return;
            }

            var cdp = await context.NewCDPSessionAsync(page).ConfigureAwait(false);

            // Everything a delivery needs to touch lives on this one session object, created fresh
            // for this start and captured by its handler and its delivery loop alone. A previous
            // start's loop, still finishing its last frame when this one begins, then has no way to
            // reach this session's state or this session's onFrame — it can only ever touch its own,
            // now-detached one.
            var session = new Session(cdp, onFrame);
            var frames = cdp.Event("Page.screencastFrame");
            session.Handler = (_, payload) =>
            {
                if (payload is { } frame)
                {
                    session.OnFrameReceived(frame);
                }
            };

            frames.OnEvent += session.Handler;
            session.Frames = frames;
            _session = session;

            await cdp.SendAsync("Page.startScreencast", new Dictionary<string, object>
            {
                ["format"] = "jpeg",
                ["quality"] = request.Quality,
                ["maxWidth"] = request.MaxWidth,

                // Square bounds: a landscape page is limited by its width, a phone-shaped one by its
                // height, and neither comes out larger than the watcher asked for.
                ["maxHeight"] = request.MaxWidth,
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_session is not { } session)
            {
                return;
            }

            _session = null;
            session.Frames!.OnEvent -= session.Handler;
            session.Stop();

            try
            {
                await session.Cdp.SendAsync("Page.stopScreencast").ConfigureAwait(false);
                await session.Cdp.DetachAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The page or its context is already closing, which stops the screencast anyway.
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// One CDP screencast session's delivery state — the CDP session itself, the runner's callback,
    /// and which frame is currently being delivered or waiting to go next. Confined to one
    /// <see cref="StartAsync"/>/<see cref="StopAsync"/> pair so that an old session's stray activity
    /// after a restart cannot touch a new session's state.
    /// </summary>
    private sealed class Session(ICDPSession cdp, Func<PreceptFrame, ValueTask> onFrame)
    {
        private readonly object _lock = new();
        private JsonElement? _pending;
        private bool _delivering;
        private bool _stopped;

        public ICDPSession Cdp { get; } = cdp;

        public ICDPSessionEvent? Frames { get; set; }

        public EventHandler<JsonElement?>? Handler { get; set; }

        /// <summary>
        /// Starts a delivery loop for <paramref name="frame"/> if none is running, or hands it off to
        /// the running one as the frame waiting to go next. Never blocks the CDP event handler: the
        /// loop itself runs on its own task.
        /// </summary>
        public void OnFrameReceived(JsonElement frame)
        {
            lock (_lock)
            {
                // CDP can dispatch an event that was already on its way when StopAsync unsubscribed
                // the handler; it must not start a delivery against a detached session.
                if (_stopped)
                {
                    return;
                }

                if (_delivering)
                {
                    _pending = frame;
                    return;
                }

                _delivering = true;
            }

            _ = DeliverLoopAsync(frame);
        }

        /// <summary>
        /// Drops whatever this session's delivery loop was holding. A frame walked away from here was
        /// never acknowledged anyway once superseded, so dropping it rather than delivering it changes
        /// nothing Chrome can observe. A loop already inside <see cref="DeliverAsync"/> at the moment
        /// this runs still finishes that one delivery — its own <c>finally</c> is what acknowledges it
        /// — but finds nothing pending afterwards and ends there.
        /// </summary>
        public void Stop()
        {
            lock (_lock)
            {
                _stopped = true;
                _pending = null;
                _delivering = false;
            }
        }

        private async Task DeliverLoopAsync(JsonElement frame)
        {
            while (true)
            {
                await DeliverAsync(frame).ConfigureAwait(false);

                lock (_lock)
                {
                    if (_pending is not { } next)
                    {
                        _delivering = false;
                        return;
                    }

                    frame = next;
                    _pending = null;
                }
            }
        }

        private async Task DeliverAsync(JsonElement frame)
        {
            try
            {
                var jpeg = Convert.FromBase64String(frame.GetProperty("data").GetString() ?? "");
                JpegSize.TryRead(jpeg, out var width, out var height);

                var timestamp = frame.TryGetProperty("metadata", out var metadata) && metadata.TryGetProperty("timestamp", out var seconds)
                    ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds.GetDouble() * 1000))
                    : DateTimeOffset.UtcNow;

                await onFrame(new PreceptFrame(jpeg, width, height, timestamp)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Decoding failed, or onFrame threw; the frame still occupies one of Chrome's
                // in-flight slots and the acknowledgement below is what frees it, whatever went
                // wrong above.
            }
            finally
            {
                try
                {
                    await Cdp.SendAsync("Page.screencastFrameAck", new Dictionary<string, object>
                    {
                        ["sessionId"] = frame.GetProperty("sessionId").GetInt32(),
                    }).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The page or its context is already closing, or this frame carried no
                    // sessionId to ack with; either way there is nothing left to tell Chrome.
                }
            }
        }
    }
}
