using System.Text.Json;
using Microsoft.Playwright;

namespace Precept.Web;

/// <summary>
/// Streams a Chromium page through the DevTools screencast. Chrome bursts a few unacknowledged
/// frames at startup, but after that it sends the next frame only once the last is acknowledged —
/// and the acknowledgement waits for <c>onFrame</c>, which the runner completes once the frame is on
/// its way and the rate limit allows another. The runner's per-stream slot keeps only the newest
/// frame, so the startup burst collapses to one anyway. A page nobody watches costs nothing: there is
/// no CDP session until the first watch.
/// </summary>
internal sealed class ChromiumFrameSource(IBrowserContext context, IPage page) : IPreceptFrameSource
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ICDPSession? _cdp;
    private ICDPSessionEvent? _frames;
    private EventHandler<JsonElement?>? _handler;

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
                    _ = DeliverAsync(cdp, frame, onFrame);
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
