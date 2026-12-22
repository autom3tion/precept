# Writing a reporter

Write a reporter of your own to send a run's results somewhere Precept does not, such as a file, a chat
tool or a dashboard only your team has. The reporters that ship use the same interface.
For those, see [Reporting](reporting.md).

`IPreceptReporter` has four events and a default implementation for each, so a reporter overrides
only what it needs:

```csharp
public sealed class SlowTestReporter : IPreceptReporter
{
    private readonly List<PreceptTestReport> _slow = [];

    public string Name => "SlowTests";

    public Task OnTestFinishedAsync(PreceptTestReport test, CancellationToken cancellationToken)
    {
        if (test.Duration > TimeSpan.FromSeconds(30))
        {
            _slow.Add(test);
        }

        return Task.CompletedTask;
    }

    public async Task OnRunFinishedAsync(PreceptRunSummary run, CancellationToken cancellationToken) =>
        await File.WriteAllLinesAsync("slow-tests.txt", _slow.Select(t => $"{t.Duration:mm\\:ss} {t.DisplayName}"), cancellationToken);
}
```

```csharp
services.AddPreceptReporter<SlowTestReporter>();
```

A reporter is resolved from the container, so it can take dependencies, including settings of its
own, bound from a subsection of `Reporting` by the overload that takes them:

```csharp
services.AddPreceptReporter<SlowTestReporter, SlowTestSettings>();   // binds Reporting:SlowTest
```

## What a reporter is given

`PreceptTestReport` describes one finished test: the verdict, the timings, the attempt count, the
categories, the lines the test logged, the files it captured and the exception itself. It names the
test in two ways:

| Member | What it holds |
| --- | --- |
| `ClassName`, `MethodName` | The code behind the test. |
| `SuiteName`, `DisplayName` | What the test is called. For a generated test these are the Gherkin feature and scenario titles, so a dashboard groups by "Checkout" rather than by `Acme.Tests.CheckoutFeature`. |
| `SuiteDescription` | The feature narrative, which is the lines under the `Feature:` heading, or `null` when there is none. It is dedented, so a destination that renders markdown does not read it as a code block. |

`SuiteName` falls back to `ClassName` for a class whose `[TestSuite]` was given no title.

`PreceptRunSummary` describes the whole run: the counts, the wall-clock duration, and up to
`MaxTrackedFailures` of the failures, so a summary does not have to collect them itself.

## Linking to what it opened

A reporter may open something with an address of its own, such as a launch, a test run or a dashboard
page. It can post that address to `PreceptRunLinks`, which is registered for every run and injectable
like any other dependency. That is how the Teams card carries a button to the ReportPortal launch
without either package knowing about the other. See
[linking a run's reports to each other](reporting.md#linking-a-runs-reports-to-each-other).

```csharp
public sealed class DashboardReporter(PreceptRunLinks links) : IPreceptReporter
{
    public string Name => "Dashboard";

    public async Task OnRunStartingAsync(PreceptRunStarting run, CancellationToken cancellationToken) =>
        links.Add("Dashboard", await OpenPageAsync(run, cancellationToken));
}
```

## When a reporter runs

Keep constructors and the `IsEnabled` and `CiOnly` getters simple. If any of them throws while
Precept selects reporters, the tests continue with reporting disabled for the entire run.
Check credentials in `OnRunStartingAsync` so a failure disables only your reporter.

Three more members shape when a reporter runs:

- Return `IsEnabled => false` when a reporter has nothing to do. It is then never given a queue.
- Return `CiOnly => true` when it belongs to a pipeline rather than to a machine. It is then left
  out of a developer's run before it is started. See [CI and local runs](reporting.md#ci-and-local-runs).
- Throw from `OnRunStartingAsync` when the reporter is switched on but has no endpoint or credential
  to talk to. Somebody is still watching the console then, and the run has already established that
  this reporter was meant to report from here.

A reporter is called one event at a time and in order, so it needs no locking of its own. What happens when it is
slow or throws is on [What reporting costs a run](reporting.md#what-reporting-costs-a-run).
