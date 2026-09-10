using System.Text.Json;
using System.Text.Json.Nodes;
using Precept.Mcp.Schema;
using Precept.Mcp.Tools;
using Precept.Web;

namespace Precept.Tests;

/// <summary>
/// Covers the two documents generated for <c>precept.json</c> — the JSON schema an editor completes
/// it from, and the reference file on the settings page showing every key at its default: that they
/// describe every section Precept ships, that they describe it out of the real types, and — the part
/// that would be felt daily if it broke — that the schema never calls a key it does not know a
/// mistake.
/// </summary>
/// <remarks>
/// Both are generated rather than written, so what is worth asserting is not their text but the
/// properties a reader depends on. A section missing from either is a setting nobody is offered; an
/// <c>additionalProperties: false</c> anywhere in the schema is a red underline under every
/// project's own settings, in a file they were invited to put them in.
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
        Check.Equal(720, (int?)Key(null, "RunTimeoutMinutes")["default"], "the run is limited to 12 hours");
        Check.True(Key(null, "DefaultTimeoutMilliseconds")["default"] is null, "and a single test is not limited at all: a 0 is left unstated, and rendered as 0 by the reference");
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

    [Test("A default the machine decides is not stated, so the schema is the same everywhere")]
    public void MachineDetectedDefaultsAreNotStated() =>
        Check.True(
            Key(null, "IsContinuousIntegration")["default"] is null,
            "it is detected from the agent's own variables, so stating it would make the committed " +
            "schema depend on where it was generated");

    // The reference page. It is rendered from the schema above rather than from the settings types a
    // second time, so what is asserted here is the rendering: that every section reaches the file,
    // that a key with no stated default falls back to the right zero, and that the block can be put
    // back into a page.

    [Test("The reference file carries every section, as a block of its own")]
    public void ReferenceCarriesEverySection()
    {
        var reference = SettingsReference.Generate();

        foreach (var (section, _) in ModuleTools.SettingsSections.Where(entry => entry.Section is not null))
        {
            var name = section!.Split(':').Last();

            Check.Contains($"\"{name}\": {{", reference, $"'{section}' is a block of the settings file");
        }

        Check.Contains("\"$schema\":", reference, "and the file names the schema an editor reads it with");
    }

    [Test("A key with no stated default is written as the zero its type binds to")]
    public void ReferenceFillsInTheZeroes()
    {
        var reference = SettingsReference.Generate();

        Check.Contains("\"MaxParallelism\": 0", reference, "an int with no default is 0, as the class has it");
        Check.Contains("\"BaseUrl\": null", reference, "a nullable string is null rather than empty");
        Check.Contains("\"Headless\": true", reference, "and a stated default is stated");
    }

    [Test("An enum lists the values it accepts, since a name is only obvious once you have seen them")]
    public void ReferenceSpellsOutEnums() =>
        Check.Contains("One of: Auto, Never, Always.", SettingsReference.Generate(),
            "InstallBrowsers is one of three names and the file says which");

    [Test("The block is spliced into a page, leaving the prose around it alone")]
    public void ReferenceSplicesIntoAPage()
    {
        var page = $"# Settings\n\nBefore.\n\n{SettingsReference.Begin}\n{SettingsReference.End}\n\nAfter.\n";
        var spliced = SettingsReference.Splice(page);

        Check.Contains("Before.", spliced, "what comes before the markers is authored, not generated");
        Check.Contains("After.", spliced, "and so is what comes after");
        Check.Contains("```jsonc", spliced, "the block is a fenced jsonc file, because the keys carry comments");
        Check.Equal(spliced, SettingsReference.Splice(spliced), "and splicing an already generated page is a no-op");
    }

    [Test("A page with nowhere to put the block says so rather than writing one")]
    public void ReferenceRefusesAPageWithoutMarkers() =>
        Check.Throws<InvalidOperationException>(
            () => SettingsReference.Splice("# Settings\n\nNo markers here.\n"),
            "silently leaving the page unchanged would look like a page with no settings in it");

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
