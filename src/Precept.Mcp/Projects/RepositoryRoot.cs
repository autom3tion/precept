namespace Precept.Mcp.Projects;

/// <summary>Finds the folder a person would run <c>dotnet test</c> from.</summary>
internal static class RepositoryRoot
{
    /// <summary>
    /// The nearest directory at or above <paramref name="start"/> that looks like the top of a
    /// repository or a solution: a <c>.git</c>, or a solution file. Null when nothing above the
    /// project says where a person would run <c>dotnet test</c> from.
    /// </summary>
    public static DirectoryInfo? Find(DirectoryInfo? start)
    {
        for (var directory = start; directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, ".git")) ||
                File.Exists(Path.Combine(directory.FullName, ".git")) ||
                directory.EnumerateFiles("*.sln").Any() ||
                directory.EnumerateFiles("*.slnx").Any())
            {
                return directory;
            }
        }

        return null;
    }
}
