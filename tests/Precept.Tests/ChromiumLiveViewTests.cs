using System.Diagnostics;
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
        // An earlier version of this test hung indefinitely (a process the runner had to be killed
        // to notice), holding onFrame open with a manually-released gate. Not reproduced since, and
        // the exact await that hung is not known — the previous write-up's guess (continuations
        // blocked on that gate) does not hold up: nothing awaited them, and every frame read already
        // had a 10s timeout. Suspected area: something in Start/Stop or the CDP session teardown
        // racing this test's own gate releases, but that is not confirmed. Nothing below holds
        // onFrame open with a manual gate any more regardless, and this bound is what turns any
        // future regression into a failure instead of another hang.
        await RunAsync().WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static async Task RunAsync()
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

            var inFlightLock = new object();
            var inFlight = 0;
            var maxInFlight = 0;

            await source.StartAsync(new PreceptFrameRequest(320, 40, 1), async frame =>
            {
                lock (inFlightLock)
                {
                    inFlight++;
                    maxInFlight = Math.Max(maxInFlight, inFlight);
                }

                frames.Writer.TryWrite(frame);

                // About what turning a frame into something a dashboard can show costs: long enough
                // that, before delivery was serialized, Chrome's continuously in-flight frames each
                // got their own concurrent onFrame call and multiplied the requested pace several
                // times over.
                await Task.Delay(250);

                lock (inFlightLock)
                {
                    inFlight--;
                }
            }, CancellationToken.None);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var first = await frames.Reader.ReadAsync(timeout.Token);

            Check.Equal((byte)0xFF, first.Jpeg.Span[0], "a JPEG");
            Check.Equal((byte)0xD8, first.Jpeg.Span[1], "from its first two bytes");
            Check.True(first.Width is > 0 and <= 320, $"scaled to the requested width, got {first.Width}");

            var count = 1;
            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed < TimeSpan.FromSeconds(3))
            {
                await frames.Reader.ReadAsync(timeout.Token);
                count++;
            }

            await source.StopAsync();
            await source.StopAsync();
            await context.CloseAsync();

            Check.Equal(1, maxInFlight, "only one onFrame call is ever in flight at a time");

            // ~250ms per frame over ~3s of an animated page is about 12 frames. The unserialized
            // delivery this replaced multiplied that by however many frames Chrome kept in flight —
            // measured against a real dashboard as roughly 3x for this mode. A generous ceiling,
            // well short of that multiple, is what tells the two apart without being timing-fragile.
            Check.True(count < 24, $"paced to roughly one onFrame per interval, got {count} frames in ~3s");

            // The lower bound is what catches the opposite failure: a stall that only lets a trickle
            // of frames through would still satisfy "less than 24" without this.
            Check.True(count >= 3, $"still streaming at roughly the requested pace, got {count} frames in ~3s");
        }
    }
}
