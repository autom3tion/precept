using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;

namespace Precept.Dashboard;

/// <summary>
/// Playwright's trace viewer, served on a port of its own, and the tokens that hand it a trace.
/// </summary>
/// <remarks>
/// <para>
/// The viewer renders the tested application's page snapshots in frames on its own origin, unsandboxed,
/// relying on stripping their scripts. On the dashboard's origin anything that slipped through could read
/// the page key out of localStorage; a second port is a second origin with nothing in it to read.
/// </para>
/// <para>
/// A viewer refuses a trace written by a newer Playwright ("created by a newer version of Playwright and
/// is not supported by this version of the viewer"), and the copy built into the tool is whatever
/// Playwright the tool was built against - which is not the project's once the project moves on, or once
/// the tool installed on the machine is older than the project's Precept. So a trace is opened in the
/// viewer of the app that recorded it: Playwright copies its driver, viewer included, into every build
/// output as <c>.playwright</c>, beside the <c>PreceptRuns</c> folder the run's record is in. The built-in
/// copy is only the fallback, for a trace with no app folder above it.
/// </para>
/// <para>
/// Each viewer lives under <c>/v/&lt;id&gt;/</c>, never at the root: the viewer registers its service
/// worker relative to its page, and a worker scoped to <c>/</c> would control every other viewer's page,
/// which would then talk to a worker of the wrong version.
/// </para>
/// </remarks>
internal sealed class TraceViewer(TimeProvider time)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    /// <summary>The id of the viewer built into the tool. A viewer found on disk has sixteen hex characters.</summary>
    public const string BuiltInId = "builtin";

    /// <summary>Where Playwright puts its viewer under a build output.</summary>
    public static readonly string AppViewerFolder = Path.Combine(".playwright", "package", "lib", "vite", "traceViewer");

    private const string ResourcePrefix = "traceviewer/";

    // Before Files: static fields initialize in the order they are written, and Load reads this one.
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private static readonly FrozenDictionary<string, (byte[] Content, string ContentType)> Files = Load();

    private readonly ConcurrentDictionary<string, (string Path, DateTimeOffset Expires)> _tokens = new(StringComparer.Ordinal);

    // Viewer id -> file listing (path relative to the viewer, with '/') -> file on disk.
    private readonly ConcurrentDictionary<string, FrozenDictionary<string, string>> _appViewers = new(StringComparer.Ordinal);

    /// <summary>
    /// The viewer-port address - path and query - that opens <paramref name="path"/>, which the caller
    /// has already checked is servable, in the viewer of the app that recorded it.
    /// </summary>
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
        return $"/v/{ViewerFor(path)}/index.html?trace=/t/{token}";
    }

    /// <summary>
    /// The Playwright viewer of the app <paramref name="tracePath"/> was recorded under: the nearest
    /// folder above it holding one, looking no further up than the folder that holds the app's
    /// <c>PreceptRuns</c>. Null when there is none, or when it is reached through a link.
    /// </summary>
    internal static string? FindAppViewer(string tracePath)
    {
        try
        {
            for (var dir = Path.GetDirectoryName(tracePath); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                var candidate = Path.Combine(dir, AppViewerFolder);
                if (File.Exists(Path.Combine(candidate, "index.html")) && File.Exists(Path.Combine(candidate, "sw.bundle.js")))
                {
                    // The trace was judged by where it really is; a linked .playwright could put anything here.
                    return RealPaths.IsReallyInside(candidate, dir) ? candidate : null;
                }

                // The app's own folder, and above it is not the app's any more.
                if (Directory.Exists(Path.Combine(dir, RunRecord.FolderName)))
                {
                    return null;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }

        return null;
    }

    /// <summary>Everything the viewer port answers. No route of the dashboard's own is reachable from here.</summary>
    public async Task HandleAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";

        // Nothing stricter: the viewer needs inline styles, blobs and frames of its own. It is opened as a
        // page of its own - WebKit cannot run it framed - so no page may frame it.
        headers.ContentSecurityPolicy = "frame-ancestors 'none'";

        var path = context.Request.Path.Value ?? "/";
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        IResult result;
        if (path.StartsWith("/t/", StringComparison.Ordinal))
        {
            headers.CacheControl = "no-store";
            result = _tokens.TryGetValue(path["/t/".Length..], out var entry) && entry.Expires > time.GetUtcNow() && File.Exists(entry.Path)
                ? Results.File(entry.Path, "application/zip", enableRangeProcessing: true)
                : Results.NotFound();
        }
        else if (path.StartsWith("/v/", StringComparison.Ordinal) && path.IndexOf('/', "/v/".Length) is var slash and > 0)
        {
            result = ViewerFile(path["/v/".Length..slash], path[(slash + 1)..]);
        }
        else
        {
            result = Results.NotFound();
        }

        await result.ExecuteAsync(context).ConfigureAwait(false);
    }

    private IResult ViewerFile(string id, string relative)
    {
        if (relative == "ping")
        {
            // The viewer fetches this every ten seconds, relative to its page, to keep its service worker alive.
            return Results.NoContent();
        }

        if (relative.Length == 0)
        {
            relative = "index.html";
        }

        if (id == BuiltInId)
        {
            return Files.TryGetValue(relative, out var file) ? Results.Bytes(file.Content, file.ContentType) : Results.NotFound();
        }

        // Only a file listed when the viewer was found, and only while it is still a plain file: the
        // request path is a key, never joined onto a folder, so ".." has nothing to climb.
        return _appViewers.TryGetValue(id, out var listing)
            && listing.TryGetValue(relative, out var onDisk)
            && File.Exists(onDisk)
            && new FileInfo(onDisk).LinkTarget is null
                ? Results.File(onDisk, ContentTypeOf(relative))
                : Results.NotFound();
    }

    private string ViewerFor(string tracePath)
    {
        if (FindAppViewer(tracePath) is not { } folder || RealPaths.Resolve(folder) is not { } root)
        {
            return BuiltInId;
        }

        try
        {
            // Listed afresh on every trace, not cached: a rebuild against another Playwright replaces the
            // viewer's files, and their names carry content hashes.
            var listing = new Dictionary<string, string>(StringComparer.Ordinal);
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var file in Directory.EnumerateFiles(root, "*", options))
            {
                listing[Path.GetRelativePath(root, file).Replace('\\', '/')] = file;
            }

            if (!listing.ContainsKey("index.html") || !listing.ContainsKey("sw.bundle.js"))
            {
                return BuiltInId;
            }

            var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..16];
            _appViewers[id] = listing.ToFrozenDictionary(StringComparer.Ordinal);
            return id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BuiltInId;
        }
    }

    private static string ContentTypeOf(string relative) =>
        ContentTypes.TryGetContentType(relative, out var type) ? type : "application/octet-stream";

    private static FrozenDictionary<string, (byte[] Content, string ContentType)> Load()
    {
        var assembly = typeof(TraceViewer).Assembly;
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
            files[relative] = (memory.ToArray(), ContentTypeOf(relative));
        }

        return files.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
