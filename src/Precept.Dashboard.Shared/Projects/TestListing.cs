namespace Precept.Dashboard.Projects;

/// <summary>What the page shows of a project's tests, and how far to trust it.</summary>
public sealed record TestListing(
    IReadOnlyList<ListedTestView> Tests,
    string? PreceptVersion,
    bool NamesOnly,
    bool FromLastGoodBuild,
    string? Note,
    DateTimeOffset ListedAt);

public sealed record ListedTestView(
    string Id,
    string Name,
    string Suite,
    string ClassName,
    IReadOnlyList<string> Tags,
    string? File,
    int? Line,
    int MaxAttempts);
