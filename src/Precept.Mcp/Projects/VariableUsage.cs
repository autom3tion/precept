using System.Text.RegularExpressions;
using Precept.Tooling.Projects;

namespace Precept.Mcp.Projects;

/// <summary>Finds the environment variables a project's own files ask for by name.</summary>
/// <remarks>
/// A best effort, and whatever reports it has to say so: a name held in a constant, or read by
/// another project in the solution, is not here.
/// </remarks>
internal static partial class VariableUsage
{
    /// <summary>The names, sorted. A token with a fallback is left out, because the run does without it.</summary>
    public static IReadOnlyList<string> Names(ProjectContext context)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);

        Collect(context.SourceFiles, Call());
        Collect([.. context.SourceFiles, .. context.FeatureFiles, .. context.JsonFiles], Token());

        return [.. names];

        void Collect(IEnumerable<string> files, Regex pattern)
        {
            foreach (var file in files)
            {
                try
                {
                    names.UnionWith(pattern.Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Gone or locked since it was listed; the answer is a best effort anyway.
                }
            }
        }
    }

    [GeneratedRegex("""GetEnvironmentVariable\(\s*"([A-Za-z_][A-Za-z0-9_]*)"\s*[,)]""")]
    private static partial Regex Call();

    [GeneratedRegex(@"\{\{\s*env:([A-Za-z_][A-Za-z0-9_]*)\s*\}\}")]
    private static partial Regex Token();
}
