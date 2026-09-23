using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

internal static class StaticAssets
{
    // "/" is not in here: it needs the key exchange and the locked/unlocked choice below, not a
    // fixed file. The stylesheet and the scripts stay public - they hold no data.
    private static readonly (string Route, string Resource, string ContentType)[] Files =
    [
        ("/app.css", "wwwroot/app.css", "text/css; charset=utf-8"),
        ("/app.js", "wwwroot/app.js", "text/javascript; charset=utf-8"),
        ("/projects.js", "wwwroot/projects.js", "text/javascript; charset=utf-8"),
    ];

    // The page shows test output, which can contain anything. The policy is the second line of
    // defence behind the page writing text with textContent: no inline script, nothing from elsewhere.
    private const string ContentSecurityPolicy =
        "default-src 'self'; img-src 'self' blob: data:; connect-src 'self' ws://127.0.0.1:* ws://localhost:*; frame-ancestors 'none'";

    public static void Map(WebApplication app, string key)
    {
        foreach (var (route, resource, contentType) in Files)
        {
            if (Read(resource) is not { } content)
            {
                continue;
            }

            app.MapGet(route, (HttpContext context) => WithHeaders(context, Results.Bytes(content, contentType)));
        }

        var index = Read("wwwroot/index.html");
        var locked = Read("wwwroot/locked.html");

        app.MapGet("/", (HttpContext context) =>
        {
            if (PageKey.Exchange(context, key) is { } redirect)
            {
                return redirect;
            }

            if (PageKey.Allows(context, key) && index is not null)
            {
                return WithHeaders(context, Results.Bytes(index, "text/html; charset=utf-8"));
            }

            return locked is null
                ? Results.NotFound()
                : WithHeaders(context, Results.Bytes(locked, "text/html; charset=utf-8"));
        });
    }

    private static IResult WithHeaders(HttpContext context, IResult result)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
        context.Response.Headers.XContentTypeOptions = "nosniff";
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
