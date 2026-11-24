namespace Precept.Dashboard.Projects;

/// <summary>
/// One setting of a project on one environment, layer by layer, in the order a run applies them:
/// the default, <c>precept.json</c>, the environment's overlay, the <c>PRECEPT_*</c> variables the
/// dashboard itself was started with, and the variables it hands the run. Each layer is null where it
/// says nothing. When <see cref="Hidden"/> is set every value that is set reads as a mask instead.
/// </summary>
public sealed record SettingRow(string Key, string Variable)
{
    /// <summary><c>boolean</c>, <c>integer</c>, <c>string</c>, <c>object</c> or <c>array</c>; null for a key the schema does not know.</summary>
    public string? Type { get; init; }

    public IReadOnlyList<string>? Choices { get; init; }

    public string? Description { get; init; }

    /// <summary>Whether the dashboard's Precept knows the key, as opposed to a project's own section or a key it misspelled.</summary>
    public bool Known { get; init; }

    public string? Default { get; init; }

    public string? Base { get; init; }

    public string? Overlay { get; init; }

    /// <summary>From the dashboard's own environment, which every run it starts inherits.</summary>
    public string? Inherited { get; init; }

    /// <summary>From the dashboard's run variables.</summary>
    public string? Override { get; init; }

    /// <summary>The override is in the set every environment gets, rather than this environment's own.</summary>
    public bool OverrideForAll { get; init; }

    /// <summary>The value a run gets, or null when nothing sets it and the schema states no default.</summary>
    public string? Effective { get; init; }

    /// <summary>Which layer <see cref="Effective"/> comes from: <c>default</c>, <c>base</c>, <c>overlay</c>, <c>inherited</c> or <c>override</c>.</summary>
    public string? Source { get; init; }

    /// <summary>The name reads as a secret, or the override is one: every value is masked.</summary>
    public bool Hidden { get; init; }

    /// <summary>Why the page offers no Override, if it does not.</summary>
    public string? CannotOverride { get; init; }
}

/// <summary>A project's settings on one environment, as the settings view shows them.</summary>
public sealed record SettingsView(string Environment, string BaseFile, string OverlayFile, IReadOnlyList<SettingRow> Rows, IReadOnlyList<string> Notes);
