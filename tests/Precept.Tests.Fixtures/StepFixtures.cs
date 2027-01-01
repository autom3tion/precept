using Reqnroll;

namespace Precept.Tests.Fixtures;

/// <summary>Step definitions for the MCP server to read. Nothing ever runs one.</summary>
[Binding]
[Explosive]
public class ShopSteps
{
    [Given("a clean basket")]
    [When("I empty the basket")]
    public void CleanBasket()
    {
    }

    [Given("I have {int} apples")]
    public async Task HaveApples(int count) => await Task.Delay(count);

    [When("I pick the {Colour} one")]
    public void PickColour(Colour colour)
    {
    }

    [When("I mark it {word}")]
    public void MarkIt(Colour colour)
    {
    }

    [When("I pay by (card|invoice)")]
    public void PayBy(string method)
    {
    }

    [Then("the basket holds")]
    public void BasketHolds(DataTable rows)
    {
    }

    [Then("the total is {money}")]
    public void TotalIs(Money total)
    {
    }

    [Then(@"the total is (.*) pounds")]
    public void TotalInPounds(decimal total)
    {
    }

    [Then("the (.*) is shown")]
    public void Shown(string what)
    {
    }

    [Then("the receipt is shown")]
    public void ReceiptShown()
    {
    }

    [StepArgumentTransformation(@"£(\d+)", Name = "money")]
    public static Money ToMoney(int amount) => new(amount);
}

/// <summary>The same sentence for two scopes, which only the scope tells apart.</summary>
[Binding]
public class ScopedSteps
{
    [When("I search"), Scope(Tag = "web")]
    public void SearchWeb()
    {
    }

    [When("I search"), Scope(Tag = "api")]
    public void SearchApi()
    {
    }
}

public enum Colour
{
    Red,
    Green,
}

public sealed record Money(int Amount);

/// <summary>Throws when it is created, which is how a test knows that reading steps creates nothing.</summary>
[AttributeUsage(AttributeTargets.All)]
public sealed class ExplosiveAttribute : Attribute
{
    public ExplosiveAttribute() => throw new InvalidOperationException("The project's code ran.");
}
