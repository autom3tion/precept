using System.Text.Json;
using System.Text.Json.Nodes;
using Precept.Mcp.Schema;
using Precept.Mcp.Tools;
using Precept.Web;

namespace Precept.Tests;

/// <summary>
/// Covers the JSON schema published for <c>precept.json</c>: that it describes every section
/// Precept ships, that it describes them out of the real types, and — the part that would be felt
/// daily if it broke — that it never calls a key it does not know a mistake.
/// </summary>
/// <remarks>
/// The schema is generated rather than written, so what is worth asserting is not its text but the
/// properties a reader depends on. A section missing from it is a setting with no completion; an
/// <c>additionalProperties: false</c> anywhere in it is a red underline under every project's own
/// settings, in a file they were invited to put them in.
/// </remarks>
[TestSuite("Settings schema")]
[TestCategory("unit")]
public class SettingsSchemaTests
{
    private static readonly JsonObject Schema =
        JsonNode.Parse(SettingsSchema.Generate())!.AsObject();

    [Test("Every settings section Precept ships is in the schema, at the path it binds to")]
    public void EverySectionIsDescribed()
    {
        foreach (var (section, type) in ModuleTools.SettingsSections)
        {
            var node = Section(section);

            Check.True(node is not null, $"'{section ?? "(root)"}' is a section of precept.json");
            Check.Equal("object", (string?)node!["type"], $"'{section ?? "(root)"}' is a block of keys");

            foreach (var property in type.GetProperties()
                         .Where(property => property is { CanRead: true, SetMethod.IsPublic: true }))
            {
                Check.True(
                    node["properties"]!.AsObject().ContainsKey(property.Name),
                    $"{type.Name}.{property.Name} is bound from this file and so belongs in the schema");
            }
        }
    }

    [Test("A reporter's settings are nested under Reporting, not left at the top level")]
    public void ReporterSectionsAreNested()
    {
        var reporting = Section("Reporting")!["properties"]!.AsObject();

        foreach (var name in (ReadOnlySpan<string>)["ReportPortal", "Teams", "AzureDevOps"])
        {
            Check.True(reporting.ContainsKey(name), $"Reporting:{name} is a block inside Reporting");
        }

        Check.False(
            Schema["properties"]!.AsObject().ContainsKey("Teams"),
            "and not also at the top level, which is not where the reporter reads it");

        Check.True(
            reporting.ContainsKey("QueueCapacity"),
            "the pipeline's own keys survive the reporters being merged in beside them");
    }

    [Test("Nothing in the schema forbids a key it does not know")]
    public void NothingIsClosed()
    {
        var closed = new List<string>();
        Walk(Schema, "$", closed);

        Check.Equal(
            0,
            closed.Count,
            $"a project's own sections are as valid as Precept's, but {string.Join(", ", closed)} would reject them");

        static void Walk(JsonObject node, string path, List<string> closed)
        {
            if (node["type"] is not null && Types(node).Contains("object") &&
                node["additionalProperties"] is JsonValue value && value.GetValueKind() == JsonValueKind.False)
            {
                closed.Add(path);
            }

            foreach (var (name, child) in node)
            {
                if (child is JsonObject nested)
                {
                    Walk(nested, $"{path}.{name}", closed);
                }
            }
        }
    }

    [Test("A key's description is the documentation written on the property")]
    public void DescriptionsComeFromTheCode()
    {
        var web = Section("Web")!["properties"]!.AsObject();

        foreach (var (name, key) in web)
        {
            Check.True(
                (string?)key!["description"] is { Length: > 0 },
                $"Web:{name} is documented on PreceptWebSettings, and that is the tooltip an editor shows");
        }

        // The summary on PreceptSettings.Filter ends in a <see cref="PreceptFilterSettings"/>, which
        // is markup in the source and has to be prose by the time it reaches a tooltip. It also has
        // to be that summary rather than the one on the class it points at: both describe the key,
        // and the property is the one written about this file.
        var filter = (string?)Key(null, "Filter")["description"] ?? string.Empty;

        Check.Contains("PreceptFilterSettings", filter, "a cross-reference resolves to the name it points at");
        Check.False(filter.Contains('<', StringComparison.Ordinal), "and no documentation markup survives into the schema");
    }

    [Test("An enum offers its names, which is what a settings file is written in")]
    public void EnumsOfferTheirNames()
    {
        var install = Key("Web", "InstallBrowsers");
        var names = install["enum"]!.AsArray().Select(value => (string?)value).ToArray();

        Check.Equal("string", (string?)install["type"], "an enum is written as a name here");

        foreach (var name in Enum.GetNames<PreceptBrowserInstall>())
        {
            Check.True(names.Contains(name), $"'{name}' is one of the values InstallBrowsers accepts");
        }
    }

    [Test("A default is declared where the class has one worth stating")]
    public void DefaultsAreTheClassOwn()
    {
        Check.Equal(true, (bool?)Key("Web", "Headless")["default"], "PreceptWebSettings starts headless");
        Check.Equal(30000, (int?)Key("Api", "TimeoutMilliseconds")["default"], "and the API times out at 30s");
    }

    [Test("A default that would be a lie is left out rather than stated")]
    public void MisleadingDefaultsAreOmitted()
    {
        Check.True(
            Key(null, "MaxParallelism")["default"] is null,
            "MaxParallelism is 0 on a fresh instance and the processor count by the time a run reads it");
    }

    [Test("A property that accepts null says so, so writing null is not an error")]
    public void NullableKeysAdmitNull()
    {
        var types = Types(Key("Api", "BaseUrl"));

        Check.True(types.Contains("string"), "BaseUrl is text");
        Check.True(types.Contains("null"), "and may be written as null to mean unset");

        Check.False(Types(Key("Api", "TimeoutMilliseconds")).Contains("null"),
            "where an int is not nullable, null is not offered either");
    }

    [Test("A dictionary of connection strings is a block of named strings")]
    public void DictionariesBindByName()
    {
        var connections = Key(null, "ConnectionStrings");

        Check.Equal("object", (string?)connections["type"], "ConnectionStrings is a block");
        Check.Equal("string", (string?)connections["additionalProperties"]!["type"],
            "whose keys are names the project chooses and whose values are connection strings");
    }

    [Test("Generating twice gives the same file, so the committed copy only moves when a setting does")]
    public void GenerationIsDeterministic() =>
        Check.Equal(SettingsSchema.Generate(), SettingsSchema.Generate(),
            "CI compares the generated schema against the one in the repository");

    /// <summary>The schema node for a section path, or <see langword="null"/> if it has none.</summary>
    private static JsonObject? Section(string? section)
    {
        var node = Schema;

        foreach (var name in (section ?? string.Empty).Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            if (node["properties"]?.AsObject()[name] is not JsonObject child)
            {
                return null;
            }

            node = child;
        }

        return node;
    }

    /// <summary>One key of a section.</summary>
    private static JsonObject Key(string? section, string name) =>
        Section(section)!["properties"]!.AsObject()[name]!.AsObject();

    /// <summary>The type keywords on a node, whether it carries one or several.</summary>
    private static string[] Types(JsonObject node) =>
        node["type"] switch
        {
            JsonArray array => array.Select(value => (string?)value ?? string.Empty).ToArray(),
            { } single => [(string?)single ?? string.Empty],
            null => [],
        };
}
