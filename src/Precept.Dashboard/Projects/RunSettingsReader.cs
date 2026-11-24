using System.Xml;
using System.Xml.Linq;

namespace Precept.Dashboard.Projects;

/// <summary>
/// Reads the environment variables out of a VSTest <c>.runsettings</c> file, for a suite moving to
/// Precept: Precept itself never reads one, because <c>.runsettings</c> belongs to VSTest. Only
/// <c>RunConfiguration/EnvironmentVariables</c> is taken. A <c>TestRunParameters</c> entry is listed
/// as not taken, since it is a value a test asks the adapter for, not a variable, and there is no
/// name the dashboard could give it that a suite would read.
/// </summary>
/// <remarks>
/// On the server, not in the page, so the browser does not download an XML parser for a dialog most
/// readers never open. The page sends the file as it is, and gets back what it holds; nothing is saved.
/// </remarks>
internal static class RunSettingsReader
{
    /// <summary>Far beyond any real <c>.runsettings</c>; a bigger body is refused before it is read.</summary>
    public const int MaxBytes = 256 * 1024;

    // Matched against the name with '_', '.' and '-' taken out, so API_KEY and ApiKey are one word.
    // WEBHOOK because a webhook's address is its credential: anyone holding a Teams one can post to it.
    private static readonly string[] SecretWords =
        ["PASSWORD", "PASSWD", "PWD", "SECRET", "TOKEN", "APIKEY", "ACCESSKEY", "PRIVATEKEY", "CONNECTIONSTRING", "CREDENTIAL", "WEBHOOK"];

    public static RunSettingsImport Read(string xml)
    {
        XDocument document;
        try
        {
            // No DTD and no resolver: a file is data, and must not be able to pull in another file or
            // a URL as it is read, nor expand an entity into something the size of the machine's memory.
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            return new RunSettingsImport([], [], $"The file is not valid XML: {ex.Message}");
        }

        if (document.Root is not { Name.LocalName: "RunSettings" } root)
        {
            return new RunSettingsImport([], [], $"This is not a .runsettings file: its root element is <{document.Root?.Name.LocalName}>, not <RunSettings>.");
        }

        List<ImportedVariable> variables = [];
        List<SkippedSetting> skipped = [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var element in root.Elements("RunConfiguration").Elements("EnvironmentVariables").Elements())
        {
            var name = element.Name.LocalName;
            if (element.HasElements)
            {
                skipped.Add(new SkippedSetting(name, "It holds elements rather than a value."));
            }
            else if (VariableNames.Problem(name) is { } problem)
            {
                skipped.Add(new SkippedSetting(name, problem));
            }
            else if (!seen.Add(name))
            {
                skipped.Add(new SkippedSetting(name, "It is in the file more than once; the first is taken."));
            }
            else
            {
                // As written: VSTest expands nothing in these, and neither does the dashboard.
                variables.Add(new ImportedVariable(name, element.Value, LooksSecret(name)));
            }
        }

        foreach (var parameter in root.Elements("TestRunParameters").Elements("Parameter"))
        {
            skipped.Add(new SkippedSetting(
                (string?)parameter.Attribute("name") ?? "(a parameter with no name)",
                "A test run parameter, not an environment variable. Add it by hand under the variable name your code reads."));
        }

        return new RunSettingsImport(variables, skipped, variables.Count == 0 && skipped.Count == 0 ? "The file sets no environment variables." : null);
    }

    /// <summary>The guess the page starts a row's Secret box with; the reader can untick it before saving.</summary>
    public static bool LooksSecret(string name)
    {
        var word = new string([.. name.Where(char.IsAsciiLetterOrDigit)]).ToUpperInvariant();
        return SecretWords.Any(secret => word.Contains(secret, StringComparison.Ordinal));
    }
}
