namespace Precept.Tests;

[TestSuite("Test listing")]
[TestCategory("unit")]
public class TestListingTests
{
    private static readonly PreceptSettings Settings = new() { IsContinuousIntegration = false };

    private static IReadOnlyList<PreceptTestCase> Tests() =>
        [.. PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, Settings)
            .SelectMany(c => c.Tests)
            .Where(t => t.DeclaringClass.Type == typeof(BasicFixture))];

    [Test("A listed test carries what the dashboard shows and selects by")]
    public void ListedTestFields()
    {
        var test = Tests().First();

        var listed = PreceptTestListing.From(test);

        Check.Equal(test.Uid, listed.Id, "the id the run reports");
        Check.Equal(test.DisplayName, listed.Name, "the name");
        Check.Equal(typeof(BasicFixture).FullName!, listed.ClassName, "the class a suite filter names");
        Check.Equal(test.DeclaringClass.SuiteName, listed.Suite, "the suite");
        Check.Equal(test.MaxAttempts, listed.MaxAttempts, "attempts, not retries");
    }

    [Test("A listing round-trips through its file")]
    public void ListingRoundTrips()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("precept-list").FullName, "tests.json");

        PreceptTestListing.Write(path, Tests());
        var read = PreceptTestListing.Read(path);

        Check.Equal(Tests().Count, read.Count, "every test");
        Check.Contains("\"preceptVersion\"", File.ReadAllText(path), "and the version it was listed by");
    }

    [Test("An ids file selects exactly those tests")]
    public void IdsSelect()
    {
        var tests = Tests();
        var ids = new HashSet<string>(StringComparer.Ordinal) { tests[0].Uid };

        var kept = tests.Where(t => PreceptTestListing.Selected(t, ids)).ToArray();

        Check.Equal(1, kept.Length, "one id, one test");
        Check.True(tests.All(t => PreceptTestListing.Selected(t, null)), "no file selects everything");
    }

    [Test("Ids survive the file they are handed over in, whatever a row's value holds")]
    public void IdsRoundTrip()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("precept-ids").FullName, "ids.txt");
        string[] ids = ["Acme.Pays", "Acme.Row(\"one\ntwo\")", "Acme.Row(\"a\r\nb\")", "\"quoted\"", " spaced ", "Acme.Row(\"\u0085\u2028\")"];

        TestIdsFile.Write(path, ids);
        var read = new PreceptCommandLineProvider().ReadTestsFile(new Options(path, PreceptCommandLineProvider.TestsFileOption))!;

        Check.True(read.SetEquals(ids), string.Join(" | ", read));
        Check.Equal("Acme.Pays", File.ReadLines(path).First(), "an ordinary id is written as it is, which an older runner reads too");
    }

    [Test("An ids file takes JSON strings, and refuses a broken one")]
    public async Task IdsAsJsonStrings()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("precept-ids").FullName, "ids.txt");
        var provider = new PreceptCommandLineProvider();
        var option = provider.GetCommandLineOptions().Single(o => o.Name == PreceptCommandLineProvider.TestsFileOption);

        await File.WriteAllTextAsync(path, "\"Acme.Row(\\\"one\\ntwo\\\")\"\n\nAcme.Pays\n");
        var read = new PreceptCommandLineProvider().ReadTestsFile(new Options(path, PreceptCommandLineProvider.TestsFileOption))!;
        Check.True(read.SetEquals(["Acme.Row(\"one\ntwo\")", "Acme.Pays"]), string.Join(" | ", read));
        Check.True((await provider.ValidateOptionArgumentsAsync(option, [path])).IsValid, "both forms are accepted");

        await File.WriteAllTextAsync(path, "Acme.Pays\n\"Acme.Row(\n");
        var broken = await provider.ValidateOptionArgumentsAsync(option, [path]);
        Check.False(broken.IsValid, "a line that opens a string and does not close it is refused");
        Check.Contains("line 2", broken.ErrorMessage ?? "", "and named");
    }

    [Test("The listing file is readable by its owner only")]
    public void ListingIsOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var path = Path.Combine(Directory.CreateTempSubdirectory("precept-list").FullName, "tests.json");
        File.WriteAllText(path, "left by an earlier listing");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        PreceptTestListing.Write(path, Tests());

        Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path), "a file that was already there is replaced, not reused");
        Check.Equal(Tests().Count, PreceptTestListing.Read(path).Count, "and holds the listing");
    }

    [Test("--precept-list-tests-json without --list-tests is refused, and its help names the fields it writes")]
    public async Task ListJsonNeedsListTests()
    {
        var provider = new PreceptCommandLineProvider();

        var alone = await provider.ValidateCommandLineOptionsAsync(new Options("value", PreceptCommandLineProvider.ListTestsJsonOption));
        var listing = await provider.ValidateCommandLineOptionsAsync(new Options("value", PreceptCommandLineProvider.ListTestsJsonOption, "list-tests"));
        var neither = await provider.ValidateCommandLineOptionsAsync(new Options("value"));

        Check.False(alone.IsValid, "a run that would write nothing is refused");
        Check.Contains("--list-tests", alone.ErrorMessage ?? "", "and told what is missing");
        Check.True(listing.IsValid, "with --list-tests it is fine");
        Check.True(neither.IsValid, "and without it nothing changes");

        var help = provider.GetCommandLineOptions().Single(o => o.Name == PreceptCommandLineProvider.ListTestsJsonOption).Description;
        foreach (var field in new[] { "id", "name", "suite", "className", "tags", "file", "line", "maxAttempts" })
        {
            Check.Contains(field, help, $"the help names {field}");
        }

        Check.Contains("\"className\"", System.Text.Json.JsonSerializer.Serialize(PreceptTestListing.From(Tests()[0]), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)), "which are the names the file uses");
    }

    [Test("The listing and test-id options carry the names the documentation gives them")]
    public void OptionNames()
    {
        Check.Equal("precept-list-tests-json", PreceptCommandLineProvider.ListTestsJsonOption, "the JSON form of --list-tests");
        Check.Equal("precept-tests-file", PreceptCommandLineProvider.TestsFileOption, "a file of test ids, and the name says so");
    }

    private sealed class Options(string value, params string[] set) : ICommandLineOptions
    {
        public bool IsOptionSet(string optionName) => set.Contains(optionName);

        public bool TryGetOptionArgumentList(string optionName, [NotNullWhen(true)] out string[]? arguments)
        {
            arguments = set.Contains(optionName) ? [value] : null;
            return arguments is not null;
        }
    }
}
