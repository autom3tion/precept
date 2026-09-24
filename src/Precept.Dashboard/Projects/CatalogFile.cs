using System.Text.Json;

namespace Precept.Dashboard.Projects;

internal enum ProjectSource
{
    Folder,
    Run,
}

/// <summary>
/// The latest run of a project, as its card shows it. <c>Environment</c> and <c>StartedAt</c> are
/// optional because catalogs saved before they were recorded have neither.
/// </summary>
internal sealed record LastRun(int Passed, int Failed, int Skipped, DateTimeOffset At, string? Environment = null, DateTimeOffset? StartedAt = null);

internal sealed record CatalogData(
    IReadOnlyList<string> Folders,
    IReadOnlyList<CatalogEntry> Projects)
{
    public static CatalogData Empty { get; } = new([], []);
}

/// <summary>
/// One project the dashboard knows, as saved. A removed project is kept with <c>Removed</c> set rather
/// than deleted, so it stays off the list when a folder scan or a run finds it again.
/// </summary>
internal sealed record CatalogEntry(string Path, ProjectSource Source, bool Removed, LastRun? LastRun, int? TestCount = null);

/// <summary>The folders and projects the dashboard remembers across restarts.</summary>
internal static class CatalogFile
{
    public const string FileName = "dashboard-projects.json";

    public static string PathBeside(string addressFile) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(addressFile))!, FileName);

    /// <summary>
    /// The saved catalog, or an empty one. A file that will not parse is moved aside rather than
    /// overwritten by the next save, so a list the user built up by hand is never lost silently.
    /// </summary>
    public static CatalogData Read(string path, out string? problem)
    {
        problem = null;

        if (!File.Exists(path))
        {
            return CatalogData.Empty;
        }

        try
        {
            var data = JsonSerializer.Deserialize<CatalogData>(File.ReadAllBytes(path), DashboardProtocol.Json)
                       ?? throw new JsonException("the file holds no catalog");

            return new CatalogData(
                data.Folders ?? [],
                [.. (data.Projects ?? []).Where(entry => !string.IsNullOrWhiteSpace(entry.Path))]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file may be fine and only locked or unreadable for now; moving it aside would lose it.
            problem = $"The project list in {path} could not be read ({ex.Message}). The dashboard started with an empty list.";
            return CatalogData.Empty;
        }
        catch (JsonException ex)
        {
            var backup = path + ".bak";

            try
            {
                File.Move(path, backup, overwrite: true);
                problem = $"The project list in {path} could not be read ({ex.Message}). It was kept as {backup}, and the dashboard started with an empty list.";
            }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException)
            {
                problem = $"The project list in {path} could not be read ({ex.Message}), and could not be moved aside ({move.Message}). The dashboard started with an empty list.";
            }

            return CatalogData.Empty;
        }
    }

    /// <summary>
    /// Owner-only, like the address file: the folder paths say where someone keeps their code.
    /// </summary>
    public static void Write(string path, CatalogData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        // Written beside and moved into place, so a crash mid-write leaves the previous list intact.
        // Deleted first because a create mode applies only to a file that does not exist yet.
        var temporary = path + ".tmp";
        File.Delete(temporary);

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        {
            JsonSerializer.Serialize(stream, data, DashboardProtocol.Json);
        }

        File.Move(temporary, path, overwrite: true);
    }
}
