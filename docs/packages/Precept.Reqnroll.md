# Precept.Reqnroll

Runs [Reqnroll](https://reqnroll.net) feature files on the Precept test runner. Carries both the
generator plugin that turns `.feature` files into Precept test classes and the runtime plugin that
maps pending and ignored steps onto Precept outcomes — nothing else is needed for Gherkin.

```bash
dotnet add package Precept.Reqnroll
```

```gherkin
@smoke
Scenario Outline: Adding many pairs of numbers
	Given I have entered <left> into the calculator
	When I press add
	Then the result should be <total>
```

`.feature` files compile on their own once this package is referenced; there is no code-behind to
check in. "Go to test" from a test explorer lands in the `.feature` file rather than the generated
code, because the generator emits the source location of the scenario itself.

Worth knowing: the generator emits **one class per feature file**, and Precept's default unit of
parallelism is a class — so a suite of two feature files puts at most two units in flight however
high `MaxParallelism` is. Set `"ParallelScope": "Test"` to schedule scenarios individually.

---

Part of **[Precept](https://github.com/autom3tion/precept#readme)**, a .NET 10 test automation framework.
Full documentation: [writing tests in Gherkin](https://github.com/autom3tion/precept#gherkin) ·
[test explorer navigation](https://github.com/autom3tion/precept#test-explorer-navigation) ·
[execution model](https://github.com/autom3tion/precept#execution-model) ·
[test data from Gherkin](https://github.com/autom3tion/precept#from-gherkin)
