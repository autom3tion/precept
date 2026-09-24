using Precept.Dashboard.Client.State;
using Precept.Dashboard.Client.Wire;

namespace Precept.Dashboard.Client.Browser;

/// <summary>
/// Puts received frames on screen. The JPEG goes straight to the browser: Razor never renders a frame,
/// it only renders the <c>img</c> a frame lands on (<c>data-frame</c> = <see cref="FrameKey.Id"/>).
/// </summary>
internal sealed class FrameDisplay(BrowserPage browser, WatchPlanner watches)
{
    // The newest frame shown per stream, so one that overtook it on the wire is not shown over it.
    private readonly Dictionary<FrameKey, (uint StreamId, uint Sequence)> _shown = [];

    public void Show(FrameMeta meta, DashboardFrameHeader header, ReadOnlySpan<byte> jpeg)
    {
        var key = new FrameKey(meta.Run, meta.TestId, meta.Name);

        // The page may have stopped watching with one frame still in flight.
        if (!watches.IsWatching(key))
        {
            return;
        }

        // Older than what is shown: a frame that overtook it, or a stream that has since restarted.
        if (_shown.TryGetValue(key, out var shown) && shown.StreamId == header.StreamId && header.Sequence <= shown.Sequence)
        {
            return;
        }

        _shown[key] = (header.StreamId, header.Sequence);
        browser.ShowFrame(key.Id, jpeg.ToArray());
    }

    public bool HasFrame(FrameKey key) => _shown.ContainsKey(key);

    /// <summary>Whether any of a test's browsers has shown a frame since the test started.</summary>
    public bool HasFramesFor(string run, string testId) => _shown.Keys.Any(k => k.Run == run && k.TestId == testId);

    /// <summary>Forgets the frames of a test that ended, or of every test of a run (<paramref name="testId"/> null).</summary>
    public void Forget(string run, string? testId)
    {
        foreach (var key in _shown.Keys.Where(k => k.Run == run && (testId is null || k.TestId == testId)).ToList())
        {
            _shown.Remove(key);
            browser.ForgetFrame(key.Id);
        }
    }

    public void Clear()
    {
        foreach (var key in _shown.Keys)
        {
            browser.ForgetFrame(key.Id);
        }

        _shown.Clear();
    }
}
