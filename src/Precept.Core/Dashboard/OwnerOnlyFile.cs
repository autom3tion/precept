namespace Precept.Dashboard;

/// <summary>
/// The files a dashboard and a run hand each other: readable by their owner only, since they carry
/// the page key, test names and paths, and never seen half-written by whoever polls them.
/// </summary>
internal static class OwnerOnlyFile
{
    /// <summary>
    /// Writes beside <paramref name="path"/> and moves into place, so a reader never sees part of the
    /// file. Deleted first because a create mode applies only to a file that does not exist yet.
    /// </summary>
    public static void Write(string path, Action<Stream> write)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        var temporary = full + ".tmp";
        File.Delete(temporary);

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temporary, options))
        {
            write(stream);
        }

        File.Move(temporary, full, overwrite: true);
    }
}
