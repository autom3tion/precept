using Reqnroll;

namespace Precept.Sample.Tests.Steps;

/// <summary>
/// Step definitions for <c>Calculator.feature</c>. Reqnroll binds these by regular expression;
/// <see cref="ScenarioContext"/> keeps per-scenario state isolated between parallel scenarios.
/// </summary>
[Binding]
public class CalculatorSteps
{
    private readonly ScenarioContext _scenario;
    private readonly List<int> _operands = [];

    public CalculatorSteps(ScenarioContext scenario) => _scenario = scenario;

    [Given("a clean calculator")]
    public void GivenACleanCalculator()
    {
        _operands.Clear();
        _scenario.Set(0, "result");
    }

    [Given("I have entered {int} into the calculator")]
    public void GivenIHaveEntered(int number) => _operands.Add(number);

    [When("I press add")]
    public void WhenIPressAdd()
    {
        var total = _operands.Sum();
        _scenario.Set(total, "result");

        // Anything logged here lands in the Precept test log and is shown when the test fails.
        PreceptTestContext.Current?.Log($"add({string.Join(" + ", _operands)}) = {total}");
    }

    [Then("the result should be {int} on the screen")]
    public void ThenTheResultShouldBe(int expected)
    {
        var actual = _scenario.Get<int>("result");
        if (actual != expected)
        {
            throw new PreceptAssertionException($"Expected the screen to show {expected} but it showed {actual}.");
        }
    }
}
