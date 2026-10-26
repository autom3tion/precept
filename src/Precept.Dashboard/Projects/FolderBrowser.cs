namespace Precept.Dashboard.Projects;

// Folder is the path the search resolved to, the form a FolderView carries. The page cannot expand
// "~" itself, and without it could not tell that ~/work is the /Users/me/work already on the list.
internal sealed record FolderPreview(int Found, bool Truncated, string? Problem, string? Folder = null);

/// <summary>
/// What the Add folder dialog asks about a path while it is typed. Both answers read directory entries
/// only: a suggestion never names a file, and a preview never starts MSBuild, so a folder is shown before
/// the dashboard trusts it with anything.
/// </summary>
internal static class FolderBrowser
{
    public const int MaxSuggestions = 50;

    /// <summary>How many of a folder's folders a listing holds: more than anyone reads, few enough to send at once.</summary>
    public const int MaxListed = 500;

    /// <summary>
    /// Set only by a test, called synchronously right before a found candidate reaches
    /// <see cref="PreviewAsync(string, Action{PreviewedProject}, CancellationToken, string?, Action{int}?)"/>'s
    /// own callback. Its only use is holding a preview's scan open — until released or the preview's own
    /// token is cancelled — so a test can prove a scan really stops, rather than merely finishing fast
    /// enough that nothing could tell the difference. Never set in production, and filtered by the
    /// caller on the folder under test so an unrelated preview running at the same time is unaffected.
    /// </summary>
    internal static Action<string, CancellationToken>? TestFoundHook { get; set; }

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

    /// <summary>
    /// A folder as the dialog browses it: its folders, the way up, and the places to start from.
    /// Like <see cref="Suggest"/> it reads directory entries only, never names a file, and leaves
    /// out hidden folders and links, so a folder is shown before the dashboard trusts it with
    /// anything. An empty path is the home folder.
    /// </summary>
    public static FolderListing Browse(string path, string? home = null)
    {
        home = ProjectCatalog.ExpandHome("~", home);
        var places = Places(home);
        FolderListing Refused(string why) => new(null, null, [], [], false, places, why);

        var asked = string.IsNullOrWhiteSpace(path) ? home : ProjectCatalog.ExpandHome(path, home);
        if (string.IsNullOrWhiteSpace(asked) || !Path.IsPathFullyQualified(asked))
        {
            return Refused("Use a full path, like ~/work.");
        }

        // GetFullPath walks any "..", so the answer names where the path led, not what was typed.
        // A path no file system could hold (a NUL in it) is not there either: said so, not thrown,
        // because the page waits for an answer.
        string full;
        try
        {
            full = Path.GetFullPath(asked);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Refused("No folder here.");
        }

        var root = Path.GetPathRoot(full) ?? "";
        if (full.Length > root.Length)
        {
            full = Path.TrimEndingDirectorySeparator(full);
        }

        if (!Directory.Exists(full))
        {
            return Refused("No folder here.");
        }

        try
        {
            // Sorted before the cap: the first five hundred by name, not whichever the disk gave first.
            var names = Directory.EnumerateDirectories(full, "*", Options)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(name => !name.StartsWith('.'))
                .Order(StringComparer.OrdinalIgnoreCase)
                .Take(MaxListed + 1)
                .ToList();
            return new FolderListing(
                full,
                full.Length > root.Length ? Path.GetDirectoryName(full) : null,
                Crumbs(full, root),
                [.. names.Take(MaxListed).Select(name => new FolderEntry(name, Path.Combine(full, name)))],
                names.Count > MaxListed,
                places,
                null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Refused("Can't read this folder.");
        }
    }

    // From the root down to the folder itself, each with the path a click on it asks for.
    private static List<FolderEntry> Crumbs(string full, string root)
    {
        var crumbs = new List<FolderEntry> { new(root, root) };
        var at = root;
        foreach (var part in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            at = Path.Combine(at, part);
            crumbs.Add(new FolderEntry(part, at));
        }

        return crumbs;
    }

    private static string[] Roots()
    {
        if (!OperatingSystem.IsWindows())
        {
            return ["/"];
        }

        try
        {
            return Directory.GetLogicalDrives();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The places are a convenience; a listing without the drives is still a listing.
            return [];
        }
    }

    // Home, the two folders under it most people keep work in when they exist, and the roots: on
    // Windows the drives, elsewhere the one root. Not every mount point: a Mac has a dozen nobody browses.
    private static List<FolderEntry> Places(string home)
    {
        var places = new List<FolderEntry> { new("Home", home) };
        foreach (var name in new[] { "Desktop", "Documents" })
        {
            var folder = Path.Combine(home, name);
            if (Directory.Exists(folder))
            {
                places.Add(new FolderEntry(name, folder));
            }
        }

        foreach (var root in Roots())
        {
            // Home can be a root itself (a service account's, a container's): said once.
            if (places.All(place => place.Path != root))
            {
                places.Add(new FolderEntry(root, root));
            }
        }

        return places;
    }

    public static Task<FolderPreview> PreviewAsync(string path, Action<PreviewedProject> onFound, CancellationToken ct, string? home = null, Action<int>? onFolder = null)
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
            var scan = ProjectScanner.Scan(full, ct, onFolder: onFolder, onFound: file =>
            {
                count++;
                TestFoundHook?.Invoke(file, ct);
                var folder = Path.GetRelativePath(full, Path.GetDirectoryName(file)!);
                onFound(new PreviewedProject(Path.GetFileNameWithoutExtension(file), folder));
            });
            return new FolderPreview(count, scan.Note is not null, null, full);
        }, ct);
    }
}
