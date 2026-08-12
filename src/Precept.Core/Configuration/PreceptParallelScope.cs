namespace Precept;

/// <summary>
/// What Precept treats as one unit of parallel work. This is the difference between
/// <see cref="PreceptSettings.MaxParallelism"/> being reachable and being a ceiling nothing gets
/// near: a suite of four feature files can never put more than four <see cref="Class"/>-scoped
/// units in flight, however high the limit is set.
/// </summary>
public enum PreceptParallelScope
{
    /// <summary>
    /// A whole class is one unit. Classes run alongside each other; the tests inside one class run
    /// one after another, so state a feature builds up is seen by its scenarios in order.
    /// </summary>
    Class = 0,

    /// <summary>
    /// A single test is one unit. Scenarios of the same feature may run at the same time, which is
    /// what makes a suite of few, long feature files use the whole limit.
    /// <para>
    /// The class's <c>[BeforeSuite]</c> still completes before any of its tests start and its
    /// <c>[AfterSuite]</c> still runs after the last one finishes, but anything a scenario leaves
    /// behind for the next one — a static field, a shared record in the database, Reqnroll's
    /// <c>FeatureContext</c> — is no longer sequenced. Reqnroll acquires a pooled runner per
    /// scenario, so its own <c>[BeforeFeature]</c> hooks run once per runner rather than once per
    /// feature, exactly as they do under any other parallel-capable provider.
    /// </para>
    /// </summary>
    Test = 1,
}
