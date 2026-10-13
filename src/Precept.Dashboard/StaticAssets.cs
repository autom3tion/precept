using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

/// <summary>
/// The page: what <c>Precept.Dashboard.Client</c> publishes, and the logo, every file embedded at
/// build time so the tool is one assembly and cannot serve a stale page from disk.
/// </summary>
/// <remarks>
/// All public: the shell holds no data. The page reads its key from its own address, keeps it, and
/// shows the locked message itself until it has one the dashboard accepts.
/// </remarks>
internal static class StaticAssets
{
    // The page shows test output, which can contain anything. The policy is the second line of
    // defence behind Razor writing every value as text: no inline script, nothing from elsewhere.
    // 'wasm-unsafe-eval' is there because .NET runs as WebAssembly, and a policy without it stops the
    // runtime from compiling; it allows compiling WebAssembly and nothing else - no eval, no inline
    // script. Inline styles are allowed because MudBlazor cannot run without them: its theme is a
    // <style> element and its components set style attributes, which no nonce covers. A style can
    // only be injected by injecting markup, which is what the first line of defence prevents, and
    // script-src is no looser for it. A video artifact plays from a blob the page fetched, which
    // media-src has to name. A trace opens in a tab of its own, so the page frames nothing.
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'";

    private const string ResourcePrefix = "wwwroot/";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        // WebAssembly.instantiateStreaming refuses any other type.
        [".wasm"] = "application/wasm",
        [".dat"] = "application/octet-stream",
    };

    // Route -> the file. Case-insensitive, like DashboardServer.PublicPaths, so the check that lets a
    // path through and the route that serves it can never disagree.
    private static readonly Lazy<Dictionary<string, (byte[] Content, string ContentType)>> Files = new(Load);

    /// <summary>True for a path the page answers without the key: exactly the embedded files.</summary>
    public static bool IsPublic(string path) => Files.Value.ContainsKey(path);

    public static void Map(WebApplication app)
    {
        // A route per file rather than a catch-all, so a path that is not a file falls through to the
        // key check and a 404 like any other unknown route.
        foreach (var (route, (content, contentType)) in Files.Value)
        {
            app.MapGet(route, (HttpContext context) => WithHeaders(context, Results.Bytes(content, contentType)));
        }
    }

    private static IResult WithHeaders(HttpContext context, IResult result)
    {
        // The dashboard listens on a free port by default, and a browser caches by origin, port
        // included: a cached copy would rarely be found again, and a stale page never should be.
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
        context.Response.Headers.XContentTypeOptions = "nosniff";

        // The page is opened with its key in the address, for the moment before it takes it out;
        // nothing it loads may carry that address along in a Referer.
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        return result;
    }

    private static Dictionary<string, (byte[] Content, string ContentType)> Load()
    {
        var files = new Dictionary<string, (byte[], string)>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(StaticAssets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            // MSBuild's RecursiveDir keeps the build machine's separator.
            var normalized = name.Replace('\\', '/');
            if (!normalized.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(name)!;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var path = normalized[ResourcePrefix.Length..];
            var file = (memory.ToArray(), ContentTypes.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream"));
            files["/" + path] = file;
            if (path == "index.html")
            {
                files["/"] = file;
            }
        }

        // Browsers request this by default whatever the page declares; serving it avoids a 404 in the console.
        if (files.TryGetValue("/icon.png", out var icon))
        {
            files["/favicon.ico"] = icon;
        }

        return files;
    }
}
