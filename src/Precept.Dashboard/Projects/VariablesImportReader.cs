using System.Xml;
using System.Xml.Linq;

namespace Precept.Dashboard.Projects;

/// <summary>
/// Reads the environment variables out of a <c>.runsettings</c> or <c>.env</c> file for the
/// Variables dialog. Of a <c>.runsettings</c>, only <c>RunConfiguration/EnvironmentVariables</c> is
/// taken. A <c>TestRunParameters</c> entry is listed as not taken, since it is a value a test asks
/// the adapter for, not a variable, and there is no name the dashboard could give it that a suite
/// would read.
/// </summary>
/// <remarks>
/// <para>
/// A <c>.env</c> file is read by <see cref="VariablesFile"/>, as a run given it would. A
/// <c>.runsettings</c> is not: a run refuses the whole file for one entry it cannot use, since
/// nobody is there to ask, while here the reader sees what was left out and why before saving.
/// </para>
/// <para>
/// On the server, not in the page, so the browser does not download an XML parser for a dialog most
/// readers never open. The page sends the file as it is, and gets back what it holds; nothing is saved.
/// </para>
/// </remarks>
internal static class VariablesImportReader
{
    /// <summary>Far beyond any real variables file; a bigger body is refused before it is read.</summary>
    public const int MaxBytes = 256 * 1024;

    public static VariablesImport Read(string text) => VariablesFile.IsXml(text) ? ReadRunSettings(text) : ReadLines(text);

    private static VariablesImport ReadLines(string text)
    {
        var file = VariablesFile.Parse(text);
        if (file.Error is { } error)
        {
            return new VariablesImport([], [], $"The file could not be read, {error}");
        }

        return Take(file.Variables, VariableNames.LooksSecret, NoVariables);
    }

    /// <summary>The variables the dashboard can hold, and why it cannot hold the others.</summary>
    /// <param name="found">What was read.</param>
    /// <param name="secret">Whether a name starts out secret.</param>
    /// <param name="none">What to say when nothing was read.</param>
    public static VariablesImport Take(IReadOnlyDictionary<string, string> found, Func<string, bool> secret, string none)
    {
        List<ImportedVariable> variables = [];
        List<SkippedSetting> skipped = [];
        foreach (var (name, value) in found)
        {
            if (VariableNames.Problem(name) is { } problem)
            {
                skipped.Add(new SkippedSetting(name, problem));
            }
            else if (variables.Any(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                // Two variables to a run on Unix, and one to the dashboard, which compares without case.
                skipped.Add(new SkippedSetting(name, "It is there more than once, in different case; the first is taken."));
            }
            else
            {
                variables.Add(new ImportedVariable(name, value, secret(name)));
            }
        }

        return Imported(variables, skipped, none);
    }

    private const string NoVariables = "The file sets no environment variables.";

    private static VariablesImport Imported(List<ImportedVariable> variables, List<SkippedSetting> skipped, string none) =>
        new(variables, skipped, variables.Count == 0 && skipped.Count == 0 ? none : null);

    private static VariablesImport ReadRunSettings(string text)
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
            using var reader = XmlReader.Create(new StringReader(text.TrimStart('\uFEFF').TrimStart()), settings);
            document = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            return new VariablesImport([], [], $"The file is not valid XML: {ex.Message}");
        }

        if (document.Root is not { Name.LocalName: "RunSettings" } root)
        {
            return new VariablesImport([], [], $"This is not a .runsettings file: its root element is <{document.Root?.Name.LocalName}>, not <RunSettings>.");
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
                variables.Add(new ImportedVariable(name, element.Value, VariableNames.LooksSecret(name)));
            }
        }

        foreach (var parameter in root.Elements("TestRunParameters").Elements("Parameter"))
        {
            skipped.Add(new SkippedSetting(
                (string?)parameter.Attribute("name") ?? "(a parameter with no name)",
                "A test run parameter, not an environment variable. Add it by hand under the variable name your code reads."));
        }

        return Imported(variables, skipped, NoVariables);
    }
}
