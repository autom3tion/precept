using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

internal static class StaticAssets
{
    // All public: the shell holds no data. The page reads its key from its own address, keeps it,
    // and shows the locked message itself until it has one the dashboard accepts.
    private static readonly (string Route, string Resource, string ContentType)[] Files =
    [
        ("/", "wwwroot/index.html", "text/html; charset=utf-8"),
        ("/app.css", "wwwroot/app.css", "text/css; charset=utf-8"),
        ("/app.js", "wwwroot/app.js", "text/javascript; charset=utf-8"),
        ("/attachments.js", "wwwroot/attachments.js", "text/javascript; charset=utf-8"),
        ("/detail.js", "wwwroot/detail.js", "text/javascript; charset=utf-8"),
        ("/editor.js", "wwwroot/editor.js", "text/javascript; charset=utf-8"),
        ("/folders.js", "wwwroot/folders.js", "text/javascript; charset=utf-8"),
        ("/grid.js", "wwwroot/grid.js", "text/javascript; charset=utf-8"),
        ("/highlight.js", "wwwroot/highlight.js", "text/javascript; charset=utf-8"),
        ("/projects.js", "wwwroot/projects.js", "text/javascript; charset=utf-8"),
        ("/theme.js", "wwwroot/theme.js", "text/javascript; charset=utf-8"),
        ("/ui.js", "wwwroot/ui.js", "text/javascript; charset=utf-8"),
        ("/icon.svg", "wwwroot/icon.svg", "image/svg+xml"),
        ("/icon.png", "wwwroot/icon.png", "image/png"),
        // Browsers request this by default whatever the page declares; serving it avoids a 404 in the console.
        ("/favicon.ico", "wwwroot/icon.png", "image/png"),
    ];

    // The page shows test output, which can contain anything. The policy is the second line of
    // defence behind the page writing text with textContent: no inline script, nothing from elsewhere.
    // A video artifact plays from a blob the page fetched, which media-src has to name, and a trace
    // opens in the trace viewer on the dashboard's second port, the one origin the page may frame.
    private static string ContentSecurityPolicy(int viewerPort) =>
        $"default-src 'self'; img-src 'self' blob: data:; media-src 'self' blob:; frame-src http://127.0.0.1:{viewerPort}; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'";

    /// <summary>Maps the page files. <paramref name="viewerPort"/> is read per request: it is bound after mapping.</summary>
    public static void Map(WebApplication app, Func<int> viewerPort)
    {
        foreach (var (route, resource, contentType) in Files)
        {
            if (Read(resource) is not { } content)
            {
                continue;
            }

            app.MapGet(route, (HttpContext context) => WithHeaders(context, viewerPort(), Results.Bytes(content, contentType)));
        }
    }

    private static IResult WithHeaders(HttpContext context, int viewerPort, IResult result)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy(viewerPort);
        context.Response.Headers.XContentTypeOptions = "nosniff";

        // The page is opened with its key in the address, for the moment before it takes it out;
        // nothing it loads may carry that address along in a Referer.
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        return result;
    }

    private static byte[]? Read(string resource)
    {
        using var stream = typeof(StaticAssets).Assembly.GetManifestResourceStream(resource);
        if (stream is null)
        {
            return null;
        }

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
