using Precept.TestPlatform.Discovery;
using Precept.Tests.Fixtures;

namespace Precept.Tests;

/// <summary>
/// Covers the <c>Filter</c> section of <c>precept.json</c>: tests it removes are gone from the
/// model, not marked skipped, so nothing publishes them and nothing can run them.
/// </summary>
[TestSuite("Configured filtering")]
[TestCategory("unit")]
public class FilterTests
{
    private static readonly PreceptSettings Settings = new() { MaxParallelism = 1, DefaultRetryAttempts = 1 };

    /// <summary>Discovers the fixture assembly afresh and applies a filter to it.</summary>
    /// <remarks>
    /// Afresh on every call because the selection prunes the model in place; a shared model would
    /// leak one test's exclusions into the next.
    /// </remarks>
    private static (IReadOnlyList<PreceptTestClass> Kept, int Excluded) Filtered(string? include, string? exclude) =>
        PreceptTestSelection.Apply(
            PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, Settings),
            new PreceptFilterSettings { Include = include, Exclude = exclude });

    private static bool Has<T>(IReadOnlyList<PreceptTestClass> classes) => classes.Any(c => c.Type == typeof(T));

    private static IEnumerable<string> Names(IReadOnlyList<PreceptTestClass> classes) =>
        classes.SelectMany(c => c.Tests).Select(t => t.DisplayName);

    [Test("An excluded category takes its tests out of the model")]
    public void ExcludeByCategory()
    {
        var (kept, excluded) = Filtered(include: null, exclude: "fixture");

        Check.False(Has<BasicFixture>(kept), "every BasicFixture test carries the class category 'fixture'");
        Check.True(Has<RowFixture>(kept), "an unrelated class is untouched");
        Check.Equal(10, excluded, "BasicFixture's ten tests were excluded");
    }

    [Test("An excluded name takes matching tests out, wherever they are declared")]
    public void ExcludeByName()
    {
        var (kept, _) = Filtered(include: null, exclude: "name:Fails");

        Check.False(Names(kept).Contains("Fails"), "no test named 'Fails' survives");
        Check.True(Has<BasicFixture>(kept), "BasicFixture keeps its other tests");
        Check.False(
            Has<AfterScenarioOnFailureFixture>(kept),
            "AfterScenarioOnFailureFixture declared only 'Fails', so the class goes with it");
    }

    [Test("A name pattern matches with wildcards")]
    public void ExcludeByNamePattern()
    {
        var (kept, _) = Filtered(include: null, exclude: "name:Async*");

        Check.False(Names(kept).Any(n => n.StartsWith("Async", StringComparison.Ordinal)), "both async tests are gone");
        Check.True(Names(kept).Contains("Passes"), "a test that does not match stays");
    }

    [Test("An excluded class takes the whole suite out")]
    public void ExcludeByClass()
    {
        var (kept, _) = Filtered(include: null, exclude: "class:RowFixture");

        Check.False(Has<RowFixture>(kept), "the named class is gone");
        Check.True(Has<BasicFixture>(kept), "other classes remain");
    }

    [Test("A class left with no tests is dropped, so its hooks cannot run either")]
    public void EmptiedClassIsDropped()
    {
        var (kept, _) = Filtered(include: null, exclude: "name:Body");

        Check.False(
            Has<LifecycleFixture>(kept),
            "LifecycleFixture has [BeforeSuite] and [AfterSuite] hooks but only one test");
    }

    [Test("An include expression keeps only what matches")]
    public void Include()
    {
        var (kept, _) = Filtered(include: "extra", exclude: null);

        Check.Equal(1, kept.Sum(c => c.Tests.Count), "only the test tagged 'extra' survives");
        Check.Equal("Extra category", Names(kept).Single(), "and it is the expected one");
    }

    [Test("Excluding wins over including")]
    public void ExcludeBeatsInclude()
    {
        var (kept, _) = Filtered(include: "fixture", exclude: "extra");

        Check.True(Has<BasicFixture>(kept), "the included class is still there");
        Check.False(Names(kept).Contains("Extra category"), "but the excluded test within it is not");
    }

    [Test("An empty filter changes nothing")]
    public void EmptyFilterIsANoOp()
    {
        var all = PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, Settings);
        var (kept, excluded) = Filtered(include: null, exclude: "   ");

        Check.Equal(all.Count, kept.Count, "the same classes come back");
        Check.Equal(0, excluded, "nothing was excluded");
    }

    [Test("A malformed expression says which key to go and fix")]
    [TestCase("(smoke", null, "Filter:Include")]
    [TestCase(null, "smoke and", "Filter:Exclude")]
    public void MalformedExpressionNamesItsKey(string? include, string? exclude, string expectedKey)
    {
        var failure = Check.Throws<InvalidOperationException>(
            () => Filtered(include, exclude),
            "a filter that cannot be parsed fails the run");

        Check.Contains(expectedKey, failure.Message, "the message names the configuration key");
    }
}
