# The runner

How a run is put together: where services are built, which tests are chosen, how they are scheduled, how one test runs, and where a test says it was written.

## The shape of it

```mermaid
flowchart TD
    application["<b>PreceptTestApplication</b><br/>settings and services"]
    discover["<b>PreceptTestDiscoverer</b><br/>minus the Filter section"]
    listed["<b>A discovery request</b><br/>lists the tests"]
    select["<b>A run request</b><br/>runs the tests"]
    hooks["<b>PreceptRunHooks</b><br/>BeforeRunAsync"]
    schedule["<b>PreceptTestSchedule</b><br/>classes, in parallel"]
    executor["<b>PreceptTestExecutor</b><br/>one test, all its attempts"]
    platform["<b>Microsoft.Testing.Platform</b>"]
    observers["<b>PreceptRunObservers</b><br/>reporters, feed, record"]

    application --> discover
    discover --> listed
    discover --> select
    select --> hooks
    hooks --> schedule
    schedule --> executor
    executor -->|"result"| platform
    executor -->|"result"| observers
```

`PreceptTestFramework` holds this together: the platform's contract, the choice of tests and the course of one run.

| Class | What it does |
| --- | --- |
| `PreceptTestNodeFactory` | Makes the nodes the platform is sent |
| `PreceptRunOutput` | Writes the lines about the run |
| `PreceptRunObservers` | Holds what follows a run: the reporters, the feed and the record |

Three rules hold the design together:

1. **An exception must not leave `ExecuteRequestAsync`.** The platform treats one as a crash: exit 134, no TRX, no session close.
2. **Every selected test gets a verdict**, even when its setup failed or the run was out of time.
3. **Only the framework publishes.** The platform takes nodes and output only from the extension it registered, so whatever is published names `PreceptTestFramework` as its producer, never one of the classes above.

**What fails a run without failing a test** goes through `FailRun`: a failed or hung `[AfterSuite]`, `AfterRunAsync`, an unknown id. It is kept until `CloseTestSessionAsync`, which returns it as a failed session. That gives exit code 10, and leaves the verdicts and the TRX as they are. It is written to the error stream too, because `dotnet test` shows that and not the session's message.

`FrameworkRunTests` pins the order of a run's events.

For a dashboard connecting partway through a run, `DashboardFeed` and `DashboardSnapshot` preserve the order of the initial rows and live events. See [the dashboard feed](dashboard.md#the-feed-on-the-runs-side).

## HTML and TRX reports

`Precept.TestPlatform` references both MTP writers so their `buildTransitive` props register them in
the consumer's generated entry point. Registering them again in `AddPrecept` would duplicate those
hooks. HTML reads the ordinary test nodes, including `StandardOutputProperty` for Gherkin steps.
Only TRX needs the extra properties gated by `PreceptTrxReportCapability`.

## Services and the project's startup

**`AddPrecept` does not build settings or services at registration time.** It does so inside `RegisterTestFramework`'s factory (`PreceptTestApplication.cs`), because `--precept-environment` decides which `precept.{env}.json` overlay is loaded, and the command line has not been parsed at registration.

| Step | When | Why |
| --- | --- | --- |
| `BeforeRunAsync` | On the first run request that selected a test, through `PreceptRunHooks`, next to where the reporting pipeline is built | Not at session creation: the platform opens a session for a discovery request too, on `--list-tests` and every test explorer refresh |
| `AfterRunAsync` | When the session closes, and only if `BeforeRunAsync` ran | A session that only discovered tests owes no teardown |
| The root provider is disposed | In `CloseTestSessionAsync`, after `AfterRunAsync` | The project's teardown may still use it |

**A `BeforeRunAsync` that throws fails every selected test** with its exception, the way a broken `[BeforeSuite]` fails its class. An ignored test is the exception to both: it never needed the setup, so it stays skipped. It must not propagate, by the first rule above.

`PreceptRunHooks` keeps the failure and gives it to every later run request in the session, without calling the hook again. An IDE gets a new framework per request, but the platform's hot reload sends several requests to one, and the second would otherwise run its tests against an environment that was never prepared.

**`PreceptTestApplication.RunAsync` is not `async`, and must stay that way.** A project with a `Main` of its own need not name its assembly: `Assembly.GetCallingAssembly()` finds it, one frame up the stack. Inside an `async` method that frame belongs to the runtime, and the run found no tests and no startup. So the public method takes the assembly and hands over to a private `async` one, and is marked `NoInlining` so that the frame is there in Release too. A caller whose `Main` is `async` is fine, because its state machine is compiled into its own assembly. `CustomMainTests` runs such an app.

## Discovery of asynchronous methods

`PreceptTestDiscoverer.EnsureRunnable` checks both tests and hooks. Reflection reports `void` for
both synchronous and `async void` methods. The compiler's `AsyncStateMachineAttribute` distinguishes
the latter. Discovery rejects them because the executor could otherwise report a pass at the first
incomplete await and miss a later exception.

`MethodsOf` adds the private methods of base classes, which `Type.GetMethods` leaves out whatever flags it is given. A private hook in a base class was skipped once with nothing to say so. A class that has such a hook beside its own is refused since 1.0, where 0.16 ran the one and ignored the other. This is on purpose: ignoring one again would hide setup that was asked for. `upgrading.md` tells consumers.

MTP can still send a request after session creation reports a discovery error. The framework
completes that request without repeating discovery, which would let the exception escape the host.

## Two filters

Both use the same expression language, `TestFilterExpression` in Core, but at different stages:

| Filter | Applied in | Effect |
| --- | --- | --- |
| The `Filter` section of `precept.json` | `PreceptTestFramework.Discover()` | The tests are absent. They are never published as nodes, a stale explorer tree cannot bring them back by uid, and their `[BeforeSuite]` and `[AfterSuite]` hooks do not run. |
| `--precept-filter`, and MTP's own filter | Each request | Selects among what discovery kept |

### Ids in a file

`--precept-tests-file` is read and written by `TestIdsFile` in Core, which the dashboard uses too. A uid holds its row's values, so it can hold a line break. The uid itself stays as it is, because history and test explorers match on it. The file takes a JSON string instead, and `Write` uses one only where it must, since a runner from before 1.0 reads plain lines.

An id that no discovered test has fails the run. Those tests were asked for by name, and leaving one out in silence let a failing suite turn green.

## Scheduling

`PreceptTestSchedule` owns it, kept out of `PreceptTestFramework` so the rules are testable without platform types.

- **Tests are grouped by declaring class.** `ParallelScope` says whether a unit is a class (the default, its tests run in sequence) or a single test.
- **`MaxParallelism` bounds the units in flight.**
- **A class whose selected tests are all ignored runs neither of its hooks.** An ignored suite is often one whose environment is down, and its setup would fail there.
- **Anything `[NonParallelizable]` runs afterwards, alone.** One such test takes its whole class with it, so the class's hooks still run once. Before each such class and each of its tests the schedule waits for [abandoned bodies](#when-a-limit-fires).

The default scope matters more than it looks. Reqnroll emits one class per `.feature`, so a two-feature suite has two units however high the limit. That is why the runner reports the effective width at startup.

## One test: attempts and retries

**The code counts attempts, not reruns.** `[Retry(n)]` and `DefaultRetries` count reruns, and 0 means none. The discoverer turns them into `PreceptTestCase.MaxAttempts` by adding the one run every test makes. The executor, the banner and `PreceptTestReport.Attempts` all speak in attempts, because a report of how many times a test ran should not need arithmetic to read.

**A rerun waits for an abandoned attempt**, up to 5 seconds, and is given up when that attempt goes on. Two attempts at once can create the same order twice. The wait comes after the cleanup, which is what ends most abandoned bodies.

Each attempt gets its own DI scope, context and artifact folder. The folder's name always ends in a hash of the uid: `a/b` and `a_b` have one name once the separator is replaced, and `x` and `X` are one folder on macOS and Windows. `PreceptTestExecutor` merges the last two at the end:

| Each attempt gets its own | What the result carries |
| --- | --- |
| `PreceptTestContext`, with its log | Every attempt's log, under `[Attempt n of m]` headers. Without that only the last one's messages reach the result, and a scenario that failed twice and passed on the third reported one clean green run. |
| `ArtifactDirectory`: a rerun's is `attempt-n` under the test's own, because every module writes the same file names each time | Every attempt's files, labelled by attempt |

### The verdict

**During an attempt the verdict lives on `PreceptTestContext`** (`Outcome`, `Failure`) and nowhere else. What runs after the body can read it or make it worse, in this order:

1. The after hook
2. The verifications
3. Disposal, where a module decides what to keep. `Precept.Web` reads the verdict for the failure screenshot and the trace.

`PreceptTestExecutor` once kept a local copy as well. A failing `[AfterTest]` reached the result but not the context, so the browser threw its diagnostics away.

**A cleanup that throws is logged and does not change the verdict.** One cut off by the run's end does, see [below](#when-a-limit-fires). Disposal goes in this order: the resources registered on the context, the test class, the attempt's DI scope. Each catches its own exceptions. The scope goes after `DiscardEmptyArtifactDirectory`, which resolves the directory from it. The scope was an `await using` once, which disposes after the last handler in `RunAttemptAsync`. One scoped service that threw from `Dispose` ended the run with exit 134.

**`PreceptTestExecutor.RunAsync` returns a result and does not throw when the run ends**, a retry delay included. The test keeps the failure of the attempt it was waiting to repeat. An exception would leave `ExecuteRequestAsync`.

## Time limits

**The default limit is on the run, not the test.**

| Setting | Default | How it is enforced |
| --- | --- | --- |
| `RunTimeoutMinutes` | 720 (12 hours) | A `PreceptRunDeadline`, whose token every test runs under |
| `DefaultTimeoutMilliseconds` | 0, no limit | The test's own token |

A 30-second default per test shipped in the templates once. It was harmless while the timeout only cancelled a token nobody read. The day the body was raced against it, every long browser scenario was cut off and its browser disposed under it.

### When a limit fires

- **The body is raced against the token**, not only cancelled (`WithinTimeoutAsync`). A Reqnroll step never sees the token, so cancellation alone left a hung step holding the run open until the agent killed it.
- **A body whose `[BeforeTest]` outlasted the limit never starts.** The two run as one piece of work, so an abandoned hook that finished later was once followed by the body, after the cleanup and the published verdict. The token is checked between them.
- **The abandoned body runs on until disposal fails it.** The after hook, verifications and disposal still run, so a failure's diagnostics are captured.
- **`AbandonedBodies` remembers it until it ends**, for a rerun and for `[NonParallelizable]` tests, which wait up to 5 seconds. A body that goes on is named once and not waited for again. Otherwise one hung body would cost 5 seconds for every test after it.
- **When the run's limit fires**, tests in flight fail with the reason. The schedule stops starting class hooks, but still passes every remaining test to the executor, so each is published as not run. The request completes normally.
- **A class reads the token once it holds its slot**, not before it queues for one. Under `Test` scope the run can end during that wait, and a `[BeforeSuite]` checked too early set up a class whose tests never ran. `[AfterSuite]` follows whether setup started, not the token, so a class that was set up is always torn down.
- **Lifecycle hooks are raced too** (`RunSetupHookAsync`, `RunTeardownHookAsync`), for the same reason as the body. `[BeforeSuite]` is abandoned at once. That is not a setup failure: its tests go to the executor, which reports them as not run. `[AfterTest]` and `[AfterSuite]` run under `PreceptRunDeadline.TeardownToken`, cancelled 30 seconds after the run ended, because cleaning up is what is still wanted then.
- **Verifications and disposal run under it too** (`WithinTeardownAsync`): the registered resources, the test class and the DI scope. They were awaited directly once, and a browser that did not close held the run open past every limit. Each resource is raced on its own, so one that hangs leaves the others their turn. One that is cut off fails its test, as `[AfterTest]` does.
- **All teardown hooks share that one token.** Each had 30 seconds of its own once, and a hanging `[AfterTest]` followed by a hanging `[AfterSuite]` held the run for a minute. A hook reached after the token is cancelled is started and not waited for.
- **A `[BeforeSuite]` still waiting for a thread when the run ends never starts**, and its class gets no `[AfterSuite]`. Started late, it could run after its own teardown.
- **An abandoned `[AfterTest]` fails a skipped or inconclusive test too.** One that throws only fails a test that passed.
- **A class without a hook never goes through the thread pool for it.** The trip gave up its place at the gate, and under `Test` scope the next class's setup ran before its tests.
- **`BeforeRunAsync` and `AfterRunAsync` are not covered.** The first belongs to the session and is awaited by every later request, and the second runs after the deadline is disposed, as does the disposal of the root provider.
- **No limit of any kind is enforced while `Debugger.IsAttached`**, because the clock keeps running at a breakpoint. The executor takes it as a `Func<bool>` so the rule is testable.

## Source location

Two sources say where a test was written, and the first wins:

1. `[TestSource(file, line)]`, in the namespace `Precept.Generated`, emitted by the Reqnroll generator. This is what makes "Go to test" land in the `.feature` file rather than the code-behind.
2. `PreceptSourceLocator`, which reads the portable PDB and follows async and iterator state machines.
