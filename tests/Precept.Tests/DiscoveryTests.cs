namespace Precept.Tests;

[TestSuite("Discovery")]
[TestCategory("unit")]
public class DiscoveryTests
{
    private static readonly PreceptSettings Settings = new() { MaxParallelism = 1, DefaultRetries = 0 };

    private static IReadOnlyList<PreceptTestClass> Discover() =>
        PreceptTestDiscoverer.Discover(typeof(BasicFixture).Assembly, Settings);

    private static PreceptTestClass ClassFor<T>() =>
        Discover().SingleOrDefault(c => c.Type == typeof(T))
        ?? throw new PreceptAssertionException($"'{typeof(T).Name}' was not discovered.");

    private static PreceptTestCase CaseNamed(PreceptTestClass testClass, string method) =>
        testClass.Tests.FirstOrDefault(t => t.Method.Name == method)
        ?? throw new PreceptAssertionException(
            $"'{method}' was not discovered on '{testClass.Type.Name}'. Found: {string.Join(", ", testClass.Tests.Select(t => t.Method.Name))}.");

    [Test("A class without [TestSuite] is not discovered")]
    public void IgnoresUnmarkedClasses() =>
        Check.False(
            Discover().Any(c => c.Type == typeof(NotATestClass)),
            "NotATestClass carries [Test] methods but no [TestSuite]");

    [Test("An assembly whose types cannot all be loaded is reported, not quietly trimmed")]
    public void LoadFailureIsDescribed()
    {
        // Reflection hands back the types that loaded and null for those that did not, with one
        // loader exception per failure — the same missing assembly reported once per type.
        var failure = new ReflectionTypeLoadException(
            [typeof(BasicFixture), null, null],
            [
                new FileNotFoundException("Could not load file or assembly 'Contoso.Steps, Version=2.0.0.0'."),
                new FileNotFoundException("Could not load file or assembly 'Contoso.Steps, Version=2.0.0.0'."),
                new TypeLoadException("Could not load type 'Contoso.Page'."),
            ]);

        var message = PreceptTestDiscoverer.DescribeLoadFailure(typeof(BasicFixture).Assembly, failure);

        Check.Contains("2 type(s) in 'Precept.Tests.Fixtures'", message, "it counts what was lost and names the assembly");
        Check.Contains("Contoso.Steps", message, "and names the assembly that would not load");
        Check.Equal(1, message.Split("Contoso.Steps").Length - 1, "the same cause is listed once, not once per type");
        Check.Contains("Could not load type 'Contoso.Page'", message, "every distinct cause is listed");
    }

    [Test("Every marked scenario is discovered")]
    public void FindsScenarios()
    {
        var basic = ClassFor<BasicFixture>();
        Check.Equal(10, basic.Tests.Count, "BasicFixture declares ten scenarios");
    }

    [Test("A scenario without a display name falls back to a humanised method name")]
    public void HumanisesMethodNames() =>
        Check.Equal(
            "No display name given",
            CaseNamed(ClassFor<BasicFixture>(), nameof(BasicFixture.NoDisplayNameGiven)).DisplayName,
            "NoDisplayNameGiven becomes readable");

    [Test("Test uids are unique within a class")]
    public void UidsAreUnique()
    {
        foreach (var testClass in Discover())
        {
            var uids = testClass.Tests.Select(t => t.Uid).ToArray();
            Check.Equal(uids.Length, uids.Distinct(StringComparer.Ordinal).Count(), $"{testClass.Type.Name} has unique uids");
        }
    }

    [Test("Class and method categories are merged")]
    public void MergesCategories()
    {
        var extra = CaseNamed(ClassFor<BasicFixture>(), nameof(BasicFixture.ExtraCategory));

        Check.True(extra.Categories.Contains("fixture"), "class-level category is present");
        Check.True(extra.Categories.Contains("extra"), "method-level category is present");
    }

    [Test("An ignored scenario carries its reason and is not run")]
    public void CapturesIgnoreReason()
    {
        var ignored = CaseNamed(ClassFor<BasicFixture>(), nameof(BasicFixture.MarkedIgnore));
        Check.Equal("because the fixture says so", ignored.SkipReason, "the reason survives discovery");
    }

    [Test("Each [TestCase] becomes its own test case")]
    public void ExpandsRows()
    {
        var rows = ClassFor<RowFixture>().Tests.Where(t => t.Method.Name == nameof(RowFixture.Adds)).ToArray();
        Check.Equal(3, rows.Length, "three rows produce three cases");
        Check.True(rows.Any(r => r.DisplayName.Contains("named row")), "an explicit row display name is used");
    }

    [Test("[TestCase] rows make a method a test without [Test]")]
    public void RowsImplyTest()
    {
        var rows = ClassFor<RowFixture>().Tests
            .Where(t => t.Method.Name == nameof(RowFixture.RowsWithoutTestAttribute))
            .ToArray();

        Check.Equal(2, rows.Length, "both rows are discovered");
        Check.True(
            rows.All(r => r.DisplayName.StartsWith("Rows without test attribute", StringComparison.Ordinal)),
            "the display name falls back to the humanised method name");
    }

    [Test("Row values are coerced to the parameter types")]
    public void CoercesRowValues()
    {
        var stringRow = ClassFor<RowFixture>().Tests
            .Single(t => t.Method.Name == nameof(RowFixture.Adds) && t.Arguments![0] is int and 4);

        Check.True(stringRow.Arguments!.All(a => a is int), "string row values become ints");
    }

    [Test("A row can be ignored independently of its siblings")]
    public void IgnoresSingleRow()
    {
        var rows = ClassFor<RowFixture>().Tests.Where(t => t.Method.Name == nameof(RowFixture.RowIgnore)).ToArray();

        Check.Equal(1, rows.Count(r => r.SkipReason is not null), "exactly one row is skipped");
        Check.Equal(1, rows.Count(r => r.SkipReason is null), "the other row still runs");
    }

    [Test("Method-level policy overrides class-level policy")]
    public void ResolvesPolicy()
    {
        var policy = ClassFor<PolicyFixture>();
        var inherits = CaseNamed(policy, nameof(PolicyFixture.Inherits));
        var overrides = CaseNamed(policy, nameof(PolicyFixture.Overrides));

        Check.Equal(5, inherits.MaxAttempts, "class [Retry(4)] is four reruns on top of the first run");
        Check.Equal(9000, inherits.TimeoutMilliseconds, "class timeout applies when the method has none");
        Check.Equal(2, overrides.MaxAttempts, "method [Retry(1)] wins, and is one rerun");
        Check.Equal(1234, overrides.TimeoutMilliseconds, "method timeout wins");
    }

    [Test("Lifecycle hooks are located")]
    public void FindsHooks()
    {
        var lifecycle = ClassFor<LifecycleFixture>();

        Check.True(lifecycle.BeforeFeature is not null, "[BeforeSuite] is found");
        Check.True(lifecycle.AfterFeature is not null, "[AfterSuite] is found");
        Check.True(lifecycle.BeforeScenario is not null, "[BeforeTest] is found");
        Check.True(lifecycle.AfterScenario is not null, "[AfterTest] is found");
    }

    [Test("Private hooks and tests of a base class are found")]
    public void FindsPrivateBaseMembers()
    {
        var derived = ClassFor<PrivateBaseMembersFixture>();

        Check.True(derived.BeforeFeature is not null, "a private static hook is not inherited by reflection, but it was marked");
        Check.True(derived.BeforeScenario is not null, "nor is a private instance hook");
        Check.Equal(
            "A private test in the base class, Body",
            string.Join(", ", derived.Tests.Select(t => t.DisplayName).Order(StringComparer.Ordinal)),
            "and a marked test is not dropped without a word");
    }

    [Test("A private hook in a base class counts towards the one of its kind")]
    public void RejectsAHookBesideAPrivateBaseHook()
    {
        var message = Check.Throws<InvalidOperationException>(
            () => PreceptTestDiscoverer.DiscoverType(typeof(HookBesideAPrivateBaseHook), Settings),
            "one of the two would otherwise never run").Message;

        Check.Contains("more than one", message, "the message names the conflict");
        Check.Contains("PrivateMembersBase.BeforeTest", message, "and where the hidden one is");
        Check.Contains("HookBesideAPrivateBaseHook.Setup", message, "and the one beside it");
    }

    [Test("A non-parallelizable class is marked as such")]
    public void MarksNonParallelizable() =>
        Check.True(ClassFor<NonParallelFixture>().NonParallelizable, "the class-level attribute is honoured");

    [Test("A plain test is located from debug symbols alone")]
    public void LocatesFromSymbols()
    {
        var passes = CaseNamed(ClassFor<BasicFixture>(), nameof(BasicFixture.Passes));

        Check.True(
            passes.SourceFile?.EndsWith("Fixtures.cs", StringComparison.Ordinal) == true,
            $"the PDB names the declaring file, but got '{passes.SourceFile}'");
        Check.True(Path.IsPathRooted(passes.SourceFile!), "an editor needs an absolute path to open");
        Check.True(passes.SourceLine > 0, "and a line to jump to");
    }

    [Test("An async test is located through its state machine")]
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

    [Test("A declared source location wins over debug symbols")]
    public void PrefersDeclaredSource()
    {
        var declared = CaseNamed(ClassFor<SourceFixture>(), nameof(SourceFixture.DeclaresLine));

        Check.Equal("Features/Ledger.feature", declared.SourceFile, "the .feature file is reported, not the generated C#");
        Check.Equal(12, declared.SourceLine, "the scenario's own line is used");
    }

    [Test("A test with no source attribute of its own falls back to the class")]
    public void InheritsClassSource()
    {
        var inherited = CaseNamed(ClassFor<SourceFixture>(), nameof(SourceFixture.InheritsClassSource));

        Check.Equal("Features/Ledger.feature", inherited.SourceFile, "the class attribute supplies the file");
        Check.Equal(2, inherited.SourceLine, "and the line");
    }

    [Test("An example row is located at its own line in the table")]
    public void LocatesRows()
    {
        var rows = ClassFor<SourceFixture>().Tests.Where(t => t.Method.Name == nameof(SourceFixture.Rows)).ToArray();

        Check.Equal(2, rows.Length, "both rows are discovered");
        Check.Equal(26, rows[0].SourceLine, "a row with its own line points at that row");
        Check.Equal(20, rows[1].SourceLine, "a row without one falls back to the scenario");
    }

    [Test("A project-relative path is resolved against debug symbols")]
    public void ResolvesRelativePaths()
    {
        var resolved = CaseNamed(ClassFor<SourceFixture>(), nameof(SourceFixture.ResolvesAgainstSymbols));

        Check.True(
            Path.IsPathRooted(resolved.SourceFile!),
            $"'Fixtures.cs' is turned into a path an editor can open, but got '{resolved.SourceFile}'");
        Check.True(resolved.SourceLine > 0, "a declared line of 0 lets the symbols supply the line");
    }

    [Test("A test whose parameters have no rows is rejected")]
    public void RejectsUnsuppliedParameters() =>
        Check.Contains(
            "no [TestCase]",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(MissingRows), Settings),
                "a parameterised test with no rows cannot run").Message,
            "the message names the cause");

    [Test("A row with the wrong number of values is rejected")]
    public void RejectsRowArity() =>
        Check.Contains(
            "supplies",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(WrongRowArity), Settings),
                "a row must match the parameter count").Message,
            "the message states the mismatch");

    [Test("A row value that cannot be converted is rejected")]
    public void RejectsUnconvertibleRowValue() =>
        Check.Contains(
            "Cannot convert",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(UnconvertibleRow), Settings),
                "'abc' is not an int").Message,
            "the message names the offending value");

    [Test("A test with an unsupported return type is rejected")]
    public void RejectsBadReturnType() =>
        Check.Contains(
            "must return void, Task or ValueTask",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(BadReturnType), Settings),
                "an int-returning method is not runnable").Message,
            "the message states the requirement");

    [Test("Discovery rejects an async void test before it can pass prematurely")]
    public void RejectsAsyncVoidTest()
    {
        var failure = Check.Throws<InvalidOperationException>(
            () => PreceptTestDiscoverer.DiscoverType(typeof(AsyncVoidTest), Settings),
            "the runner cannot await an async void test");

        Check.Contains("AsyncVoidTest.Scenario", failure.Message, "the message identifies the test");
        Check.Contains("async void", failure.Message, "the message explains the problem");
        Check.Contains("Task or ValueTask", failure.Message, "the message explains how to fix it");
    }

    [Test("Discovery rejects an async void lifecycle hook")]
    public void RejectsAsyncVoidHook()
    {
        var failure = Check.Throws<InvalidOperationException>(
            () => PreceptTestDiscoverer.DiscoverType(typeof(AsyncVoidHook), Settings),
            "the runner cannot await an async void hook");

        Check.Contains("AsyncVoidHook.Setup", failure.Message, "the message identifies the hook");
        Check.Contains("async void", failure.Message, "the message explains the problem");
    }

    [Test("A non-static feature hook is rejected")]
    public void RejectsInstanceFeatureHook() =>
        Check.Contains(
            "must be static",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(InstanceFeatureHook), Settings),
                "[BeforeSuite] must be static").Message,
            "the message states the requirement");

    [Test("Two hooks of the same kind on one class are rejected")]
    public void RejectsDuplicateHooks() =>
        Check.Contains(
            "more than one",
            Check.Throws<InvalidOperationException>(
                () => PreceptTestDiscoverer.DiscoverType(typeof(DuplicateHooks), Settings),
                "an ambiguous hook must not be picked arbitrarily").Message,
            "the message names the conflict");

    // These types deliberately have no [TestSuite], so the runner never discovers them; the
    // scenarios above reach them through DiscoverType.
    private class MissingRows
    {
        [Test("Takes a parameter nobody supplies")]
        public void Scenario(int value)
        {
        }
    }

    private class WrongRowArity
    {
        [Test]
        [TestCase(1, 2)]
        public void Scenario(int only)
        {
        }
    }

    private class UnconvertibleRow
    {
        [Test]
        [TestCase("abc")]
        public void Scenario(int number)
        {
        }
    }

    private class BadReturnType
    {
        [Test]
        public int Scenario() => 42;
    }

    private class AsyncVoidTest
    {
        [Test]
        public async void Scenario() => await Task.Yield();
    }

    private class AsyncVoidHook
    {
        [BeforeTest]
        public async void Setup() => await Task.Yield();

        [Test]
        public void Scenario()
        {
        }
    }

    private class InstanceFeatureHook
    {
        [BeforeSuite]
        public void Hook()
        {
        }

        [Test]
        public void Scenario()
        {
        }
    }

    private class HookBesideAPrivateBaseHook : PrivateMembersBase
    {
        [BeforeTest]
        public void Setup()
        {
        }
    }

    private class DuplicateHooks
    {
        [BeforeTest]
        public void First()
        {
        }

        [BeforeTest]
        public void Second()
        {
        }

        [Test]
        public void Scenario()
        {
        }
    }
}
