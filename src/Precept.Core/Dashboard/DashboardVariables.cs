using System.Text.Json;

namespace Precept.Dashboard;

internal sealed record StoredVariable(string Name, string Value, bool Secret)
{
    /// <summary>The file it was imported from; null for one typed in.</summary>
    public string? Origin { get; init; }
}

/// <summary>One project's variables for one environment; a null environment is every environment.</summary>
internal sealed record StoredVariableSet(string? Environment, IReadOnlyList<StoredVariable> Variables);

/// <summary>Keyed by the project file rather than its id, so a hand-read file says whose variables these are.</summary>
internal sealed record StoredProjectVariables(string Path, IReadOnlyList<StoredVariableSet> Sets);

internal sealed record VariablesData(IReadOnlyList<StoredProjectVariables> Projects)
{
    public static VariablesData Empty { get; } = new([]);
}

/// <summary>What the dashboard holds for one project, or why a run cannot use it.</summary>
internal sealed record SavedVariables(string Project, IReadOnlyList<StoredVariableSet> Sets, string? Error)
{
    /// <summary>Whether the <see cref="Error"/> is only that nothing was ever saved, rather than something to put right.</summary>
    public bool NothingSaved { get; init; }

    /// <summary>What a run on <paramref name="environment"/> gets, in the shape of a file that held it.</summary>
    public VariablesFileResult On(string environment) => new(
        DashboardVariables.Merge(Sets, environment).ToDictionary(v => v.Variable.Name, v => v.Variable.Value, StringComparer.Ordinal),
        HasOtherSettings: false,
        Error: null);
}

/// <summary>
/// The file the dashboard keeps its run variables in, as everything that reads it does: the dashboard
/// that writes it, a run told to use it, and the MCP server that says what it holds.
/// </summary>
/// <remarks>
/// A run reads it only when <c>--precept-variables dashboard:&lt;project&gt;</c> names it. The project
/// is spelled out because a test app does not know which project file it was built from.
/// </remarks>
internal static class DashboardVariables
{
    public const string FileName = "dashboard-variables.json";

    /// <summary>What a <c>--precept-variables</c> value starts with to mean the dashboard, not a file.</summary>
    public const string Prefix = "dashboard:";

    public static string PathBeside(string addressFile) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(addressFile))!, FileName);

    /// <summary>What is saved for a project. Reads only: a file that will not parse is the dashboard's to move aside.</summary>
    /// <param name="project">The project file.</param>
    /// <param name="variable">Environment-variable lookup, which may say where the dashboard keeps its files.</param>
    public static SavedVariables For(string project, Func<string, string?> variable)
    {
        if (string.IsNullOrWhiteSpace(project))
        {
            return Refused(project, $"'{Prefix}' needs the test project's .csproj after it.");
        }

        var full = Path.GetFullPath(project.Trim());
        var path = PathBeside(DashboardAddressFile.ResolvePath(variable));

        IReadOnlyList<StoredVariableSet> sets;
        try
        {
            sets = File.Exists(path) ? SetsOf(Load(path), full) : [];
        }
        catch (JsonException)
        {
            // Without the parser's message, which can quote the file.
            return Refused(full, $"The dashboard's variables in '{path}' could not be read: the file is not valid.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Refused(full, $"The dashboard's variables in '{path}' could not be read: {ex.Message}");
        }

        if (sets.Count == 0)
        {
            return Refused(full, $"The dashboard has no variables saved for '{full}'.") with { NothingSaved = true };
        }

        // The dashboard checks names as it saves them, but the file can be edited by hand.
        return sets.SelectMany(set => set.Variables).Select(v => VariableNames.Problem(v.Name)).FirstOrDefault(p => p is not null) is { } problem
            ? Refused(full, problem)
            : new SavedVariables(full, sets, null);
    }

    private static SavedVariables Refused(string project, string error) => new(project, [], error);

    /// <summary>The file's content, with whatever a hand edit left out filled in.</summary>
    public static VariablesData Load(string path)
    {
        var data = JsonSerializer.Deserialize<VariablesData>(File.ReadAllBytes(path), DashboardProtocol.Json)
                   ?? throw new JsonException("the file holds no variables");

        return new VariablesData([.. (data.Projects ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p.Path))
            .Select(p => p with
            {
                Sets = [.. (p.Sets ?? []).Select(set => set with
                {
                    Variables = [.. (set.Variables ?? []).Where(v => !string.IsNullOrEmpty(v.Name)).Select(v => v with { Value = v.Value ?? "" })],
                })],
            })]);
    }

    public static IReadOnlyList<StoredVariableSet> SetsOf(VariablesData data, string projectPath)
    {
        var full = Path.GetFullPath(projectPath);
        return data.Projects.FirstOrDefault(p => SamePath(p.Path, full))?.Sets ?? [];
    }

    /// <summary>
    /// The every-environment set with the environment's own on top of it, each variable with whether
    /// it came from the former.
    /// </summary>
    public static IReadOnlyList<(StoredVariable Variable, bool ForAll)> Merge(IReadOnlyList<StoredVariableSet> sets, string? environment)
    {
        // Case-insensitive, as Windows and the settings binder both are: PRECEPT_WEB__HEADLESS in
        // the environment's set replaces Precept_Web__Headless from the every-environment set.
        var merged = new Dictionary<string, (StoredVariable, bool)>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in sets.Where(set => set.Environment is null).Concat(sets.Where(set => set.Environment == environment)))
        {
            foreach (var variable in set.Variables)
            {
                merged[variable.Name] = (variable, set.Environment is null);
            }
        }

        return [.. merged.Values];
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}

/// <summary>Which names a variable the dashboard sets may have.</summary>
internal static class VariableNames
{
    public const int MaxLength = 256;

    // Each of these decides something the dashboard has already decided for the run, or would have
    // the run tell the page something other than what it ran.
    private static readonly Dictionary<string, string> Owned = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PRECEPT_ENVIRONMENT"] = "The environment is picked beside the Run button, and a variable would have the run report one environment while holding the settings of another.",
        ["DOTNET_ENVIRONMENT"] = "The environment is picked beside the Run button, and a variable would have the run report one environment while holding the settings of another.",
        ["PRECEPT_DASHBOARD"] = "It decides whether the run can be followed at all, and the dashboard follows every run it starts.",
        ["PRECEPT_DASHBOARD_FILE"] = "It moves the dashboard's own files, and is read from where the dashboard was started.",
    };

    // Each steers the runtime or the loader rather than the suite: a startup hook, a profiler or a
    // preloaded library runs code of the variable's choosing in the test app. The page key is what
    // keeps a stranger from the Run button; this keeps one stolen key from being a way to load code.
    private static readonly string[] RuntimePrefixes = ["DOTNET_", "COMPLUS_", "CORECLR_", "COR_", "LD_", "DYLD_"];

    // Matched against the name with '_', '.', '-' and ':' taken out, so API_KEY and ApiKey are one word.
    // WEBHOOK because a webhook's address is its credential: anyone holding a Teams one can post to it.
    // AUTHORIZATION and COOKIE are the headers under Api:DefaultHeaders that carry one.
    private static readonly string[] SecretWords =
        ["PASSWORD", "PASSWD", "PWD", "SECRET", "TOKEN", "APIKEY", "ACCESSKEY", "PRIVATEKEY", "CONNECTIONSTRING", "CREDENTIAL", "WEBHOOK", "AUTHORIZATION", "COOKIE"];

    /// <summary>
    /// Whether a variable or settings key reads as a secret: an import starts it ticked, and the
    /// settings view hides its value. A guess from the name, and only ever a reason to hide more.
    /// </summary>
    public static bool LooksSecret(string name)
    {
        var word = new string([.. name.Where(char.IsAsciiLetterOrDigit)]).ToUpperInvariant();
        return SecretWords.Any(secret => word.Contains(secret, StringComparison.Ordinal));
    }

    /// <summary>
    /// What two spellings of one variable have in common. Unix tells names apart by case and the
    /// settings reader does not, so a process given <c>PRECEPT_SHOP__REGION</c> and
    /// <c>PRECEPT_Shop__Region</c> holds both and takes its setting from whichever is listed last.
    /// Other names keep their case there: <c>path</c> is not <c>PATH</c>.
    /// </summary>
    public static string Identity(string name) =>
        OperatingSystem.IsWindows() || name.StartsWith("PRECEPT_", StringComparison.OrdinalIgnoreCase) ? name.ToUpperInvariant() : name;

    /// <summary>Null when the name can be set, or why it cannot.</summary>
    public static string? Problem(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return "A variable needs a name.";
        }

        if (name.Length > MaxLength)
        {
            return $"A variable name can be at most {MaxLength} characters.";
        }

        // Letters, digits, '_', '.' and '-': the '-' because a dictionary key such as
        // PRECEPT_API__DEFAULTHEADERS__X-TENANT is a real setting, and no '=' or space, which a
        // process environment cannot hold in a name on every platform.
        if (char.IsAsciiDigit(name[0]) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-'))
        {
            return $"{name} is not a variable name. Use letters, digits, '_', '.' and '-', not starting with a digit.";
        }

        if (Owned.TryGetValue(name, out var why))
        {
            return $"{name} cannot be set here. {why}";
        }

        if (RuntimePrefixes.FirstOrDefault(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) is { } runtime)
        {
            return $"{name} cannot be set here. Variables starting {runtime} steer the .NET runtime or the loader rather than the tests.";
        }

        return null;
    }
}
