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

/// <summary>Not marked with <c>[TestSuite]</c>, so discovery must ignore it entirely.</summary>
public class NotATestClass
{
    [Test("Would look like a test if the class were marked")]
    public void Scenario()
    {
    }
}

// The narrative is indented the way Gherkin hands it over, tabs included, so discovery's clean-up
// of it is exercised by every test that reads a report.
[TestSuite("Basic", Description = "\tIn order to report a run\n\tAs a dashboard\n\tI want the feature narrative")]
[TestCategory("fixture")]
public class BasicFixture
{
    [Test("Passes")]
    public void Passes() => Journal.Add("passes");

    [Test]
    public void NoDisplayNameGiven()
    {
    }

    [Test("Fails")]
    public void Fails() => throw new PreceptAssertionException("deliberate failure");

    [Test("Skips itself")]
    public void SkipsItself() => throw new PreceptIgnoreException("not applicable here");

    [Test("Is pending")]
    public void IsPending() => throw new PreceptPendingException("not written yet");

    [Test("Marked ignore")]
    [Ignore("because the fixture says so")]
    public void MarkedIgnore() => throw new InvalidOperationException("must never run");

    [Test("Extra category")]
    [TestCategory("extra")]
    public void ExtraCategory()
    {
    }

    [Test("Async passes")]
    public async Task AsyncPasses() => await Task.Yield();

    [Test("Async fails")]
    public async Task AsyncFails()
    {
        await Task.Yield();
        throw new PreceptAssertionException("deliberate async failure");
    }

    [Test("Value task passes")]
    public ValueTask ValueTaskPasses() => ValueTask.CompletedTask;
}

[TestSuite("Rows")]
public class RowFixture
{
    [Test("Adds")]
    [TestCase(1, 2, 3)]
    [TestCase("4", "5", "9")]
    [TestCase(10, 20, 30, DisplayName = "named row")]
    public void Adds(int left, int right, int expected)
    {
        if (left + right != expected)
        {
            throw new PreceptAssertionException($"{left} + {right} != {expected}");
        }
    }

    [Test("Coerces various types")]
    [TestCase("2024-01-15T10:30:00+00:00", "00:05:00", "Tuesday", "e2b1c3d4-0000-0000-0000-000000000000")]
    public void Coerces(DateTimeOffset when, TimeSpan duration, DayOfWeek day, Guid id)
    {
        Journal.Add($"coerced {when:yyyy-MM-dd} {duration} {day} {id}");
    }

    [Test("Accepts nulls for nullable parameters")]
    [TestCase(null, null)]
    [TestCase(7, "seven")]
    public void Nullable(int? number, string? text) => Journal.Add($"nullable {number?.ToString() ?? "null"} {text ?? "null"}");

    [Test("A row can be ignored on its own")]
    [TestCase(1, Ignore = "this row only")]
    [TestCase(2)]
    public void RowIgnore(int value) => Journal.Add($"row {value}");

    /// <summary>Rows without a <c>[Test]</c> of their own: the rows alone make this a test.</summary>
    [TestCase(1)]
    [TestCase(2)]
    public void RowsWithoutTestAttribute(int value) => Journal.Add($"bare row {value}");
}

[TestSuite("Lifecycle")]
public class LifecycleFixture
{
    [BeforeSuite]
    public static void BeforeFeature() => Journal.Add("before-feature");

    [AfterSuite]
    public static void AfterFeature() => Journal.Add("after-feature");

    [BeforeTest]
    public void BeforeScenario() => Journal.Add("before-scenario");

    [AfterTest]
    public void AfterScenario() => Journal.Add($"after-scenario:{PreceptTestContext.Current?.Outcome}");

    [Test("Body")]
    public void Body() => Journal.Add("body");
}

[TestSuite("After scenario runs on failure")]
public class AfterScenarioOnFailureFixture
{
    [AfterTest]
    public void AfterScenario() => Journal.Add($"cleanup saw {PreceptTestContext.Current?.Outcome}");

    [Test("Fails")]
    public void Fails() => throw new PreceptAssertionException("boom");
}

[TestSuite("After scenario fails")]
public class AfterScenarioFailsFixture
{
    [AfterTest]
    public void AfterScenario() => throw new InvalidOperationException("cleanup broke");

    [Test("Passes, then its hook fails")]
    public void Passes() => PreceptTestContext.Current!.RegisterForDisposal(new Witness());

    private sealed class Witness : IDisposable
    {
        public void Dispose() =>
            Journal.Add($"disposal saw {PreceptTestContext.Current?.Outcome}: {PreceptTestContext.Current?.Failure?.Message}");
    }
}

[TestSuite("Retry")]
public class RetryFixture
{
    public static int Attempts;

    [Test("Passes on the third attempt")]
    [Retry(2)]
    public void EventuallyPasses()
    {
        Attempts++;
        PreceptTestContext.Current?.Log($"ran body {Attempts}");
        if (Attempts < 3)
        {
            throw new PreceptAssertionException($"attempt {Attempts}");
        }
    }

    [Test("Never passes")]
    [Retry(1)]
    public void NeverPasses() => throw new PreceptAssertionException("always fails");

    [Test("Waits a long time before its rerun")]
    [Retry(1, DelayMilliseconds = 30_000)]
    public void FailsThenWaits() => throw new PreceptAssertionException("the real failure");

    public static int ArtifactAttempts;

    // Writes the same file name on every attempt, the way a module's failure.png is written, and
    // fails the first time — so the rerun is where one attempt would overwrite the other.
    [Test("Writes a file on every attempt")]
    [Retry(1)]
    public async Task WritesOnEveryAttempt()
    {
        ArtifactAttempts++;
        await PreceptTestContext.Current!.AttachTextAsync("note.txt", $"attempt {ArtifactAttempts}");

        if (ArtifactAttempts < 2)
        {
            throw new PreceptAssertionException("first attempt fails");
        }
    }

    [Test("A skip is not retried")]
    [Retry(2)]
    public void SkipIsNotRetried()
    {
        Journal.Add("skip-attempt");
        throw new PreceptIgnoreException("skip");
    }
}

[TestSuite("Timeout")]
public class TimeoutFixture
{
    [Test("Overruns")]
    [Timeout(50)]
    public async Task Overruns() => await Task.Delay(TimeSpan.FromSeconds(30), PreceptTestContext.Current!.CancellationToken);

    // Never looks at the token — the shape of every Reqnroll step, and of most tests. The delay is
    // short so that the abandoned body does not outlive the suite by much.
    [Test("Ignores the token")]
    [Timeout(50)]
    public Task IgnoresTheToken() => Task.Delay(TimeSpan.FromSeconds(5));

    // Blocks the thread it was called on: nothing to race until the body is put on a thread of its own.
    [Test("Blocks the thread")]
    [Timeout(50)]
    public void BlocksTheThread() => Thread.Sleep(TimeSpan.FromSeconds(5));

    // A timeout long enough that only the run's own cancellation can end the attempt early.
    [Test("Waits on the token")]
    [Timeout(9000)]
    public async Task WaitsOnTheToken() => await Task.Delay(TimeSpan.FromSeconds(5), PreceptTestContext.Current!.CancellationToken);

    // Overruns its timeout by a little: long enough to fail when the limit is enforced, short
    // enough that a run where it is not — under a debugger — finishes at once.
    [Test("Overruns briefly")]
    [Timeout(50)]
    public Task OverrunsBriefly() => Task.Delay(300);

    // No [Timeout] and no interest in the token: what the run's own limit has to be able to end.
    [Test("Unlimited and ignores the token")]
    public Task UnlimitedIgnoresTheToken() => Task.Delay(TimeSpan.FromSeconds(5));

    [Test("Records that it ran")]
    public void RecordsThatItRan() => Journal.Add("timeout-fixture-ran");
}

/// <summary>A setup hook that outlasts its test's timeout, and does finish in the end.</summary>
[TestSuite("Slow setup")]
public class SlowSetupFixture
{
    /// <summary>Holds the hook. A test sets one of its own before each run.</summary>
    public static TaskCompletionSource Release { get; set; } = new();

    [BeforeTest]
    public async Task Setup()
    {
        await Release.Task;
        Journal.Add("slow-setup-finished");
    }

    [Test("Never reached")]
    [Timeout(50)]
    public void Body() => Journal.Add("slow-setup-body");

    [Test("Never reached, with no timeout of its own")]
    public void UnlimitedBody() => Journal.Add("slow-setup-body");
}

/// <summary>
/// A project startup whose hooks write to the <see cref="Journal"/>. Lives here rather than in the
/// test project because the runner takes the one <c>IPreceptStartup</c> it finds in the test
/// assembly as the project's own, and this one is a subject, not the suite's startup.
/// </summary>
public sealed class RecordingStartup : IPreceptStartup
{
    public bool FailBeforeRun { get; init; }

    public bool FailAfterRun { get; init; }

    /// <summary>Where the hooks write; a test that runs beside others gives a log of its own.</summary>
    public Action<string> Write { get; init; } = Journal.Add;

    public void ConfigureServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services, PreceptSettings settings)
    {
    }

    public Task BeforeRunAsync(IServiceProvider services)
    {
        Write("before-run");
        return FailBeforeRun ? throw new InvalidOperationException("seeding failed") : Task.CompletedTask;
    }

    public Task AfterRunAsync(IServiceProvider services)
    {
        Write("after-run");
        return FailAfterRun ? throw new InvalidOperationException("cleaning up failed") : Task.CompletedTask;
    }
}

[TestSuite("Disposal")]
public class DisposalFixture
{
    [Test("Registered resources are disposed in reverse order")]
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

[TestSuite("Verification")]
public class VerificationFixture
{
    [Test("A verification fails a test whose body passed")]
    public void FailsAPassingTest() =>
        PreceptTestContext.Current!.RegisterVerification(() =>
            throw new PreceptAssertionException("the page logged an error"));

    [Test("A verification runs after the after-test hook")]
    public void RunsAfterTheHook() =>
        PreceptTestContext.Current!.RegisterVerification(() =>
        {
            Journal.Add("verified");
            return Task.CompletedTask;
        });

    [AfterTest]
    public void AfterScenario() => Journal.Add("hook");

    [Test("A verification does not overwrite the test's own failure")]
    public void KeepsTheFirstFailure()
    {
        PreceptTestContext.Current!.RegisterVerification(() => throw new InvalidOperationException("the console was noisy too"));
        throw new PreceptAssertionException("what actually went wrong");
    }

    [Test("Every verification runs, even after one has failed")]
    public void RunsAllOfThem()
    {
        var context = PreceptTestContext.Current!;
        context.RegisterVerification(() => throw new PreceptAssertionException("first"));
        context.RegisterVerification(() =>
        {
            Journal.Add("second ran");
            return Task.CompletedTask;
        });
    }

    [Test("A verification sees the resources it is checking")]
    public void RunsBeforeDisposal()
    {
        var context = PreceptTestContext.Current!;
        context.RegisterForDisposal(new Tracked());
        context.RegisterVerification(() =>
        {
            Journal.Add("verification");
            return Task.CompletedTask;
        });
    }

    private sealed class Tracked : IDisposable
    {
        public void Dispose() => Journal.Add("disposal");
    }
}

/// <summary>A scoped registration: one instance per test, disposed when the test's scope closes.</summary>
public sealed class ScopedThing : IDisposable
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];

    public void Dispose() => Journal.Add($"scoped-disposed {Id}");
}

[TestSuite("Service scope")]
public class ScopeFixture
{
    [Test("Resolves the same scoped instance twice within one test")]
    public void ResolvesScopedService()
    {
        var services = PreceptTestContext.Current!.Services;
        var first = (ScopedThing)services.GetService(typeof(ScopedThing))!;
        var second = (ScopedThing)services.GetService(typeof(ScopedThing))!;

        Journal.Add($"scoped {first.Id} {(ReferenceEquals(first, second) ? "same" : "different")}");
    }
}

/// <summary>A scoped registration whose cleanup fails when the test's scope closes.</summary>
public sealed class ThrowsOnScopeDisposal : IDisposable
{
    public void Dispose() => throw new InvalidOperationException("the scoped cleanup failed");
}

[TestSuite("Service scope with a broken cleanup")]
public class BrokenScopeFixture
{
    [Test("Passes, then its scope fails to close")]
    public void Passes() => Resolve();

    [Test("Fails, then its scope fails to close")]
    public void Fails()
    {
        Resolve();
        throw new InvalidOperationException("what actually went wrong");
    }

    private static void Resolve() =>
        PreceptTestContext.Current!.Services.GetService(typeof(ThrowsOnScopeDisposal));
}

[TestSuite("Policy resolution")]
[Retry(4)]
[Timeout(9000)]
[TestCategory("class-level")]
public class PolicyFixture
{
    [Test("Inherits the class policy")]
    public void Inherits()
    {
    }

    [Test("Overrides the class policy")]
    [Retry(1)]
    [Timeout(1234)]
    public void Overrides()
    {
    }
}

[TestSuite("Non parallelizable")]
[NonParallelizable]
public class NonParallelFixture
{
    [Test("Runs alone")]
    public void RunsAlone()
    {
    }
}

/// <summary>
/// Stands in for a class the Reqnroll generator produced: the source attributes name a
/// <c>.feature</c> file that the compiler never saw, and the paths are project-relative, exactly
/// as the generator writes them.
/// </summary>
[TestSuite("Source")]
[TestSource("Features/Ledger.feature", 2)]
public class SourceFixture
{
    [Test("Declares its own line")]
    [TestSource("Features/Ledger.feature", 12)]
    public void DeclaresLine()
    {
    }

    [Test("Rows may declare a line of their own")]
    [TestSource("Features/Ledger.feature", 20)]
    [TestCase(1, SourceLine = 26)]
    [TestCase(2)]
    public void Rows(int value) => Journal.Add($"source row {value}");

    [Test("Falls back to the class attribute")]
    public void InheritsClassSource()
    {
    }

    /// <summary>
    /// Names a file that really is on disk, so the resolved path can be checked. Line 0 means
    /// 'somewhere in this file', which debug symbols are allowed to sharpen.
    /// </summary>
    [Test("Borrows the directory from debug symbols")]
    [TestSource("Fixtures.cs", 0)]
    public void ResolvesAgainstSymbols()
    {
    }
}

[TestSuite("Artifacts")]
public class ArtifactFixture
{
    [Test("A test that asks for its directory and writes nothing")]
    public void AsksForTheDirectory() => _ = PreceptTestContext.Current!.ArtifactDirectory;

    [Test("A test that writes a file into its directory")]
    public Task WritesAFile() => PreceptTestContext.Current!.AttachTextAsync("note.txt", "kept");

    [Test("A test that never touches its directory")]
    public void NeverAsks()
    {
    }
}

[TestSuite("Hanging suite setup")]
public class HangingSuiteSetupFixture
{
    /// <summary>Set from inside the hook, so that a test can end the run while it is running.</summary>
    public static TaskCompletionSource SetupStarted { get; set; } = new();

    [BeforeSuite]
    public static Task BeforeSuite()
    {
        SetupStarted.TrySetResult();
        return Task.Delay(TimeSpan.FromSeconds(5));
    }

    [AfterSuite]
    public static void AfterSuite() => Journal.Add("after-hanging-setup");

    [Test("Body")]
    public void Body() => Journal.Add("body");
}

[TestSuite("Hanging suite teardown")]
public class HangingSuiteTeardownFixture
{
    // Blocks rather than awaits: a hook like this one has no task to race until it has a thread of its own.
    [AfterSuite]
    public static void AfterSuite() => Thread.Sleep(TimeSpan.FromSeconds(5));

    [Test("Body")]
    public void Body() => Journal.Add("body");
}

[TestSuite("Hanging test teardown")]
public class HangingTestTeardownFixture
{
    [AfterTest]
    public Task AfterTest() => Task.Delay(TimeSpan.FromSeconds(5));

    [Test("Passes, then its hook hangs")]
    public void Passes()
    {
    }

    [Test("Skips itself, then its hook hangs")]
    public void Skips() => throw new PreceptIgnoreException("not on this environment");

    [Test("Reaches no verdict, then its hook hangs")]
    public void IsInconclusive() => throw new PreceptInconclusiveException("no data to check");

    [Test("Fails, then its hook hangs")]
    public void Fails() => throw new InvalidOperationException("what actually went wrong");
}

[TestSuite("Hanging teardown at both levels")]
public class HangingTeardownsFixture
{
    /// <summary>Set by the suite's hook as it starts, for a test that has to know it was reached.</summary>
    public static TaskCompletionSource SuiteTeardownStarted { get; set; } = new();

    [AfterTest]
    public Task AfterTest() => Task.Delay(TimeSpan.FromSeconds(6));

    [AfterSuite]
    public static Task AfterSuite()
    {
        SuiteTeardownStarted.TrySetResult();
        return Task.Delay(TimeSpan.FromSeconds(6));
    }

    [Test("Passes")]
    public void Passes()
    {
    }
}

[TestSuite("Slow test teardown")]
public class SlowTestTeardownFixture
{
    /// <summary>Called from inside the hook, so that a test can end the run exactly there.</summary>
    public static Action? OnTeardown { get; set; }

    [AfterTest]
    public async Task AfterTest()
    {
        OnTeardown?.Invoke();
        await Task.Delay(200);
        Journal.Add("slow-teardown-finished");
    }

    [Test("Passes, then its hook takes a moment")]
    public void Passes()
    {
    }
}

[TestSuite("Partly ignored, with a broken setup")]
public class PartlyIgnoredFixture
{
    [BeforeSuite]
    public static void BeforeSuite() => throw new InvalidOperationException("the environment is down");

    [Test("Needs the environment")]
    public void NeedsTheEnvironment()
    {
    }

    [Test("Ignored beside it")]
    [Ignore("the environment is down")]
    public void IgnoredBesideIt()
    {
    }
}

[TestSuite("Wholly ignored")]
[Ignore("the environment is down")]
public class WhollyIgnoredFixture
{
    [BeforeSuite]
    public static void BeforeSuite() => Journal.Add("ignored-before-suite");

    [AfterSuite]
    public static void AfterSuite() => Journal.Add("ignored-after-suite");

    [Test("Never runs")]
    public void NeverRuns() => Journal.Add("ignored-body");
}

/// <summary>Hooks and a test nobody but this class can call, for a suite that derives from it.</summary>
public abstract class PrivateMembersBase
{
    [BeforeSuite]
    private static void BeforeSuite() => Journal.Add("private-before-suite");

    [BeforeTest]
    private void BeforeTest() => Journal.Add("private-before-test");

    [Test("A private test in the base class")]
    private void PrivateTest() => Journal.Add("private-test");
}

[TestSuite("Private base members")]
public class PrivateBaseMembersFixture : PrivateMembersBase
{
    [Test("Body")]
    public void Body() => Journal.Add("body");
}

/// <summary>Cleans up slower than any limit a test sets, on whichever stage registered it.</summary>
public sealed class HangingCleanup : IAsyncDisposable
{
    public async ValueTask DisposeAsync() => await Task.Delay(TimeSpan.FromSeconds(5));
}

/// <summary>Blocks its thread in <c>Dispose</c>, so there is no task to stop waiting for.</summary>
public sealed class BlockingCleanup : IDisposable
{
    public void Dispose() => Thread.Sleep(TimeSpan.FromSeconds(5));
}

[TestSuite("Hanging cleanup")]
public class HangingCleanupFixture
{
    [Test("Registers a verification that hangs")]
    public void Verification() =>
        PreceptTestContext.Current!.RegisterVerification(() => Task.Delay(TimeSpan.FromSeconds(5)));

    [Test("Registers a resource that hangs, over one that does not")]
    public void Resource()
    {
        PreceptTestContext.Current!.RegisterForDisposal(new Noted("under-the-hanging-one"));
        PreceptTestContext.Current!.RegisterForDisposal(new HangingCleanup());
    }

    private sealed class Noted(string name) : IDisposable
    {
        public void Dispose() => Journal.Add(name);
    }

    [Test("Registers a resource that blocks its thread")]
    public void BlockingResource() => PreceptTestContext.Current!.RegisterForDisposal(new BlockingCleanup());

    [Test("Resolves a scoped service that hangs")]
    public void ScopedService() => _ = PreceptTestContext.Current!.Services.GetService(typeof(HangingCleanup));
}

[TestSuite("Hanging instance")]
public sealed class HangingInstanceFixture : IAsyncDisposable
{
    public async ValueTask DisposeAsync() => await Task.Delay(TimeSpan.FromSeconds(5));

    [Test("Passes")]
    public void Passes()
    {
    }
}

[TestSuite("Returns null for a task")]
public class NullTaskFixture
{
    [Test("Task")]
    public Task NullTask() => null!;

    [Test("Task of a value")]
    public Task<int> NullTaskOfValue() => null!;
}

[TestSuite("A hook returns null for a task")]
public class NullHookFixture
{
    [BeforeTest]
    public Task BeforeTest() => null!;

    [Test("Body")]
    public void Body()
    {
    }
}

/// <summary>A first attempt that outlives its timeout, and a second that must not run beside it.</summary>
[TestSuite("Overlapping attempts")]
public class OverlappingAttemptsFixture
{
    private static int _attempts;

    /// <summary>How long the first attempt goes on. A test sets it, and resets the count, before each run.</summary>
    public static TimeSpan FirstAttempt { get; private set; }

    public static void Reset(TimeSpan firstAttempt)
    {
        _attempts = 0;
        FirstAttempt = firstAttempt;
    }

    [Test("Outlives its timeout once")]
    [Timeout(50)]
    [Retry(1)]
    public async Task OutlivesItsTimeoutOnce()
    {
        var attempt = Interlocked.Increment(ref _attempts);
        Journal.Add($"attempt-{attempt}-start");
        if (attempt == 1)
        {
            await Task.Delay(FirstAttempt);
        }

        Journal.Add($"attempt-{attempt}-end");
    }
}

[TestSuite("Abandoned before an exclusive class")]
public class AbandonedBeforeExclusiveFixture
{
    [Test("Outlives its timeout")]
    [Timeout(50)]
    public async Task OutlivesItsTimeout()
    {
        await Task.Delay(400);
        Journal.Add("abandoned-end");
    }
}

[TestSuite("Exclusive")]
[NonParallelizable]
public class ExclusiveFixture
{
    [BeforeSuite]
    public static void BeforeSuite() => Journal.Add("exclusive-before-suite");

    [Test("A outlives its timeout")]
    [Timeout(50)]
    public async Task First()
    {
        await Task.Delay(400);
        Journal.Add("exclusive-first-end");
    }

    [Test("B runs alone")]
    public void Second() => Journal.Add("exclusive-second");
}

[TestSuite("Broken suite teardown")]
public class BrokenSuiteTeardownFixture
{
    [AfterSuite]
    public static void AfterSuite() => throw new InvalidOperationException("the environment was not cleaned up");

    [Test("Body")]
    public void Body()
    {
    }
}
