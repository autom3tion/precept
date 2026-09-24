namespace Precept.Dashboard.Projects;

public sealed record FolderSuggestions(IReadOnlyList<string> Names, string? Problem);

public sealed record PreviewedProject(string Name, string Folder);
