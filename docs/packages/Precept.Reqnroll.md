# Precept.Reqnroll

Runs [Reqnroll](https://reqnroll.net) feature files on the Precept test runner. Carries both the
generator plugin that turns `.feature` files into Precept test classes and the runtime plugin that
maps pending and ignored steps onto Precept outcomes — nothing else is needed for Gherkin.

```bash
dotnet add package Precept.Reqnroll
```

A feature file, and the bindings that make it run. The outline below produces two tests, one per row
of its `Examples:` table:

```gherkin
Feature: Calculator

@smoke
Scenario Outline: Adding two numbers
	Given I have entered <left> into the calculator
	And I have entered <right> into the calculator
	When I press add
	Then the result should be <total> on the screen

	Examples:
		| left | right | total |
		| 1    | 2     | 3     |
		| -5   | 5     | 0     |
```

```csharp
[Binding]
public class CalculatorSteps
{
    private readonly List<int> _operands = [];
    private int _result;

    [Given("I have entered {int} into the calculator")]
    public void GivenIHaveEntered(int number) => _operands.Add(number);

    [When("I press add")]
    public void WhenIPressAdd() => _result = _operands.Sum();

    [Then("the result should be {int} on the screen")]
    public Task ThenTheResultShouldBe(int expected) =>
        Assert.That(_result, "the screen").ToBeEqualAsync(expected);
}
```

Step definitions are ordinary Reqnroll `[Binding]` classes, and everything Reqnroll supports — data
tables, `ScenarioContext`, constructor injection, hooks — works unchanged. Reqnroll builds one
instance per scenario, which is why the fields above hold a scenario's own state safely while
scenarios run in parallel. The assertions are Precept's.

With [Precept.TestData](Precept.TestData.md) registered and `"Reqnroll": { "ExpandTestDataTokens": true }`
in `precept.json`, a step argument may carry a test data token —
`When I create the brand "Autotest_{{unique}}"` — and arrives at the step definition expanded, the
same value in every step of that scenario; see
[test data from Gherkin](https://autom3tion.github.io/precept-docs/test-data.html#from-gherkin).

`.feature` files compile on their own once this package is referenced; there is no code-behind to
check in. "Go to test" from a test explorer lands in the `.feature` file rather than the generated
code, because the generator emits the source location of the scenario itself.

Reqnroll is configured from the `Reqnroll` section of `precept.json` — the trace settings, the
outcome of a missing step, row tests, the non-parallelizable tags and the rest — so there is no
`reqnroll.json` to keep. See
[configuring Reqnroll](https://autom3tion.github.io/precept-docs/writing-tests.html#configuring-reqnroll).

Worth knowing: the generator emits **one class per feature file**, and Precept's default unit of
parallelism is a class — so a suite of two feature files puts at most two units in flight however
high `MaxParallelism` is. Set `"ParallelScope": "Test"` to schedule scenarios individually.

---

Part of **[Precept](https://autom3tion.github.io/precept-docs/)**, a .NET 10 test automation framework.
Full documentation: [writing tests in Gherkin](https://autom3tion.github.io/precept-docs/writing-tests.html#gherkin) ·
[test explorer navigation](https://autom3tion.github.io/precept-docs/writing-tests.html#test-explorer-navigation) ·
[execution model](https://autom3tion.github.io/precept-docs/execution-model.html#execution-model) ·
[test data from Gherkin](https://autom3tion.github.io/precept-docs/test-data.html#from-gherkin)
