namespace Precept.Files;

/// <summary>
/// CSV files for tests: one written from a data table for the system under test to import, one it
/// exported read back as rows, one it already has with a row appended.
/// </summary>
/// <remarks>
/// <para>
/// The same rows as everywhere in the module — a Reqnroll <c>table.Rows</c>, a <c>Db.QueryAsync</c>
/// result, dictionaries, objects — and the same places: a bare name is written into the running
/// test's artifact directory and attached to its result, and read from there first, then from
/// beside the test binary.
/// </para>
/// <para>
/// Reading and writing follow RFC 4180: a field holding the delimiter, a quote or a line break is
/// quoted, a quote inside one is doubled, and both are undone on the way back in. The delimiter is
/// <c>Files:CsvDelimiter</c> unless the call names one. CSV has no types: every cell reads as text,
/// and <see cref="CsvFile.Rows{T}"/> converts on the way into a property.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var path = await Csv.WriteAsync("clients.csv", table.Rows);
///
/// var export = Csv.Open("export.csv", delimiter: ";");
/// await Assert.That(export).ToContainRowsAsync(table.Rows);
/// </code>
/// </example>
public static class Csv
{
    /// <summary>A new, empty file.</summary>
    /// <param name="delimiter">The field separator, or <see langword="null"/> for <c>Files:CsvDelimiter</c>.</param>
    public static CsvFile New(string? delimiter = null) => new(Delimiter(delimiter), path: null);

    /// <summary>Parses CSV text, the first record as the header.</summary>
    public static CsvFile Parse(string text, string? delimiter = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        var file = New(delimiter);
        file.Load(text);
        return file;
    }

    /// <summary>
    /// Opens a file. A relative <paramref name="path"/> is looked for in the running test's artifact
    /// directory, then beside the test binary, then in the current directory.
    /// </summary>
    /// <exception cref="FileNotFoundException">None of those places has it.</exception>
    public static CsvFile Open(string path, string? delimiter = null)
    {
        FileLocations.EnsureRegistered();
        var resolved = FileLocations.ForReading(path);
        var file = new CsvFile(Delimiter(delimiter), resolved);
        file.Load(File.ReadAllText(resolved));
        return file;
    }

    /// <summary>Opens CSV from a stream — a download, an API response body — read as UTF-8.</summary>
    public static CsvFile Open(Stream content, string? delimiter = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        FileLocations.EnsureRegistered();

        using var reader = new StreamReader(content, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return Parse(reader.ReadToEnd(), delimiter);
    }

    /// <summary>
    /// Writes rows to a new file and returns the path. The columns are the keys of dictionary-shaped
    /// rows in the order first seen, or the public properties of objects in declaration order.
    /// </summary>
    public static async Task<string> WriteAsync<T>(string fileName, IEnumerable<T> rows, string? delimiter = null)
    {
        var file = New(delimiter);
        file.AddRows(rows);
        return await file.SaveAsync(fileName).ConfigureAwait(false);
    }

    /// <summary>Reads a file as rows, the first record as the column names, every cell as text.</summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Read(string path, string? delimiter = null) =>
        Open(path, delimiter).Rows();

    /// <summary>Reads a file as objects, columns matched to properties by name and converted to their types.</summary>
    public static IReadOnlyList<T> Read<T>(string path, string? delimiter = null)
        where T : new() =>
        Open(path, delimiter).Rows<T>();

    private static string Delimiter(string? delimiter)
    {
        var chosen = delimiter ?? FileLocations.Settings().CsvDelimiter;

        if (string.IsNullOrEmpty(chosen) || chosen.Contains('"') || chosen.Contains('\n') || chosen.Contains('\r'))
        {
            throw new ArgumentException(
                $"'{chosen}' cannot separate CSV fields. Files:CsvDelimiter and the delimiter argument take a comma, a semicolon, a tab — anything but a quote or a line break.",
                nameof(delimiter));
        }

        return chosen;
    }
}
