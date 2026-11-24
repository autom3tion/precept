using System.Globalization;
using System.Text.Json;

namespace Precept.Dashboard.Projects;

/// <summary>One key the schema describes: a setting, or a section holding settings.</summary>
internal sealed class SchemaNode
{
    public Dictionary<string, SchemaNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The key's own spelling, such as <c>Headless</c>.</summary>
    public string Name { get; init; } = "";

    /// <summary><c>boolean</c>, <c>integer</c>, <c>string</c>, <c>object</c> or <c>array</c>; null for the root.</summary>
    public string? Type { get; init; }

    public bool Nullable { get; init; }

    public IReadOnlyList<string>? Choices { get; init; }

    /// <summary>The default as JSON text, or null when the schema states none.</summary>
    public string? Default { get; init; }

    public string? Description { get; init; }

    /// <summary>A section of named settings, as opposed to a map or list whose entries a project names.</summary>
    public bool IsSection => Children.Count > 0;

    /// <summary>A map or list: set one entry at a time, never as a whole.</summary>
    public bool IsCollection => !IsSection && Type is "object" or "array";
}

/// <summary>
/// The settings of <c>precept.json</c> as the dashboard's own build knows them, read from the schema
/// <c>eng/schema.sh</c> generates out of the settings types. A project on another Precept may have
/// settings this does not list; those are still shown, from the files, with nothing known about them.
/// </summary>
internal sealed class SettingsSchema
{
    public const string ResourceName = "precept.schema.json";

    private static readonly Lazy<SettingsSchema> Embedded = new(() =>
    {
        using var stream = typeof(SettingsSchema).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"The dashboard was built without {ResourceName}.");
        using var document = JsonDocument.Parse(stream);
        return new SettingsSchema(document.RootElement);
    });

    public static SettingsSchema Default => Embedded.Value;

    public SettingsSchema(JsonElement schema)
    {
        Root = Read("", schema, isRoot: true);
    }

    public SchemaNode Root { get; }

    /// <summary>Every setting, in the schema's order, with its full key such as <c>Web:Headless</c>.</summary>
    public IEnumerable<(string Key, SchemaNode Node)> Settings() => Walk(Root, "");

    /// <summary>The node a key names, or null when the schema does not know it.</summary>
    public SchemaNode? Find(string key)
    {
        var node = Root;
        foreach (var segment in key.Split(':'))
        {
            if (!node.Children.TryGetValue(segment, out var child))
            {
                return null;
            }

            node = child;
        }

        return node;
    }

    /// <summary>
    /// The variable that sets <paramref name="key"/>. A segment the schema names is written in capitals,
    /// as the reference spells it; one a project names, such as a dictionary entry, is kept as written,
    /// because the binder takes a dictionary's key from the variable's spelling.
    /// </summary>
    public string VariableFor(string key)
    {
        var node = Root;
        var segments = new List<string>();
        foreach (var segment in key.Split(':'))
        {
            if (node is not null && node.Children.TryGetValue(segment, out var child))
            {
                segments.Add(segment.ToUpperInvariant());
                node = child;
            }
            else
            {
                segments.Add(segment);
                node = null;
            }
        }

        return "PRECEPT_" + string.Join("__", segments);
    }

    /// <summary>The settings key a <c>PRECEPT_</c> variable sets, or null for any other variable.</summary>
    public static string? KeyFor(string variable) =>
        variable.Length > "PRECEPT_".Length && variable.StartsWith("PRECEPT_", StringComparison.OrdinalIgnoreCase)
            ? variable["PRECEPT_".Length..].Replace("__", ":", StringComparison.Ordinal)
            : null;

    /// <summary>
    /// Null when the binder will take <paramref name="value"/> for the setting <paramref name="variable"/>
    /// sets, or why it will not. A value the binder refuses stops the run before its first test, with an
    /// exception that names the key but not where the value came from; refusing it here says so at once.
    /// </summary>
    public string? ValueProblem(string variable, string value)
    {
        if (KeyFor(variable) is not { } key || Find(key) is not { IsSection: false, IsCollection: false } node)
        {
            return null;
        }

        if (value.Length == 0 && node.Nullable)
        {
            return null;
        }

        return node.Type switch
        {
            "boolean" when !bool.TryParse(value, out _) =>
                $"{variable} is a boolean, so its value must be true or false. A run given '{value}' stops before its first test.",
            "integer" when !long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) =>
                $"{variable} is a whole number. A run given '{value}' stops before its first test.",
            "string" when node.Choices is { } choices && !choices.Contains(value, StringComparer.OrdinalIgnoreCase) =>
                $"{variable} is one of {string.Join(", ", choices)}. A run given '{value}' stops before its first test.",
            _ => null,
        };
    }

    private static IEnumerable<(string Key, SchemaNode Node)> Walk(SchemaNode node, string prefix)
    {
        foreach (var child in node.Children.Values)
        {
            var key = prefix.Length == 0 ? child.Name : $"{prefix}:{child.Name}";
            if (child.IsSection)
            {
                foreach (var nested in Walk(child, key))
                {
                    yield return nested;
                }
            }
            else
            {
                yield return (key, child);
            }
        }
    }

    private static SchemaNode Read(string name, JsonElement element, bool isRoot = false)
    {
        string? type = null;
        var nullable = false;
        if (element.TryGetProperty("type", out var declared))
        {
            if (declared.ValueKind == JsonValueKind.Array)
            {
                var types = declared.EnumerateArray().Select(t => t.GetString()).ToList();
                nullable = types.Contains("null");
                type = types.FirstOrDefault(t => t != "null");
            }
            else
            {
                type = declared.GetString();
            }
        }

        var node = new SchemaNode
        {
            Name = name,
            Type = isRoot ? null : type,
            Nullable = nullable,
            Choices = element.TryGetProperty("enum", out var choices) ? [.. choices.EnumerateArray().Select(c => c.ToString())] : null,
            Default = element.TryGetProperty("default", out var value) ? value.GetRawText() : null,
            Description = element.TryGetProperty("description", out var description) ? description.GetString() : null,
        };

        if (element.TryGetProperty("properties", out var properties))
        {
            foreach (var property in properties.EnumerateObject())
            {
                // The file's own pointer at the schema, not a setting.
                if (isRoot && property.Name == "$schema")
                {
                    continue;
                }

                node.Children[property.Name] = Read(property.Name, property.Value);
            }
        }

        return node;
    }
}
