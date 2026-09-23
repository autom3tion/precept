using Precept.Dashboard.Projects;

namespace Precept.Tests;

[TestSuite("Source reader")]
[TestCategory("unit")]
public class SourceReaderTests
{
    private readonly List<DirectoryInfo> _dirs = [];

    [AfterTest]
    public void Cleanup()
    {
        foreach (var dir in _dirs)
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    private string Project(params (string File, string Text)[] files)
    {
        var dir = Directory.CreateTempSubdirectory("precept-source");
        _dirs.Add(dir);
        foreach (var (file, text) in files)
        {
            var path = Path.Combine(dir.FullName, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text.ReplaceLineEndings("\n"));
        }
        return dir.FullName;
    }

    private static ListedTestView Test(string? file, int? line, string id = "N.Tests.Adds") =>
        new(id, "name", "suite", "N.Tests", [], file, line, 1);

    private const string Feature = """
        Feature: Checkout

        Background:
          Given a shop

        @smoke
        Scenario: Paying with a saved card
          Given a basket
          When I pay
          Then it is paid

        Scenario Outline: Adding numbers
          When I add <a> and <b>
          Then I get <c>

          Examples:
            | a | b | c |
            | 1 | 2 | 3 |
            | 5 | 5 | 10 |

        Rule: Guests
          Scenario: Guest checkout
            Given no account
        """;

    [Test("A scenario comes with its tags, and the background comes with it")]
    public void Scenario()
    {
        var folder = Project(("Features/Checkout.feature", Feature));

        var r = SourceReader.Read(folder, Test("Features/Checkout.feature", 7)).Source!;

        Check.Equal("gherkin", r.Language, "language");
        Check.Equal("@smoke", r.Block.Lines[0].Trim(), "starts at the tag");
        Check.Equal("Then it is paid", r.Block.Lines.Last(l => l.Trim().Length > 0).Trim(), "ends before the next scenario");
        Check.Equal("Background:", r.Background!.Lines[0].Trim(), "background");
        Check.Equal(6, r.Whole!.MarkLine, "whole file marks the block's first line, the tag");
    }

    [Test("An outline example row is matched when the listed line points at it")]
    public void OutlineRow()
    {
        var folder = Project(("Checkout.feature", Feature));

        var r = SourceReader.Read(folder, Test("Checkout.feature", 19)).Source!;

        Check.Equal("Scenario Outline: Adding numbers", r.Block.Lines[0].Trim(), "the outline block");
        Check.Equal(1, r.ExampleRow, "the second data row");
    }

    [Test("A scenario inside a rule ends at the end of the file")]
    public void RuleScenario()
    {
        var folder = Project(("Checkout.feature", Feature));

        var r = SourceReader.Read(folder, Test("Checkout.feature", 22)).Source!;

        Check.Equal("Scenario: Guest checkout", r.Block.Lines[0].Trim(), "starts at the scenario");
        Check.Equal("Given no account", r.Block.Lines.Last().Trim(), "to the end");
    }

    private const string Code = """"
        namespace N;

        public class Tests
        {
            /// <summary>Docs.</summary>
            [Test("adds")]
            [Retry(2)]
            public async Task Adds()
            {
                var s = "{ not a brace }";
                var v = @"}}";
                var r = """
                    {
                    """;
                Func<int, int> f = x => { return x; };
                await Task.Delay(1);
            }

            [Test("short")]
            public void Short() => Check.True(true, "}");

            [Test("next")]
            public void Next() { }
        }
        """";

    [Test("A method comes with its attributes and docs, and braces in strings do not end it")]
    public void Method()
    {
        var folder = Project(("Tests.cs", Code));

        var r = SourceReader.Read(folder, Test("Tests.cs", 9)).Source!;

        Check.Equal("csharp", r.Language, "language");
        Check.Equal("/// <summary>Docs.</summary>", r.Block.Lines[0].Trim(), "starts at the docs");
        Check.Equal("}", r.Block.Lines.Last().Trim(), "ends at the method's brace");
        Check.True(r.Block.Lines.Any(l => l.Contains("Task.Delay", StringComparison.Ordinal)), "has the body");
        Check.False(r.Block.Lines.Any(l => l.Contains("Short", StringComparison.Ordinal)), "stops before the next method");
        Check.False(r.Approximate, "exact");
    }

    [Test("An expression-bodied method ends at its semicolon")]
    public void ExpressionBodied()
    {
        var folder = Project(("Tests.cs", Code));

        var r = SourceReader.Read(folder, Test("Tests.cs", 20, "N.Tests.Short")).Source!;

        Check.Equal("[Test(\"short\")]", r.Block.Lines[0].Trim(), "attribute");
        Check.True(r.Block.Lines.Last().TrimEnd().EndsWith(";", StringComparison.Ordinal), "ends at ;");
        Check.Equal(2, r.Block.Lines.Count, "two lines");
    }

    [Test("Braces that never close give the lines around the test, marked")]
    public void Unbalanced()
    {
        var body = string.Join("\n", Enumerable.Range(0, 500).Select(i => i == 100 ? "public void T() {" : "// filler {"));
        var folder = Project(("Broken.cs", body));

        var r = SourceReader.Read(folder, Test("Broken.cs", 101, "N.Tests.T")).Source!;

        Check.True(r.Approximate, "approximate");
        Check.Equal(101, r.Block.MarkLine, "the test's line is marked");
        Check.True(r.Block.Lines.Count <= 2 * SourceReader.FallbackRadius + 1, "about forty lines");
    }

    [Test("Paths outside the project, other file types, big files and missing locations are refused")]
    public void Refusals()
    {
        var outside = Project(("Secret.cs", "class S {}"));
        var folder = Project(("Tests.cs", Code), ("notes.txt", "x"), ("Big.cs", new string('a', (int)SourceReader.MaxBytes + 1)));

        Check.Equal("The source isn't in this project.", SourceReader.Read(folder, Test("../" + Path.GetFileName(outside) + "/Secret.cs", 1)).Problem, "..");
        Check.Equal("The source isn't in this project.", SourceReader.Read(folder, Test(Path.Combine(outside, "Secret.cs"), 1)).Problem, "absolute outside");
        Check.Equal("Only .feature and .cs files are shown.", SourceReader.Read(folder, Test("notes.txt", 1)).Problem, "extension");
        Check.Equal("The file is too big to show.", SourceReader.Read(folder, Test("Big.cs", 1)).Problem, "size");
        Check.Equal("No source location for this test.", SourceReader.Read(folder, Test(null, null)).Problem, "no location");
        Check.Equal("No source location for this test.", SourceReader.Read(folder, null).Problem, "unknown test");
        Check.True(SourceReader.Read(folder, Test("Gone.cs", 3)).Problem!.StartsWith("The source isn't at Gone.cs:3", StringComparison.Ordinal), "missing file");
    }

    [Test("A symlink inside the project that points outside it is refused")]
    public void SymlinkOut()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var outside = Project(("Secret.cs", "class S {}"));
        var folder = Project(("Tests.cs", Code));
        File.CreateSymbolicLink(Path.Combine(folder, "Link.cs"), Path.Combine(outside, "Secret.cs"));

        Check.Equal("The source isn't in this project.", SourceReader.Read(folder, Test("Link.cs", 1)).Problem, "symlink out");
    }

    [Test("A folder inside the project that links outside it is refused")]
    public void SymlinkedFolderOut()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var outside = Project(("Secret.cs", "class S {}"));
        var folder = Project(("Tests.cs", Code));
        Directory.CreateSymbolicLink(Path.Combine(folder, "Shared"), outside);

        Check.Equal("The source isn't in this project.", SourceReader.Read(folder, Test("Shared/Secret.cs", 1)).Problem, "linked folder out");
    }

    [Test("Links that stay inside the project are read")]
    public void SymlinkInside()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Project(("Real/Tests.cs", Code));
        File.CreateSymbolicLink(Path.Combine(folder, "Link.cs"), Path.Combine(folder, "Real", "Tests.cs"));
        Directory.CreateSymbolicLink(Path.Combine(folder, "Alias"), Path.Combine(folder, "Real"));

        Check.Equal(null, SourceReader.Read(folder, Test("Link.cs", 9)).Problem, "linked file inside");
        Check.Equal(null, SourceReader.Read(folder, Test("Alias/Tests.cs", 9)).Problem, "linked folder inside");
    }

    [Test("Tags on an Examples table stay inside the outline")]
    public void TaggedExamples()
    {
        var folder = Project(("Tagged.feature", """
            Feature: F

            Scenario Outline: Tagged
              When I add <a>

              @fast
              Examples:
                | a |
                | 1 |
            """));

        var r = SourceReader.Read(folder, Test("Tagged.feature", 9)).Source!;

        Check.Equal("| 1 |", r.Block.Lines.Last().Trim(), "the table is in the block");
        Check.Equal(0, r.ExampleRow, "the first data row");
    }

    [Test("A line outside any scenario shows the whole file, marked at that line")]
    public void GherkinFallback()
    {
        var folder = Project(("Checkout.feature", Feature));

        var r = SourceReader.Read(folder, Test("Checkout.feature", 4)).Source!;

        Check.Equal(1, r.Block.StartLine, "whole file");
        Check.Equal(4, r.Block.MarkLine, "marked at the listed line");
    }

    [Test("A .cs link is judged by its target: too big, or not source at all")]
    public void LinkTargetJudged()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Project(("Generated/Huge.cs", new string('a', (int)SourceReader.MaxBytes + 1)), (".env", "SECRET=1"), ("notes.txt", "x"));
        File.CreateSymbolicLink(Path.Combine(folder, "Big.cs"), Path.Combine(folder, "Generated", "Huge.cs"));
        File.CreateSymbolicLink(Path.Combine(folder, "Env.cs"), Path.Combine(folder, ".env"));
        File.CreateSymbolicLink(Path.Combine(folder, "Notes.cs"), Path.Combine(folder, "notes.txt"));

        Check.Equal("The file is too big to show.", SourceReader.Read(folder, Test("Big.cs", 1)).Problem, "size of the target");
        Check.Equal("Only .feature and .cs files are shown.", SourceReader.Read(folder, Test("Env.cs", 1)).Problem, "extension of the target, .env");
        Check.Equal("Only .feature and .cs files are shown.", SourceReader.Read(folder, Test("Notes.cs", 1)).Problem, "extension of the target, .txt");
    }

    [Test("A long run of quotes inside a raw string is scanned in linear time")]
    public void LongQuoteRun()
    {
        var line = "        var s = " + new string('"', 60_000) + "x" + new string('"', 59_999);
        var code = string.Join("\n", "public void Q()", "{", line, "        " + new string('"', 60_000) + ";", "}");
        var folder = Project(("Quotes.cs", code));

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = SourceReader.Read(folder, Test("Quotes.cs", 2, "N.Tests.Q")).Source!;
        clock.Stop();

        Check.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"took {clock.Elapsed}");
        Check.False(r.Approximate, "the raw string closes and the method ends");
        Check.Equal(5, r.Block.Lines.Count, "the whole method");
    }
}
