using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Precept.Dashboard;

/// <summary>
/// The key that lets a browser drive the dashboard. The dashboard builds and runs code as its user,
/// and loopback is reachable by every account on the machine; only the user can read the file the
/// key is in, so only the user's browser can present it.
/// </summary>
internal static class PageKey
{
    public const string CookieName = "precept_dashboard";

    public static bool Allows(HttpContext context, string key) =>
        context.Request.Cookies.TryGetValue(CookieName, out var presented) &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented ?? ""), Encoding.UTF8.GetBytes(key));

    /// <summary>
    /// The link <c>precept-dashboard</c> opens carries the key once; it becomes a cookie, and the
    /// browser is sent back to an address without it, so the key is not left in history or on screen.
    /// </summary>
    public static IResult? Exchange(HttpContext context, string key)
    {
        if (context.Request.Query["key"].ToString() is not { Length: > 0 } presented ||
            !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(key)))
        {
            return null;
        }

        context.Response.Cookies.Append(CookieName, key, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Secure = false,
        });

        return Results.Redirect("/");
    }
}
