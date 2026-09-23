namespace Precept.Dashboard;

/// <summary>How closely a session is being watched. The rates and sizes behind each live in the runner.</summary>
internal static class DashboardStreamMode
{
    public const string Thumb = "thumb";

    public const string Full = "full";

    public static bool IsKnown(string? mode) => mode is Thumb or Full;
}
