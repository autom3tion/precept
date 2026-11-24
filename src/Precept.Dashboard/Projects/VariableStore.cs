using System.Text.Json;

namespace Precept.Dashboard.Projects;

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

/// <summary>What a run is handed: the merged variables, or why the launch must not start.</summary>
internal sealed record ResolvedVariables(IReadOnlyDictionary<string, string> Variables, string? Problem)
{
    public static ResolvedVariables None { get; } = new(new Dictionary<string, string>(), null);
}

/// <summary>
/// The environment variables the dashboard hands the test apps it launches, per project and environment.
/// </summary>
/// <remarks>
/// <para>
/// A file of its own rather than part of <see cref="CatalogData"/>: these values are secrets, the
/// project list is the file people paste into a bug report, and a variables file that will not parse
/// must not take the project list aside with it.
/// </para>
/// <para>
/// Owner-only plaintext, the same protection the page key and the history database rely on. A secret
/// goes into the page and never comes back out: <see cref="View"/> leaves its value out, and an edit
/// that sends no value keeps the one stored.
/// </para>
/// </remarks>
internal sealed class VariableStore
{
    public const string FileName = "dashboard-variables.json";

    private readonly string? _path;
    private readonly Lock _gate = new();
    private VariablesData _data;

    // False when the file exists but could not be opened: saving now would overwrite variables the
    // user set and the dashboard only failed to read this time.
    private readonly bool _writable;

    /// <param name="path">The file; null keeps the variables in memory only, for a hub built without one.</param>
    public VariableStore(string? path)
    {
        _path = path;
        if (path is null)
        {
            _data = VariablesData.Empty;
            _writable = true;
            return;
        }

        _data = Read(path, out var problem, out _writable);
        LoadProblem = problem;
    }

    public static string PathBeside(string addressFile) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(addressFile))!, FileName);

    /// <summary>Why the saved variables could not be read when the dashboard started, if they could not.</summary>
    public string? LoadProblem { get; }

    /// <summary>Every set the project has, with secrets' values left out. Empty sets are not kept.</summary>
    public IReadOnlyList<VariableSetView> View(string projectPath)
    {
        lock (_gate)
        {
            return [.. SetsOf(projectPath).Select(set => new VariableSetView(
                set.Environment,
                [.. set.Variables.Select(v => new VariableView(v.Name, v.Secret ? null : v.Value, v.Secret) { Origin = v.Origin })]))];
        }
    }

    /// <summary>Whether the project has any variables at all; a page is replayed only the projects that do.</summary>
    public bool Has(string projectPath)
    {
        lock (_gate)
        {
            return SetsOf(projectPath).Count > 0;
        }
    }

    /// <summary>
    /// Replaces one set of the project's variables with <paramref name="edits"/>, and returns null, or
    /// returns why it was refused and changes nothing.
    /// </summary>
    public string? Save(string projectPath, string? environment, IReadOnlyList<VariableEdit> edits)
    {
        lock (_gate)
        {
            if (!_writable)
            {
                return "The saved variables could not be read when the dashboard started, so changes are not saved until it restarts.";
            }

            var existing = SetsOf(projectPath).FirstOrDefault(set => set.Environment == environment)?.Variables ?? [];
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<StoredVariable> variables = [];
            foreach (var edit in edits)
            {
                var name = edit.Name?.Trim() ?? "";
                if (VariableNames.Problem(name) is { } problem)
                {
                    return problem;
                }

                if (!seen.Add(name))
                {
                    return $"{name} is in the list twice.";
                }

                string value;
                if (edit.Value is { } given)
                {
                    value = given;
                }
                else if (existing.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase)) is { } kept)
                {
                    // Otherwise unticking Secret would be a way to read one: the next view sends what is no longer secret.
                    if (kept.Secret && !edit.Secret)
                    {
                        return $"To stop keeping {name} secret, type its value again.";
                    }

                    value = kept.Value;
                }
                else
                {
                    return $"{name} has no value.";
                }

                // A NUL ends the variable at the operating system, so the run would get part of it.
                if (value.Contains('\0', StringComparison.Ordinal))
                {
                    return $"The value of {name} has a NUL character in it.";
                }

                // A stored secret was checked when it was saved; one being kept is not checked again.
                if (edit.Value is not null && SettingsSchema.Default.ValueProblem(name, value) is { } wrong)
                {
                    return wrong;
                }

                variables.Add(new StoredVariable(name, value, edit.Secret) { Origin = OriginOf(edit.Origin) });
            }

            var full = Path.GetFullPath(projectPath);
            var others = SetsOf(projectPath).Where(set => set.Environment != environment);
            IReadOnlyList<StoredVariableSet> sets = variables.Count == 0
                ? [.. others]
                : [.. others, new StoredVariableSet(environment, variables)];
            sets = [.. sets.OrderBy(set => set.Environment is not null).ThenBy(set => set.Environment, StringComparer.Ordinal)];

            var projects = _data.Projects.Where(p => !SamePath(p.Path, full));
            var next = new VariablesData(sets.Count == 0 ? [.. projects] : [.. projects, new StoredProjectVariables(full, sets)]);

            if (_path is not null)
            {
                try
                {
                    OwnerOnlyFile.Write(_path, stream => JsonSerializer.Serialize(stream, next, DashboardProtocol.Json));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return $"The variables could not be saved ({ex.Message}).";
                }
            }

            _data = next;
            return null;
        }
    }

    /// <summary>
    /// What a run of the project on <paramref name="environment"/> is handed: the every-environment
    /// set, with the environment's own set on top of it. Names are checked again here, because the
    /// file is one anyone with the user's account can edit by hand.
    /// </summary>
    public ResolvedVariables Resolve(string projectPath, string environment)
    {
        lock (_gate)
        {
            var sets = SetsOf(projectPath);
            if (sets.Count == 0)
            {
                return ResolvedVariables.None;
            }

            // Case-insensitive, as Windows and the settings binder both are: PRECEPT_WEB__HEADLESS in
            // the environment's set replaces Precept_Web__Headless from the every-environment set.
            var merged = new Dictionary<string, (string Name, string Value)>(StringComparer.OrdinalIgnoreCase);
            foreach (var set in sets.Where(set => set.Environment is null).Concat(sets.Where(set => set.Environment == environment)))
            {
                foreach (var variable in set.Variables)
                {
                    if (VariableNames.Problem(variable.Name) is { } problem)
                    {
                        return new ResolvedVariables(new Dictionary<string, string>(), problem);
                    }

                    merged[variable.Name] = (variable.Name, variable.Value);
                }
            }

            return new ResolvedVariables(merged.Values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal), null);
        }
    }

    /// <summary>
    /// The variables a run on <paramref name="environment"/> gets, each with whether it came from the
    /// every-environment set: <see cref="Resolve"/>'s answer, for the settings view, values and all.
    /// The values never leave the dashboard for a secret; the view masks them.
    /// </summary>
    public IReadOnlyList<(StoredVariable Variable, bool ForAll)> Layered(string projectPath, string environment)
    {
        lock (_gate)
        {
            var merged = new Dictionary<string, (StoredVariable, bool)>(StringComparer.OrdinalIgnoreCase);
            var sets = SetsOf(projectPath);
            foreach (var set in sets.Where(set => set.Environment is null).Concat(sets.Where(set => set.Environment == environment)))
            {
                foreach (var variable in set.Variables)
                {
                    merged[variable.Name] = (variable, set.Environment is null);
                }
            }

            return [.. merged.Values];
        }
    }

    // A file name, for display: anything longer or stranger is not one, and is dropped rather than refused.
    private static string? OriginOf(string? origin) =>
        origin is { Length: > 0 and <= 260 } && !origin.Any(char.IsControl) ? origin : null;

    // Called with the gate held.
    private IReadOnlyList<StoredVariableSet> SetsOf(string projectPath)
    {
        var full = Path.GetFullPath(projectPath);
        return _data.Projects.FirstOrDefault(p => SamePath(p.Path, full))?.Sets ?? [];
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// The saved variables, or none. A file that will not parse is moved aside rather than overwritten
    /// by the next save, as the project list is.
    /// </summary>
    private static VariablesData Read(string path, out string? problem, out bool writable)
    {
        problem = null;
        writable = true;

        if (!File.Exists(path))
        {
            return VariablesData.Empty;
        }

        try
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            writable = false;
            problem = $"The run variables in {path} could not be read ({ex.Message}). Runs start without them until the dashboard restarts.";
            return VariablesData.Empty;
        }
        catch (JsonException ex)
        {
            var backup = path + ".bak";
            try
            {
                File.Move(path, backup, overwrite: true);
                problem = $"The run variables in {path} could not be read ({ex.Message}). They were kept as {backup}, and runs start without them.";
            }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException)
            {
                writable = false;
                problem = $"The run variables in {path} could not be read ({ex.Message}), and could not be moved aside ({move.Message}). Runs start without them until the dashboard restarts.";
            }

            return VariablesData.Empty;
        }
    }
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
        ["PRECEPT_DASHBOARD_FILE"] = "It moves the dashboard's own files, which a run never reads.",
    };

    // Each steers the runtime or the loader rather than the suite: a startup hook, a profiler or a
    // preloaded library runs code of the variable's choosing in the test app. The page key is what
    // keeps a stranger from the Run button; this keeps one stolen key from being a way to load code.
    private static readonly string[] RuntimePrefixes = ["DOTNET_", "COMPLUS_", "CORECLR_", "COR_", "LD_", "DYLD_"];

    // Matched against the name with '_', '.', '-' and ':' taken out, so API_KEY and ApiKey are one word.
    // WEBHOOK because a webhook's address is its credential: anyone holding a Teams one can post to it.
    private static readonly string[] SecretWords =
        ["PASSWORD", "PASSWD", "PWD", "SECRET", "TOKEN", "APIKEY", "ACCESSKEY", "PRIVATEKEY", "CONNECTIONSTRING", "CREDENTIAL", "WEBHOOK"];

    /// <summary>
    /// Whether a variable or settings key reads as a secret: an import starts it ticked, and the
    /// settings view hides its value. A guess from the name, and only ever a reason to hide more.
    /// </summary>
    public static bool LooksSecret(string name)
    {
        var word = new string([.. name.Where(char.IsAsciiLetterOrDigit)]).ToUpperInvariant();
        return SecretWords.Any(secret => word.Contains(secret, StringComparison.Ordinal));
    }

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
