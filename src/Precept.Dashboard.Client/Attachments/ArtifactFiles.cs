using System.Text.Json;
using Precept.Dashboard.Client.Browser;
using Precept.Dashboard.Client.Connection;
using Precept.Dashboard.Client.Feedback;

namespace Precept.Dashboard.Client.Attachments;

/// <summary>
/// Fetches the files a test attached, which the dashboard serves only for paths a run reported
/// (<c>/api/artifact</c>) and only behind the page key. A file arrives as a <c>blob:</c> URL the page
/// shows it from; a failure is said in a toast, once, by the method that failed.
/// </summary>
internal sealed class ArtifactFiles(BrowserPage browser, PageKey key, HttpClient http, Toasts toasts)
{
    public const int TextLimit = 1024 * 1024;

    // Thumbnails outlive a redraw of the panel; past this many the oldest are let go.
    private const int MaxThumbnails = 120;

    private readonly Dictionary<(string Run, string Path), Task<string?>> _thumbnails = [];
    private readonly Queue<(string Run, string Path)> _thumbnailOrder = new();
    private readonly MissingFiles _missing = new();

    /// <summary>Whether the dashboard has already said it has no such file for this run.</summary>
    public bool IsMissing(string run, string path) => _missing.Contains(run, path);

    /// <summary>An image's thumbnail, fetched once and kept. Null, quietly, when it cannot be had.</summary>
    public Task<string?> ThumbnailAsync(string run, string path)
    {
        if (!_thumbnails.TryGetValue((run, path), out var url))
        {
            url = FetchUrlAsync(run, path, quiet: true);
            _thumbnails.Add((run, path), url);
            _thumbnailOrder.Enqueue((run, path));
            if (_thumbnailOrder.Count > MaxThumbnails)
            {
                var oldest = _thumbnailOrder.Dequeue();
                _ = RevokeWhenReadyAsync(_thumbnails[oldest]);
                _thumbnails.Remove(oldest);
            }
        }

        return url;
    }

    /// <summary>The file as a <c>blob:</c> URL, which the caller revokes when it is done showing it.</summary>
    public async Task<string?> FetchUrlAsync(string run, string path, bool quiet = false)
    {
        var fetched = await browser.FetchArtifactUrlAsync(key.Current ?? "", run, path);
        if (fetched.Url is null)
        {
            _missing.Note(run, path, fetched.Status);
            Say(fetched.Status, quiet);
        }

        return fetched.Url;
    }

    /// <summary>The first <see cref="TextLimit"/> characters of a text file, and the file's size.</summary>
    public async Task<FetchedText?> FetchTextAsync(string run, string path)
    {
        var fetched = await browser.FetchArtifactTextAsync(key.Current ?? "", run, path, TextLimit);
        if (fetched.Text is null)
        {
            _missing.Note(run, path, fetched.Status);
            Say(fetched.Status, quiet: false);
            return null;
        }

        return fetched;
    }

    /// <summary>
    /// Opens a trace in Playwright's viewer, which runs on the dashboard's second port and fetches the
    /// trace itself by a one-hour token. Call it straight from the click, before any await: the tab is
    /// opened first, while the browser still counts it as the reader's doing.
    /// </summary>
    public async Task OpenTraceAsync(string run, string path)
    {
        var tab = browser.OpenPendingTab();
        var url = await TraceUrlAsync(run, path);
        if (url is null)
        {
            browser.ClosePendingTab(tab);
            return;
        }

        browser.SendPendingTab(tab, url);
    }

    public void Revoke(string url) => browser.RevokeUrl(url);

    private async Task<string?> TraceUrlAsync(string run, string path)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"/api/trace?run={Uri.EscapeDataString(run)}&path={Uri.EscapeDataString(path)}");
        request.Headers.Add("X-Precept-Key", key.Current);
        try
        {
            using var response = await http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                _missing.Note(run, path, (int)response.StatusCode);
                Say((int)response.StatusCode, quiet: false);
                return null;
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return json.RootElement.TryGetProperty("url", out var url) ? url.GetString() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            Say(0, quiet: false);
            return null;
        }
    }

    private void Say(int status, bool quiet)
    {
        if (quiet)
        {
            return;
        }

        toasts.Show(
            status switch
            {
                0 => "The dashboard could not be reached.",
                404 => "This file is no longer on disk.",
                _ => $"The file could not be read ({status}).",
            },
            ToastKind.Error);
    }

    private async Task RevokeWhenReadyAsync(Task<string?> url)
    {
        if (await url is { } ready)
        {
            browser.RevokeUrl(ready);
        }
    }
}

/// <summary>
/// The files the dashboard answered 404 for. A past run's screenshots and traces stay where the run
/// wrote them, and a clean build takes them: the tile then says so instead of offering to open nothing.
/// </summary>
internal sealed class MissingFiles
{
    private readonly HashSet<(string Run, string Path)> _missing = [];

    public bool Contains(string run, string path) => _missing.Contains((run, path));

    public void Note(string run, string path, int status)
    {
        if (status == 404)
        {
            _missing.Add((run, path));
        }
    }
}
