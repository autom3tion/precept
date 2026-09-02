using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Precept.Mcp.Schema;

/// <summary>
/// Renders one <c>precept.json</c> carrying every setting Precept ships, at its real default, with
/// each key's documentation above it — the reference block on the settings page of the site.
/// </summary>
/// <remarks>
/// <para>
/// Built by walking the schema <see cref="SettingsSchema"/> has already generated, rather than the
/// settings types a second time: the schema has been through the section grafting, the defaults and
/// the ordering, so the two documents cannot disagree about what a setting is called or what it
/// starts as. A key whose schema declares no default is one whose default is the zero for its type —
/// that is the rule <see cref="SettingsSchema"/> writes by, and this reads it back.
/// </para>
/// <para>
/// The output is spliced into an existing page between two markers rather than written whole, so the
/// prose around it stays where prose belongs: in markdown, editable, and reviewed like any other
/// page.
/// </para>
/// </remarks>
internal static class SettingsReference
{
    /// <summary>Where the generated block starts in the page.</summary>
    public const string Begin = "<!-- generated: settings -->";

    /// <summary>Where it ends.</summary>
    public const string End = "<!-- /generated -->";

    /// <summary>How wide a comment line may be, counting its indent and the <c>//</c>.</summary>
    private const int Width = 100;

    /// <summary>Replaces the generated block in a page, leaving everything around it alone.</summary>
    /// <exception cref="InvalidOperationException">The page has no markers to splice between.</exception>
    public static string Splice(string page)
    {
        var start = page.IndexOf(Begin, StringComparison.Ordinal);
        var end = page.IndexOf(End, StringComparison.Ordinal);

        if (start < 0 || end < start)
        {
            throw new InvalidOperationException(
                $"The page has no '{Begin}' … '{End}' block for the settings reference to go in.");
        }

        // jsonc, not json: every key carries its documentation as a // comment, and the settings
        // files accept those — the .NET JSON configuration provider skips them.
        var block = $"{Begin}\n\n```jsonc\n{Generate()}\n```\n\n";

        return page[..start] + block + page[end..];
    }

    /// <summary>The settings file itself, without the fence around it.</summary>
    public static string Generate()
    {
        var schema = JsonNode.Parse(SettingsSchema.Generate())!.AsObject();
        var text = new StringBuilder();

        text.AppendLine("{");
        Render(schema, text, depth: 1);
        text.Append('}');

        return text.ToString();
    }

    /// <summary>The keys of one block, each preceded by what it is for.</summary>
    private static void Render(JsonObject node, StringBuilder text, int depth)
    {
        var keys = Order(node["properties"]!.AsObject(), depth).ToArray();
        var indent = new string(' ', depth * 2);

        for (var i = 0; i < keys.Length; i++)
        {
            var (name, value) = keys[i];

            if (i > 0)
            {
                text.AppendLine();
            }

            foreach (var line in Comment(value, indent))
            {
                text.AppendLine(line);
            }

            var separator = i == keys.Length - 1 ? string.Empty : ",";

            if (IsBlock(value))
            {
                text.AppendLine($"{indent}{Quote(name)}: {{");
                Render(value, text, depth + 1);
                text.AppendLine($"{indent}}}{separator}");
            }
            else
            {
                text.AppendLine($"{indent}{Quote(name)}: {Value(value)}{separator}");
            }
        }
    }

    /// <summary>
    /// The order a block reads in: the settings first, then the blocks nested under it, each
    /// alphabetically. A file whose sections are interleaved with the keys beside them is
    /// alphabetical and unreadable — everything at one level belongs together.
    /// </summary>
    /// <remarks>
    /// <c>$schema</c> leads the root, because that is where an editor looks for it and where a
    /// reader copying the file wants it.
    /// </remarks>
    private static IEnumerable<(string Name, JsonObject Value)> Order(JsonObject properties, int depth)
    {
        var keys = properties
            .Where(pair => pair.Value is JsonObject)
            .Select(pair => (Name: pair.Key, Value: pair.Value!.AsObject()))
            .ToArray();

        if (depth == 1 && keys.FirstOrDefault(key => key.Name == "$schema") is { Name: not null } schema)
        {
            yield return schema;
        }

        foreach (var key in keys.Where(key => key.Name != "$schema" && !IsBlock(key.Value)))
        {
            yield return key;
        }

        foreach (var key in keys.Where(key => IsBlock(key.Value)))
        {
            yield return key;
        }
    }

    /// <summary>Whether a key is a block of further keys rather than a value.</summary>
    private static bool IsBlock(JsonObject node) => node["properties"] is JsonObject { Count: > 0 };

    /// <summary>
    /// The key's documentation, wrapped to <see cref="Width"/>, with the values an enum accepts
    /// spelled out after it — a name is only obvious once you have seen the list.
    /// </summary>
    private static IEnumerable<string> Comment(JsonObject node, string indent)
    {
        var description = (string?)node["description"] ?? string.Empty;

        if (node["enum"] is JsonArray values)
        {
            var names = values.Select(value => (string?)value).Where(name => name is not null);
            description = $"{description} One of: {string.Join(", ", names)}.".TrimStart();
        }

        if (description.Length == 0)
        {
            yield break;
        }

        var line = new StringBuilder($"{indent}//");

        foreach (var word in description.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length + 1 + word.Length > Width)
            {
                yield return line.ToString();
                line = new StringBuilder($"{indent}//");
            }

            line.Append(' ').Append(word);
        }

        yield return line.ToString();
    }

    /// <summary>
    /// What the key holds when nothing sets it. The schema states a default only where there is one
    /// worth stating, so a key without one falls back to the zero for its type — which is what the
    /// settings class would have given the run anyway.
    /// </summary>
    private static string Value(JsonObject node)
    {
        if (node["default"] is { } declared)
        {
            return declared.ToJsonString(Options);
        }

        var types = node["type"] switch
        {
            JsonArray array => array.Select(value => (string?)value).ToArray(),
            { } single => [(string?)single],
            null => [],
        };

        if (types.Contains("null"))
        {
            return "null";
        }

        return types.FirstOrDefault() switch
        {
            "boolean" => "false",
            "integer" or "number" => "0",
            "array" => "[]",
            "object" => "{}",
            _ => "\"\"",
        };
    }

    private static string Quote(string name) => JsonSerializer.Serialize(name, Options);

    private static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
