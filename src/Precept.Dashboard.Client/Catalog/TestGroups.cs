using Precept.Dashboard.Projects;

namespace Precept.Dashboard.Client.Catalog;

public enum GroupBy
{
    Suite,
    Tag,
}

/// <summary>
/// One row of the project page's left list: a suite, or a tag. A suite name can span classes, and
/// running it runs them all. A tag row's <see cref="Tag"/> is empty for the tests with no tag.
/// </summary>
public sealed record TestGroup(string Key, string Name, IReadOnlyList<ListedTestView> Tests, IReadOnlyList<string> ClassNames, string? ClassName, string? Tag)
{
    /// <summary>The same group narrowed to some of its tests: its key, name and classes stay the whole group's.</summary>
    public TestGroup WithTests(IReadOnlyList<ListedTestView> tests) => this with { Tests = tests };
}

/// <summary>Builds the left list's rows from a listing, in the order the page shows them.</summary>
public static class TestGroups
{
    // Numeric, so "Test 2" comes before "Test 10"; and case-insensitive, as the reader reads it.
    private static readonly IComparer<string> ByName = new NaturalComparer();

    /// <summary>
    /// Suites or tags. Tags alphabetically, with the untagged last. Suites and their tests in the order
    /// discovery found them, which follows the source, unless <paramref name="alphabetically"/>.
    /// A test with two tags is in both tag rows.
    /// </summary>
    public static IReadOnlyList<TestGroup> Of(IEnumerable<ListedTestView> tests, GroupBy by, bool alphabetically)
    {
        var groups = new List<(string Key, string Name, List<ListedTestView> Tests, List<string> Classes, string? ClassName, string? Tag)>();
        var index = new Dictionary<string, int>();

        void Add(string key, string name, string? className, string? tag, ListedTestView test)
        {
            if (!index.TryGetValue(key, out var at))
            {
                at = groups.Count;
                index[key] = at;
                groups.Add((key, name, [], [], className, tag));
            }

            groups[at].Tests.Add(test);
            if (tag is null && test.ClassName.Length > 0 && !groups[at].Classes.Contains(test.ClassName))
            {
                groups[at].Classes.Add(test.ClassName);
            }
        }

        foreach (var test in tests)
        {
            if (by == GroupBy.Tag)
            {
                if (test.Tags.Count == 0)
                {
                    Add("", "No tag", null, "", test);
                }

                foreach (var tag in test.Tags)
                {
                    Add(tag, "@" + tag.TrimStart('@'), null, tag, test);
                }
            }
            else
            {
                var name = SuiteOf(test);
                Add(name, name, test.ClassName, null, test);
            }
        }

        IEnumerable<TestGroup> list = groups.Select(g => new TestGroup(
            g.Key,
            g.Name,
            alphabetically ? [.. g.Tests.OrderBy(t => t.Name, ByName)] : g.Tests,
            g.Classes,
            g.ClassName,
            g.Tag));

        if (by == GroupBy.Tag)
        {
            list = list.OrderBy(g => g.Tag == "").ThenBy(g => g.Name, ByName);
        }
        else if (alphabetically)
        {
            list = list.OrderBy(g => g.Name, ByName);
        }

        return [.. list];
    }

    /// <summary>The suite a test is listed under: its suite name, else its class, else "Tests".</summary>
    public static string SuiteOf(ListedTestView test) =>
        test.Suite.Length > 0 ? test.Suite : test.ClassName.Length > 0 ? test.ClassName : "Tests";

    /// <summary>
    /// What a run of several rows is called: the dashboard puts the same words on the launch, so the
    /// run bar does not change its mind when it hears back.
    /// </summary>
    public static string Label(GroupBy by, IReadOnlyList<TestGroup> groups) => groups switch
    {
        [var one] => one.Name,
        _ when by == GroupBy.Tag && groups.Count <= 3 => string.Join(", ", groups.Select(g => g.Name)),
        _ when by == GroupBy.Tag => $"{groups.Count} tags",
        _ => $"{groups.Count} suites",
    };

    /// <summary>How many different tests the rows hold together: a test with two picked tags counts once.</summary>
    public static int DistinctTests(IEnumerable<TestGroup> groups) =>
        groups.SelectMany(g => g.Tests).Select(t => t.Id).Distinct().Count();

    // Digits compare as numbers: runs of digits are padded before comparing, case ignored.
    private sealed class NaturalComparer : IComparer<string>
    {
        public int Compare(string? x, string? y) =>
            string.Compare(Pad(x ?? ""), Pad(y ?? ""), StringComparison.OrdinalIgnoreCase);

        private static string Pad(string text) =>
            System.Text.RegularExpressions.Regex.Replace(text, @"\d+", m => m.Value.PadLeft(12, '0'));
    }
}
