using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Reqnroll.Configuration;

namespace Precept.Reqnroll.Generator
{
    /// <summary>
    /// Reads the build-time keys of the <c>Reqnroll</c> section of a project's <c>precept.json</c>
    /// onto the configuration the code-behind generator works from.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the keys that shape generated code are read here: the feature language, row tests, the
    /// non-parallelizable tags, debug-friendly output and method naming. Everything else in the
    /// section is a runtime concern and is applied by the runtime plugin, out of the run's real
    /// configuration — overlays and environment variables included. Those cannot apply here: the
    /// code-behind is compiled once, before any environment is chosen, so this reads
    /// <c>precept.json</c> itself and nothing beside it.
    /// </para>
    /// <para>
    /// A hand-written reader rather than the settings class, because this assembly is loaded by
    /// MSBuild and targets .NET Standard 2.0, where Precept's configuration does not exist. Keys are
    /// matched without regard to case, as the configuration binder matches them at runtime, and
    /// comments and trailing commas are allowed, as they are everywhere else the file is read.
    /// </para>
    /// </remarks>
    public static class PreceptSettingsFile
    {
        /// <summary>The settings file, beside the project file.</summary>
        public const string FileName = "precept.json";

        /// <summary>The section this reads.</summary>
        public const string Section = "Reqnroll";

        private static readonly JsonDocumentOptions ReadOptions = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        /// <summary>
        /// Applies the section in <paramref name="projectFolder"/>'s <c>precept.json</c> to
        /// <paramref name="configuration"/>. A project with no file, or no section, is left as it is.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The file is not JSON, or a key holds a value of the wrong kind. Either fails the build,
        /// naming the file and the key: the run would refuse the same file, and a generator that
        /// quietly ignored it would compile the feature files against settings nobody asked for.
        /// </exception>
        public static void ApplyTo(ReqnrollConfiguration configuration, string projectFolder)
        {
            if (configuration == null)
            {
                throw new ArgumentNullException(nameof(configuration));
            }

            if (string.IsNullOrEmpty(projectFolder))
            {
                return;
            }

            var path = Path.Combine(projectFolder, FileName);

            if (!File.Exists(path))
            {
                return;
            }

            JsonDocument document;

            try
            {
                document = JsonDocument.Parse(File.ReadAllText(path), ReadOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException($"{path} is not valid JSON: {ex.Message}", ex);
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object ||
                    !TryGetProperty(document.RootElement, Section, out var section) ||
                    section.ValueKind != JsonValueKind.Object)
                {
                    return;
                }

                foreach (var key in section.EnumerateObject())
                {
                    Apply(configuration, key, path);
                }
            }
        }

        private static void Apply(ReqnrollConfiguration configuration, JsonProperty key, string path)
        {
            switch (key.Name.ToUpperInvariant())
            {
                case "FEATURELANGUAGE":
                    var language = Text(key, path);
                    if (!string.IsNullOrWhiteSpace(language))
                    {
                        configuration.FeatureLanguage = CultureInfo.GetCultureInfo(language);
                    }
                    break;

                case "ALLOWROWTESTS":
                    configuration.AllowRowTests = Flag(key, path);
                    break;

                case "ADDNONPARALLELIZABLEMARKERFORTAGS":
                    configuration.AddNonParallelizableMarkerForTags = Texts(key, path);
                    break;

                case "ALLOWDEBUGGENERATEDFILES":
                    configuration.AllowDebugGeneratedFiles = Flag(key, path);
                    break;

                case "DISABLEFRIENDLYTESTNAMES":
                    configuration.DisableFriendlyTestNames = Flag(key, path);
                    break;

                // A runtime key, or one this version does not know. The runtime plugin reads the
                // former; the latter is the binder's business, and it ignores unknown keys too.
                default:
                    break;
            }
        }

        private static bool Flag(JsonProperty key, string path)
        {
            switch (key.Value.ValueKind)
            {
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.String when bool.TryParse(key.Value.GetString(), out var parsed):
                    // The configuration binder reads "true" as true, so the file may say it either way.
                    return parsed;
                default:
                    throw Wrong(key, path, "true or false");
            }
        }

        private static string Text(JsonProperty key, string path)
        {
            switch (key.Value.ValueKind)
            {
                case JsonValueKind.String:
                    return key.Value.GetString();
                case JsonValueKind.Null:
                    return null;
                default:
                    throw Wrong(key, path, "a string");
            }
        }

        private static string[] Texts(JsonProperty key, string path)
        {
            if (key.Value.ValueKind == JsonValueKind.Null)
            {
                return Array.Empty<string>();
            }

            if (key.Value.ValueKind != JsonValueKind.Array)
            {
                throw Wrong(key, path, "an array of strings");
            }

            var values = new List<string>();

            foreach (var element in key.Value.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String)
                {
                    throw Wrong(key, path, "an array of strings");
                }

                values.Add(element.GetString());
            }

            return values.ToArray();
        }

        private static InvalidOperationException Wrong(JsonProperty key, string path, string expected) =>
            new InvalidOperationException(
                $"{Section}:{key.Name} in {path} must be {expected}, not {key.Value.ValueKind.ToString().ToLowerInvariant()}.");

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }

            value = default;
            return false;
        }
    }
}
