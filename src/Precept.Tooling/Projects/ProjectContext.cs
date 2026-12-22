using System.Text.Json;

namespace Precept.Tooling.Projects;

/// <summary>
/// Everything the checks need to know about one consumer project, gathered once: the evaluated
/// MSBuild properties and package references, the settings and feature files around it, and the
/// nearest <c>global.json</c>.
/// </summary>
/// <remarks>
/// MSBuild evaluation is best effort. A project that has never restored, or that is broken in a way
/// that stops evaluation, still deserves the filesystem-level answers — so a failed evaluation
/// leaves <see cref="Evaluated"/> false and the checks that need those values skip themselves rather
/// than failing the whole tool. <see cref="Notes"/> carries what was lost, so an answer never looks
/// more authoritative than it is.
/// </remarks>
internal sealed class ProjectContext
{
    private ProjectContext(FileInfo projectFile)
    {
        ProjectFile = projectFile;
        Directory = projectFile.Directory!;
    }

    /// <summary>The <c>.csproj</c> under inspection.</summary>
    public FileInfo ProjectFile { get; }

    /// <summary>The directory containing it.</summary>
    public DirectoryInfo Directory { get; }

    /// <summary>Evaluated MSBuild properties, empty when evaluation failed.</summary>
    public IReadOnlyDictionary<string, string> Properties { get; private set; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Package identities the project references, evaluated. Empty when evaluation failed.</summary>
    public IReadOnlyList<string> PackageReferences { get; private set; } = [];

    /// <summary>Nearest <c>global.json</c> at or above the project, if any.</summary>
    public FileInfo? GlobalJson { get; private set; }

    /// <summary>Whether MSBuild evaluation succeeded.</summary>
    public bool Evaluated { get; private set; }

    /// <summary>Caveats worth surfacing alongside any answer built from this context.</summary>
    public IReadOnlyList<string> Notes => _notes;

    private readonly List<string> _notes = [];

    /// <summary>Resolves <paramref name="path"/> to a project and gathers its context.</summary>
    /// <param name="path">A <c>.csproj</c>, or a directory holding exactly one.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="evaluate">How to evaluate the project; MSBuild by default.</param>
    public static async Task<ProjectContext> LoadAsync(
        string path,
        CancellationToken ct,
        ProjectEvaluator? evaluate = null)
    {
        var projectFile = Locate(path);
        var context = new ProjectContext(projectFile);

        context.Apply(await (evaluate ?? MsBuildEvaluator.EvaluateAsync)(projectFile, ct));
        context.GlobalJson = FindUpwards(context.Directory, "global.json");

        return context;
    }

    private void Apply(ProjectEvaluation evaluation)
    {
        Properties = evaluation.Properties;
        PackageReferences = evaluation.PackageReferences;
        Evaluated = evaluation.Succeeded;

        if (evaluation.Note is { } note)
        {
            _notes.Add(note);
        }
    }

    private static FileInfo Locate(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("A project path is required.", nameof(path));
        }

        var full = Path.GetFullPath(path);

        if (File.Exists(full))
        {
            return full.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                ? new FileInfo(full)
                : throw new ArgumentException($"'{path}' is not a .csproj.", nameof(path));
        }

        if (!System.IO.Directory.Exists(full))
        {
            throw new ArgumentException($"'{path}' does not exist.", nameof(path));
        }

        var candidates = System.IO.Directory.GetFiles(full, "*.csproj");

        return candidates.Length switch
        {
            1 => new FileInfo(candidates[0]),
            0 => throw new ArgumentException($"No .csproj in '{path}'.", nameof(path)),
            _ => throw new ArgumentException(
                $"'{path}' holds {candidates.Length} project files; name one of them.", nameof(path)),
        };
    }


    /// <summary>An evaluated property, or the empty string. An unset property and an absent one are
    /// the same thing to MSBuild, and are the same thing here.</summary>
    public string Property(string name) => Properties.GetValueOrDefault(name) ?? string.Empty;

    /// <summary>The built app, as MSBuild names it: what the dashboard runs to list and execute tests.</summary>
    public string TargetPath => Property("TargetPath");

    /// <summary>The frameworks the project builds for, in the order the project lists them.</summary>
    public IReadOnlyList<string> TargetFrameworks
    {
        get
        {
            var many = Property("TargetFrameworks");
            var list = (many.Length > 0 ? many : Property("TargetFramework"))
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return list;
        }
    }

    /// <summary>Whether the project references a package, by evaluated identity.</summary>
    public bool References(string packageId) =>
        PackageReferences.Contains(packageId, StringComparer.OrdinalIgnoreCase);

    /// <summary>The output directory, absolute. Falls back to the conventional path.</summary>
    public string OutputDirectory
    {
        get
        {
            var output = Properties.GetValueOrDefault("OutputPath");

            if (!string.IsNullOrWhiteSpace(output))
            {
                return Path.GetFullPath(output.Replace('\\', Path.DirectorySeparatorChar), Directory.FullName);
            }

            var framework = Properties.GetValueOrDefault("TargetFramework") is { Length: > 0 } tfm ? tfm : "net10.0";
            return Path.Combine(Directory.FullName, "bin", "Debug", framework);
        }
    }

    /// <summary>Feature files belonging to the project, excluding anything under an output path.</summary>
    public IReadOnlyList<string> FeatureFiles => EnumerateFeatures(underOutput: false);

    /// <summary>
    /// Feature files that ended up under <c>bin</c> or <c>obj</c>. Reqnroll globs
    /// <c>**\*.feature</c> with no exclude, so each of these is a second code-behind and a second
    /// copy of every scenario in it.
    /// </summary>
    public IReadOnlyList<string> StrayFeatureFiles => EnumerateFeatures(underOutput: true);

    private IReadOnlyList<string> EnumerateFeatures(bool underOutput)
    {
        try
        {
            return
            [
                .. System.IO.Directory
                    .EnumerateFiles(Directory.FullName, "*.feature", SearchOption.AllDirectories)
                    .Where(file => IsUnderOutputPath(file) == underOutput)
                    .Order(StringComparer.Ordinal),
            ];
        }
        catch (IOException)
        {
            return [];
        }
    }

    private bool IsUnderOutputPath(string file)
    {
        var relative = Path.GetRelativePath(Directory.FullName, file);
        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return segments.Any(segment =>
            segment.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Hand-written C# in the project: everything under it except generated code-behind and
    /// anything below an output path. Several checks answer "does this project call X anywhere?",
    /// and a match inside <c>bin</c> or inside a <c>.feature.cs</c> would answer it wrongly.
    /// </summary>
    public IReadOnlyList<string> SourceFiles
    {
        get
        {
            try
            {
                return
                [
                    .. System.IO.Directory
                        .EnumerateFiles(Directory.FullName, "*.cs", SearchOption.AllDirectories)
                        .Where(file => !file.EndsWith(".feature.cs", StringComparison.OrdinalIgnoreCase))
                        .Where(file => !IsUnderOutputPath(file))
                        .Order(StringComparer.Ordinal),
                ];
            }
            catch (IOException)
            {
                return [];
            }
        }
    }

    /// <summary>Every <c>.json</c> file in the project, test data included, except those under an output path.</summary>
    public IReadOnlyList<string> JsonFiles
    {
        get
        {
            try
            {
                return
                [
                    .. System.IO.Directory
                        .EnumerateFiles(Directory.FullName, "*.json", SearchOption.AllDirectories)
                        .Where(file => !IsUnderOutputPath(file))
                        .Order(StringComparer.Ordinal),
                ];
            }
            catch (IOException)
            {
                return [];
            }
        }
    }

    /// <summary>Settings files in the project directory, base first.</summary>
    public IReadOnlyList<string> SettingsFiles
    {
        get
        {
            try
            {
                return [.. System.IO.Directory.GetFiles(Directory.FullName, "precept*.json").Order(StringComparer.Ordinal)];
            }
            catch (IOException)
            {
                return [];
            }
        }
    }

    /// <summary>Reads and parses a settings file from the project directory, if it is there and valid.</summary>
    public JsonDocument? ReadSettings(string fileName)
    {
        var path = Path.Combine(Directory.FullName, fileName);

        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(
                File.ReadAllText(path),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _notes.Add($"{fileName} could not be parsed and was ignored: {ex.Message}");
            return null;
        }
    }

    internal static FileInfo? FindUpwards(DirectoryInfo start, string fileName)
    {
        for (var directory = start; directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, fileName);

            if (File.Exists(candidate))
            {
                return new FileInfo(candidate);
            }
        }

        return null;
    }
}
