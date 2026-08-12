using System.Net;
using Reqnroll;
using Precept.Api;

namespace Precept.Sample.Tests.Steps;

/// <summary>Step definitions for <c>Users.feature</c>, driving the Precept.Api module.</summary>
[Binding]
public class ApiSteps
{
    private readonly ScenarioContext _scenario;

    public ApiSteps(ScenarioContext scenario) => _scenario = scenario;

    private ApiResponse Response =>
        _scenario.TryGetValue<ApiResponse>("response", out var response)
            ? response
            : throw new PreceptAssertionException("No request has been sent yet in this scenario.");

    [When("I GET {string}")]
    public async Task WhenIGet(string path) => _scenario.Set(await Rest.Get(path).SendAsync(), "response");

    [When("I POST to {string}")]
    public async Task WhenIPost(string path) =>
        _scenario.Set(await Rest.Post(path).WithJsonBody(new { sku = "ABC", quantity = 2 }).SendAsync(), "response");

    [Then("the response status should be {int}")]
    public Task ThenTheStatusShouldBe(int expected) => Assert.That(Response).ToHaveStatusAsync((HttpStatusCode)expected);

    [Then("the response field {string} should be {string}")]
    public Task ThenTheFieldShouldBe(string path, string expected) =>
        Assert.That(Response).ToHaveJsonValueAsync(path, expected);
}
