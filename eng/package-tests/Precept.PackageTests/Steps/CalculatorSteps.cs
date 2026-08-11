using Reqnroll;
using Precept;

namespace Precept.PackageTests.Steps;

/// <summary>
/// Bindings for <c>Gherkin.feature</c>. Their presence proves the Reqnroll runtime plugin from the
/// Precept.Reqnroll package is loaded — Reqnroll finds it by the *.ReqnrollPlugin.dll convention in
/// the output folder, which only happens if the package laid it down correctly.
/// </summary>
[Binding]
public class CalculatorSteps
{
    private int _result;

    [Given("a calculator")]
    public void GivenACalculator() => _result = 0;

    [When("I add {int} and {int}")]
    public void WhenIAdd(int left, int right) => _result = left + right;

    [Then("the result is {int}")]
    public void ThenTheResultIs(int expected)
    {
        if (_result != expected)
        {
            throw new PreceptAssertionException($"Expected {expected}, got {_result}.");
        }
    }
}
