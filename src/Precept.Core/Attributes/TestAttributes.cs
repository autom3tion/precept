namespace Precept;

/// <summary>
/// Marks a class as a Precept test container. Reqnroll's generator emits this on every
/// class generated from a <c>.feature</c> file; it can also be applied by hand to a
/// plain C# test class.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class PreceptFeatureAttribute : Attribute
{
    public PreceptFeatureAttribute()
    {
    }

    public PreceptFeatureAttribute(string displayName) => DisplayName = displayName;

    /// <summary>Human readable feature title. Falls back to the class name.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Free-form description, usually the Gherkin feature narrative.</summary>
    public string? Description { get; set; }
}

/// <summary>
/// Marks a method as an executable test. The method must be parameterless (or take only
/// values supplied by <see cref="PreceptRowAttribute"/>) and return <see cref="Task"/>,
/// <see cref="ValueTask"/> or <see langword="void"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class PreceptScenarioAttribute : Attribute
{
    public PreceptScenarioAttribute()
    {
    }

    public PreceptScenarioAttribute(string displayName) => DisplayName = displayName;

    /// <summary>Human readable scenario title. Falls back to the method name.</summary>
    public string? DisplayName { get; init; }
}

/// <summary>
/// Supplies one set of arguments for a data-driven test, mirroring a Gherkin
/// <c>Examples</c> row. Applying it turns the method into one test case per row.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public sealed class PreceptRowAttribute : Attribute
{
    public PreceptRowAttribute(params object?[] arguments) => Arguments = arguments ?? [null];

    public object?[] Arguments { get; }

    /// <summary>Optional display name for this specific row.</summary>
    public string? DisplayName { get; set; }

    /// <summary>When set, the row is reported as skipped with this reason.</summary>
    public string? Ignore { get; set; }

    /// <summary>Categories that apply to this row only (Gherkin example tags).</summary>
    public string[] Categories { get; set; } = [];

    /// <summary>
    /// 1-based line of the row inside the file named by <see cref="PreceptSourceAttribute"/>. The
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
public sealed class PreceptCategoryAttribute : Attribute
{
    public PreceptCategoryAttribute(string name) => Name = name;

    public string Name { get; }
}

/// <summary>Reports the test (or every test in the class) as skipped without running it.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class PreceptIgnoreAttribute : Attribute
{
    public PreceptIgnoreAttribute()
    {
    }

    public PreceptIgnoreAttribute(string reason) => Reason = reason;

    public string? Reason { get; init; }
}

/// <summary>
/// Forces the test (or every test in the class) onto the exclusive execution queue: it runs
/// alone, with no other test in flight. Use for tests that mutate global state.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class PreceptNonParallelizableAttribute : Attribute;

/// <summary>
/// Retries the test up to <see cref="MaxAttempts"/> times while it keeps failing. Only the
/// final attempt is reported as the test outcome; earlier failures are attached as messages.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class PreceptRetryAttribute : Attribute
{
    public PreceptRetryAttribute(int maxAttempts)
    {
        if (maxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), maxAttempts, "Attempt count must be at least 1.");
        }

        MaxAttempts = maxAttempts;
    }

    public int MaxAttempts { get; }

    /// <summary>Delay in milliseconds before each retry.</summary>
    public int DelayMilliseconds { get; set; }
}

/// <summary>Fails the test if it has not completed within the given number of milliseconds.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class PreceptTimeoutAttribute : Attribute
{
    public PreceptTimeoutAttribute(int milliseconds)
    {
        if (milliseconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(milliseconds), milliseconds, "Timeout must be positive.");
        }

        Milliseconds = milliseconds;
    }

    public int Milliseconds { get; }
}
