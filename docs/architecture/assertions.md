# Assertions

How the assertion engine is put together, and what a new assertion gets from it.

`Assert.That(x)` returns a `Subject<T>`; assertions are extension methods on it that hand an `Expectation<T>` to `AssertionRunner`. Everything cross-cutting lives in the runner — `.Not`, `.Within`, `.Because`, polling for `Assert.Eventually`, and collection into an `Assert.MultipleAsync` scope — so a new assertion is one method and gets all of it. An expectation built with `Expectation.For` has negation applied for it; one built with the `Expectation<T>` constructor sees `AssertionContext.IsNegated` and handles it, which is how `Precept.Web` pushes `.Not` and the timeout into Playwright's `Expect()` instead of retrying on top of it. The engine only polls a subject created by `Eventually`, never a fixed value.
