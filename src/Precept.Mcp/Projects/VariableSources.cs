using Precept.Tooling.Projects;

namespace Precept.Mcp.Projects;

/// <summary>What a variables file is for.</summary>
internal enum VariableScope
{
    /// <summary>One environment, which the file or its name says.</summary>
    Environment,

    /// <summary><c>precept.json</c> with no overlay: what the VS Code extension exports as <c>base</c>.</summary>
    Base,

    /// <summary>Nothing says. The user has to.</summary>
    Unknown,
}

/// <summary>One file that could supply a run's secrets.</summary>
/// <param name="Path">The file, in full.</param>
/// <param name="Scope">What it is for.</param>
/// <param name="Environment">The environment, when <paramref name="Scope"/> is <see cref="VariableScope.Environment"/>.</param>
/// <param name="Content">What the runner would read from it.</param>
internal sealed record VariableSource(
    string Path,
    VariableScope Scope,
    string? Environment,
    VariablesFileResult Content);

/// <summary>Finds the <c>.runsettings</c> and <c>.env</c> files that belong to a project.</summary>
internal static class VariableSources
{
    private static readonly string[] Templates = [".example", ".sample", ".template"];

    /// <summary>
    /// The folders searched, the project's first. A <c>.runsettings</c> file usually sits beside the
    /// solution, because Visual Studio selects one per solution. Without a repository or a solution
    /// above it the project's own folder is all there is: a file further up belongs to something else.
    /// </summary>
    public static IReadOnlyList<DirectoryInfo> Folders(ProjectContext context)
    {
        List<DirectoryInfo> folders = [context.Directory];

        if (RepositoryRoot.Find(context.Directory) is { } root)
        {
            for (var folder = context.Directory; folder.FullName != root.FullName; folder = folder.Parent!)
            {
                folders.Add(folder.Parent!);
            }
        }

        return folders;
    }

    /// <summary>Every candidate file, read.</summary>
    /// <param name="context">The project.</param>
    /// <param name="requested">The environment asked for, which a file may be named after without the project having an overlay for it.</param>
    public static IReadOnlyList<VariableSource> Find(ProjectContext context, string? requested) =>
        [.. Folders(context).SelectMany(Files).Select(path => Read(context, path, requested))];

    private static IEnumerable<string> Files(DirectoryInfo folder)
    {
        try
        {
            return
            [
                .. folder.EnumerateFiles()
                    .Where(file => IsVariablesFile(file.Name))
                    .Select(file => file.FullName)
                    .Order(StringComparer.Ordinal),
            ];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool IsVariablesFile(string name) =>
        !Templates.Any(ending => name.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) &&
        (name.EndsWith(".runsettings", StringComparison.OrdinalIgnoreCase) ||
         name.Equals(".env", StringComparison.OrdinalIgnoreCase) ||
         name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase));

    private static VariableSource Read(ProjectContext context, string path, string? requested)
    {
        var content = VariablesFile.Read(path);

        // What the file says about itself outranks what it is called: the run obeys the variable.
        if (content.Variables.GetValueOrDefault("PRECEPT_ENVIRONMENT") is { } declared && !string.IsNullOrWhiteSpace(declared))
        {
            return new VariableSource(path, VariableScope.Environment, declared.Trim(), content);
        }

        var file = Path.GetFileName(path);
        var name = file.StartsWith(".env", StringComparison.OrdinalIgnoreCase)
            ? file[".env".Length..].TrimStart('.')
            : Path.GetFileNameWithoutExtension(file);

        if (name.Length == 0 || name.Equals("base", StringComparison.OrdinalIgnoreCase))
        {
            return new VariableSource(path, VariableScope.Base, null, content);
        }

        // A name is only a hint. Taking 'secrets.runsettings' for an environment called 'secrets'
        // would send its values to a run with no overlay, against whatever precept.json points at.
        var isEnvironment =
            name.Equals(requested, StringComparison.OrdinalIgnoreCase) ||
            name.Equals(PreceptSettings.DefaultEnvironment, StringComparison.OrdinalIgnoreCase) ||
            context.SettingsFiles.Any(settings =>
                Path.GetFileName(settings).Equals($"precept.{name}.json", StringComparison.OrdinalIgnoreCase));

        return isEnvironment
            ? new VariableSource(path, VariableScope.Environment, name, content)
            : new VariableSource(path, VariableScope.Unknown, null, content);
    }
}
