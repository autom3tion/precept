namespace Precept.TestPlatform.Discovery;

/// <summary>
/// Applies the <c>Filter</c> section of <c>precept.json</c> to a discovered test model, removing the
/// tests this environment says do not exist.
/// </summary>
/// <remarks>
/// <para>
/// This runs over the built model rather than inside <see cref="PreceptTestDiscoverer"/>, because it
/// is a policy about which tests a run has, not a rule about what a test is: discovery keeps
/// answering the same way, and this step is testable on its own.
/// </para>
/// <para>
/// Pruning the model, rather than filtering on the way out, is what makes the tests genuinely
/// absent. They are never published as discovered nodes, so no test explorer lists them; they cannot
/// be reached by a run request naming them by uid, which is what a stale explorer tree sends; and a
/// class left with no tests is dropped entirely, so its <c>[BeforeSuite]</c> and <c>[AfterSuite]</c>
/// hooks never run either.
/// </para>
/// </remarks>
internal static class PreceptTestSelection
{
    /// <summary>
    /// Removes the filtered-out tests from <paramref name="classes"/> and reports how many went.
    /// </summary>
    /// <remarks>
    /// The classes are edited in place: every <see cref="PreceptTestCase.DeclaringClass"/> points
    /// back at its class, so rebuilding them would mean rebuilding the whole model to keep those
    /// references honest. The model is freshly discovered and owned by the caller.
    /// </remarks>
    public static (IReadOnlyList<PreceptTestClass> Kept, int Excluded) Apply(
        IReadOnlyList<PreceptTestClass> classes,
        PreceptFilterSettings filter)
    {
        ArgumentNullException.ThrowIfNull(classes);
        ArgumentNullException.ThrowIfNull(filter);

        if (filter.IsEmpty)
        {
            return (classes, 0);
        }

        var include = filter.ParseInclude();
        var exclude = filter.ParseExclude();

        var excluded = 0;
        var kept = new List<PreceptTestClass>(classes.Count);

        foreach (var testClass in classes)
        {
            excluded += testClass.Tests.RemoveAll(test => !ShouldRun(test, include, exclude));

            if (testClass.Tests.Count > 0)
            {
                kept.Add(testClass);
            }
        }

        return (kept, excluded);
    }

    /// <summary>
    /// A test survives when the include expression is absent or matches, and the exclude expression
    /// is absent or does not. Excluding wins, so a test can be pulled out of a pack it belongs to.
    /// </summary>
    private static bool ShouldRun(PreceptTestCase test, TestFilterExpression? include, TestFilterExpression? exclude)
    {
        var subject = SubjectFor(test);

        if (include is not null && !include.Matches(subject))
        {
            return false;
        }

        return exclude is null || !exclude.Matches(subject);
    }

    /// <summary>Describes a test in the terms the filter language talks about.</summary>
    internal static TestFilterSubject SubjectFor(PreceptTestCase test)
    {
        var type = test.DeclaringClass.Type;
        return new TestFilterSubject(test.DisplayName, type.Name, type.FullName, test.Categories);
    }
}
