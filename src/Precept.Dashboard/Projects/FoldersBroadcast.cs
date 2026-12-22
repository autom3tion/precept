namespace Precept.Dashboard.Projects;

/// <summary>
/// Tells the pages which folders the catalog holds and how far each search has got: at most every
/// 200 ms while one runs, and at once when the last one ends or a page's command is answered.
/// </summary>
internal sealed class FoldersBroadcast
{
    // A folder search reports progress on every folder it reads, which while a big tree scans would
    // redraw the page faster than it can paint. Guards the throttle state below, and every send of a
    // "folders" message, kept separate from the pages' gate because it is timing, not catalog data. Reading
    // ProjectCatalog.FolderViews and calling _broadcast is one critical section under this lock for
    // every path that sends: without that, a throttled send for an older, still-searching snapshot
    // could be paused by the scheduler between its own read and its own send, and land after a
    // finished snapshot a different thread already read and sent - the page would see the search
    // reopen after it was told the search was done.
    private readonly Lock _sending = new();
    private long _sentAt;
    private bool _dirty;
    private bool _timerRunning;

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(200);

    private readonly ProjectCatalog _catalog;
    private readonly Action<byte[]> _broadcast;
    private readonly CancellationToken _stopping;

    public FoldersBroadcast(ProjectCatalog catalog, Action<byte[]> broadcast, CancellationToken stopping)
    {
        _catalog = catalog;
        _broadcast = broadcast;
        _stopping = stopping;

        // Elapsed-since-last-send starts past the throttle window, so the very first progress report
        // goes out at once rather than waiting out a window that never really started.
        _sentAt = Environment.TickCount64 - (long)Interval.TotalMilliseconds;
    }

    /// <summary>
    /// The catalog's callback for any change to a folder's view: a search starting, its progress, or it
    /// finishing, and a folder being added or removed. Throttled to at most one broadcast every 200 ms
    /// while a search is still running, since a scan reports every folder it reads; a finished search
    /// (nothing left searching) is sent at once, because that is the message the page is waiting for.
    /// </summary>
    public void Changed()
    {
        lock (_sending)
        {
            var views = _catalog.FolderViews;
            if (views.All(v => v.Searching is null))
            {
                _dirty = false;
                _sentAt = Environment.TickCount64;
                _broadcast(UiMessages.Folders(views, null));
                return;
            }

            var elapsed = Environment.TickCount64 - _sentAt;
            if (elapsed >= Interval.TotalMilliseconds && !_timerRunning)
            {
                _sentAt = Environment.TickCount64;
                _broadcast(UiMessages.Folders(views, null));
                return;
            }

            _dirty = true;
            if (!_timerRunning)
            {
                _timerRunning = true;
                _ = ScheduleAsync();
            }
        }
    }

    /// <summary>
    /// Sends the folders message at once, bypassing the throttle: a page command finished, and its
    /// answer (or refusal) is the note the reader asked for. Only this message carries it: a progress
    /// message sent later is about a search, possibly another folder's, and a note repeated there, or
    /// replayed to a page that connects later, would read as news about something it never answered.
    /// </summary>
    public void SendNow(string? note)
    {
        lock (_sending)
        {
            _dirty = false;
            _sentAt = Environment.TickCount64;
            _broadcast(UiMessages.Folders(_catalog.FolderViews, note));
        }
    }

    // A bounded, one-shot delay: it fires once, 200 ms out, and stops - never a recurring timer that
    // could outlive the dashboard. Tied to the dashboard's own stopping token so it neither fires nor
    // leaks past shutdown; the read of FolderViews and the send stay under _sending with every
    // other sender, so this can never land a stale snapshot after a newer one already went out.
    private async Task ScheduleAsync()
    {
        try
        {
            await Task.Delay(Interval, _stopping);
        }
        catch (OperationCanceledException)
        {
            lock (_sending)
            {
                _timerRunning = false;
                _dirty = false;
            }

            return;
        }

        lock (_sending)
        {
            _timerRunning = false;
            if (!_dirty)
            {
                return;
            }

            _dirty = false;
            _sentAt = Environment.TickCount64;
            _broadcast(UiMessages.Folders(_catalog.FolderViews, null));
        }
    }
}
