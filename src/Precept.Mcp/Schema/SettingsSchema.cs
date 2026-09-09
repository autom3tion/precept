using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Precept.Mcp.Tools;

namespace Precept.Mcp.Schema;

/// <summary>
/// Generates the JSON schema for <c>precept.json</c> out of the settings classes themselves.
/// </summary>
/// <remarks>
/// <para>
/// The sections come from <see cref="ModuleTools.SettingsSections"/> — the same catalogue the server
/// answers <c>precept_explain_module</c> from — and everything under a section comes from reflecting
/// its type: the keys from its settable properties, the types and enum values from their CLR types,
/// the defaults from a new instance, and the descriptions from the assembly's documentation file.
/// Nothing about the file is restated here, so a setting added to a module reaches the schema in the
/// same commit that adds it. That is why this lives in the server rather than in the documentation
/// build: no other project in the repository references every module.
/// </para>
/// <para>
/// The output is deliberately permissive. <c>additionalProperties</c> is never false, at the root or
/// anywhere below it, because a project's own sections — registered with
/// <c>AddPreceptSettings&lt;T&gt;()</c> — are as legitimate as Precept's own and must not be
/// underlined as mistakes. The schema completes and describes the keys Precept knows; it does not
/// police the file.
/// </para>
/// </remarks>
internal static class SettingsSchema
{
    /// <summary>Where the generated schema is published, and therefore what <c>$id</c> says.</summary>
    /// <remarks>
    /// The documentation site, because it is already public: the packages on nuget.org link into it,
    /// so it resolves for readers who cannot see the source repository. One address, always the
    /// latest — an unknown key never warns, so a project on an older Precept is no worse off against
    /// a newer schema than against the schema of its own version.
    /// </remarks>
    public const string Id = "https://autom3tion.github.io/precept-docs/precept.schema.json";

    /// <summary>
    /// Draft 07 rather than a later draft: it is what every editor that reads a <c>$schema</c> key —
    /// Visual Studio, VS Code, Rider — implements completely, and this schema uses nothing a later
    /// draft would add.
    /// </summary>
    private const string Draft = "http://json-schema.org/draft-07/schema#";

    /// <summary>The schema, as the text to write to <c>precept.schema.json</c>.</summary>
    public static string Generate()
    {
        var generation = new Generation(XmlDocumentation.LoadFrom(AppContext.BaseDirectory));

        var root = new JsonObject
        {
            ["$schema"] = Draft,
            ["$id"] = Id,
            ["title"] = "Precept settings",
            ["description"] =
                "Settings for a Precept test suite: precept.json beside the test binary and the " +
                "precept.{environment}.json overlays next to it. Generated from Precept's own " +
                "settings classes. Sections and keys this schema does not name are allowed " +
                "everywhere — a suite's own settings sections are as valid here as Precept's.",
            ["type"] = "object",
            ["additionalProperties"] = true,
            ["properties"] = new JsonObject
            {
                ["$schema"] = new JsonObject
                {
                    ["type"] = "string",
                    ["description"] =
                        "The schema this file is validated against. Read by editors, and by nothing in Precept.",
                    ["default"] = Id,
                },
            },
        };

        foreach (var (section, type) in ModuleTools.SettingsSections)
        {
            Merge(Locate(root, section), Describe(type, generation, []));
        }

        Sort(root);

        return JsonSerializer.Serialize(root, WriteOptions) + Environment.NewLine;
    }

    /// <summary>
    /// The node a section's keys belong under, creating the objects on the way there. A section is a
    /// configuration path — <c>Reporting:Teams</c> is the <c>Teams</c> object inside the
    /// <c>Reporting</c> one — and <see langword="null"/> is the file's top level.
    /// </summary>
    private static JsonObject Locate(JsonObject root, string? section)
    {
        if (string.IsNullOrEmpty(section))
        {
            return root;
        }

        var node = root;

        foreach (var name in section.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var properties = node["properties"]!.AsObject();

            if (properties[name] is not JsonObject child)
            {
                child = new JsonObject
                {
                    ["type"] = "object",
                    ["additionalProperties"] = true,
                    ["properties"] = new JsonObject(),
                };

                properties[name] = child;
            }

            node = child;
        }

        return node;
    }

    /// <summary>
    /// Folds a generated section into the node standing for it, which may already carry keys — the
    /// <c>Reporting</c> object is described by Core's own settings class and then added to by each
    /// reporter that binds a subsection of it.
    /// </summary>
    private static void Merge(JsonObject target, JsonObject source)
    {
        if (target["description"] is null && source["description"] is { } description)
        {
            target["description"] = description.DeepClone();
        }

        var properties = target["properties"]!.AsObject();

        foreach (var (name, value) in source["properties"]!.AsObject())
        {
            properties[name] = value?.DeepClone();
        }
    }

    /// <summary>A settings class as a schema object: one property per key it binds.</summary>
    /// <param name="type">The settings class.</param>
    /// <param name="generation">The documentation and nullability state this generation carries.</param>
    /// <param name="visiting">
    /// The types on the way here, so a settings class that refers back to one of them describes the
    /// key and stops rather than recursing until the stack runs out.
    /// </param>
    private static JsonObject Describe(Type type, Generation generation, HashSet<Type> visiting)
    {
        var node = new JsonObject
        {
            ["type"] = "object",
            ["additionalProperties"] = true,
        };

        if (generation.Documentation.Summary(type) is { } summary)
        {
            node["description"] = summary;
        }

        var properties = new JsonObject();
        node["properties"] = properties;

        if (!visiting.Add(type))
        {
            return node;
        }

        object? defaults;

        try
        {
            defaults = Activator.CreateInstance(type);
        }
        catch (MissingMethodException)
        {
            defaults = null;
        }

        // A public setter is what makes a property a setting. The rest are values the run computes —
        // PreceptSettings.BasePath and .Configuration among them — and offering one as a key invites
        // someone to set it and wonder why nothing happened.
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(property => property is { CanRead: true, SetMethod.IsPublic: true }))
        {
            properties[property.Name] = Describe(property, defaults, generation, visiting);
        }

        visiting.Remove(type);

        return node;
    }

    /// <summary>One settings property as the key it binds from.</summary>
    private static JsonObject Describe(
        PropertyInfo property,
        object? defaults,
        Generation generation,
        HashSet<Type> visiting)
    {
        var nullable = generation.Nullability.Create(property).ReadState == NullabilityState.Nullable;
        var type = Describe(property.PropertyType, nullable, generation, visiting);
        var described = new JsonObject();

        // The property's own summary, falling back to the summary on the class where the key is a
        // block of its own. Both describe the key, but the property is written about this file —
        // "the proxy the browser is launched behind" says more here than the proxy class does.
        // The description leads, because a tooltip shows the object in the order it is written.
        if ((generation.Documentation.Summary(property) ?? (string?)type["description"]) is { } summary)
        {
            described["description"] = summary;
        }

        foreach (var (name, value) in type)
        {
            if (name != "description")
            {
                described[name] = value?.DeepClone();
            }
        }

        if (Default(property, defaults) is { } fallback)
        {
            described["default"] = fallback;
        }

        return described;
    }

    /// <summary>One CLR type as the JSON it binds from.</summary>
    private static JsonObject Describe(Type type, bool nullable, Generation generation, HashSet<Type> visiting)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;

        if (underlying.IsEnum)
        {
            // The names, not the numbers: configuration binds either, but a name is what an editor
            // can offer and what makes a settings file readable.
            var names = new JsonArray();

            foreach (var name in Enum.GetNames(underlying))
            {
                names.Add(name);
            }

            return new JsonObject { ["type"] = Keyword("string", nullable), ["enum"] = names };
        }

        if (underlying == typeof(string))
        {
            return new JsonObject { ["type"] = Keyword("string", nullable) };
        }

        if (underlying == typeof(bool))
        {
            return new JsonObject { ["type"] = Keyword("boolean", nullable) };
        }

        if (Integers.Contains(underlying))
        {
            return new JsonObject { ["type"] = Keyword("integer", nullable) };
        }

        if (underlying == typeof(float) || underlying == typeof(double) || underlying == typeof(decimal))
        {
            return new JsonObject { ["type"] = Keyword("number", nullable) };
        }

        if (Dictionary(underlying) is { } value)
        {
            return new JsonObject
            {
                ["type"] = Keyword("object", nullable),
                ["additionalProperties"] = Describe(value, nullable: false, generation, visiting),
            };
        }

        if (Element(underlying) is { } element)
        {
            return new JsonObject
            {
                ["type"] = Keyword("array", nullable),
                ["items"] = Describe(element, nullable: false, generation, visiting),
            };
        }

        if (IsSettingsObject(underlying))
        {
            var node = Describe(underlying, generation, visiting);
            node["type"] = Keyword("object", nullable);
            return node;
        }

        // TimeSpan, Uri, and anything else a binder builds from text.
        return new JsonObject { ["type"] = Keyword("string", nullable) };
    }

    /// <summary>
    /// A type keyword, widened to admit an explicit <c>null</c> where the property accepts one.
    /// Writing null for a setting you mean to leave unset is a reasonable thing to do, and a schema
    /// that underlines it teaches nobody anything.
    /// </summary>
    private static JsonNode Keyword(string type, bool nullable) =>
        nullable ? new JsonArray(type, "null") : JsonValue.Create(type)!;

    /// <summary>The value type of a string-keyed dictionary, or <see langword="null"/>.</summary>
    private static Type? Dictionary(Type type) =>
        type.GetInterfaces().Prepend(type)
            .FirstOrDefault(candidate => candidate.IsGenericType &&
                                         candidate.GetGenericTypeDefinition() == typeof(IDictionary<,>) &&
                                         candidate.GetGenericArguments()[0] == typeof(string))
            ?.GetGenericArguments()[1];

    /// <summary>The element type of a sequence, or <see langword="null"/>.</summary>
    private static Type? Element(Type type) =>
        type.IsArray
            ? type.GetElementType()
            : type.GetInterfaces().Prepend(type)
                .FirstOrDefault(candidate => candidate.IsGenericType &&
                                             candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                ?.GetGenericArguments()[0];

    /// <summary>
    /// Whether a type is one of Precept's own settings objects, and therefore a block of the file
    /// rather than a value in it. The assembly is the test, not the name: PreceptWebProxySettings and
    /// PreceptWebHttpCredentials are both nested blocks and only one of them is named for it.
    /// </summary>
    private static bool IsSettingsObject(Type type) =>
        type is { IsClass: true, IsAbstract: false } &&
        type.Assembly.GetName().Name?.StartsWith("Precept", StringComparison.Ordinal) == true;

    /// <summary>
    /// The property's default, or <see langword="null"/> where declaring one would say nothing.
    /// </summary>
    /// <remarks>
    /// A default equal to the CLR zero is omitted on purpose. Some of them are not the real default
    /// at all — <c>MaxParallelism</c> is 0 on a fresh instance and the processor count by the time a
    /// run reads it — and the rest spend a line per key saying a value is off, empty or absent, which
    /// the key being absent already says.
    /// </remarks>
    private static JsonNode? Default(PropertyInfo property, object? defaults)
    {
        if (Detected.Contains((property.DeclaringType!, property.Name)))
        {
            return null;
        }

        object? value;

        try
        {
            value = defaults is null ? null : property.GetValue(defaults);
        }
        catch (TargetInvocationException)
        {
            return null;
        }

        return value switch
        {
            null or "" => null,
            bool flag when !flag => null,
            IEnumerable items and not string when !items.GetEnumerator().MoveNext() => null,
            _ when IsSettingsObject(value.GetType()) => null,
            _ when IsZero(value) => null,
            _ => JsonSerializer.SerializeToNode(value, DefaultOptions),
        };
    }

    private static bool IsZero(object value) =>
        (Integers.Contains(value.GetType()) || value is float or double or decimal) &&
        Convert.ToDecimal(value, CultureInfo.InvariantCulture) == 0m;

    /// <summary>
    /// Puts the document in a canonical order, so the committed file changes only when a setting
    /// does. Reflection returns a type's properties in metadata order, which nothing promises to
    /// keep stable, and a schema that reorders itself between builds fails the check in CI for no
    /// reason anyone can act on. Keys within a node are ordered by what they say rather than by name
    /// — a section's description reads before the mechanics of validating it — and the settings
    /// under a section are ordered by name, which is how an editor lists them anyway.
    /// </summary>
    private static void Sort(JsonObject node)
    {
        Reorder(node, key => Array.IndexOf(Keywords, key) is var rank and >= 0 ? rank : Keywords.Length);

        if (node["properties"] is JsonObject properties)
        {
            Reorder(properties, _ => 0, StringComparer.Ordinal);

            foreach (var (_, value) in properties)
            {
                if (value is JsonObject child)
                {
                    Sort(child);
                }
            }
        }

        foreach (var name in (ReadOnlySpan<string>)["additionalProperties", "items"])
        {
            if (node[name] is JsonObject nested)
            {
                Sort(nested);
            }
        }
    }

    /// <summary>
    /// Rewrites a node's keys in a new order. A <see cref="JsonNode"/> belongs to one parent, so the
    /// values are cloned out before the node is emptied and put back.
    /// </summary>
    private static void Reorder(JsonObject node, Func<string, int> rank, IComparer<string>? then = null)
    {
        var ordered = node
            .Select((pair, index) => (pair.Key, Value: pair.Value?.DeepClone(), Index: index))
            .OrderBy(entry => rank(entry.Key))
            .ThenBy(entry => then is null ? string.Empty : entry.Key, then ?? StringComparer.Ordinal)
            .ThenBy(entry => entry.Index)
            .ToArray();

        node.Clear();

        foreach (var entry in ordered)
        {
            node[entry.Key] = entry.Value;
        }
    }

    /// <summary>
    /// The order a schema node's own keys read in: what this is, then what it accepts, then what is
    /// under it.
    /// </summary>
    private static readonly string[] Keywords =
        ["$schema", "$id", "title", "description", "type", "enum", "default", "additionalProperties", "items", "properties"];

    /// <summary>
    /// The state one generation carries. <c>NullabilityInfoContext</c> is not thread-safe and the
    /// suite that covers this runs classes in parallel, so it belongs to the call rather than to the
    /// type. (Named in code rather than by cref: ClosedXML, reached through Precept.Files, targets
    /// .NET Standard and ships a polyfill of the type under the same name, which makes the cref
    /// ambiguous.)
    /// </summary>
    private sealed record Generation(XmlDocumentation Documentation)
    {
        public NullabilityInfoContext Nullability { get; } = new();
    }

    /// <summary>
    /// Defaults the machine decides rather than the settings class, which must not reach the
    /// generated documents. <c>PreceptSettings.IsContinuousIntegration</c> is detected from the
    /// build agent's own variables, so a schema generated on an agent would state <c>true</c> and
    /// one generated on a laptop <c>false</c> — and the committed copy would then fail its check on
    /// nothing but where it was produced. The property documents its own detection; a stated default
    /// would be a claim about the reader's machine that this generator is in no position to make.
    /// </summary>
    private static readonly HashSet<(Type Declaring, string Property)> Detected =
    [
        (typeof(PreceptSettings), nameof(PreceptSettings.IsContinuousIntegration)),
    ];

    private static readonly HashSet<Type> Integers =
    [
        typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
        typeof(int), typeof(uint), typeof(long), typeof(ulong),
    ];

    private static readonly JsonSerializerOptions DefaultOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Relaxed escaping so the em dashes and quotes the settings documentation is written with
    /// survive as themselves. The file is served as UTF-8 and read by editors, not by a shell.
    /// </summary>
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
