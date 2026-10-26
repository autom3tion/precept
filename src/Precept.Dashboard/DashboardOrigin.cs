namespace Precept.Dashboard;

internal static class DashboardOrigin
{
    /// <summary>
    /// Whether a page socket comes from the dashboard's own page. A request with no Origin is not a
    /// browser, and only browsers can be tricked into connecting by another site.
    /// </summary>
    public static bool IsOwn(string? origin, int port) =>
        string.IsNullOrEmpty(origin)
        || origin == $"http://127.0.0.1:{port}"
        || origin == $"http://localhost:{port}";
}
