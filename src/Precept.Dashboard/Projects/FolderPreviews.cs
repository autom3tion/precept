namespace Precept.Dashboard.Projects;

/// <summary>
/// The search a page runs while its reader is still typing a folder: at most one per page, stopped by
/// the page's next one or by the page going away.
/// </summary>
internal sealed class FolderPreviews
{
    // One preview per page: a new preview for a page cancels whatever that page had running.
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _previews = new();

    // A page that closed while a previewFolder command was already past its Task.Yield (see
    // UiHub.Command) must not have that command start a search nobody will read. Entries are consumed
    // by the next previewFolder that checks them, and pruned by age, so a page whose Guid nothing ever
    // asks about again does not sit here forever.
    private readonly ConcurrentDictionary<Guid, long> _closedPages = new();

    private const long ClosedPageTombstoneMs = 30_000;

    /// <summary>
    /// One preview per page: a new path cancels the search for the old one, so a slow folder typed past
    /// never keeps reading the disk. Found projects are sent in batches, so a big folder is a handful of
    /// messages rather than one per project.
    /// </summary>
    public async Task RunAsync(UiPage page, string previewId, string? path, CancellationToken ct)
    {
        if (_closedPages.TryRemove(page.Id, out _))
        {
            // A previewFolder already past its Task.Yield when the page closed; consuming the tombstone
            // here, rather than only reading it, is what keeps the table bounded, since a page's Guid is
            // never reused and nothing else would ever remove it.
            return;
        }

        var mine = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // Swapped in one atomic step. Two previewFolder commands for the same page can run concurrently
        // (the second dispatched before the first's Task.Yield returns), and reading the old CTS,
        // awaiting its cancellation, then writing the new one left a window where a third command could
        // read a CTS that was about to be replaced anyway, cancel it a second time, or race the first
        // command's own finally to dispose it.
        CancellationTokenSource? old = null;
        _previews.AddOrUpdate(page.Id, mine, (_, existing) => { old = existing; return mine; });

        if (old is not null)
        {
            try
            {
                old.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The superseded preview already finished and disposed its own token; nothing to cancel.
            }
        }

        try
        {
            // PageClosed can land in the gap between the tombstone check above and the swap just made.
            if (_closedPages.TryRemove(page.Id, out _) || string.IsNullOrEmpty(path))
            {
                return;
            }

            var batch = new List<PreviewedProject>();
            var lastSent = Environment.TickCount64;
            void Flush()
            {
                List<PreviewedProject> send;
                lock (batch)
                {
                    if (batch.Count == 0) return;
                    send = [.. batch];
                    batch.Clear();
                }
                page.Send(UiMessages.FolderPreviewFound(previewId, send));
                lastSent = Environment.TickCount64;
            }

            // Checked on every folder read, not only every find: a folder with one early match and a
            // long empty tail must not hold that match back until the scan ends.
            void MaybeFlush()
            {
                if (Environment.TickCount64 - lastSent >= 150) Flush();
            }

            var result = await FolderBrowser.PreviewAsync(path, found =>
            {
                lock (batch) batch.Add(found);
                MaybeFlush();
            }, mine.Token, onFolder: _ => MaybeFlush());
            Flush();
            page.Send(UiMessages.FolderPreviewDone(previewId, result));
        }
        catch (OperationCanceledException)
        {
            // Superseded or the page closed; the page ignores anything for an old previewId anyway.
        }
        finally
        {
            _previews.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(page.Id, mine));
            mine.Dispose();
        }
    }

    /// <summary>
    /// A page's preview search is abandoned when the page itself disconnects. Never throws: it runs from
    /// <c>UiHub</c>'s connection cleanup, where an exception would stop that page's watches from being
    /// cleared.
    /// </summary>
    public void PageClosed(Guid page)
    {
        _closedPages[page] = Environment.TickCount64;
        PruneClosedPages();

        if (_previews.TryRemove(page, out var preview))
        {
            try
            {
                preview.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The preview finished and disposed its own token between the TryRemove above and here.
            }
        }
    }

    private void PruneClosedPages()
    {
        var cutoff = Environment.TickCount64 - ClosedPageTombstoneMs;
        foreach (var (page, at) in _closedPages)
        {
            if (at < cutoff)
            {
                _closedPages.TryRemove(new KeyValuePair<Guid, long>(page, at));
            }
        }
    }
}
