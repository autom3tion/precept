using Precept.Dashboard;

namespace Precept.TestPlatform.Dashboard;

/// <summary>The spec's stream modes: what a watch in each mode asks of a source of each kind.</summary>
internal static class LiveViewModes
{
    /// <summary>
    /// <see langword="null"/> when this kind cannot serve this mode. Only Chromium screencasts cheaply
    /// enough for thumbnails; the other engines take a screenshot per frame, which a grid of them
    /// would turn into a constant tax on every running test.
    /// </summary>
    public static PreceptFrameRequest? RequestFor(string mode, string kind) => (mode, kind) switch
    {
        (DashboardStreamMode.Thumb, "chromium") => new PreceptFrameRequest(320, 40, 1),
        (DashboardStreamMode.Thumb, _) => null,
        (DashboardStreamMode.Full, "chromium") => new PreceptFrameRequest(1280, 70, 15),
        (DashboardStreamMode.Full, _) => new PreceptFrameRequest(1280, 70, 2),
        _ => null,
    };
}
