using System.Text.Json;
using Precept.Tooling.Projects;

namespace Precept.Mcp.Projects;

/// <summary>One data file the run would load, and where it was found.</summary>
/// <param name="Name">The name as configured, which is how the reader will recognise it.</param>
/// <param name="ProjectPath">Where it sits in the project, or <see langword="null"/> if it does not.</param>
/// <param name="OutputPath">Where it sits in the output directory, or <see langword="null"/> if it does not.</param>
internal sealed record TestDataFile(string Name, string? ProjectPath, string? OutputPath)
{
    /// <summary>Whether the file exists in the project directory.</summary>
    public bool InProject => ProjectPath is not null;

    /// <summary>Whether the file exists where the run will read it from.</summary>
    public bool InOutput => OutputPath is not null;
}

/// <summary>
/// Where a project's test data lives, and whether it reaches the run.
/// </summary>
/// <remarks>
/// Data files are read from beside the test binary, and Precept's targets copy <c>precept*.json</c>
/// but not these — the names are the consumer's to choose. A file left behind in the project
/// directory is therefore the module's one silent failure, and it is shared between the diagnostic
/// that reports it and the tool that explains it so the two cannot disagree about which files a run
/// would look for.
/// </remarks>
internal sealed class TestDataLayout
{
    /// <summary>The <c>TestData</c> section name, taken from the settings type rather than spelled out.</summary>
    public static string Section { get; } = PreceptSettings.SectionNameFor(typeof(TestDataSettings));

    private TestDataLayout(
        TestDataSettings settings,
        bool configured,
        string dataDirectory,
        IReadOnlyList<TestDataFile> files,
        IReadOnlyList<string> registrations)
    {
        Settings = settings;
        Configured = configured;
        DataDirectory = dataDirectory;
        Files = files;
        Registrations = registrations;
    }

    /// <summary>The module's settings, as far as they can be read from the project's own file.</summary>
    public TestDataSettings Settings { get; }

    /// <summary>Whether <c>precept.json</c> has a <c>TestData</c> section at all.</summary>
    public bool Configured { get; }

    /// <summary>Where the run reads data from: <see cref="TestDataSettings.Directory"/>, resolved against the output directory.</summary>
    public string DataDirectory { get; }

    /// <summary>Every file the run would look for, each followed by its environment overlay.</summary>
    public IReadOnlyList<TestDataFile> Files { get; }

    /// <summary>Project sources calling <c>AddPreceptTestData</c>, relative to the project directory.</summary>
    public IReadOnlyList<string> Registrations { get; }

    /// <summary>Files that are in the project and will not be read, because they were never copied.</summary>
    public IReadOnlyList<TestDataFile> NotCopied => [.. Files.Where(file => file.InProject && !file.InOutput)];

    /// <summary>
    /// Whether this project uses the module at all. A lone <c>testdata.json</c> is not enough on its
    /// own: nothing reads it, so telling an agent to wire up a copy step would be an edit to a
    /// project that has no test data problem.
    /// </summary>
    public bool InUse(ProjectContext context) =>
        Registrations.Count > 0 || Configured || context.References("Precept.TestData");

    /// <summary>Reads the layout for a project, for the environment a run there would resolve to.</summary>
    /// <param name="context">The project.</param>
    /// <param name="environment">The resolved environment, which names each file's overlay.</param>
    public static TestDataLayout For(ProjectContext context, string environment)
    {
        var (settings, configured) = ReadSettings(context);

        // TestDataBuilder resolves a relative directory against AppContext.BaseDirectory, which for
        // a run is the output directory — not the project directory this server is looking at.
        var directory = Path.IsPathRooted(settings.Directory)
            ? settings.Directory
            : Path.GetFullPath(settings.Directory, context.OutputDirectory);

        List<TestDataFile> files = [];

        foreach (var file in settings.Files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            files.Add(Locate(context, directory, file));

            if (settings.EnvironmentOverlay)
            {
                var overlay = $"{Path.GetFileNameWithoutExtension(file)}.{environment}{Path.GetExtension(file)}";

                files.Add(Locate(context, directory, Path.Combine(Path.GetDirectoryName(file) ?? string.Empty, overlay)));
            }
        }

        var registrations = context.SourceFiles
            .Where(file => Mentions(file, "AddPreceptTestData"))
            .Select(file => Path.GetRelativePath(context.Directory.FullName, file))
            .ToArray();

        return new TestDataLayout(settings, configured, directory, files, registrations);
    }

    private static TestDataFile Locate(ProjectContext context, string dataDirectory, string file)
    {
        var project = Path.IsPathRooted(file) ? file : Path.Combine(context.Directory.FullName, file);
        var output = Path.IsPathRooted(file) ? file : Path.Combine(dataDirectory, file);

        return new TestDataFile(
            file,
            File.Exists(project) ? project : null,
            File.Exists(output) ? output : null);
    }

    /// <summary>
    /// Binds the <c>TestData</c> section by hand. The real binding is Core's, over a configuration
    /// built from the output directory; here there is a file on disk and no run to build one from.
    /// </summary>
    private static (TestDataSettings Settings, bool Configured) ReadSettings(ProjectContext context)
    {
        var settings = new TestDataSettings();

        using var document = context.ReadSettings(PreceptSettings.BaseFileName);

        if (Property(document?.RootElement, Section) is not { ValueKind: JsonValueKind.Object } section)
        {
            return (settings, false);
        }

        if (Property(section, nameof(TestDataSettings.Directory)) is { ValueKind: JsonValueKind.String } directory)
        {
            settings.Directory = directory.GetString()!;
        }

        if (Property(section, nameof(TestDataSettings.Files)) is { ValueKind: JsonValueKind.Array } files)
        {
            settings.Files =
            [
                .. files.EnumerateArray()
                    .Where(file => file.ValueKind == JsonValueKind.String)
                    .Select(file => file.GetString()!),
            ];
        }

        if (Property(section, nameof(TestDataSettings.EnvironmentOverlay)) is { ValueKind: JsonValueKind.False })
        {
            settings.EnvironmentOverlay = false;
        }

        if (Property(section, nameof(TestDataSettings.LeaseTimeoutMilliseconds)) is { ValueKind: JsonValueKind.Number } lease &&
            lease.TryGetInt32(out var milliseconds))
        {
            settings.LeaseTimeoutMilliseconds = milliseconds;
        }

        return (settings, true);
    }

    /// <summary>
    /// A property by name, case-insensitively — configuration binding is, and a settings file
    /// written in camel case is normal, so a case-sensitive read would report a configured section
    /// as absent.
    /// </summary>
    private static JsonElement? Property(JsonElement? element, string name)
    {
        if (element is not { ValueKind: JsonValueKind.Object } parent)
        {
            return null;
        }

        foreach (var property in parent.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a source file mentions something. Case-insensitively, because one caller asks about
    /// a token name and token names are matched case-insensitively by the resolver.
    /// </summary>
    public static bool Mentions(string path, string text)
    {
        try
        {
            return File.ReadLines(path).Any(line => line.Contains(text, StringComparison.OrdinalIgnoreCase));
        }
        catch (IOException)
        {
            return false;
        }
    }
}
