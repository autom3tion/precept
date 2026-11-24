namespace Precept.Dashboard.Projects;

/// <summary>
/// One environment variable the dashboard hands a project's test app. A secret's <see cref="Value"/>
/// is always null on the wire: the page can set one, and is never sent it back.
/// </summary>
public sealed record VariableView(string Name, string? Value, bool Secret);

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
public sealed record VariableEdit(string Name, string? Value, bool Secret);
