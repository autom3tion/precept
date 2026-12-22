using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Precept.Mcp.Projects;
using Precept.Tooling.Projects;

namespace Precept.Mcp.Tools;

/// <summary>
/// Says where a project's secrets are and how to run with them. Names only: whatever this returns
/// becomes part of a conversation, and a value in it would have left the machine.
/// </summary>
[McpServerToolType]
internal static partial class SecretsTools
{
    /// <summary>The first Precept whose runner has <c>--precept-variables</c>.</summary>
    internal const string MinimumRunner = "0.16.0";

    private const string BaseConfiguration = "base";

    [McpServerTool(Name = "precept_explain_secrets")]
    [Description("""
        Finds the .runsettings or .env file that holds a Precept project's secrets for an
        environment, and gives the command that runs the suite with them.

        Call this before running a suite against an environment that needs credentials, or when a run
        fails because a password, token or API key is missing. Secrets are deliberately not in
        precept.{environment}.json, so nothing in the project's settings shows that they are needed.

        Returns variable names, never values. Read-only. When it says to ask the user, ask: choosing
        the wrong file sends one environment's credentials to another.
        """)]
    public static async Task<string> ExplainSecrets(
        [Description("Path to the test project's .csproj, or a directory containing exactly one.")]
        string projectPath,
        [Description("The environment to run against, for example \"stage\", or \"base\" for precept.json with no overlay. Omit to see what there is.")]
        string? environment = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var context = await ProjectContext.LoadAsync(projectPath, cancellationToken);

            var states = new Dictionary<string, GitState>(StringComparer.Ordinal);
            foreach (var source in VariableSources.Find(context, environment))
            {
                states[source.Path] = await GitTracking.StateAsync(source.Path, cancellationToken);
            }

            return Render(context, environment, System.Environment.GetEnvironmentVariable, path => states.GetValueOrDefault(path));
        }
        catch (ArgumentException ex)
        {
            return $"Could not inspect '{projectPath}': {ex.Message}";
        }
    }

    /// <summary>The body of <see cref="ExplainSecrets"/>, once the project has been loaded.</summary>
    /// <param name="context">The project.</param>
    /// <param name="environment">The environment asked for, if one was.</param>
    /// <param name="variable">Environment-variable lookup.</param>
    /// <param name="git">How git treats a file.</param>
    internal static string Render(
        ProjectContext context,
        string? environment,
        Func<string, string?> variable,
        Func<string, GitState> git)
    {
        environment = string.IsNullOrWhiteSpace(environment) ? null : environment.Trim();

        var sources = VariableSources.Find(context, environment);
        var chosen = Choose(sources, environment);

        var text = new StringBuilder();
        text.AppendLine($"# Secrets for {context.ProjectFile.Name}");
        text.AppendLine();

        if (sources.Count == 0)
        {
            RenderNoSource(text, context);
        }
        else
        {
            RenderSources(text, sources, variable, git);
            RenderRun(text, context, chosen, environment);
        }

        RenderMissing(text, context, chosen is null ? sources : [chosen], variable);

        if (sources.Count > 0)
        {
            text.AppendLine(
                "Values are withheld on purpose. Do not open the file or ask for a value in chat; pass its path " +
                "to the run. Your shell's variables may differ from this server's.");
            text.AppendLine();
        }

        text.AppendLine($"Note: {PreceptVersions.Provenance(context)}");
        foreach (var note in context.Notes)
        {
            text.AppendLine($"Note: {note}");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>The one file that can be recommended without guessing, or null.</summary>
    private static VariableSource? Choose(IReadOnlyList<VariableSource> sources, string? environment)
    {
        var matches = environment switch
        {
            null => sources,
            _ when environment.Equals(BaseConfiguration, StringComparison.OrdinalIgnoreCase) =>
                [.. sources.Where(source => source.Scope is VariableScope.Base)],
            _ => [.. sources.Where(source => environment.Equals(source.Environment, StringComparison.OrdinalIgnoreCase))],
        };

        return matches is [{ Content.Error: null } only] ? only : null;
    }

    private static void RenderNoSource(StringBuilder text, ProjectContext context)
    {
        text.AppendLine("**No known source of secrets was found.** There is no .runsettings or .env file in:");
        text.AppendLine();
        foreach (var folder in VariableSources.Folders(context))
        {
            text.AppendLine($"- {folder.FullName}");
        }

        text.AppendLine();
        text.AppendLine(
            "If the suite needs credentials, tell the user, who can supply them in one of these ways. Do not ask " +
            "for the values in chat.");
        text.AppendLine();
        text.AppendLine(
            "- The Precept Test Explorer for VS Code keeps variables where only it can read them. It can export an " +
            "environment's variables as a .runsettings or .env file.");
        text.AppendLine(
            "- Otherwise, create stage.runsettings or .env.stage (named after the environment) beside the project " +
            "or the solution, and add it to .gitignore.");
        text.AppendLine("- Or set the variables in the shell the tests are run from.");
        text.AppendLine();
    }

    private static void RenderSources(
        StringBuilder text,
        IReadOnlyList<VariableSource> sources,
        Func<string, string?> variable,
        Func<string, GitState> git)
    {
        text.AppendLine("Files found:");
        text.AppendLine();

        foreach (var source in sources)
        {
            var scope = source.Scope switch
            {
                VariableScope.Environment => $"environment '{source.Environment}'",
                VariableScope.Base => "the base configuration, with no environment",
                _ => "environment not known: neither the file nor its name says",
            };

            text.AppendLine($"- {source.Path}");
            text.AppendLine($"  For: {scope}");

            if (source.Content.Error is { } error)
            {
                text.AppendLine($"  Cannot be used: {error}");
            }
            else
            {
                var names = source.Content.Variables.Keys
                    .Select(name => variable(name) is null ? name : $"{name} (already set)")
                    .ToArray();
                text.AppendLine($"  Variables: {(names.Length == 0 ? "none" : string.Join(", ", names))}");
            }

            if (git(source.Path) switch
                {
                    GitState.Tracked => "This file is committed to git, or staged, so its secrets are shared with everyone who has the repository. Tell the user.",
                    GitState.NotIgnored => "This file is not ignored by git, so it could be committed by accident. Suggest adding it to .gitignore.",
                    _ => null,
                } is { } warning)
            {
                text.AppendLine($"  WARNING: {warning}");
            }
        }

        text.AppendLine();

        if (sources.Any(source => source.Content.Variables.Keys.Any(name => variable(name) is not null)))
        {
            text.AppendLine(
                "A variable marked as already set is set in this server's process. A run keeps a value it already has " +
                "and does not take the file's.");
            text.AppendLine();
        }
    }

    private static void RenderRun(StringBuilder text, ProjectContext context, VariableSource? chosen, string? environment)
    {
        if (chosen is null)
        {
            text.AppendLine(environment is null
                ? "Ask the user which environment to run against and which file to use, then call this again with the environment."
                : $"No single usable file is for '{environment}'. Ask the user which file to use. Do not pick one yourself: " +
                  "it may hold another environment's credentials.");
            text.AppendLine();
            return;
        }

        if (PreceptVersions.ForProject(context) is { } project && PreceptVersions.IsOlderThan(project.Version, MinimumRunner))
        {
            text.AppendLine(
                $"Use {chosen.Path}. The project is on Precept {project.Version}, and passing the file to a run needs " +
                $"{MinimumRunner} or newer. Suggest the upgrade, or ask the user to run the suite where the variables are already set.");
            text.AppendLine();
            return;
        }

        // Stated even when the file sets PRECEPT_ENVIRONMENT, because one already in the shell would
        // win over the file's and take these credentials somewhere else.
        var target = chosen.Scope is VariableScope.Environment ? environment ?? chosen.Environment : null;

        // An agent runs this line as it stands, and both the file's name and the environment inside it
        // were written by whoever could write to the folder.
        if (!Quotable(context.ProjectFile.FullName) || !Quotable(chosen.Path) || (target is not null && !PlainName().IsMatch(target)))
        {
            text.AppendLine(
                "No command is given, because a path or the environment name holds characters a shell would act on. " +
                "Ask the user to rename it, or to run the suite with --precept-variables themself.");
            text.AppendLine();
            return;
        }

        text.AppendLine("Run with it:");
        text.AppendLine();
        text.AppendLine("```bash");
        text.AppendLine(
            $"dotnet run --project \"{context.ProjectFile.FullName}\" -- --precept-variables \"{chosen.Path}\"" +
            (target is null ? string.Empty : $" --precept-environment {target}"));
        text.AppendLine("```");
        text.AppendLine();
        text.AppendLine("Add the run's other options, such as --precept-filter, to the end of it.");
        text.AppendLine();
    }

    private static void RenderMissing(
        StringBuilder text,
        ProjectContext context,
        IReadOnlyList<VariableSource> supplying,
        Func<string, string?> variable)
    {
        var supplied = supplying.SelectMany(source => source.Content.Variables.Keys).ToHashSet(StringComparer.Ordinal);
        var missing = VariableUsage.Names(context)
            .Where(name => !supplied.Contains(name) && variable(name) is null)
            .ToArray();

        if (missing.Length == 0)
        {
            return;
        }

        text.AppendLine($"Read by the project, and supplied by nothing found here: {string.Join(", ", missing)}.");
        text.AppendLine(
            "Some may be optional. The list may be incomplete too: a name held in a constant, or read in another " +
            "project, is not seen.");
        text.AppendLine();
    }

    /// <summary>Whether a path stays one literal argument inside double quotes, in every shell.</summary>
    private static bool Quotable(string path) => path.IndexOfAny(['"', '$', '`', '%', '!', '\n', '\r']) < 0;

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z")]
    private static partial Regex PlainName();
}
