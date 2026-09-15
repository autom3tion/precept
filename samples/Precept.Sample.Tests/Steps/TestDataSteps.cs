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
    public Task ThenTheUsernameShouldBe(string expected) =>
        Assert.That(_scenario.Get<TestUser>("user").Username, "the username").ToBeEqualAsync(expected);

    [When("I read the {string} client from test data")]
    public void WhenIReadTheClient(string key) => _scenario.Set(TestData.Get<Client>(key), "client");

    [Then("the client email should end with {string}")]
    public Task ThenTheEmailShouldEndWith(string suffix) =>
        Assert.That(_scenario.Get<Client>("client").Email, "the client email").ToEndWithAsync(suffix);

    [Then("reading the same client again gives the same email")]
    public Task ThenReadingAgainIsStable() =>
        Assert.That(TestData.Get<Client>("new").Email, "the email read again")
            .Because("Get returns the same item for the whole scenario")
            .ToBeEqualAsync(_scenario.Get<Client>("client").Email);

    [Then("asking for another client gives a different email")]
    public Task ThenANewOneIsDifferent() =>
        Assert.That(TestData.New<Client>("new").Email, "the email from New<Client>()")
            .Not.ToBeEqualAsync(_scenario.Get<Client>("client").Email);

    [When("I read the {string} vehicle from test data")]
    public void WhenIReadTheVehicle(string key) => _scenario.Set(TestData.Get<Vehicle>(key), "vehicle");

    [Then("the plate should look like {string}")]
    public Task ThenThePlateShouldLookLike(string shape) =>
        // An assertion no library ships: a predicate and a description are enough for a message
        // that reads like the built-in ones.
        Assert.That(_scenario.Get<Vehicle>("vehicle").Plate, "the plate").ToSatisfyAsync(
            plate => plate?.Length == shape.Length && plate.Zip(shape).All(
                pair => pair.Second == '#' ? char.IsAsciiDigit(pair.First) : pair.First == pair.Second),
            $"look like '{shape}'");

    [Then("the vehicle should have been registered in the past")]
    public Task ThenRegisteredInThePast() =>
        Assert.That(_scenario.Get<Vehicle>("vehicle").RegisteredOn, "the registration date")
            .ToBeLessThanAsync(DateOnly.FromDateTime(DateTime.UtcNow));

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

        var response = await Rest.Get($"/clients/{client.Id}").SendAsync();

        await Assert.That(response).ToHaveStatusAsync(HttpStatusCode.OK);
        await Assert.That(response).ToHaveJsonValueAsync("email", client.Email);
    }

    [Then("the client created earlier should no longer exist")]
    public async Task ThenTheEarlierClientIsGone()
    {
        // Skipped rather than failed when this scenario runs on its own, since there is then nothing
        // for the previous one to have cleaned up.
        var id = _lastCreatedClientId
            ?? throw new PreceptIgnoreException("No earlier scenario created a client in this run.");

        await Assert.That(await Rest.Get($"/clients/{id}").SendAsync()).ToHaveStatusAsync(HttpStatusCode.NotFound);
    }

    [When("I lease a driver from the pool")]
    public async Task WhenILeaseADriver() =>
        _scenario.Set((await TestData.LeaseAsync<TestUser>("drivers")).Value, "driver");

    [Then("the driver should be one of the two in the pool")]
    public Task ThenTheDriverIsFromThePool() =>
        Assert.That(_scenario.Get<TestUser>("driver").Username, "the leased driver")
            .ToBeOneOfAsync(TestData.All<TestUser>("drivers").Select(driver => driver.Username).ToArray());

    // The brand arrives as written in the feature file, {{unique}} and all: a step resolves what it
    // wants resolved, and nothing between the feature file and the step definition rewrites an
    // argument on its behalf.
    [When("I note the brand {string}")]
    public void WhenINoteTheBrand(string brand) => _scenario.Set(TestData.Resolve(brand), "brand");

    [Then("the noted brand should start with {string} and carry a generated suffix")]
    public Task ThenTheBrandWasGenerated(string prefix) =>
        Assert.That(_scenario.Get<string>("brand"), "the noted brand").ToSatisfyAsync(
            brand => brand is not null
                && brand.StartsWith(prefix, StringComparison.Ordinal)
                && brand.Length > prefix.Length
                && !brand.Contains("{{", StringComparison.Ordinal),
            $"start with '{prefix}' and end in a generated suffix");

    [Then("the brand {string} should be the noted one")]
    public Task ThenTheBrandIsTheNotedOne(string brand) =>
        Assert.That(TestData.Resolve(brand), "the brand named in a later step")
            .Because("{{unique}} is the same value for the whole scenario")
            .ToBeEqualAsync(_scenario.Get<string>("brand"));

    [Then("these brands should all be the noted one:")]
    public async Task ThenTheTableBrandsAreTheNotedOne(DataTable brands)
    {
        foreach (var row in brands.Rows)
        {
            await Assert.That(TestData.Resolve(row["brand"]), "a brand from the table").ToBeEqualAsync(_scenario.Get<string>("brand"));
        }
    }
}
