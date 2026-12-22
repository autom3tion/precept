# Assertions

How the assertion engine is put together, what a new assertion gets from it, and how one that is not awaited is reported.

`Assert.That(x)` returns a `Subject<T>`; assertions are extension methods on it that hand an `Expectation<T>` to `AssertionRunner`. Everything cross-cutting lives in the runner — `.Not`, `.Within`, `.Because`, polling for `Assert.Eventually`, and collection into an `Assert.MultipleAsync` scope — so a new assertion is one method and gets all of it. An expectation built with `Expectation.For` has negation applied for it; one built with the `Expectation<T>` constructor sees `AssertionContext.IsNegated` and handles it, which is how `Precept.Web` pushes `.Not` and the timeout into Playwright's `Expect()` instead of retrying on top of it. The engine only polls a subject created by `Eventually`, never a fixed value.

`ToPassAsync` retries a block, and does it inside its own expectation, as a web assertion does, so the runner still evaluates it once. Each attempt runs with the surrounding `AssertionScope` suspended. In an `Assert.MultipleAsync` a failing assertion is recorded instead of thrown, so without that the first attempt would look like a pass. `Assert.Eventually` does not do this: its function is meant to read a value, not to assert.

## An assertion nobody awaits is reported by an analyzer

The price of the awaited shape is that a forgotten `await` makes a test that always passes. The compiler warns (CS4014) in an `async` method only, so in a `void` test the build said nothing. `UnawaitedAssertionAnalyzer` in `src/Precept.Analyzers` reports it everywhere as `PRECEPT001`.

- **It looks at one place, the expression statement**, because that is the only place a value is thrown away; the body of a `void` lambda or expression-bodied method is one too. Awaited, returned, assigned or passed on, the assertion is an operand of something else, so none of those needs a rule. It does not follow a task into a variable. `_ =` is left alone as the way to say it on purpose.
- **An assertion is recognised by its shape, not its name**: it returns a task and is called on a `Subject<T>`, or is a method of `Assert`. A new assertion in a module or a suite is covered without touching the analyzer, as long as its first parameter is a `Subject<T>`. A C# 14 extension block has no such parameter; there the subject is the instance.
- **It is a warning.** Upgrading to a minor release is promised to be a version bump and a test run, and an error would break that.
- **It ships inside `Precept.Core`**, under `analyzers/dotnet/cs`, because that is the package with the assertions and every other one depends on it. Two things keep it reaching a consumer: `Directory.Build.targets` lets analyzers through on every packed reference to Core, and `eng/verify-packages.sh` builds a project that references the runner alone and has the mistake in it.
- **`Microsoft.CodeAnalysis.CSharp` stays at the version of the first .NET 10 SDK.** An older compiler does not load an analyzer built against a newer one, and says so only in a warning.
- Analyzers do not flow across a `ProjectReference`, so the sample names `Precept.Analyzers` itself. The framework's own tests do not, because they assert with `Check`.
