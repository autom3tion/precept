using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

/// <summary>
/// The key that lets a browser drive the dashboard. The dashboard builds and runs code as its user,
/// and loopback is reachable by every account on the machine; only the user can read the file the
/// key is in, so only the user's browser can present it.
/// </summary>
/// <remarks>
/// Never a cookie. Cookies ignore the port, so one set by the dashboard would be sent to every other
/// service on 127.0.0.1 as well, and SameSite treats all of those ports as one site. The page keeps
/// the key in localStorage, which is scoped to the origin, port included, and presents it itself.
/// </remarks>
internal static class PageKey
{
    /// <summary>How the page presents the key on an ordinary request.</summary>
    public const string Header = "X-Precept-Key";

    /// <summary>
    /// How the page presents the key on its socket. A browser cannot set a header on a WebSocket
    /// handshake, so the socket carries it in its address; the request goes only to this dashboard,
    /// and nothing here logs addresses.
    /// </summary>
    public const string QueryName = "key";

    public static bool Allows(HttpContext context, string key) => Matches(Presented(context), key);

    /// <summary>Compared in constant time, so the time a refusal takes says nothing about how close a guess was.</summary>
    public static bool Matches(string? presented, string key) =>
        !string.IsNullOrEmpty(presented) &&
        !string.IsNullOrEmpty(key) &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(key));

    private static string? Presented(HttpContext context)
    {
        if (context.Request.Headers[Header].ToString() is { Length: > 0 } header)
        {
            return header;
        }

        // Only the page socket may carry the key in its address: anywhere else it would end up in
        // the browser's history. Endpoint routing folds "/ui/" onto "/ui", so the trailing slash is
        // folded here too, or the check would be stricter than the route it guards.
        var path = context.Request.Path.Value ?? "";
        return string.Equals(path.TrimEnd('/'), "/ui", StringComparison.OrdinalIgnoreCase)
            ? context.Request.Query[QueryName].ToString()
            : null;
    }
}
