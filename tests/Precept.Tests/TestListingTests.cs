using Precept.TestPlatform.Discovery;
using Precept.Tests.Fixtures;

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
}
