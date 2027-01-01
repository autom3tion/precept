namespace Precept.Dashboard;

internal enum RunRecordState
{
    Running,
    Finished,
}

/// <summary>
/// <c>run.json</c>: what a run is and how it ended. Written when the run starts and once more when
/// it ends, so a header still saying <see cref="RunRecordState.Running"/> for a process that is gone
/// is a run that crashed.
/// </summary>
internal sealed record RunRecordHeader
{
    public int Format { get; init; } = RunRecord.FormatVersion;

    public string RunId { get; init; } = "";

    public int Pid { get; init; }

    /// <summary>The pipe a tool can connect to while the run is going, or null when the run opened none.</summary>
    public string? Pipe { get; init; }

    public string PreceptVersion { get; init; } = "";

    /// <summary>The project file the run was built from, or empty when it could not be told.</summary>
    public string ProjectPath { get; init; } = "";

    public string Assembly { get; init; } = "";

    public string Environment { get; init; } = "";

    public int TestCount { get; init; }

    public int MaxParallelism { get; init; }

    public DateTimeOffset StartTime { get; init; }

    /// <summary>
    /// Where this run's tests wrote their files. A project setting a reader does not load, and the
    /// only folder a reader should open an artifact from.
    /// </summary>
    public string ArtifactDirectory { get; init; } = "";

    public RunRecordState State { get; init; }

    public DateTimeOffset? EndTime { get; init; }

    public int Passed { get; init; }

    public int Failed { get; init; }

    public int Skipped { get; init; }

    public int Inconclusive { get; init; }

    /// <summary>
    /// What failed the run without failing a test, such as an <c>[AfterSuite]</c> hook that threw, or
    /// null. The counts alone would call such a run passed, and its process exits with code 10.
    /// </summary>
    public string? Failure { get; init; }

    /// <summary>Results the counts include and the results file does not: the disk failed, or fell behind.</summary>
    public int MissingResults { get; init; }
}

/// <summary>One line of <c>results.jsonl</c>: a finished test.</summary>
internal sealed record RunRecordResult
{
    public string TestId { get; init; } = "";

    public string DisplayName { get; init; } = "";

    public string ClassName { get; init; } = "";

    public string Suite { get; init; } = "";

    public IReadOnlyList<string> Tags { get; init; } = [];

    public PreceptOutcome Outcome { get; init; }

    public DateTimeOffset StartTime { get; init; }

    public DateTimeOffset EndTime { get; init; }

    public long DurationMs { get; init; }

    public int Attempts { get; init; } = 1;

    public int MaxAttempts { get; init; } = 1;

    public string? SkipReason { get; init; }

    public DashboardFailure? Failure { get; init; }

    public IReadOnlyList<string> Messages { get; init; } = [];

    public IReadOnlyList<DashboardArtifact> Artifacts { get; init; } = [];
}

/// <summary>
/// The record a run leaves beside the built app, in a folder a tool can find from what MSBuild says
/// about the project. The run writes it and never reads it; whatever shows runs reads it and never
/// writes it, which is why both sides share this one definition.
/// </summary>
internal static class RunRecord
{
    /// <summary>Raised only for a change an older reader would misread. A new field is not such a change.</summary>
    public const int FormatVersion = 1;

    /// <summary>The most a header may weigh and still be read. A real one is a few hundred bytes.</summary>
    public const int MaxHeaderBytes = 1024 * 1024;

    public const string FolderName = "PreceptRuns";

    public const string HeaderFile = "run.json";

    public const string ResultsFile = "results.jsonl";

    public static void WriteHeader(string folder, RunRecordHeader header) =>
        OwnerOnlyFile.Write(Path.Combine(folder, HeaderFile), stream => JsonSerializer.Serialize(stream, header, DashboardProtocol.Json));

    public static RunRecordHeader? TryReadHeader(string folder)
    {
        try
        {
            // Shared as widely as the results are: on Windows a reader that holds the header any more
            // tightly makes the run's last write of it fail, and a finished run stays "running".
            using var stream = new FileStream(Path.Combine(folder, HeaderFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            // A record is a file in a project folder: whoever can write there can write this.
            return stream.Length > MaxHeaderBytes ? null : JsonSerializer.Deserialize<RunRecordHeader>(stream, DashboardProtocol.Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The result as one line, newline included, so an append is one write.</summary>
    public static byte[] SerializeResult(RunRecordResult result)
    {
        // The serializer escapes every control character, so the only newline is the one added here.
        var json = JsonSerializer.SerializeToUtf8Bytes(result, DashboardProtocol.Json);
        var line = new byte[json.Length + 1];
        json.CopyTo(line, 0);
        line[^1] = (byte)'\n';
        return line;
    }

    public static IReadOnlyList<RunRecordResult> ReadResults(string folder)
    {
        var path = Path.Combine(folder, ResultsFile);
        if (!File.Exists(path))
        {
            return [];
        }

        var results = new List<RunRecordResult>();

        // The run holds the file open for appending, so the reader must allow that or it cannot open it.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        foreach (var line in Lines(stream, DashboardProtocol.MaxMessageBytes))
        {
            try
            {
                if (JsonSerializer.Deserialize<RunRecordResult>(line, DashboardProtocol.Json) is { } result)
                {
                    results.Add(result);
                }
            }
            catch (JsonException)
            {
                // The last line of a run that was killed while writing it.
            }
        }

        return results;
    }

    /// <summary>
    /// The file's lines, without ever holding more than <paramref name="maxLineBytes"/> of one. A line
    /// longer than that is passed over: no run writes one, and a reader that took a line at its word
    /// would hold the whole of a file with no newline in it.
    /// </summary>
    private static IEnumerable<byte[]> Lines(Stream stream, int maxLineBytes)
    {
        var buffer = new byte[81920];
        var line = new MemoryStream();
        var skipping = false;

        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            var start = 0;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] != (byte)'\n')
                {
                    continue;
                }

                if (!skipping && line.Length + (i - start) <= maxLineBytes)
                {
                    line.Write(buffer, start, i - start);
                    if (line.Length > 0)
                    {
                        yield return line.ToArray();
                    }
                }

                line.SetLength(0);
                skipping = false;
                start = i + 1;
            }

            if (skipping)
            {
                continue;
            }

            if (line.Length + (read - start) > maxLineBytes)
            {
                skipping = true;
                line.SetLength(0);
            }
            else
            {
                line.Write(buffer, start, read - start);
            }
        }

        // No newline at the end: a line the run was still writing. Left to the parser to refuse.
        if (!skipping && line.Length > 0)
        {
            yield return line.ToArray();
        }
    }
}
