namespace Precept;

/// <summary>
/// Marks a class as holding tests. Reqnroll's generator emits this on every class generated from
/// a <c>.feature</c> file; it can also be applied by hand to a plain C# test class. Discovery
/// looks at nothing else, so a class without it is never searched for tests.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class TestSuiteAttribute : Attribute
{
    public TestSuiteAttribute()
    {
    }

    public TestSuiteAttribute(string displayName) => DisplayName = displayName;

    /// <summary>Human readable suite title — a Gherkin feature title. Falls back to the class name.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Free-form description, usually the Gherkin feature narrative.</summary>
    public string? Description { get; set; }
}

/// <summary>
/// Marks a method as an executable test. The method must be parameterless (or take only
/// values supplied by <see cref="TestCaseAttribute"/>) and return <see cref="Task"/>,
/// <see cref="ValueTask"/> or <see langword="void"/>.
/// <para>
/// Optional on a method that already carries <see cref="TestCaseAttribute"/>: rows imply a test.
/// Use it there only to give the test a display name of its own.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class TestAttribute : Attribute
{
    public TestAttribute()
    {
    }

    public TestAttribute(string displayName) => DisplayName = displayName;

    /// <summary>Human readable test title — a Gherkin scenario title. Falls back to the method name.</summary>
    public string? DisplayName { get; init; }
}

/// <summary>
/// Supplies one set of arguments for a data-driven test, mirroring a Gherkin <c>Examples</c> row.
/// Applying it turns the method into one test case per row, and marks the method as a test whether
/// or not <see cref="TestAttribute"/> is also present.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class TestCaseAttribute : Attribute
{
    public TestCaseAttribute(params object?[] arguments) => Arguments = arguments ?? [null];

    public object?[] Arguments { get; }

    /// <summary>Optional display name for this specific row.</summary>
    public string? DisplayName { get; set; }

    /// <summary>When set, the row is reported as skipped with this reason.</summary>
    public string? Ignore { get; set; }

    /// <summary>Categories that apply to this row only (Gherkin example tags).</summary>
    public string[] Categories { get; set; } = [];

    /// <summary>
    /// 1-based line of the row inside the file named by <see cref="Generated.TestSourceAttribute"/>. The
    /// Reqnroll generator sets it to the row's line in the <c>Examples</c> table so a test explorer
    /// navigates to that row rather than to the scenario heading. 0 means unknown.
    /// </summary>
    public int SourceLine { get; set; }
}

/// <summary>
/// Adds a category (Gherkin tag) used for filtering and reporting. Applied at class level
/// it covers every test in the class.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class TestCategoryAttribute : Attribute
{
    public TestCategoryAttribute(string name) => Name = name;

    public string Name { get; }
}

/// <summary>Reports the test (or every test in the class) as skipped without running it.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class IgnoreAttribute : Attribute
{
    public IgnoreAttribute()
    {
    }

    public IgnoreAttribute(string reason) => Reason = reason;

    public string? Reason { get; init; }
}

/// <summary>
/// Forces the test (or every test in the class) onto the exclusive execution queue: it runs
/// alone, with no other test in flight. Use for tests that mutate global state.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class NonParallelizableAttribute : Attribute;

/// <summary>
/// Reruns the test up to <see cref="Retries"/> further times while it keeps failing, so
/// <c>[Retry(1)]</c> gives a failing test one more go and <c>[Retry(0)]</c> gives it none. Only the
/// final attempt is reported as the test outcome; what the earlier ones logged, and why they
/// failed, is kept in the test's output.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class RetryAttribute : Attribute
{
    public RetryAttribute(int retries)
    {
        if (retries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(retries), retries, "Retry count cannot be negative.");
        }

        Retries = retries;
    }

    /// <summary>How many reruns a failing test gets, on top of the run it always makes.</summary>
    public int Retries { get; }

    /// <summary>Delay in milliseconds before each retry.</summary>
    public int DelayMilliseconds { get; set; }
}

/// <summary>
/// Fails the test if it has not completed within the given number of milliseconds. Not enforced
/// while a debugger is attached, so a breakpoint never turns into a timed-out test with its browser
/// closed under it.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class TimeoutAttribute : Attribute
{
    public TimeoutAttribute(int milliseconds)
    {
        if (milliseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds), milliseconds, "Timeout must be positive.");
        }

        Milliseconds = milliseconds;
    }

    public int Milliseconds { get; }
}
