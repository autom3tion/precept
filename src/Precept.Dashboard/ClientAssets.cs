using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

/// <summary>
/// The Blazor page (<c>Precept.Dashboard.Client</c>), served at <c>/next/</c> beside the JavaScript
/// page while it is being built. Every file is embedded at build time, like the JavaScript page's.
/// </summary>
internal static class ClientAssets
{
    public const string Prefix = "/next/";

    // The JavaScript page's policy, plus 'wasm-unsafe-eval': .NET runs as WebAssembly, and a policy
    // without it stops the runtime from compiling. It allows compiling WebAssembly and nothing else —
    // no eval, no inline script.
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; img-src 'self' blob: data:; media-src 'self' blob:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'";

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json",
        // WebAssembly.instantiateStreaming refuses any other type.
        [".wasm"] = "application/wasm",
        [".dat"] = "application/octet-stream",
    };

    // Path under /next/ -> the file. Case-insensitive, like DashboardServer.PublicPaths, so the check
    // that lets a path through and the lookup that serves it can never disagree.
    private static readonly Lazy<Dictionary<string, (byte[] Content, string ContentType)>> Files = new(Load);

    /// <summary>
    /// True for a path the page shell answers without the key: exactly the embedded files, and the
    /// bare prefix. Like the JavaScript page's, they hold no data.
    /// </summary>
    public static bool IsPublic(string path) =>
        path.Equals(Prefix.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) ||
        path.Equals(Prefix, StringComparison.OrdinalIgnoreCase) ||
        (path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && Files.Value.ContainsKey(path[Prefix.Length..]));

    public static void Map(WebApplication app)
    {
        app.MapGet(Prefix + "{**path}", (HttpContext context, string? path) =>
        {
            // The page's <base href> is /next/, so it only works with the slash. Endpoint routing
            // folds /next/ onto /next as well, which is why this is decided here and not by a route.
            if (!context.Request.Path.Value!.EndsWith('/') && string.IsNullOrEmpty(path))
            {
                return Results.Redirect(Prefix);
            }

            if (!Files.Value.TryGetValue(string.IsNullOrEmpty(path) ? "index.html" : path, out var file))
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            return Results.Bytes(file.Content, file.ContentType);
        });
    }

    private static Dictionary<string, (byte[] Content, string ContentType)> Load()
    {
        var files = new Dictionary<string, (byte[], string)>(StringComparer.OrdinalIgnoreCase);
        var assembly = typeof(ClientAssets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            // MSBuild's RecursiveDir keeps the build machine's separator.
            var normalized = name.Replace('\\', '/');
            if (!normalized.StartsWith("next/", StringComparison.Ordinal))
            {
                continue;
            }

            using var stream = assembly.GetManifestResourceStream(name)!;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var path = normalized["next/".Length..];
            var type = ContentTypes.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream");
            files[path] = (memory.ToArray(), type);
        }

        return files;
    }
}
