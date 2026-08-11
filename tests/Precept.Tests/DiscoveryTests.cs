using Precept.TestPlatform.Discovery;
using Precept.Tests.Fixtures;

namespace Precept.Tests;

[PreceptFeature("Discovery")]
[PreceptCategory("unit")]
public class DiscoveryTests
{
    private static readonly PreceptSettings Settings = new() { MaxParallelism = 1, DefaultRetryAttempts = 1 };

    private static IReadOnlyList<PreceptTestClass> Discover() =>
        PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, Settings);

    private static PreceptTestClass ClassFor<T>() =>
        Discover().SingleOrDefault(c => c.Type == typeof(T))
        ?? throw new PreceptAssertionException($"'{typeof(T).Name}' was not discovered.");

    private static PreceptTestCase CaseNamed(PreceptTestClass testClass, string method) =>
        testClass.Tests.FirstOrDefault(t => t.Method.Name == method)
        ?? throw new PreceptAssertionException(
            $"'{method}' was not discovered on '{testClass.Type.Name}'. Found: {string.Join(", ", testClass.Tests.Select(t => t.Method.Name))}.");

    [PreceptScenario("A class without [PreceptFeature] is not discovered")]
    public void IgnoresUnmarkedClasses() =>
        Check.False(
            Discover().Any(c => c.Type == typeof(NotATestClass)),
            "NotATestClass carries [PreceptScenario] methods but no [PreceptFeature]");

    [PreceptScenario("Every marked scenario is discovered")]
    public void FindsScenarios()
    {
        var basic = ClassFor<BasicFixture>();
        Check.Equal(10, basic.Tests.Count, "BasicFixture declares ten scenarios");
    }

    [PreceptScenario("A scenario without a display name falls back to a humanised method name")]
    public void HumanisesMethodNames() =>
        Check.Equal(
            "No display name given",
            CaseNamed(ClassFor<BasicFixture>(), nameof(BasicFixture.NoDisplayNameGiven)).DisplayName,
            "NoDisplayNameGiven becomes readable");

    [PreceptScenario("Test uids are unique within a class")]
    public void UidsAreUnique()
    {
        foreach (var testClass in Discover())
        {
            var uids = testClass.Tests.Select(t => t.Uid).ToArray();
            Check.Equal(uids.Length, uids.Distinct(StringComparer.Ordinal).Count(), $"{testClass.Type.Name} has unique uids");
        }
    }

    [PreceptScenario("Class and method categories are merged")]
    public void MergesCategories()
    {
        var extra = CaseNamed(ClassFor<BasicFixture>(), nameof(BasicFixture.ExtraCategory));

        Check.True(extra.Categories.Contains("fixture"), "class-level category is present");
        Check.True(extra.Categories.Contains("extra"), "method-level category is present");
    }

    [PreceptScenario("An ignored scenario carries its reason and is not run")]
    public void CapturesIgnoreReason()
    {
        var ignored = CaseNamed(ClassFor<BasicFixture>(), nameof(BasicFixture.MarkedIgnore));
        Check.Equal("because the fixture says so", ignored.SkipReason, "the reason survives discovery");
    }

    [PreceptScenario("Each [PreceptRow] becomes its own test case")]
    public void ExpandsRows()
    {
        var rows = ClassFor<RowFixture>().Tests.Where(t => t.Method.Name == nameof(RowFixture.Adds)).ToArray();
        Check.Equal(3, rows.Length, "three rows produce three cases");
        Check.True(rows.Any(r => r.DisplayName.Contains("named row")), "an explicit row display name is used");
    }

    [PreceptScenario("Row values are coerced to the parameter types")]
    public void CoercesRowValues()
    {
        var stringRow = ClassFor<RowFixture>().Tests
            .Single(t => t.Method.Name == nameof(RowFixture.Adds) && t.Arguments![0] is int and 4);

        Check.True(stringRow.Arguments!.All(a => a is int), "string row values become ints");
    }

    [PreceptScenario("A row can be ignored independently of its siblings")]
    public void IgnoresSingleRow()
    {
        var rows = ClassFor<RowFixture>().Tests.Where(t => t.Method.Name == nameof(RowFixture.RowIgnore)).ToArray();

        Check.Equal(1, rows.Count(r => r.SkipReason is not null), "exactly one row is skipped");
        Check.Equal(1, rows.Count(r => r.SkipReason is null), "the other row still runs");
    }

    [PreceptScenario("Method-level policy overrides class-level policy")]
    public void ResolvesPolicy()
    {
        var policy = ClassFor<PolicyFixture>();
        var inherits = CaseNamed(policy, nameof(PolicyFixture.Inherits));
        var overrides = CaseNamed(policy, nameof(PolicyFixture.Overrides));

        Check.Equal(5, inherits.MaxAttempts, "class retry applies when the method has none");
        Check.Equal(9000, inherits.TimeoutMilliseconds, "class timeout applies when the method has none");
        Check.Equal(2, overrides.MaxAttempts, "method retry wins");
        Check.Equal(1234, overrides.TimeoutMilliseconds, "method timeout wins");
    }

    [PreceptScenario("Lifecycle hooks are located")]
    public void FindsHooks()
    {
        var lifecycle = ClassFor<LifecycleFixture>();

        Check.True(lifecycle.BeforeFeature is not null, "[PreceptBeforeFeature] is found");
        Check.True(lifecycle.AfterFeature is not null, "[PreceptAfterFeature] is found");
        Check.True(lifecycle.BeforeScenario is not null, "[PreceptBeforeScenario] is found");
        Check.True(lifecycle.AfterScenario is not null, "[PreceptAfterScenario] is found");
    }

    [PreceptScenario("A non-parallelizable class is marked as such")]
    public void MarksNonParallelizable() =>
        Check.True(ClassFor<NonParallelFixture>().NonParallelizable, "the class-level attribute is honoured");

    [PreceptScenario("A plain test is located from debug symbols alone")]
    public void LocatesFromSymbols()
    {
        var passes = CaseNamed(ClassFor<BasicFixture>(), nameof(BasicFixture.Passes));

        Check.True(
            passes.SourceFile?.EndsWith("Fixtures.cs", StringComparison.Ordinal) == true,
            $"the PDB names the declaring file, but got '{passes.SourceFile}'");
        Check.True(Path.IsPathRooted(passes.SourceFile!), "an editor needs an absolute path to open");
        Check.True(passes.SourceLine > 0, "and a line to jump to");
    }

    [PreceptScenario("An async test is located through its state machine")]
    public void LocatesAsyncTests()
    {
        // The body of an async method lives on a compiler-generated type, so the sequence points
        // are not on the method the attribute sits on.
        var async = CaseNamed(ClassFor<BasicFixture>(), nameof(BasicFixture.AsyncPasses));

        Check.True(
            async.SourceFile?.EndsWith("Fixtures.cs", StringComparison.Ordinal) == true,
            $"the state machine still resolves to the source file, but got '{async.SourceFile}'");
        Check.True(async.SourceLine > 0, "and to a line inside it");
    }

    [PreceptScenario("A declared source location wins over debug symbols")]
    public void PrefersDeclaredSource()
    {
        var declared = CaseNamed(ClassFor<SourceFixture>(), nameof(SourceFixture.DeclaresLine));

        Check.Equal("Features/Ledger.feature", declared.SourceFile, "the .feature file is reported, not the generated C#");
        Check.Equal(12, declared.SourceLine, "the scenario's own line is used");
    }

    [PreceptScenario("A test with no source attribute of its own falls back to the class")]
    public void InheritsClassSource()
    {
        var inherited = CaseNamed(ClassFor<SourceFixture>(), nameof(SourceFixture.InheritsClassSource));

        Check.Equal("Features/Ledger.feature", inherited.SourceFile, "the class attribute supplies the file");
        Check.Equal(2, inherited.SourceLine, "and the line");
    }

    [PreceptScenario("An example row is located at its own line in the table")]
    public void LocatesRows()
    {
        var rows = ClassFor<SourceFixture>().Tests.Where(t => t.Method.Name == nameof(SourceFixture.Rows)).ToArray();

        Check.Equal(2, rows.Length, "both rows are discovered");
        Check.Equal(26, rows[0].SourceLine, "a row with its own line points at that row");
        Check.Equal(20, rows[1].SourceLine, "a row without one falls back to the scenario");
    }

    [PreceptScenario("A project-relative path is resolved against debug symbols")]
    public void ResolvesRelativePaths()
    {
        var resolved = CaseNamed(ClassFor<SourceFixture>(), nameof(SourceFixture.ResolvesAgainstSymbols));

        Check.True(
            Path.IsPathRooted(resolved.SourceFile!),
            $"'Fixtures.cs' is turned into a path an editor can open, but got '{resolved.SourceFile}'");
        Check.True(resolved.SourceLine > 0, "a declared line of 0 lets the symbols supply the line");
    }

    [PreceptScenario("A test whose parameters have no rows is rejected")]
    public void RejectsUnsuppliedParameters() =>
        Check.Contains(
            "no [PreceptRow]",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(MissingRows), Settings),
                "a parameterised test with no rows cannot run").Message,
            "the message names the cause");

    [PreceptScenario("A row with the wrong number of values is rejected")]
    public void RejectsRowArity() =>
        Check.Contains(
            "supplies",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(WrongRowArity), Settings),
                "a row must match the parameter count").Message,
            "the message states the mismatch");

    [PreceptScenario("A row value that cannot be converted is rejected")]
    public void RejectsUnconvertibleRowValue() =>
        Check.Contains(
            "Cannot convert",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(UnconvertibleRow), Settings),
                "'abc' is not an int").Message,
            "the message names the offending value");

    [PreceptScenario("A test with an unsupported return type is rejected")]
    public void RejectsBadReturnType() =>
        Check.Contains(
            "must return void, Task or ValueTask",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(BadReturnType), Settings),
                "an int-returning method is not runnable").Message,
            "the message states the requirement");

    [PreceptScenario("A non-static feature hook is rejected")]
    public void RejectsInstanceFeatureHook() =>
        Check.Contains(
            "must be static",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(InstanceFeatureHook), Settings),
                "[PreceptBeforeFeature] must be static").Message,
            "the message states the requirement");

    [PreceptScenario("Two hooks of the same kind on one class are rejected")]
    public void RejectsDuplicateHooks() =>
        Check.Contains(
            "more than one",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(DuplicateHooks), Settings),
                "an ambiguous hook must not be picked arbitrarily").Message,
            "the message names the conflict");

    // These types deliberately have no [PreceptFeature], so the runner never discovers them; the
    // scenarios above reach them through DiscoverType.
    private class MissingRows
    {
        [PreceptScenario("Takes a parameter nobody supplies")]
        public void Scenario(int value)
        {
        }
    }

    private class WrongRowArity
    {
        [PreceptScenario]
        [PreceptRow(1, 2)]
        public void Scenario(int only)
        {
        }
    }

    private class UnconvertibleRow
    {
        [PreceptScenario]
        [PreceptRow("abc")]
        public void Scenario(int number)
        {
        }
    }

    private class BadReturnType
    {
        [PreceptScenario]
        public int Scenario() => 42;
    }

    private class InstanceFeatureHook
    {
        [PreceptBeforeFeature]
        public void Hook()
        {
        }

        [PreceptScenario]
        public void Scenario()
        {
        }
    }

    private class DuplicateHooks
    {
        [PreceptBeforeScenario]
        public void First()
        {
        }

        [PreceptBeforeScenario]
        public void Second()
        {
        }

        [PreceptScenario]
        public void Scenario()
        {
        }
    }
}
