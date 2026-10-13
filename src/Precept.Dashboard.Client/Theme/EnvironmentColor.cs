namespace Precept.Dashboard.Client.Theme;

/// <summary>
/// Which of the palette's colours an environment takes. The colour means nothing — there is no
/// "production is red" — it only makes the same name look the same on every card, button and run,
/// so a reader notices when the target is not the one they expected.
/// </summary>
internal static class EnvironmentColor
{
    /// <summary>How many colours app.css defines, as <c>env-0</c> to <c>env-7</c>.</summary>
    public const int Slots = 8;

    /// <summary>
    /// FNV-1a over the lower-cased name. Not <see cref="string.GetHashCode()"/>: that is seeded per
    /// process, so the colour would change on every reload.
    /// </summary>
    public static int SlotOf(string name)
    {
        var hash = 2166136261;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(name.ToLowerInvariant()))
        {
            hash = unchecked((hash ^ b) * 16777619);
        }

        return (int)(hash % Slots);
    }

    public static string CssClass(string name) => $"env-{SlotOf(name)}";
}
