using System.Net;
using Precept.Api;
using Reqnroll;

namespace Precept.Sample.Tests.Steps;

/// <summary>Step definitions for <c>TestData.feature</c>, driving the Precept.TestData module.</summary>
[Binding]
public class TestDataSteps
{
    /// <summary>
    /// The id of the client the previous scenario created, so the scenario after it can prove that
    /// the factory's cleanup really ran. Scenarios in one feature run sequentially, in file order.
    /// </summary>
    private static string? _lastCreatedClientId;

    private readonly ScenarioContext _scenario;

    public TestDataSteps(ScenarioContext scenario) => _scenario = scenario;

    [When("I read the {string} user from test data")]
    public void WhenIReadTheUser(string key) => _scenario.Set(TestData.Get<TestUser>(key), "user");

    [Then("the username should be {string}")]
    public void ThenTheUsernameShouldBe(string expected)
    {
        var actual = _scenario.Get<TestUser>("user").Username;

        if (actual != expected)
        {
            throw new PreceptAssertionException($"Expected the username '{expected}' but the data gave '{actual}'.");
        }
    }

    [When("I read the {string} client from test data")]
    public void WhenIReadTheClient(string key) => _scenario.Set(TestData.Get<Client>(key), "client");

    [Then("the client email should end with {string}")]
    public void ThenTheEmailShouldEndWith(string suffix)
    {
        var email = _scenario.Get<Client>("client").Email;

        if (!email.EndsWith(suffix, StringComparison.Ordinal))
        {
            throw new PreceptAssertionException($"Expected an email ending in '{suffix}' but got '{email}'.");
        }
    }

    [Then("reading the same client again gives the same email")]
    public void ThenReadingAgainIsStable()
    {
        var again = TestData.Get<Client>("new").Email;

        if (again != _scenario.Get<Client>("client").Email)
        {
            throw new PreceptAssertionException(
                $"The same item gave two different emails inside one scenario: '{_scenario.Get<Client>("client").Email}' then '{again}'.");
        }
    }

    [Then("asking for another client gives a different email")]
    public void ThenANewOneIsDifferent()
    {
        var another = TestData.New<Client>("new").Email;

        if (another == _scenario.Get<Client>("client").Email)
        {
            throw new PreceptAssertionException($"New<Client>() returned the same email again: '{another}'.");
        }
    }

    [When("I read the {string} vehicle from test data")]
    public void WhenIReadTheVehicle(string key) => _scenario.Set(TestData.Get<Vehicle>(key), "vehicle");

    [Then("the plate should look like {string}")]
    public void ThenThePlateShouldLookLike(string shape)
    {
        var plate = _scenario.Get<Vehicle>("vehicle").Plate;
        var matches = plate.Length == shape.Length &&
                      plate.Zip(shape).All(pair => pair.Second == '#' ? char.IsAsciiDigit(pair.First) : pair.First == pair.Second);

        if (!matches)
        {
            throw new PreceptAssertionException($"Expected a plate shaped like '{shape}' but got '{plate}'.");
        }
    }

    [Then("the vehicle should have been registered in the past")]
    public void ThenRegisteredInThePast()
    {
        var registered = _scenario.Get<Vehicle>("vehicle").RegisteredOn;

        if (registered >= DateOnly.FromDateTime(DateTime.UtcNow))
        {
            throw new PreceptAssertionException($"Expected a date in the past but the data gave {registered:yyyy-MM-dd}.");
        }
    }

    [When("I create a client through the API")]
    public async Task WhenICreateAClient()
    {
        var client = await TestData.CreateAsync<Client>("new");

        _scenario.Set(client, "client");
        _lastCreatedClientId = client.Id;
    }

    [Then("the client should exist in the API")]
    public async Task ThenTheClientShouldExist()
    {
        var client = _scenario.Get<Client>("client");

        (await Rest.Get($"/clients/{client.Id}").SendAsync())
            .ShouldHaveStatus(HttpStatusCode.OK)
            .ShouldHaveJsonValue("email", client.Email);
    }

    [Then("the client created earlier should no longer exist")]
    public async Task ThenTheEarlierClientIsGone()
    {
        // Skipped rather than failed when this scenario runs on its own, since there is then nothing
        // for the previous one to have cleaned up.
        var id = _lastCreatedClientId
            ?? throw new PreceptIgnoreException("No earlier scenario created a client in this run.");

        (await Rest.Get($"/clients/{id}").SendAsync()).ShouldHaveStatus(HttpStatusCode.NotFound);
    }

    [When("I lease a driver from the pool")]
    public async Task WhenILeaseADriver() =>
        _scenario.Set((await TestData.LeaseAsync<TestUser>("drivers")).Value, "driver");

    [Then("the driver should be one of the two in the pool")]
    public void ThenTheDriverIsFromThePool()
    {
        var driver = _scenario.Get<TestUser>("driver").Username;
        var pool = TestData.All<TestUser>("drivers").Select(d => d.Username).ToArray();

        if (!pool.Contains(driver, StringComparer.Ordinal))
        {
            throw new PreceptAssertionException(
                $"Leased '{driver}', which is not in the pool ({string.Join(", ", pool)}).");
        }
    }
}
