# Assertions

How the assertion engine is put together, what a new assertion gets from it, and how one that is not awaited is reported.

## The shape of it

```mermaid
flowchart TD
    that["<b>Assert.That(x)</b><br/>a fixed value"]
    eventually["<b>Assert.Eventually(…)</b><br/>a value read again"]
    subject["<b>Subject&lt;T&gt;</b><br/>.Not .Within .Because"]
    method["<b>ToBeSomethingAsync</b><br/>an extension method"]
    runner["<b>AssertionRunner</b><br/>evaluates, polls, words it"]
    scope[("<b>AssertionScope</b>")]
    thrown["<b>PreceptAssertionException</b>"]

    that --> subject
    eventually --> subject
    subject --> method
    method -->|"Expectation&lt;T&gt;"| runner
    runner -->|"failed"| thrown
    runner -->|"failed, in MultipleAsync"| scope
    scope -->|"when the block ends"| thrown
```

The engine is in `src/Precept.Core/Assertions`. A module's assertions are in the module, and the analyzer is in `src/Precept.Analyzers`.

Three rules to keep:

1. **An assertion is one extension method on `Subject<T>`** that hands over an `Expectation<T>`. Anything every assertion needs belongs in the engine.
2. **Only one thing retries.** The runner polls, or the expectation waits on its own, never both.
3. **An assertion's first parameter is a `Subject<T>` and it returns a task.** That is how the analyzer knows it.

## Writing an assertion

Everything cross-cutting comes with the engine, so a new assertion gets all of this for free:

| The test writes | What handles it |
| --- | --- |
| `.Not` | `Expectation.For` applies it. An expectation built with the constructor handles it itself. |
| `.Within` | The runner, for a subject that polls. An expectation that waits on its own reads the timeout from `AssertionContext`. |
| `.Because` | The runner adds it to the failure message |
| `Assert.Eventually` | The runner reads the value again until the expectation holds |
| `Assert.MultipleAsync` | The runner records the failure in the `AssertionScope` instead of throwing |

There are two ways to build the expectation:

- **`Expectation.For`** takes a predicate. Use it unless there is a reason not to.
- **The `Expectation<T>` constructor** is for a check with its own idea of negation or waiting. It sees `AssertionContext.IsNegated` and handles it. This is how `Precept.Web` pushes `.Not` and the timeout into Playwright's `Expect()` instead of retrying on top of it.

## Who retries

| | Reads again | Evaluated by the runner |
| --- | --- | --- |
| `Assert.That(x)` | Never: a fixed value does not change by being looked at | Once |
| `Assert.Eventually(…)` | The runner | Until it holds or time runs out |
| A web assertion | Playwright, inside the expectation | Once |
| `ToPassAsync` | The expectation runs the whole block again | Once |

**Each `ToPassAsync` attempt runs with the surrounding `AssertionScope` suspended.** In an `Assert.MultipleAsync` a failing assertion is recorded instead of thrown, so without that the first attempt would look like a pass. `Assert.Eventually` does not do this: its function is meant to read a value, not to assert.

**Both retry a cancellation that is not the test's own.** `HttpClient` reports a timeout as a `TaskCanceledException`, so the filter asks whether the test's token was cancelled, not what type was thrown.

## An assertion nobody awaits

The price of the awaited shape is that a forgotten `await` makes a test that always passes. The compiler warns (CS4014) in an `async` method only, so in a `void` test the build said nothing. `UnawaitedAssertionAnalyzer` reports it everywhere, as `PRECEPT001`.

### What it reports

- **It looks at one place, the expression statement**, because that is the only place a value is thrown away. The body of a `void` lambda or expression-bodied method is one too.
- **Awaited, returned, assigned or passed on needs no rule**, because there the assertion is an operand of something else. It does not follow a task into a variable. `_ =` is left alone as the way to say it on purpose.
- **An assertion is recognised by its shape, not its name.** It returns a task and is called on a `Subject<T>`, or is a method of `Assert`. So a new assertion in a module or a suite is covered without touching the analyzer.
- **A C# 14 extension block has no subject parameter.** There the subject is the instance, and the analyzer looks at that too.
- **It is a warning.** Upgrading to a minor release is promised to be a version bump and a test run, and an error would break that.

### How it reaches a consumer

- **It ships inside `Precept.Core`**, under `analyzers/dotnet/cs`. That is the package with the assertions, and every other one depends on it.
- **`Directory.Build.targets` lets analyzers through** on every packed reference to Core. The condition on `PrivateAssets` matches the project filename so other references keep their own settings. `eng/verify-packages.sh` checks this by building a project that references the runner alone and has the mistake in it.
- **`Microsoft.CodeAnalysis.CSharp` stays at the version of the first .NET 10 SDK.** An older compiler does not load an analyzer built against a newer one, and says so only in a warning.
- **Analyzers do not flow across a `ProjectReference`**, so the sample names `Precept.Analyzers` itself. The framework's own tests do not, because they assert with `Check`.
