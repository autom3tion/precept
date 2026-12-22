using Precept.Dashboard;

namespace Precept.TestPlatform;

/// <summary>What <c>--precept-variables</c> did to this process, by name only.</summary>
/// <param name="Path">The file, in full, or <c>dashboard:</c> and the project.</param>
/// <param name="Applied">Variables set from it.</param>
/// <param name="Skipped">Variables it holds that the process already had.</param>
/// <param name="DeclaredEnvironment">The environment the file says its values belong to, if it says.</param>
internal sealed record RunVariables(
    string Path,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Skipped,
    string? DeclaredEnvironment)
{
    private const string EnvironmentVariable = "PRECEPT_ENVIRONMENT";

    /// <summary>Sets every variable in the file that is not already set.</summary>
    /// <remarks>
    /// The process wins so that a build agent, or one variable typed before a command, stays in
    /// charge of a run whose file says otherwise. An empty variable counts as set: blanking one is
    /// how a value is switched off for a run.
    /// </remarks>
    /// <param name="path">The file in full, or the dashboard's project, for the run to name.</param>
    /// <param name="file">What it holds.</param>
    /// <param name="existing">The names the process already has.</param>
    /// <param name="set">Sets one.</param>
    public static RunVariables Apply(string path, VariablesFileResult file, IEnumerable<string> existing, Action<string, string> set)
    {
        if (file.Error is { } error)
        {
            // The platform refuses the command line first; this is for a host that skipped that.
            throw new InvalidOperationException(error);
        }

        var taken = existing.Select(VariableNames.Identity).ToHashSet(StringComparer.Ordinal);

        List<string> applied = [];
        List<string> skipped = [];
        foreach (var (name, value) in file.Variables)
        {
            if (!taken.Add(VariableNames.Identity(name)))
            {
                skipped.Add(name);
                continue;
            }

            set(name, value);
            applied.Add(name);
        }

        var declared = file.Variables.GetValueOrDefault(EnvironmentVariable);

        return new RunVariables(
            path,
            applied,
            skipped,
            string.IsNullOrWhiteSpace(declared) ? null : declared.Trim());
    }

    /// <summary>What the run says about it, given the environment it ended up against.</summary>
    public IReadOnlyList<(string Text, bool IsWarning)> Describe(string environment)
    {
        List<(string, bool)> lines = [];

        if (Applied.Count > 0)
        {
            lines.Add(($"[Precept] Variables from '{Path}': {string.Join(", ", Applied)}.", false));
        }
        else if (Skipped.Count == 0)
        {
            // The dashboard may well hold some for another environment, which is the likely mistake.
            var scope = Path.StartsWith(DashboardVariables.Prefix, StringComparison.Ordinal) ? $" for '{environment}'" : "";
            lines.Add(($"[Precept] '{Path}' holds no environment variables{scope}.", false));
        }

        if (Skipped.Count > 0)
        {
            lines.Add(($"[Precept] Already set, so not taken from the file: {string.Join(", ", Skipped)}.", false));
        }

        if (DeclaredEnvironment is { } declared && !declared.Equals(environment, StringComparison.OrdinalIgnoreCase))
        {
            lines.Add((
                $"[Precept] '{Path}' names environment '{declared}', but this run is against '{environment}'. " +
                "Check that its credentials are the ones you meant to use there.",
                true));
        }

        return lines;
    }
}
