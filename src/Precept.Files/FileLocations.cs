namespace Precept.Files;

/// <summary>
/// Where a file name points. A test hands the module bare names — <c>clients.xlsx</c> — and the
/// module decides where that is, the same way for Excel and for XML.
/// </summary>
/// <remarks>
/// A file a test writes goes into the test's artifact directory: that is where its screenshots and
/// logs already go, it is unique to the test, so parallel scenarios writing <c>import.xlsx</c> do not
/// overwrite each other, and a file there is one <see cref="PreceptTestContext.AddArtifact"/> away
/// from the report. A file a test reads is looked for in that directory first, because the file it
/// most often reads back is the one it just wrote, then beside the test binary, where a fixture
/// copied to the output directory lives.
/// </remarks>
internal static class FileLocations
{
    /// <summary>The settings in force, from the running test's services.</summary>
    /// <exception cref="InvalidOperationException">
    /// A test is running and the module was never registered. Outside a test — a run-level hook, a
    /// project's own unit tests — the defaults apply, since there is no container to have registered
    /// anything in.
    /// </exception>
    public static PreceptFilesSettings Settings()
    {
        if (PreceptTestContext.Current is not { } test)
        {
            return new PreceptFilesSettings();
        }

        return test.Services.GetService(typeof(PreceptFilesSettings)) as PreceptFilesSettings
            ?? throw new InvalidOperationException(
                "Precept.Files is not registered. Call services.AddPreceptFiles() from your IPreceptStartup.");
    }

    /// <summary>
    /// Fails now, inside a test, if the module was never registered — rather than on the first call
    /// that happens to read a setting. Every file type's constructor calls this, so the failure lands
    /// on the first thing a step does with the module whichever file type that is, and the message
    /// is the same one each time. Outside a test there is nothing to check.
    /// </summary>
    public static void EnsureRegistered() => _ = Settings();

    /// <summary>The full path a file should be written to, its directory created.</summary>
    public static string ForWriting(string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var path = Path.IsPathRooted(fileName)
            ? fileName
            : PreceptTestContext.Current is { } test
                ? Path.Combine(test.ArtifactDirectory, fileName)
                : Path.GetFullPath(fileName);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>The full path of an existing file, wherever the name was meant to point.</summary>
    /// <exception cref="FileNotFoundException">Nowhere it could have meant has the file.</exception>
    public static string ForReading(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (Path.IsPathRooted(path))
        {
            return File.Exists(path)
                ? path
                : throw new FileNotFoundException($"There is no file at '{path}'.", path);
        }

        var candidates = new List<string>();

        if (PreceptTestContext.Current is { } test)
        {
            candidates.Add(Path.Combine(test.ArtifactDirectory, path));
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, path));
        candidates.Add(Path.GetFullPath(path));

        return candidates.FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException(
                $"No file named '{path}' in any of the places it could mean: " +
                $"{string.Join(", ", candidates.Distinct(StringComparer.Ordinal))}. " +
                "A fixture file needs CopyToOutputDirectory to reach the test binary.",
                path);
    }

    /// <summary>Records a file the module has just written, when a test is running and asked for it.</summary>
    public static void Written(string path, string description)
    {
        if (PreceptTestContext.Current is not { } test)
        {
            return;
        }

        test.Log($"Wrote {path}");

        if (Settings().AttachWrittenFiles)
        {
            test.AddArtifact(path, description);
        }
    }
}
