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
internal sealed class ChromiumFrameSource(IBrowserContext context, IPage page) : IPreceptFrameSource
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _deliveryLock = new();
    private ICDPSession? _cdp;
    private ICDPSessionEvent? _frames;
    private EventHandler<JsonElement?>? _handler;
    private JsonElement? _pending;
    private bool _delivering;

    public async Task StartAsync(PreceptFrameRequest request, Func<PreceptFrame, ValueTask> onFrame, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cdp is not null)
            {
                return;
            }

            var cdp = await context.NewCDPSessionAsync(page).ConfigureAwait(false);
            var frames = cdp.Event("Page.screencastFrame");
            EventHandler<JsonElement?> handler = (_, payload) =>
            {
                if (payload is { } frame)
                {
                    OnFrameReceived(cdp, frame, onFrame);
                }
            };

            frames.OnEvent += handler;
            (_cdp, _frames, _handler) = (cdp, frames, handler);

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
            if (_cdp is not { } cdp)
            {
                return;
            }

            _frames!.OnEvent -= _handler;
            (_cdp, _frames, _handler) = (null, null, null);

            lock (_deliveryLock)
            {
                // A frame this stop is walking away from was never acknowledged anyway once it is
                // superseded, so dropping it here rather than delivering it changes nothing Chrome
                // can observe.
                _pending = null;
                _delivering = false;
            }

            try
            {
                await cdp.SendAsync("Page.stopScreencast").ConfigureAwait(false);
                await cdp.DetachAsync().ConfigureAwait(false);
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
    /// Starts a delivery loop for <paramref name="frame"/> if none is running, or hands it off to
    /// the running one as the frame waiting to go next. Never blocks the CDP event handler: the loop
    /// itself runs on its own task.
    /// </summary>
    private void OnFrameReceived(ICDPSession cdp, JsonElement frame, Func<PreceptFrame, ValueTask> onFrame)
    {
        lock (_deliveryLock)
        {
            if (_delivering)
            {
                _pending = frame;
                return;
            }

            _delivering = true;
        }

        _ = DeliverLoopAsync(cdp, frame, onFrame);
    }

    private async Task DeliverLoopAsync(ICDPSession cdp, JsonElement frame, Func<PreceptFrame, ValueTask> onFrame)
    {
        while (true)
        {
            await DeliverAsync(cdp, frame, onFrame).ConfigureAwait(false);

            lock (_deliveryLock)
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

    private static async Task DeliverAsync(ICDPSession cdp, JsonElement frame, Func<PreceptFrame, ValueTask> onFrame)
    {
        try
        {
            var jpeg = Convert.FromBase64String(frame.GetProperty("data").GetString() ?? "");
            JpegSize.TryRead(jpeg, out var width, out var height);

            var timestamp = frame.TryGetProperty("metadata", out var metadata) && metadata.TryGetProperty("timestamp", out var seconds)
                ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds.GetDouble() * 1000))
                : DateTimeOffset.UtcNow;

            await onFrame(new PreceptFrame(jpeg, width, height, timestamp)).ConfigureAwait(false);
            await cdp.SendAsync("Page.screencastFrameAck", new Dictionary<string, object>
            {
                ["sessionId"] = frame.GetProperty("sessionId").GetInt32(),
            }).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A frame that arrives as the page closes or the screencast stops has nowhere to go.
        }
    }
}
