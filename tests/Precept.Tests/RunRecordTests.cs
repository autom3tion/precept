using System.Text;
using Precept.Dashboard;

namespace Precept.Tests;

[TestSuite("Run record")]
[TestCategory("unit")]
public class RunRecordTests
{
    private static readonly DateTimeOffset Start = new(2026, 10, 12, 9, 0, 0, TimeSpan.Zero);

    private static string NewFolder() => Directory.CreateTempSubdirectory("precept-run-record").FullName;

    private static RunRecordHeader Header() => new()
    {
        RunId = "run1",
        Pid = 42,
        PreceptVersion = "1.2.3",
        ProjectPath = "/src/Acme.Tests/Acme.Tests.csproj",
        Assembly = "Acme.Tests",
        Environment = "local",
        TestCount = 3,
        MaxParallelism = 4,
        StartTime = Start,
        ArtifactDirectory = "/src/Acme.Tests/bin/PreceptArtifacts",
    };

    private static RunRecordResult Result(string id, string name = "A test") => new()
    {
        TestId = id,
        DisplayName = name,
        ClassName = "Acme.CheckoutTests",
        Suite = "Checkout",
        Tags = ["smoke"],
        Outcome = PreceptOutcome.Passed,
        StartTime = Start,
        EndTime = Start.AddSeconds(1),
        DurationMs = 1000,
        Messages = ["Given a basket"],
    };

    private static void Append(string folder, params RunRecordResult[] results)
    {
        using var stream = new FileStream(Path.Combine(folder, RunRecord.ResultsFile), FileMode.Append);
        foreach (var result in results)
        {
            stream.Write(RunRecord.SerializeResult(result));
        }
    }

    [Test("A header written is the header read back")]
    public void AHeaderRoundTrips()
    {
        var folder = NewFolder();
        var finished = Header() with { State = RunRecordState.Finished, EndTime = Start.AddMinutes(1), Passed = 2, Failed = 1 };

        RunRecord.WriteHeader(folder, finished);

        Check.Equal(finished, RunRecord.TryReadHeader(folder), "every field survives the file");
    }

    [Test("A new header says it is running and which format wrote it")]
    public void AHeaderStartsAsRunning()
    {
        var header = Header();

        Check.Equal(RunRecordState.Running, header.State, "a record is of a run in progress until its end is written");
        Check.Equal(RunRecord.FormatVersion, header.Format, "a reader can tell a format it does not know");
        Check.True(header.Pipe is null, "no pipe is named until a run opens one");
    }

    [Test("The state is written as a word, not a number")]
    public void TheStateIsAWord()
    {
        var folder = NewFolder();

        RunRecord.WriteHeader(folder, Header());

        Check.Contains("\"state\":\"running\"", File.ReadAllText(Path.Combine(folder, RunRecord.HeaderFile)), "a person reading the file can tell what it says");
    }

    [Test("A folder with no header, or one that is not JSON, reads as no header")]
    public void AMissingOrBrokenHeaderIsNoHeader()
    {
        var empty = NewFolder();
        var broken = NewFolder();
        File.WriteAllText(Path.Combine(broken, RunRecord.HeaderFile), "{ not json");

        Check.True(RunRecord.TryReadHeader(empty) is null, "nothing was written");
        Check.True(RunRecord.TryReadHeader(broken) is null, "a file that cannot be parsed is not a record");
    }

    [Test("A result is one line, whatever its text holds")]
    public void AResultIsOneLine()
    {
        var folder = NewFolder();
        var awkward = Result("t1", "Оплата \"картой\"\nвторая строка") with { Messages = ["line one\nline two", "<b>&'+"] };

        var bytes = RunRecord.SerializeResult(awkward);
        Append(folder, awkward);
        var read = RunRecord.ReadResults(folder);

        Check.Equal(1, bytes.Count(b => b == (byte)'\n'), "one newline");
        Check.Equal((byte)'\n', bytes[^1], "and it ends the line");
        Check.Equal(1, read.Count, "one line is one result");
        Check.Equal(awkward.DisplayName, read[0].DisplayName, "the name comes back unchanged");
        Check.Equal("line one\nline two", read[0].Messages[0], "and so does a log line with a newline in it");
        Check.Equal("<b>&'+", read[0].Messages[1], "and markup-shaped text");
    }

    [Test("Results are read back in the order they were written")]
    public void ResultsKeepTheirOrder()
    {
        var folder = NewFolder();

        Append(folder, Result("a"), Result("b"), Result("c"));

        Check.Equal("a,b,c", string.Join(",", RunRecord.ReadResults(folder).Select(r => r.TestId)), "the order tests finished in");
    }

    [Test("A half-written last line is skipped and the rest is read")]
    public void AHalfWrittenLastLineIsSkipped()
    {
        var folder = NewFolder();
        Append(folder, Result("a"), Result("b"));
        var half = RunRecord.SerializeResult(Result("c"));
        using (var stream = new FileStream(Path.Combine(folder, RunRecord.ResultsFile), FileMode.Append))
        {
            stream.Write(half, 0, half.Length / 2);
        }

        var read = RunRecord.ReadResults(folder);

        Check.Equal("a,b", string.Join(",", read.Select(r => r.TestId)), "a run killed mid-line loses that line only");
    }

    [Test("A header far larger than any run writes is not read")]
    public void AnOversizedHeaderIsNoHeader()
    {
        var folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, RunRecord.HeaderFile), "{\"runId\":\"" + new string('x', RunRecord.MaxHeaderBytes) + "\"}");

        Check.True(RunRecord.TryReadHeader(folder) is null, "a record is a file anyone who can write the folder can write, and is read within limits");
    }

    [Test("A line larger than a message may be is skipped, and the lines around it are read")]
    public void AnOversizedLineIsSkipped()
    {
        var folder = NewFolder();
        Append(folder, Result("a"));
        using (var stream = new FileStream(Path.Combine(folder, RunRecord.ResultsFile), FileMode.Append))
        {
            stream.Write(new byte[DashboardProtocol.MaxMessageBytes + 10].AsSpan());
            stream.WriteByte((byte)'\n');
        }

        Append(folder, Result("b"));

        Check.Equal("a,b", string.Join(",", RunRecord.ReadResults(folder).Select(r => r.TestId)), "one absurd line does not cost the record, or the memory to hold it");
    }

    [Test("A folder with no results file reads as no results")]
    public void NoResultsFileIsNoResults() =>
        Check.Equal(0, RunRecord.ReadResults(NewFolder()).Count, "a run that finished no test wrote no file");

    [Test("Results can be read while the run still has the file open")]
    public void ResultsAreReadableWhileBeingWritten()
    {
        var folder = NewFolder();
        using var writer = new FileStream(Path.Combine(folder, RunRecord.ResultsFile), FileMode.Append, FileAccess.Write, FileShare.Read);
        writer.Write(RunRecord.SerializeResult(Result("a")));
        writer.Flush();

        Check.Equal(1, RunRecord.ReadResults(folder).Count, "the dashboard reads a record the run is still appending to");
    }
}
