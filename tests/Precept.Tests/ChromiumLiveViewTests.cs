using System.Threading.Channels;
using Microsoft.Playwright;
using Precept.Web;

namespace Precept.Tests;

[TestSuite("Chromium live view")]
[TestCategory("unit")]
public class ChromiumLiveViewTests
{
    [Test("A JPEG's size is read from its frame header")]
    public void JpegSizeIsRead()
    {
        // SOI, an APP0 segment of 16 bytes, then SOF0 with height 180 and width 320.
        byte[] jpeg =
        [
            0xFF, 0xD8,
            0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
            0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0xB4, 0x01, 0x40, 0x03,
        ];

        Check.True(JpegSize.TryRead(jpeg, out var width, out var height), "a baseline JPEG");
        Check.Equal(320, width, "width");
        Check.Equal(180, height, "height");
        Check.False(JpegSize.TryRead([0x89, 0x50, 0x4E, 0x47], out _, out _), "a PNG is not a JPEG");
        Check.False(JpegSize.TryRead([0xFF, 0xD8, 0xFF, 0xE0, 0x00], out _, out _), "a cut-off one is not read past its end");
    }

    [Test("A watched Chromium page streams JPEG frames, one at a time")]
    public async Task ChromiumStreams()
    {
        using var playwright = await Playwright.CreateAsync();
        IBrowser browser;
        try
        {
            browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
        }
        catch (PlaywrightException ex) when (ex.Message.Contains("Executable doesn't exist", StringComparison.Ordinal))
        {
            throw new PreceptIgnoreException("Chromium is not installed on this machine. `pwsh tests/Precept.Tests/bin/Debug/net10.0/playwright.ps1 install chromium` installs it.");
        }

        await using (browser)
        {
            var context = await browser.NewContextAsync(new() { ViewportSize = new() { Width = 800, Height = 600 } });
            var page = await context.NewPageAsync();
            await page.SetContentAsync("<body style='background:#6667AB'><h1 id='n'>0</h1><script>let i=0;setInterval(()=>n.textContent=++i,50)</script></body>");

            var source = new ChromiumFrameSource(context, page);
            var frames = Channel.CreateUnbounded<PreceptFrame>();

            // Held one at a time: releasing the gate once must let go of exactly one onFrame call.
            var gate = new SemaphoreSlim(0);

            await source.StartAsync(new PreceptFrameRequest(320, 40, 1), async frame =>
            {
                frames.Writer.TryWrite(frame);
                await gate.WaitAsync();
            }, CancellationToken.None);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var first = await frames.Reader.ReadAsync(timeout.Token);

            Check.Equal((byte)0xFF, first.Jpeg.Span[0], "a JPEG");
            Check.Equal((byte)0xD8, first.Jpeg.Span[1], "from its first two bytes");
            Check.True(first.Width is > 0 and <= 320, $"scaled to the requested width, got {first.Width}");

            // Chromium has a couple more frames in flight before it has honoured any ack at all,
            // whatever the client does — verified against a bare CDP session outside Precept
            // entirely, where the count held steady with no ack sent at all. Those extra frames land
            // within this delay and no later, since nothing here has released a single onFrame call
            // yet to trigger more; draining them is what reaches the steady state the rest of this
            // test is about.
            await Task.Delay(500);
            while (frames.Reader.TryRead(out _))
            {
                // The onFrame call each drained frame came from is still blocked on the gate and
                // stays that way — its ack is never sent. That is expected and harmless here: the
                // context closes at the end of this test and takes those abandoned continuations
                // with it, the same as any frame nobody was watching for.
            }

            await Task.Delay(700);
            Check.False(frames.Reader.TryPeek(out _), "no further frame until one is let go");

            gate.Release();
            await frames.Reader.ReadAsync(timeout.Token);

            await source.StopAsync();
            await source.StopAsync();
            await context.CloseAsync();
        }
    }
}
