namespace Precept.Dashboard.Client.State;

/// <summary>
/// Turns a burst of changes into one redraw. A live run sends hundreds of messages a second, and a
/// redraw per message would spend the page's whole time drawing states nobody saw.
/// </summary>
internal sealed class RenderSchedule
{
    // About two frames at 60 Hz: soon enough to look live, rare enough to batch a burst.
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(33);

    private bool _queued;

    /// <summary>Time to draw: everything that changed since the last tick is drawn at once.</summary>
    public event Action? Tick;

    public void Request()
    {
        if (_queued)
        {
            return;
        }

        _queued = true;
        _ = FireAsync();
    }

    private async Task FireAsync()
    {
        await Task.Delay(Interval);
        _queued = false;
        Tick?.Invoke();
    }
}
