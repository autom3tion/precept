using Precept.Dashboard.Projects;

namespace Precept.Dashboard;

/// <summary>One page command, over the wire. Not every field applies to every <see cref="Kind"/>.</summary>
public sealed record UiCommand(string? Kind, string? Run, string? TestId, string? Name, string? Mode, string? Path, string? Id)
{
    /// <summary>
    /// The largest command the dashboard reads, in bytes of JSON. It closes the page's connection on a
    /// larger one, so a page checks before it sends what a reader can make large.
    /// </summary>
    public const int MaxBytes = 64 * 1024;

    /// <summary>
    /// A run's environment; null for the project's default. For <c>setVariables</c>, the set's
    /// environment; null for the set every environment gets.
    /// </summary>
    public string? Environment { get; init; }

    /// <summary>For <c>setVariables</c>: the whole set, replacing what was saved.</summary>
    public IReadOnlyList<VariableEdit>? Variables { get; init; }

    /// <summary>A run's scope: "all", "suite", "tag" or "tests".</summary>
    public string? Scope { get; init; }

    public IReadOnlyList<string>? ClassNames { get; init; }

    public IReadOnlyList<string>? Tags { get; init; }

    public IReadOnlyList<string>? TestIds { get; init; }

    /// <summary>Which preview this command belongs to, so a reply can be matched to it and old ones ignored.</summary>
    public string? PreviewId { get; init; }

    /// <summary>Correlates a per-page reply, such as <c>testSource</c>, or a <c>setVariables</c>, with the request that asked for it.</summary>
    public string? RequestId { get; init; }

    /// <summary>For <c>history</c>: only runs that started before this. Null asks for the newest.</summary>
    public DateTimeOffset? Before { get; init; }

    /// <summary>For <c>setRetention</c>: how many days a run is kept.</summary>
    public int? Days { get; init; }
}
