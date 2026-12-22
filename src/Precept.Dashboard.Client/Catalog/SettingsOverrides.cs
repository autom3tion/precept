using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

/// <summary>
/// The settings view's rules, apart from the component: which rows it lists, and the set an override
/// saves. An override is a variable in the environment's own set, so setting one replaces that whole
/// set with the variable added: every other variable is sent back as it is, a secret with no value
/// so the dashboard keeps the one it holds.
/// </summary>
internal static class SettingsOverrides
{
    /// <summary>Whether a row is shown: one some layer sets, unless every setting is asked for, matching the filter.</summary>
    public static bool Shows(SettingRow row, string filter, bool everySetting)
    {
        if (!everySetting && row.Base is null && row.Overlay is null && row.Inherited is null && row.Override is null)
        {
            return false;
        }

        filter = filter.Trim();
        return filter.Length == 0
               || row.Key.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || row.Variable.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || (!row.Hidden && row.Effective?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true);
    }

    /// <summary>The set with <paramref name="variable"/> set to <paramref name="value"/>, replacing one of the same name in any case.</summary>
    public static IReadOnlyList<VariableEdit> With(IReadOnlyList<VariableView> set, string variable, string value, bool secret) =>
        [.. Kept(set).Where(edit => !Same(edit.Name, variable)), new VariableEdit(variable, value, secret)];

    /// <summary>The set without <paramref name="variable"/>.</summary>
    public static IReadOnlyList<VariableEdit> Without(IReadOnlyList<VariableView> set, string variable) =>
        [.. Kept(set).Where(edit => !Same(edit.Name, variable))];

    /// <summary>The values an override editor offers to pick from, or null when it is typed.</summary>
    public static IReadOnlyList<string>? Choices(SettingRow row) =>
        row.Type == "boolean" ? ["true", "false"] : row.Choices;

    private static IEnumerable<VariableEdit> Kept(IReadOnlyList<VariableView> set) =>
        set.Select(v => new VariableEdit(v.Name, v.Secret ? null : v.Value, v.Secret) { Origin = v.Origin });

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
