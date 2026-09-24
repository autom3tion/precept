using System.Globalization;
using System.Text.Json;
using Microsoft.Playwright;

// Opens a dashboard page in headless Chromium on Live runs' Grid, the way a reader watching browsers
// would, and measures what the page itself does while a run streams into it: the frames it puts on
// screen, the longest its thread was blocked, and whether it fell behind and reconnected. Then it
// opens the first running tile large and measures the full view the same way.
//
// Usage: PageCheck <port> <page> <seconds>
//   page: "blazor" (served at /next/) or "javascript" (served at /). Names, not paths: Git Bash on
//   Windows rewrites an argument that looks like a path. Both pages are measured the same way, so
//   the two lines this prints for the same run compare the pages and nothing else.
//
// The run is started separately; this waits up to a minute for its first browser to appear. A
// headless page counts as visible, which matters: a hidden page watches nothing.
var port = int.Parse(args[0]);
var pagePath = args[1] switch
{
    "blazor" => "/next/",
    "javascript" => "/",
    var other => throw new ArgumentException($"The page is \"blazor\" or \"javascript\", not \"{other}\"."),
};
var seconds = int.Parse(args[2]);

// The dashboard's own address file carries the key, as it does for the Viewer: never a command line.
var addressFile = Environment.GetEnvironmentVariable("PRECEPT_DASHBOARD_FILE")
    ?? throw new InvalidOperationException("PRECEPT_DASHBOARD_FILE is not set.");
using var address = JsonDocument.Parse(File.ReadAllText(addressFile));
var key = address.RootElement.GetProperty("key").GetString() ?? "";

// Counts every frame the page shows (each becomes a blob: URL, on both pages), the longest gap
// between 10 ms timer ticks (a blocked thread delays them), and every time the page stops saying
// "live" (a disconnect: MaxBacklog closes a page that falls behind).
const string Probe = """
    (() => {
      let frames = 0, longest = 0, reconnects = 0, wasLive = false, since = performance.now(), last = since;
      const create = URL.createObjectURL.bind(URL);
      URL.createObjectURL = blob => { frames++; return create(blob); };
      setInterval(() => {
        const now = performance.now();
        longest = Math.max(longest, now - last);
        last = now;
        const live = document.querySelector("#connection, .pill")?.textContent.includes("live") ?? false;
        if (wasLive && !live) reconnects++;
        wasLive = live;
      }, 10);
      window.__probe = {
        reset() { frames = 0; longest = 0; reconnects = 0; since = performance.now(); },
        read() {
          const seconds = (performance.now() - since) / 1000;
          return { framesPerSecond: Math.round(frames / seconds * 10) / 10, longestBlockMs: Math.round(longest), reconnects };
        },
      };
    })();
    """;

using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
var page = await browser.NewPageAsync(new() { ViewportSize = new() { Width = 1600, Height = 1000 } });
await page.AddInitScriptAsync(Probe);
await page.GotoAsync($"http://127.0.0.1:{port}{pagePath}?key={Uri.EscapeDataString(key)}#/live/grid");

await page.WaitForSelectorAsync(".tile.running", new() { Timeout = 60_000 });
await page.EvaluateAsync("() => window.__probe.reset()");
await page.WaitForTimeoutAsync(seconds * 1000);
var grid = await page.EvaluateAsync<Measure>("() => window.__probe.read()");
var tiles = await page.Locator(".tile.running").CountAsync();
var streamed = await page.EvaluateAsync<int>("() => [...document.querySelectorAll('.tile-img')].filter(i => i.src).length");

// The focused tile: one browser in full, over whatever the tiles were getting.
await page.Locator(".tile.running").First.ClickAsync();
await page.EvaluateAsync("() => window.__probe.reset()");
await page.WaitForTimeoutAsync(Math.Max(3, seconds / 2) * 1000);
var focused = await page.EvaluateAsync<Measure>("() => window.__probe.read()");
var fullShown = await page.EvaluateAsync<bool>("() => !!document.querySelector('.gf-img')?.src");

var name = pagePath == "/" ? "JavaScript page" : "Blazor page";
Console.WriteLine(string.Create(
    CultureInfo.InvariantCulture,
    $"{name,-16} grid: {grid.FramesPerSecond,5:0.0} frames/s on {streamed}/{tiles} running tiles, longest block {grid.LongestBlockMs} ms, " +
    $"{grid.Reconnects} reconnects; focused: {focused.FramesPerSecond,5:0.0} frames/s, full view {(fullShown ? "shown" : "NOT SHOWN")}, " +
    $"longest block {focused.LongestBlockMs} ms"));

// Settable properties: Playwright builds an evaluate result with a parameterless constructor.
internal sealed class Measure
{
    public double FramesPerSecond { get; set; }

    public int LongestBlockMs { get; set; }

    public int Reconnects { get; set; }
}
