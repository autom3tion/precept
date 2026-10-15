namespace Precept.Dashboard;

/// <summary>
/// Paths with every link along them followed. <see cref="Path.GetFullPath(string)"/> resolves none,
/// and resolving only a file's own link misses a linked folder on the way to it, so a path is walked
/// a component at a time.
/// </summary>
internal static class RealPaths
{
    // A link chain longer than this is treated as a loop; the OS gives up at a similar depth.
    private const int MaxLinkHops = 40;

    public static readonly StringComparison Comparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    /// <summary>The path with every link along it followed, or null for a loop or an unreadable link.</summary>
    public static string? Resolve(string path)
    {
        var hops = 0;
        return Resolve(path, ref hops);
    }

    /// <summary>Whether <paramref name="path"/> lies below <paramref name="root"/>; neither is resolved here.</summary>
    public static bool IsInside(string path, string root) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, Comparison);

    /// <summary>
    /// Whether <paramref name="path"/>, links followed, lies below <paramref name="root"/>, links
    /// followed. The root is resolved too: on macOS the temp folder itself sits behind /var -> /private/var.
    /// False for anything that cannot be resolved, a path that is not fully qualified included.
    /// </summary>
    public static bool IsReallyInside(string path, string root)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(root))
        {
            return false;
        }

        try
        {
            return Resolve(path) is { } realPath && Resolve(root) is { } realRoot && IsInside(realPath, realRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static string? Resolve(string path, ref int hops)
    {
        var full = Path.GetFullPath(path);
        var current = Path.GetPathRoot(full)!;
        var parts = full[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            current = Path.Combine(current, part);
            FileSystemInfo entry = new FileInfo(current);
            if (entry.LinkTarget is not { } target)
            {
                continue;
            }

            if (++hops > MaxLinkHops)
            {
                return null;
            }

            // A relative target is relative to the link's folder, which is already real at this point;
            // the target may itself run through links, so it is walked again.
            var next = Resolve(Path.Combine(Path.GetDirectoryName(current)!, target), ref hops);
            if (next is null)
            {
                return null;
            }

            current = next;
        }

        return Path.TrimEndingDirectorySeparator(current);
    }
}
