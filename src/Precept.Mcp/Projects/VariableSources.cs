using Precept.Dashboard;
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

/// <summary>One place that could supply a run's secrets: a file, or the dashboard.</summary>
/// <param name="Path">What <c>--precept-variables</c> takes: the file in full, or <c>dashboard:</c> and the project.</param>
/// <param name="Scope">What it is for.</param>
/// <param name="Environment">The environment, when <paramref name="Scope"/> is <see cref="VariableScope.Environment"/>.</param>
/// <param name="Content">What the runner would read from it.</param>
internal sealed record VariableSource(
    string Path,
    VariableScope Scope,
    string? Environment,
    VariablesFileResult Content)
{
    /// <summary>Whether these are variables saved in the dashboard.</summary>
    public bool IsDashboard { get; init; }
}

/// <summary>Finds what the dashboard holds for a project, and the <c>.runsettings</c> and <c>.env</c> files that belong to it.</summary>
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

    /// <summary>
    /// What the dashboard holds: a source for each environment it has variables for, or for the one
    /// asked for when only the every-environment set reaches it.
    /// </summary>
    /// <param name="context">The project.</param>
    /// <param name="requested">The environment asked for, or null. Not a name for the base configuration.</param>
    /// <param name="baseConfiguration">Whether the base configuration was asked for.</param>
    /// <param name="variable">Environment-variable lookup.</param>
    /// <param name="problem">Why what it holds cannot be used, if it cannot.</param>
    public static IReadOnlyList<VariableSource> Saved(
        ProjectContext context,
        string? requested,
        bool baseConfiguration,
        Func<string, string?> variable,
        out string? problem)
    {
        var saved = DashboardVariables.For(context.ProjectFile.FullName, variable);
        problem = saved.NothingSaved ? null : saved.Error;
        if (saved.Error is not null)
        {
            return [];
        }

        var environments = saved.Sets.Select(set => set.Environment).OfType<string>().ToList();
        var forEvery = environments.Count < saved.Sets.Count;

        List<VariableSource> sources = [.. environments.Select(name => Source(VariableScope.Environment, name))];

        if (forEvery && requested is not null && !baseConfiguration && !environments.Contains(requested, StringComparer.OrdinalIgnoreCase))
        {
            sources.Add(Source(VariableScope.Environment, requested));
        }
        else if (forEvery && (baseConfiguration || (requested is null && environments.Count == 0)))
        {
            sources.Add(Source(VariableScope.Base, null));
        }

        return sources;

        VariableSource Source(VariableScope scope, string? environment) => new(
            DashboardVariables.Prefix + saved.Project,
            scope,
            environment,
            saved.On(environment ?? PreceptSettings.DefaultEnvironment)) { IsDashboard = true };
    }

    /// <summary>Every candidate file, read.</summary>
    /// <param name="context">The project.</param>
    /// <param name="requested">The environment asked for, which a file may be named after without the project having an overlay for it.</param>
    /// <param name="extension">Only files whose name ends in this, for a caller with no use for the rest.</param>
    public static IReadOnlyList<VariableSource> Find(ProjectContext context, string? requested, string? extension = null) =>
        [.. Folders(context).SelectMany(folder => Files(folder, extension ?? "")).Select(path => Read(context, path, requested))];

    private static IEnumerable<string> Files(DirectoryInfo folder, string extension)
    {
        try
        {
            return
            [
                .. folder.EnumerateFiles()
                    .Where(file => IsVariablesFile(file.Name) && file.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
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

    /// <summary>
    /// Whether the file has no length, which is how a named pipe looks. Some password managers make
    /// <c>.env</c> one, and opening it waits for them, for ever when they are not running.
    /// </summary>
    private static bool HasNoLength(string path)
    {
        try
        {
            // A link's own length is that of the path in it.
            return new FileInfo(File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path).Length == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // Reading it says what is wrong.
        }
    }

    private static VariableSource Read(ProjectContext context, string path, string? requested)
    {
        var content = HasNoLength(path)
            ? VariablesFileResult.Refused($"'{path}' is empty, or a pipe that another program fills, so it was not opened.")
            : VariablesFile.Read(path);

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
