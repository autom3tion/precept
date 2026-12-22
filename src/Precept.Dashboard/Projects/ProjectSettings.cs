using System.Text.Json;

namespace Precept.Dashboard.Projects;

/// <summary>
/// A project's settings on one environment, every key with every layer: what the settings view shows.
/// </summary>
/// <remarks>
/// <para>
/// Replays the order <c>PreceptSettings.Load</c> applies, without calling it: that binds onto the
/// runner's types and keeps only the answer, where the view needs each layer and keys no type declares.
/// </para>
/// <para>
/// The files are read from the project folder, not from the output folder a run reads: the output
/// may not exist before the first build, and the build copies these same files there.
/// </para>
/// </remarks>
internal static class ProjectSettings
{
    /// <summary>What a hidden value reads as; the same for every value, so its length says nothing.</summary>
    public const string Mask = "••••••";

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <param name="projectFolder">The folder holding the project file and its settings files.</param>
    /// <param name="environment">The environment whose overlay is read.</param>
    /// <param name="schema">The settings the dashboard's Precept knows.</param>
    /// <param name="inherited">The <c>PRECEPT_*</c> variables the dashboard itself holds, which every run it starts inherits.</param>
    /// <param name="overrides">What the dashboard hands this environment's runs, and whether each is from the every-environment set.</param>
    public static SettingsView Build(
        string projectFolder,
        string environment,
        SettingsSchema schema,
        IReadOnlyDictionary<string, string> inherited,
        IReadOnlyList<(StoredVariable Variable, bool ForAll)> overrides)
    {
        List<string> notes = [];
        var baseFile = PreceptSettings.BaseFileName;
        var overlayFile = $"precept.{environment}.json";

        var layerBase = ReadFile(Path.Combine(projectFolder, baseFile), notes);
        var overlayPath = Path.Combine(projectFolder, overlayFile);
        var layerOverlay = ReadFile(overlayPath, notes);

        // The run says the same when it starts, and says nothing for the environment that has none by design.
        if (!File.Exists(overlayPath) && environment != PreceptSettings.DefaultEnvironment)
        {
            notes.Add($"There is no {overlayFile} in the project folder, so a run on {environment} uses {baseFile} alone.");
        }

        var layerInherited = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in inherited)
        {
            if (SettingsSchema.KeyFor(name) is { } key && !string.Equals(name, DashboardAddressFile.PathVariable, StringComparison.OrdinalIgnoreCase))
            {
                layerInherited[key] = value;
            }
        }

        var layerOverride = new Dictionary<string, (StoredVariable Variable, bool ForAll)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in overrides)
        {
            if (SettingsSchema.KeyFor(entry.Variable.Name) is { } key)
            {
                layerOverride[key] = entry;
            }
        }

        // Every key the schema knows and every key any layer sets, spelled as the schema spells it
        // where it can be, otherwise as it was first met.
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, _) in schema.Settings())
        {
            keys.TryAdd(key, key);
        }

        foreach (var key in layerBase.Keys.Concat(layerOverlay.Keys).Concat(layerInherited.Keys).Concat(layerOverride.Keys))
        {
            keys.TryAdd(key, key);
        }

        List<SettingRow> rows = [];
        foreach (var key in keys.Values.Order(StringComparer.OrdinalIgnoreCase))
        {
            var node = schema.Find(key);

            // A section with keys of its own (Web, Reporting:Teams) is a heading, not a row; it is set through its keys.
            if (node is { IsSection: true })
            {
                continue;
            }

            var variable = schema.VariableFor(key);
            layerOverride.TryGetValue(key, out var over);
            var hidden = VariableNames.LooksSecret(key) || over.Variable is { Secret: true };

            string? Shown(string? value) => value is not null && hidden ? Mask : value;

            var value = Value(layerBase, key);
            var overlay = Value(layerOverlay, key);
            var fromInherited = layerInherited.GetValueOrDefault(key);
            var fromOverride = over.Variable?.Value;

            (string? Effective, string? Source) effective =
                fromOverride is not null ? (fromOverride, "override")
                : fromInherited is not null ? (fromInherited, "inherited")
                : overlay is not null ? (overlay, "overlay")
                : value is not null ? (value, "base")
                : node?.Default is { } fallback ? (Unquoted(fallback), "default")
                : (null, null);

            rows.Add(new SettingRow(key, variable)
            {
                Type = node?.Type,
                Choices = node?.Choices,
                Description = node?.Description,
                Known = node is not null,
                Default = node?.Default is { } d ? Unquoted(d) : null,
                Base = Shown(value),
                Overlay = Shown(overlay),
                Inherited = Shown(fromInherited),
                Override = Shown(fromOverride),
                OverrideForAll = over.Variable is not null && over.ForAll,
                Effective = Shown(effective.Effective),
                Source = effective.Source,
                Hidden = hidden,
                CannotOverride = node is { IsCollection: true }
                    ? $"{(node.Type == "array" ? "A list" : "A map")} is set one entry at a time, as {variable}__{(node.Type == "array" ? "0" : "<key>")}."
                    : VariableNames.Problem(variable),
            });
        }

        return new SettingsView(environment, baseFile, overlayFile, rows, notes);
    }

    // A JSON string default reads as its text; every other default (a number, true, a list) as its JSON.
    private static string Unquoted(string json) =>
        json.Length >= 2 && json[0] == '"' ? JsonSerializer.Deserialize<string>(json) ?? json : json;

    private static string? Value(Dictionary<string, string?> layer, string key) =>
        layer.TryGetValue(key, out var value) ? value ?? "null" : null;

    /// <summary>A settings file as configuration keys, nested objects joined with ':' and list entries numbered.</summary>
    private static Dictionary<string, string?> ReadFile(string path, List<string> notes)
    {
        var keys = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
        {
            return keys;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path), Lenient);
            Flatten(document.RootElement, "", keys);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            notes.Add($"{Path.GetFileName(path)} could not be read ({ex.Message}), so its settings are not shown.");
        }

        return keys;
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string?> keys)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    // The file's pointer at its schema is not a setting.
                    if (prefix.Length == 0 && property.Name == "$schema")
                    {
                        continue;
                    }

                    Flatten(property.Value, prefix.Length == 0 ? property.Name : $"{prefix}:{property.Name}", keys);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Flatten(item, $"{prefix}:{index++}", keys);
                }

                break;
            case JsonValueKind.Null:
                keys[prefix] = null;
                break;
            case JsonValueKind.String:
                keys[prefix] = element.GetString();
                break;
            default:
                // true, false and numbers, as the configuration provider writes them.
                keys[prefix] = element.GetRawText();
                break;
        }
    }
}
