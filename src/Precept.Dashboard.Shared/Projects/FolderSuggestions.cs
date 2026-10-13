namespace Precept.Dashboard.Projects;

public sealed record FolderSuggestions(IReadOnlyList<string> Names, string? Problem);

public sealed record PreviewedProject(string Name, string Folder);

/// <summary>A folder by the name to show and the full path to ask for next.</summary>
public sealed record FolderEntry(string Name, string Path);

/// <summary>
/// One folder as the Add folder dialog browses it. Every path in it is full and was worked out by
/// the dashboard, so the page never joins or splits one: it shows a name and sends back the path
/// beside it. <see cref="Folder"/> is null when the path could not be listed, and
/// <see cref="Problem"/> says why; <see cref="Places"/> are sent even then, as the way out.
/// </summary>
public sealed record FolderListing(
    string? Folder,
    string? Parent,
    IReadOnlyList<FolderEntry> Crumbs,
    IReadOnlyList<FolderEntry> Folders,
    bool Truncated,
    IReadOnlyList<FolderEntry> Places,
    string? Problem);
