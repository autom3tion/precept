using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;

namespace Precept.Dashboard;

/// <summary>
/// Playwright's trace viewer, served on a port of its own, and the tokens that hand it a trace.
/// </summary>
/// <remarks>
/// The viewer renders the tested application's page snapshots in frames on its own origin, unsandboxed,
/// relying on stripping their scripts. On the dashboard's origin anything that slipped through could read
/// the page key out of localStorage; a second port is a second origin with nothing in it to read, yet the
/// same site, so a browser that blocks third-party storage still lets the viewer run its service worker.
/// </remarks>
internal sealed class TraceViewer(TimeProvider time)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    private const string ResourcePrefix = "traceviewer/";

    private static readonly FrozenDictionary<string, (byte[] Content, string ContentType)> Files = Load();

    private readonly ConcurrentDictionary<string, (string Path, DateTimeOffset Expires)> _tokens = new(StringComparer.Ordinal);

    /// <summary>A token naming <paramref name="path"/>, which the caller has already checked is servable.</summary>
    public string Issue(string path)
    {
        var now = time.GetUtcNow();
        foreach (var (stale, entry) in _tokens)
        {
            if (entry.Expires <= now)
            {
                _tokens.TryRemove(stale, out _);
            }
        }

        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        _tokens[token] = (path, now + TokenLifetime);
        return token;
    }

    /// <summary>Everything the viewer port answers. No route of the dashboard's own is reachable from here.</summary>
    public async Task HandleAsync(HttpContext context, int dashboardPort)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";

        // Nothing stricter: the viewer needs inline styles, blobs and frames of its own. What matters is
        // that no page but the dashboard can frame it.
        headers.ContentSecurityPolicy = $"frame-ancestors http://127.0.0.1:{dashboardPort} http://localhost:{dashboardPort}";

        var path = context.Request.Path.Value ?? "/";
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        IResult result;
        if (path == "/ping")
        {
            // The viewer fetches this every ten seconds to keep its service worker alive.
            result = Results.NoContent();
        }
        else if (path.StartsWith("/t/", StringComparison.Ordinal))
        {
            headers.CacheControl = "no-store";
            result = _tokens.TryGetValue(path["/t/".Length..], out var entry) && entry.Expires > time.GetUtcNow() && File.Exists(entry.Path)
                ? Results.File(entry.Path, "application/zip", enableRangeProcessing: true)
                : Results.NotFound();
        }
        else if (Files.TryGetValue(path == "/" ? "index.html" : path.TrimStart('/'), out var file))
        {
            result = Results.Bytes(file.Content, file.ContentType);
        }
        else
        {
            result = Results.NotFound();
        }

        await result.ExecuteAsync(context).ConfigureAwait(false);
    }

    private static FrozenDictionary<string, (byte[] Content, string ContentType)> Load()
    {
        var assembly = typeof(TraceViewer).Assembly;
        var types = new FileExtensionContentTypeProvider();
        var files = new Dictionary<string, (byte[], string)>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames())
        {
            // The names come from %(RecursiveDir), which is written with the build machine's separator.
            var normalized = name.Replace('\\', '/');
            if (!normalized.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(name)!;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var relative = normalized[ResourcePrefix.Length..];
            files[relative] = (memory.ToArray(), types.TryGetContentType(relative, out var type) ? type : "application/octet-stream");
        }

        return files.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
