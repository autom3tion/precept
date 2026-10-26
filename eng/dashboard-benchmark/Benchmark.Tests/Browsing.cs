using Microsoft.Playwright;
using Precept.Web;

namespace Precept.DashboardBenchmark;

[TestSuite("Dashboard benchmark")]
public class Browsing
{
    // A page that changes every frame: the worst case for a screencast, which sends only on change.
    private const string Busy = """
        <body style="margin:0;font:32px sans-serif">
          <div id="box" style="width:200px;height:200px;background:#6667AB"></div>
          <input id="field"><ol id="list"></ol>
          <script>
            let t = 0;
            (function spin() { box.style.transform = `translateX(${(t++ % 600)}px) rotate(${t}deg)`; requestAnimationFrame(spin); })();
          </script>
        </body>
        """;

    // 250ms of sleep per step used to swallow the whole 15s budget, leaving nothing for frame
    // encoding and shipping to show up in. A short wait and many more steps makes the CDP round
    // trips (FillAsync, EvaluateAsync) the dominant cost instead, so the benchmark can actually see it.
    private const int Steps = 530;

    private static async Task WorkAsync()
    {
        var page = await Browser.PageAsync();
        await page.SetContentAsync(Busy);
        for (var i = 0; i < Steps; i++)
        {
            await page.FillAsync("#field", $"step {i}");
            await page.EvaluateAsync("n => { const li = document.createElement('li'); li.textContent = n; list.prepend(li); }", i);
            await page.WaitForTimeoutAsync(20);
        }
    }

    [Test] public Task One() => WorkAsync();
    [Test] public Task Two() => WorkAsync();
    [Test] public Task Three() => WorkAsync();
    [Test] public Task Four() => WorkAsync();
    [Test] public Task Five() => WorkAsync();
    [Test] public Task Six() => WorkAsync();
    [Test] public Task Seven() => WorkAsync();
    [Test] public Task Eight() => WorkAsync();
}
