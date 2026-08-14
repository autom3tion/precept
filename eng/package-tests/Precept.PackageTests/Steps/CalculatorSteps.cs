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

    /// <summary>
    /// Proves the packaged runtime plugin registers Precept's <c>ITraceListener</c>. Without it
    /// Reqnroll writes each step straight to the process console, where it belongs to no test: a
    /// passing scenario's steps then reach no TRX, no test explorer and no reporter, and parallel
    /// scenarios interleave their steps into one another.
    /// </summary>
    [Then("the steps that ran are recorded on the test")]
    public void ThenTheStepsAreRecorded()
    {
        var messages = PreceptTestContext.Current?.Messages ?? [];

        if (!messages.Any(m => m.Contains("When I add 2 and 3", StringComparison.Ordinal)))
        {
            throw new PreceptAssertionException(
                "Expected the scenario's own steps in the test's log. " +
                $"Got: {(messages.Count == 0 ? "nothing at all" : string.Join(" | ", messages))}");
        }
    }
}
