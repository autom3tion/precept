namespace Precept.Dashboard.Projects;

/// <summary>
/// One environment variable the dashboard hands a project's test app. A secret's <see cref="Value"/>
/// is always null on the wire: the page can set one, and is never sent it back.
/// </summary>
public sealed record VariableView(string Name, string? Value, bool Secret)
{
    /// <summary>The file it was imported from, such as <c>test.runsettings</c>; null for one typed in.</summary>
    public string? Origin { get; init; }
}

/// <summary>
/// The variables of one project for one environment, or for every environment when
/// <see cref="Environment"/> is null. A run gets the every-environment set first, and the picked
/// environment's on top of it.
/// </summary>
public sealed record VariableSetView(string? Environment, IReadOnlyList<VariableView> Variables);

/// <summary>
/// One variable as the page asks for it to be saved. A null <see cref="Value"/> keeps the value already
/// stored under that name, which is how a secret the page was never sent survives an edit of its set.
/// </summary>
public sealed record VariableEdit(string Name, string? Value, bool Secret)
{
    /// <summary>The file it was imported from; null for one typed in.</summary>
    public string? Origin { get; init; }
}

/// <summary>
/// What a <c>.runsettings</c> or <c>.env</c> file holds, as the dashboard read it for the page: the environment
/// variables it sets, and everything it would have set that is not taken, each with why. Nothing is
/// saved by reading a file; the page puts these into the set it is editing, and Save stores them.
/// </summary>
public sealed record VariablesImport(IReadOnlyList<ImportedVariable> Variables, IReadOnlyList<SkippedSetting> Skipped, string? Problem);

/// <summary>One variable a file sets. <see cref="Secret"/> is the dashboard's guess from the name.</summary>
public sealed record ImportedVariable(string Name, string Value, bool Secret);

/// <summary>Something in a file that is not imported, and why.</summary>
public sealed record SkippedSetting(string Name, string Reason);
