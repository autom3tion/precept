namespace Precept.Dashboard.Client.Theme;

/// <summary>
/// Which of the palette's colours an environment takes. The colour means nothing — there is no
/// "production is red" — it makes a name look the same wherever it is shown, and no two of one
/// project's environments look alike, so a reader notices when the target is not the one they expected.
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

    /// <summary>
    /// The colour an environment takes among the ones its project offers. The name's own colour
    /// where it can: but two names can hash to one colour (dev and prod do), and a project's two
    /// targets looking alike is exactly what the colour is there to prevent. So the project's
    /// environments are taken in the order the dashboard lists them, and one whose colour an earlier
    /// one already has moves to the next colour that is free. A name the project does not offer —
    /// an old run's — keeps its own.
    /// </summary>
    public static int SlotOf(string name, IReadOnlyList<string> among)
    {
        var taken = new bool[Slots];
        for (var i = 0; i < among.Count; i++)
        {
            var slot = SlotOf(among[i]);

            // With more environments than colours the palette starts over: every colour is free again.
            if (i > 0 && i % Slots == 0)
            {
                Array.Clear(taken);
            }

            while (taken[slot])
            {
                slot = (slot + 1) % Slots;
            }

            taken[slot] = true;
            if (string.Equals(among[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return slot;
            }
        }

        return SlotOf(name);
    }

    public static string CssClass(string name, IReadOnlyList<string>? among = null) =>
        $"env-{(among is null ? SlotOf(name) : SlotOf(name, among))}";
}
