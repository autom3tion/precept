namespace Precept.Tests.Fixtures;

/// <summary>Records what ran, so lifecycle tests can assert on ordering.</summary>
public static class Journal
{
    private static readonly Lock Gate = new();
    private static readonly List<string> Entries = [];

    public static void Add(string entry)
    {
        lock (Gate)
        {
            Entries.Add(entry);
        }
    }

    public static IReadOnlyList<string> Read()
    {
        lock (Gate)
        {
            return Entries.ToArray();
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            Entries.Clear();
        }
    }
}

/// <summary>Not marked with <c>[PreceptFeature]</c>, so discovery must ignore it entirely.</summary>
public class NotATestClass
{
    [PreceptScenario("Would look like a test if the class were marked")]
    public void Scenario()
    {
    }
}

[PreceptFeature("Basic")]
[PreceptCategory("fixture")]
public class BasicFixture
{
    [PreceptScenario("Passes")]
    public void Passes() => Journal.Add("passes");

    [PreceptScenario]
    public void NoDisplayNameGiven()
    {
    }

    [PreceptScenario("Fails")]
    public void Fails() => throw new PreceptAssertionException("deliberate failure");

    [PreceptScenario("Skips itself")]
    public void SkipsItself() => throw new PreceptIgnoreException("not applicable here");

    [PreceptScenario("Is pending")]
    public void IsPending() => throw new PreceptPendingException("not written yet");

    [PreceptScenario("Marked ignore")]
    [PreceptIgnore("because the fixture says so")]
    public void MarkedIgnore() => throw new InvalidOperationException("must never run");

    [PreceptScenario("Extra category")]
    [PreceptCategory("extra")]
    public void ExtraCategory()
    {
    }

    [PreceptScenario("Async passes")]
    public async Task AsyncPasses() => await Task.Yield();

    [PreceptScenario("Async fails")]
    public async Task AsyncFails()
    {
        await Task.Yield();
        throw new PreceptAssertionException("deliberate async failure");
    }

    [PreceptScenario("Value task passes")]
    public ValueTask ValueTaskPasses() => ValueTask.CompletedTask;
}

[PreceptFeature("Rows")]
public class RowFixture
{
    [PreceptScenario("Adds")]
    [PreceptRow(1, 2, 3)]
    [PreceptRow("4", "5", "9")]
    [PreceptRow(10, 20, 30, DisplayName = "named row")]
    public void Adds(int left, int right, int expected)
    {
        if (left + right != expected)
        {
            throw new PreceptAssertionException($"{left} + {right} != {expected}");
        }
    }

    [PreceptScenario("Coerces various types")]
    [PreceptRow("2024-01-15T10:30:00+00:00", "00:05:00", "Tuesday", "e2b1c3d4-0000-0000-0000-000000000000")]
    public void Coerces(DateTimeOffset when, TimeSpan duration, DayOfWeek day, Guid id)
    {
        Journal.Add($"coerced {when:yyyy-MM-dd} {duration} {day} {id}");
    }

    [PreceptScenario("Accepts nulls for nullable parameters")]
    [PreceptRow(null, null)]
    [PreceptRow(7, "seven")]
    public void Nullable(int? number, string? text) => Journal.Add($"nullable {number?.ToString() ?? "null"} {text ?? "null"}");

    [PreceptScenario("A row can be ignored on its own")]
    [PreceptRow(1, Ignore = "this row only")]
    [PreceptRow(2)]
    public void RowIgnore(int value) => Journal.Add($"row {value}");
}

[PreceptFeature("Lifecycle")]
public class LifecycleFixture
{
    [PreceptBeforeFeature]
    public static void BeforeFeature() => Journal.Add("before-feature");

    [PreceptAfterFeature]
    public static void AfterFeature() => Journal.Add("after-feature");

    [PreceptBeforeScenario]
    public void BeforeScenario() => Journal.Add("before-scenario");

    [PreceptAfterScenario]
    public void AfterScenario() => Journal.Add($"after-scenario:{PreceptTestContext.Current?.Outcome}");

    [PreceptScenario("Body")]
    public void Body() => Journal.Add("body");
}

[PreceptFeature("After scenario runs on failure")]
public class AfterScenarioOnFailureFixture
{
    [PreceptAfterScenario]
    public void AfterScenario() => Journal.Add($"cleanup saw {PreceptTestContext.Current?.Outcome}");

    [PreceptScenario("Fails")]
    public void Fails() => throw new PreceptAssertionException("boom");
}

[PreceptFeature("Retry")]
public class RetryFixture
{
    public static int Attempts;

    [PreceptScenario("Passes on the third attempt")]
    [PreceptRetry(3)]
    public void EventuallyPasses()
    {
        Attempts++;
        if (Attempts < 3)
        {
            throw new PreceptAssertionException($"attempt {Attempts}");
        }
    }

    [PreceptScenario("Never passes")]
    [PreceptRetry(2)]
    public void NeverPasses() => throw new PreceptAssertionException("always fails");

    [PreceptScenario("A skip is not retried")]
    [PreceptRetry(3)]
    public void SkipIsNotRetried()
    {
        Journal.Add("skip-attempt");
        throw new PreceptIgnoreException("skip");
    }
}

[PreceptFeature("Timeout")]
public class TimeoutFixture
{
    [PreceptScenario("Overruns")]
    [PreceptTimeout(50)]
    public async Task Overruns() => await Task.Delay(TimeSpan.FromSeconds(30), PreceptTestContext.Current!.CancellationToken);
}

[PreceptFeature("Disposal")]
public class DisposalFixture
{
    [PreceptScenario("Registered resources are disposed in reverse order")]
    public void RegistersResources()
    {
        var context = PreceptTestContext.Current!;
        context.RegisterForDisposal(new Tracked("first"));
        context.RegisterForDisposal(new Tracked("second"));
    }

    private sealed class Tracked(string name) : IDisposable
    {
        public void Dispose() => Journal.Add($"disposed {name}");
    }
}

/// <summary>A scoped registration: one instance per test, disposed when the test's scope closes.</summary>
public sealed class ScopedThing : IDisposable
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];

    public void Dispose() => Journal.Add($"scoped-disposed {Id}");
}

[PreceptFeature("Service scope")]
public class ScopeFixture
{
    [PreceptScenario("Resolves the same scoped instance twice within one test")]
    public void ResolvesScopedService()
    {
        var services = PreceptTestContext.Current!.Services;
        var first = (ScopedThing)services.GetService(typeof(ScopedThing))!;
        var second = (ScopedThing)services.GetService(typeof(ScopedThing))!;

        Journal.Add($"scoped {first.Id} {(ReferenceEquals(first, second) ? "same" : "different")}");
    }
}

[PreceptFeature("Policy resolution")]
[PreceptRetry(5)]
[PreceptTimeout(9000)]
[PreceptCategory("class-level")]
public class PolicyFixture
{
    [PreceptScenario("Inherits the class policy")]
    public void Inherits()
    {
    }

    [PreceptScenario("Overrides the class policy")]
    [PreceptRetry(2)]
    [PreceptTimeout(1234)]
    public void Overrides()
    {
    }
}

[PreceptFeature("Non parallelizable")]
[PreceptNonParallelizable]
public class NonParallelFixture
{
    [PreceptScenario("Runs alone")]
    public void RunsAlone()
    {
    }
}

/// <summary>
/// Stands in for a class the Reqnroll generator produced: the source attributes name a
/// <c>.feature</c> file that the compiler never saw, and the paths are project-relative, exactly
/// as the generator writes them.
/// </summary>
[PreceptFeature("Source")]
[PreceptSource("Features/Ledger.feature", 2)]
public class SourceFixture
{
    [PreceptScenario("Declares its own line")]
    [PreceptSource("Features/Ledger.feature", 12)]
    public void DeclaresLine()
    {
    }

    [PreceptScenario("Rows may declare a line of their own")]
    [PreceptSource("Features/Ledger.feature", 20)]
    [PreceptRow(1, SourceLine = 26)]
    [PreceptRow(2)]
    public void Rows(int value) => Journal.Add($"source row {value}");

    [PreceptScenario("Falls back to the class attribute")]
    public void InheritsClassSource()
    {
    }

    /// <summary>
    /// Names a file that really is on disk, so the resolved path can be checked. Line 0 means
    /// 'somewhere in this file', which debug symbols are allowed to sharpen.
    /// </summary>
    [PreceptScenario("Borrows the directory from debug symbols")]
    [PreceptSource("Fixtures.cs", 0)]
    public void ResolvesAgainstSymbols()
    {
    }
}
