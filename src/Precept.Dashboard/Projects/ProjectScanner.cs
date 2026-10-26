namespace Precept.Dashboard.Projects;

internal sealed record ScanResult(IReadOnlyList<string> Projects, string? Note);

/// <summary>
/// Finds Precept test projects under a folder by reading files only. Nothing here runs MSBuild: a
/// folder can hold hundreds of projects, and evaluating each one just to list it would take minutes.
/// </summary>
internal static class ProjectScanner
{
    public const int MaxDepth = 8;
    public const int MaxCandidates = 500;

    private static readonly string[] SkippedNames = ["bin", "obj", "node_modules"];

    // Symlinks are skipped so a link back up the tree cannot make the walk endless, and hidden
    // folders because that is where tools keep their caches.
    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
    };

    public static ScanResult Scan(string folder, CancellationToken ct, Action<int>? onFolder = null, Action<string>? onFound = null)
    {
        var found = new List<string>();
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((Path.GetFullPath(folder), 0));
        var looked = 0;

        while (pending.TryPop(out var current))
        {
            ct.ThrowIfCancellationRequested();

            string[] files;
            string[] directories;
            try
            {
                files = [.. Directory.EnumerateFiles(current.Path, "*.csproj", Options).Order(StringComparer.Ordinal)];
                directories = current.Depth < MaxDepth
                    ? [.. Directory.EnumerateDirectories(current.Path, "*", Options).Where(IsSearched).Order(StringComparer.Ordinal)]
                    : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            finally
            {
                onFolder?.Invoke(++looked);
            }

            foreach (var file in files.Where(IsCandidate))
            {
                if (found.Count == MaxCandidates)
                {
                    return new ScanResult(found, $"Stopped after {MaxCandidates} projects. Add a narrower folder.");
                }

                found.Add(file);
                onFound?.Invoke(file);
            }

            // Pushed in reverse so the walk visits folders in name order.
            foreach (var directory in directories.Reverse())
            {
                pending.Push((directory, current.Depth + 1));
            }
        }

        return new ScanResult(found, null);
    }

    /// <summary>
    /// A textual check, deliberately loose: a package reference, a project reference into a source
    /// checkout and a property that names the package all mention it, and inspection sorts out the rest.
    /// </summary>
    public static bool IsCandidate(string csprojPath)
    {
        try
        {
            return File.ReadAllText(csprojPath).Contains("Precept.TestPlatform", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsSearched(string directory)
    {
        var name = Path.GetFileName(directory);

        return !name.StartsWith('.') && !SkippedNames.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
}
