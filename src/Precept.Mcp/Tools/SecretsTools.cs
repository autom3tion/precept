using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Precept.Dashboard;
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
        Finds where a Precept project's secrets for an environment are kept, in the Precept dashboard or
        in a .runsettings or .env file, and gives the command that runs the suite with them.

        Call this before running a suite against an environment that needs credentials, or when a run
        fails because a password, token or API key is missing. Secrets are deliberately not in
        precept.{environment}.json, so nothing in the project's settings shows that they are needed.

        Returns variable names, never values. Read-only. When it says to ask the user, ask: choosing
        the wrong source sends one environment's credentials to another.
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

        // The dashboard's first: they were saved for running this project, on that environment.
        IReadOnlyList<VariableSource> sources =
        [
            .. VariableSources.Saved(context, environment, IsBase(environment), variable, out var problem),
            .. VariableSources.Find(context, environment),
        ];
        var matches = Matching(sources, environment);
        var chosen = Choose(matches);

        var text = new StringBuilder();
        text.AppendLine($"# Secrets for {context.ProjectFile.Name}");
        text.AppendLine();

        if (problem is not null)
        {
            text.AppendLine($"WARNING: {problem} It may hold what this run needs. Tell the user.");
            text.AppendLine();
        }

        if (sources.Count == 0)
        {
            RenderNoSource(text, context);
        }
        else
        {
            RenderSources(text, sources, variable, git);
            RenderRun(text, context, chosen, matches, environment, variable);
        }

        RenderMissing(text, context, chosen is null ? sources : [chosen], variable);

        if (sources.Count > 0)
        {
            text.AppendLine(
                "Values are withheld on purpose. Do not open the file, or the dashboard's, or ask for a value in chat; " +
                "pass its path to the run as shown. Your shell's variables may differ from this server's.");
            text.AppendLine();
        }

        text.AppendLine($"Note: {PreceptVersions.Provenance(context)}");
        foreach (var note in context.Notes)
        {
            text.AppendLine($"Note: {note}");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// Whether a runner is from before <c>--precept-variables</c>. Versions are compared without
    /// their prerelease part, and 0.16.0-rc.1 was published before the option was added.
    /// </summary>
    private static bool LacksVariables(string version) =>
        PreceptVersions.IsOlderThan(version, MinimumRunner) || version.Split('+')[0] == "0.16.0-rc.1";

    private static bool IsBase(string? environment) =>
        BaseConfiguration.Equals(environment, StringComparison.OrdinalIgnoreCase);

    /// <summary>The one source that can be recommended without guessing, or null.</summary>
    private static VariableSource? Choose(VariableSource[] matches)
    {
        // A file nothing assigns to an environment is never recommended, even when it is the only
        // one: a run with it would go wherever precept.json points, with nobody told.
        if (matches is [{ Content.Error: null, Scope: not VariableScope.Unknown } only])
        {
            return only;
        }

        return matches is [{ IsDashboard: true } saved, .. var files] &&
               files.All(file =>
                   file.Content.Error is null &&
                   file.Scope == saved.Scope &&
                   string.Equals(file.Environment, saved.Environment, StringComparison.OrdinalIgnoreCase)) &&
               Lacking(saved, files).Count == 0
            ? saved
            : null;
    }

    /// <summary>
    /// What the files hold and the dashboard does not. The dashboard also overrides ordinary
    /// settings, so variables saved there are not by themselves a sign that the secrets are.
    /// </summary>
    private static IReadOnlyList<string> Lacking(VariableSource saved, IEnumerable<VariableSource> files) =>
    [
        .. files.SelectMany(file => file.Content.Variables.Keys)
            // A name the dashboard refuses, such as the one that picks the environment, is not missing from it.
            .Where(name => VariableNames.Problem(name) is null)
            .Except(saved.Content.Variables.Keys, StringComparer.OrdinalIgnoreCase),
    ];

    /// <summary>The sources for the environment asked for, or all of them when none was.</summary>
    private static VariableSource[] Matching(IReadOnlyList<VariableSource> sources, string? environment) =>
        environment is null ? [.. sources]
        : IsBase(environment) ? [.. sources.Where(source => source.Scope is VariableScope.Base)]
        : [.. sources.Where(source => environment.Equals(source.Environment, StringComparison.OrdinalIgnoreCase))];

    /// <summary>Why no file is recommended, and what to ask.</summary>
    private static string Question(VariableSource[] matches, string? environment)
    {
        var unreadable = matches.Count(source => source.Content.Error is not null);

        if (matches.Length > 0 && unreadable == matches.Length)
        {
            return "No file here can be used until it is corrected. Ask the user to fix it: the reason is given above.";
        }

        if (environment is null)
        {
            return matches.Length == 1
                ? "Nothing says which environment this file is for. Ask the user, and do not guess from its name."
                : "Ask the user which environment to run against. If that leaves more than one file, ask which to use.";
        }

        const string warning = "Do not pick one yourself: it may hold another environment's credentials.";

        if (unreadable == 0 && matches is [{ IsDashboard: true } saved, .. { Length: > 0 } files])
        {
            return $"The dashboard's variables for '{environment}' are not the only ones, and it does not hold " +
                   $"{string.Join(", ", Lacking(saved, files))}. Ask the user which source to use, or to import the file " +
                   "under Variables in the dashboard.";
        }

        return matches.Length == 0
            ? $"No file found is for '{environment}'. Ask the user whether one of these is meant for it. {warning}"
            : unreadable > 0
                ? $"No file is recommended, because one of the files for '{environment}' cannot be read and the other may " +
                  $"be out of date. Ask the user which to use. {warning}"
                : $"{matches.Length} files are for '{environment}'. Ask the user which to use. {warning}";
    }

    private static void RenderNoSource(StringBuilder text, ProjectContext context)
    {
        text.AppendLine(
            "**No known source of secrets was found.** The Precept dashboard has no variables saved for this project " +
            "that can be used here, and there is no .runsettings or .env file in:");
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
            "- Run precept-dashboard, open the project, and add them under Variables. They stay on this machine.");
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
        text.AppendLine("Found:");
        text.AppendLine();

        foreach (var source in sources)
        {
            var scope = source.Scope switch
            {
                VariableScope.Environment => $"environment '{source.Environment}'",
                VariableScope.Base => "the base configuration, with no environment",
                _ => "environment not known: neither the file nor its name says",
            };

            text.AppendLine(source.IsDashboard ? $"- {source.Path} (saved in the Precept dashboard)" : $"- {source.Path}");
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
                "and does not take the one found here.");
            text.AppendLine();
        }
    }

    private static void RenderRun(
        StringBuilder text,
        ProjectContext context,
        VariableSource? chosen,
        VariableSource[] matches,
        string? environment,
        Func<string, string?> variable)
    {
        if (chosen is null)
        {
            text.AppendLine(Question(matches, environment));
            text.AppendLine();
        }

        if (PreceptVersions.ForProject(context) is { } project && LacksVariables(project.Version))
        {
            text.AppendLine(
                (chosen is null ? string.Empty : $"Use {chosen.Path}. ") +
                $"The project is on Precept {project.Version}, and passing these to a run needs " +
                $"{MinimumRunner} or newer. Suggest the upgrade, or ask the user to run the suite where the variables are already set.");
            text.AppendLine();
            return;
        }

        if (chosen is null)
        {
            var named = environment is not null && !IsBase(environment) && PlainName().IsMatch(environment) ? environment : "<the environment>";
            text.AppendLine(
                $"Once the user has answered, add this to the run: --precept-variables \"<the file>\" --precept-environment {named}");
            if (matches.Any(source => source.IsDashboard))
            {
                text.AppendLine($"For the dashboard's, put {DashboardVariables.Prefix}{context.ProjectFile.FullName} in place of the file.");
            }

            text.AppendLine();
            return;
        }

        // Always stated, even when the file sets PRECEPT_ENVIRONMENT, because one already in the shell
        // would win over the file's and take these credentials somewhere else.
        // The dashboard's own spelling, because a run looks its set up by the exact name.
        var target = chosen.IsDashboard ? chosen.Environment : environment ?? chosen.Environment;

        if (chosen.Scope is VariableScope.Base)
        {
            var resolved = EnvironmentResolution.Resolve(context, variable: variable);
            target = resolved.Value!;

            if (IsBase(environment) && !target.Equals(PreceptSettings.DefaultEnvironment, StringComparison.OrdinalIgnoreCase))
            {
                text.AppendLine(
                    $"{chosen.Path} is for the base configuration, but a run of this project goes to '{target}', which " +
                    $"{resolved.Source} selects. Ask the user which environment these variables are for.");
                text.AppendLine();
                return;
            }

            text.AppendLine($"{(chosen.IsDashboard ? "These are for every environment" : "The file names no environment")}. This command runs against '{target}', which is what the project resolves to ({resolved.Source}).");
            text.AppendLine();
        }

        // An agent runs this line as it stands, and both the file's name and the environment inside it
        // were written by whoever could write to the folder.
        if (!Quotable(context.ProjectFile.FullName) || !Quotable(chosen.Path) || target is null || !PlainName().IsMatch(target))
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
            $"dotnet run --project \"{context.ProjectFile.FullName}\" -- --precept-variables \"{chosen.Path}\" " +
            $"--precept-environment {target}");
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

    /// <summary>
    /// Whether nothing in a path can end its double quotes or be expanded inside them, in bash, zsh,
    /// cmd or PowerShell. PowerShell takes the curly quotes for the straight one.
    /// </summary>
    private static bool Quotable(string path) =>
        path.IndexOfAny(['"', '\u201C', '\u201D', '\u201E', '$', '`', '%', '!', '\n', '\r']) < 0;

    [GeneratedRegex(@"\A[A-Za-z0-9][A-Za-z0-9._-]*\z")]
    private static partial Regex PlainName();
}
