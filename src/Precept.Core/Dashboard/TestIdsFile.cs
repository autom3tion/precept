namespace Precept.Dashboard;

/// <summary>
/// The file <c>--precept-tests-file</c> takes: one test id a line, either as it is or as a JSON string.
/// </summary>
/// <remarks>
/// An id holds the values of its row, and a value may hold a line break. Written as it is, such an id
/// became two that match nothing, and its test was left out of the run without a word. No id starts
/// with a quote, because it starts with a type name, so a line that does is a JSON string.
/// </remarks>
internal static class TestIdsFile
{
    /// <summary>
    /// Writes the ids, as JSON only where the plain form would not survive: a runner from before 1.0
    /// reads nothing but the plain form.
    /// </summary>
    public static void Write(string path, IEnumerable<string> ids) =>
        OwnerOnlyFile.Write(path, stream =>
        {
            using var writer = new StreamWriter(stream);
            foreach (var id in ids)
            {
                writer.WriteLine(IsPlain(id) ? id : JsonSerializer.Serialize(id));
            }
        });

    /// <summary>Reads the ids. Blank lines are skipped.</summary>
    /// <exception cref="FormatException">A line starts with a quote and is not a JSON string.</exception>
    public static IReadOnlySet<string> Read(string path)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var number = 0;

        foreach (var line in File.ReadAllLines(path).Select(line => line.Trim()))
        {
            number++;

            if (line.StartsWith('"'))
            {
                try
                {
                    ids.Add(JsonSerializer.Deserialize<string>(line)!);
                }
                catch (JsonException ex)
                {
                    throw new FormatException($"line {number} starts with a quote but is not a JSON string: {line}", ex);
                }
            }
            else if (line.Length > 0)
            {
                ids.Add(line);
            }
        }

        return ids;
    }

    private static bool IsPlain(string id) =>
        id.Length > 0 && !id.StartsWith('"') && !id.Any(char.IsControl) && id.Trim().Length == id.Length;
}
