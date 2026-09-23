namespace Precept.Dashboard.Projects;

internal sealed record FolderSuggestions(IReadOnlyList<string> Names, string? Problem);
internal sealed record PreviewedProject(string Name, string Folder);
internal sealed record FolderPreview(int Found, bool Truncated, string? Problem);

/// <summary>
/// What the Add folder dialog asks about a path while it is typed. Both answers read directory entries
/// only: a suggestion never names a file, and a preview never starts MSBuild, so a folder is shown before
/// the dashboard trusts it with anything.
/// </summary>
internal static class FolderBrowser
{
    public const int MaxSuggestions = 50;

    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
    };

    public static FolderSuggestions Suggest(string partial, string? home = null)
    {
        var expanded = ProjectCatalog.ExpandHome(partial, home);
        if (string.IsNullOrWhiteSpace(expanded) || !Path.IsPathFullyQualified(expanded))
        {
            return new FolderSuggestions([], null);
        }

        var endsInSeparator = expanded.EndsWith(Path.DirectorySeparatorChar) || expanded.EndsWith(Path.AltDirectorySeparatorChar);
        var parent = endsInSeparator ? expanded : Path.GetDirectoryName(expanded);
        var prefix = endsInSeparator ? "" : Path.GetFileName(expanded);
        if (parent is null || !Directory.Exists(parent))
        {
            return new FolderSuggestions([], null);
        }

        try
        {
            var names = Directory.EnumerateDirectories(parent, "*", Options)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !name.StartsWith('.') && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Take(MaxSuggestions)
                .ToList();
            return new FolderSuggestions(names, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new FolderSuggestions([], "Can't read this folder.");
        }
    }

    public static Task<FolderPreview> PreviewAsync(string path, Action<PreviewedProject> onFound, CancellationToken ct, string? home = null)
    {
        ct.ThrowIfCancellationRequested();
        var full = ProjectCatalog.ExpandHome(path, home);
        if (string.IsNullOrWhiteSpace(full) || !Path.IsPathFullyQualified(full))
        {
            return Task.FromResult(new FolderPreview(0, false, "Use a full path, like ~/work."));
        }

        full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(full));
        if (!Directory.Exists(full))
        {
            return Task.FromResult(new FolderPreview(0, false, "No folder here."));
        }

        try
        {
            // The scan skips what it cannot read, so an unreadable root would look like an empty folder.
            using var probe = Directory.EnumerateFileSystemEntries(full).GetEnumerator();
            probe.MoveNext();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new FolderPreview(0, false, "Can't read this folder."));
        }

        return Task.Run(() =>
        {
            var count = 0;
            var scan = ProjectScanner.Scan(full, ct, onFound: file =>
            {
                count++;
                var folder = Path.GetRelativePath(full, Path.GetDirectoryName(file)!);
                onFound(new PreviewedProject(Path.GetFileNameWithoutExtension(file), folder));
            });
            return new FolderPreview(count, scan.Note is not null, null);
        }, ct);
    }
}
