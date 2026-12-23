namespace Precept.Tests;

/// <summary>
/// Covers the API module without an endpoint to call: how a request resolves the URI it is sent to,
/// what the shared client is built with, what a completed exchange makes of a body, and what the
/// module writes into the test log and into a failing assertion.
/// </summary>
/// <remarks>
/// Nothing here opens a socket. The request is driven through a fake <see cref="HttpMessageHandler"/>,
/// which is the seam that matters: URI resolution and payload logging happen on the way out and are
/// otherwise only visible in a report written after a real call. The response type is built directly
/// from a canned exchange, because everything it does — path navigation, JSON errors, header
/// lookup — is a function of what came back and none of it needs the call that produced it.
/// </remarks>
[TestSuite("API")]
[TestCategory("unit")]
public class ApiTests
{
    private const string BaseUrl = "https://api.test/v1/";

    // ---------------------------------------------------------------------------------------
    // Where a request is sent
    // ---------------------------------------------------------------------------------------

    [Test("A relative path resolves under the base address's own path")]
    public async Task RelativePathResolvesUnderTheBasePath()
    {
        var endpoint = await SendAsync(HttpMethod.Get, "orders");

        Check.Equal("https://api.test/v1/orders", endpoint.Last.Uri.AbsoluteUri, "the base path is kept, not replaced");
    }

    [Test("A rooted path resolves under the base path too, rather than replacing it")]
    public async Task RootedPathKeepsTheBasePath()
    {
        // Two failures in one: a leading slash normally replaces the base address's path, and on
        // Unix "/orders" also parses as an absolute file:// URI. Either one sends the request
        // somewhere the suite never configured.
        var endpoint = await SendAsync(HttpMethod.Get, "/orders/42");

        Check.Equal("https://api.test/v1/orders/42", endpoint.Last.Uri.AbsoluteUri, "the leading slash is trimmed");
        Check.Equal("https", endpoint.Last.Uri.Scheme, "and it is not a file:// URI");
    }

    [Test("An absolute HTTP URL is sent as written")]
    public async Task AbsoluteUrlWinsOverTheBaseAddress()
    {
        var endpoint = await SendAsync(HttpMethod.Get, "https://status.test/health");

        Check.Equal("https://status.test/health", endpoint.Last.Uri.AbsoluteUri, "a call outside the base address");
    }

    [Test("A relative path with no base address says which setting is missing")]
    public async Task NoBaseAddressIsAnActionableFailure()
    {
        var failure = await Check.ThrowsAsync<InvalidOperationException>(
            () => RequestFor(HttpMethod.Get, "orders", new FakeEndpoint(), baseUrl: null).SendAsync(),
            "a relative path can go nowhere without a base address");

        Check.Contains("Api.BaseUrl", failure.Message, "the message names the setting to set");
        Check.Contains("orders", failure.Message, "and the path that could not be resolved");
    }

    [Test("Query parameters are appended in order and URL-encoded")]
    public async Task QueryParametersAreEncoded()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Get, "orders", endpoint)
            .WithQuery("q", "blue widget")
            .WithQuery("filter", "size=large&colour=blue")
            .SendAsync();

        Check.Equal(
            "https://api.test/v1/orders?q=blue%20widget&filter=size%3Dlarge%26colour%3Dblue",
            endpoint.Last.Uri.AbsoluteUri,
            "a value carrying & or = is encoded rather than becoming more parameters");

        // AbsoluteUri, not ToString: the latter unescapes %20 back to a space for display, so a
        // test written against it asserts nothing about what is actually sent.
        Check.Contains("blue%20widget", endpoint.Last.Uri.PathAndQuery, "and the encoding survives onto the wire");
    }

    [Test("Query parameters join a path that already carries one")]
    public async Task QueryJoinsAnExistingQueryString()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Get, "orders?page=2", endpoint).WithQuery("size", "50").SendAsync();

        Check.Equal("https://api.test/v1/orders?page=2&size=50", endpoint.Last.Uri.AbsoluteUri, "joined with &, not a second ?");
    }

    [Test("The method the request was started with is the method sent")]
    [TestCase("GET")]
    [TestCase("POST")]
    [TestCase("PUT")]
    [TestCase("PATCH")]
    [TestCase("DELETE")]
    public async Task MethodIsCarried(string method)
    {
        var endpoint = await SendAsync(HttpMethod.Parse(method), "orders");

        Check.Equal(method, endpoint.Last.Method.Method, "the verb reaches the wire");
    }

    // ---------------------------------------------------------------------------------------
    // What is sent with it
    // ---------------------------------------------------------------------------------------

    [Test("A bearer token becomes an Authorization header")]
    public async Task BearerTokenIsAnAuthorizationHeader()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Get, "orders", endpoint).WithBearerToken("abc.def").SendAsync();

        Check.Equal("Bearer abc.def", endpoint.Last.Headers["Authorization"], "the scheme is added for the caller");
    }

    [Test("Setting a header twice replaces it, whatever the casing")]
    public async Task HeadersAreReplacedNotAppended()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Get, "orders", endpoint)
            .WithHeader("X-Tenant", "acme")
            .WithHeader("x-tenant", "globex")
            .SendAsync();

        Check.Equal("globex", endpoint.Last.Headers["X-Tenant"], "the last value wins");
        Check.Equal(1, endpoint.Last.Headers.Count(h => h.Key.Equals("X-Tenant", StringComparison.OrdinalIgnoreCase)), "sent once");
    }

    [Test("A JSON body is serialized with web conventions and typed as JSON")]
    public async Task JsonBodyIsSerializedForTheWeb()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Post, "orders", endpoint)
            .WithJsonBody(new { CustomerName = "acme", Quantity = 2 })
            .SendAsync();

        Check.Equal("""{"customerName":"acme","quantity":2}""", endpoint.Last.Body, "camel-cased, the way most APIs read it");
        Check.Contains("application/json", endpoint.Last.ContentType, "and declared as JSON");
    }

    [Test("A verbatim body is sent as given, under the content type asked for")]
    public async Task VerbatimBodyIsUntouched()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Post, "orders", endpoint)
            .WithBody("<order sku=\"ABC\" />", "application/xml")
            .SendAsync();

        Check.Equal("<order sku=\"ABC\" />", endpoint.Last.Body, "no serializer ran over it");
        Check.Contains("application/xml", endpoint.Last.ContentType, "the declared type");
    }

    [Test("A form body is URL-encoded")]
    public async Task FormBodyIsUrlEncoded()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Post, "token", endpoint)
            .WithFormBody([new("grant_type", "client_credentials"), new("scope", "orders read")])
            .SendAsync();

        Check.Equal("grant_type=client_credentials&scope=orders+read", endpoint.Last.Body, "encoded as a form");
        Check.Contains("application/x-www-form-urlencoded", endpoint.Last.ContentType, "the form content type");
    }

    [Test("A header the request cannot carry is put on the content instead")]
    public async Task ContentHeadersFallOntoTheContent()
    {
        // Content-Length and Content-Disposition are rejected by HttpRequestMessage.Headers. Without
        // the fallback they would be dropped silently and the call would go out without them.
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Post, "files", endpoint)
            .WithBody("data")
            .WithHeader("Content-Disposition", "attachment; filename=\"a.txt\"")
            .SendAsync();

        Check.Equal("attachment; filename=\"a.txt\"", endpoint.Last.Headers["Content-Disposition"], "it reached the wire");
        Check.Equal("data", endpoint.Last.Body, "and the body it belongs to is still the one that was set");
    }

    [Test("A Content-Type header replaces the one the body came with")]
    public async Task ContentTypeCanBeReplaced()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Patch, "orders/1", endpoint)
            .WithHeader("content-type", "application/merge-patch+json")
            .WithJsonBody(new { quantity = 3 })
            .SendAsync();

        Check.Equal("application/merge-patch+json", endpoint.Last.Headers["Content-Type"], "one value, the one the test asked for");
        Check.Equal("""{"quantity":3}""", endpoint.Last.Body, "over the same body");
    }

    [Test("A header no request can carry does not stop the call")]
    public async Task AResponseHeaderIsLeftOut()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Post, "orders", endpoint)
            .WithBody("data")
            .WithHeader("ETag", "\"1\"")
            .SendAsync();

        Check.Equal("data", endpoint.Last.Body, "the call went out");
    }

    [Test("A request with a body can be sent again")]
    public async Task ARequestCanBeSentAgain()
    {
        var endpoint = new FakeEndpoint();
        var json = RequestFor(HttpMethod.Post, "orders", endpoint).WithJsonBody(new { sku = "ABC" }).WithHeader("Content-Language", "en");
        var form = RequestFor(HttpMethod.Post, "token", endpoint).WithFormBody([new("scope", "orders")]);

        await json.SendAsync();
        await json.SendAsync();
        await form.SendAsync();
        await form.SendAsync();

        Check.Equal(
            """{"sku":"ABC"} {"sku":"ABC"} scope=orders scope=orders""",
            string.Join(' ', endpoint.Requests.Select(r => r.Body)),
            "each send carries the whole body, which is what polling a request needs");
        Check.Equal("en", endpoint.Requests[1].Headers["Content-Language"], "and its headers once");
    }

    // ---------------------------------------------------------------------------------------
    // The client the module shares
    // ---------------------------------------------------------------------------------------

    [Test("A base URL is given the trailing slash relative paths need")]
    [TestCase("https://api.test/v1", "https://api.test/v1/", DisplayName = "one is added")]
    [TestCase("https://api.test/v1/", "https://api.test/v1/", DisplayName = "one already there is kept")]
    [TestCase("https://api.test", "https://api.test/", DisplayName = "a bare host gets a root path")]
    public void BaseUrlIsNormalised(string configured, string expected)
    {
        using var factory = new ApiClientFactory(new PreceptApiSettings { BaseUrl = configured });

        Check.Equal(expected, factory.Client.BaseAddress!.ToString(), "so a relative path resolves under the base path");
    }

    [Test("No base URL leaves the client without one")]
    [TestCase(null!)]
    [TestCase("")]
    [TestCase("   ")]
    public void UnsetBaseUrlLeavesNoBaseAddress(string? configured)
    {
        using var factory = new ApiClientFactory(new PreceptApiSettings { BaseUrl = configured });

        Check.True(factory.Client.BaseAddress is null, "a suite calling absolute URLs needs no base address");
    }

    [Test("The configured timeout and default headers reach the client")]
    public void ClientCarriesTheSettings()
    {
        using var factory = new ApiClientFactory(new PreceptApiSettings
        {
            TimeoutMilliseconds = 45_000,
            DefaultHeaders = { ["X-Tenant"] = "acme" },
        });

        Check.Equal(TimeSpan.FromSeconds(45), factory.Client.Timeout, "the timeout every call inherits");
        Check.Equal("acme", string.Join(",", factory.Client.DefaultRequestHeaders.GetValues("X-Tenant")), "sent with every request");
        Check.True(ReferenceEquals(factory.Settings, factory.Settings), "and the settings stay reachable for the request builder");
    }

    [Test("The module binds its settings from the Api section")]
    public void SettingsBindFromTheApiSection()
    {
        var settings = PreceptSettings.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection([
                new KeyValuePair<string, string?>("Api:BaseUrl", "https://api.staging.test"),
                new KeyValuePair<string, string?>("Api:TimeoutMilliseconds", "45000"),
                new KeyValuePair<string, string?>("Api:LogPayloads", "false"),
                new KeyValuePair<string, string?>("Api:LogRequests", "false"),
            ])
            .Build());

        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddPreceptApi();

        using var provider = services.BuildServiceProvider();
        var api = provider.GetRequiredService<PreceptApiSettings>();

        Check.Equal("Api", PreceptSettings.SectionNameFor(typeof(PreceptApiSettings)), "the section keeps the name the docs give it");
        Check.Equal("https://api.staging.test", api.BaseUrl!, "bound");
        Check.Equal(45_000, api.TimeoutMilliseconds, "bound");
        Check.False(api.LogPayloads, "bound, and it defaults the other way");
        Check.False(api.LogRequests, "bound, and so does this");
        Check.True(provider.GetService<ApiClientFactory>() is not null, "and the shared client is registered");
    }

    [Test("A startup's overrides are applied after the section is bound")]
    public void ConfigureRunsAfterBinding()
    {
        var services = new ServiceCollection();
        services.AddPreceptApi(api => api.DefaultHeaders["Authorization"] = "Bearer from-vault");

        using var provider = services.BuildServiceProvider();

        Check.Equal(
            "Bearer from-vault",
            provider.GetRequiredService<PreceptApiSettings>().DefaultHeaders["Authorization"],
            "a token a project only learns at run time");
    }

    // ---------------------------------------------------------------------------------------
    // What came back
    // ---------------------------------------------------------------------------------------

    [Test("Success is any 2xx and nothing else")]
    [TestCase(200, true)]
    [TestCase(201, true)]
    [TestCase(204, true)]
    [TestCase(299, true)]
    [TestCase(199, false)]
    [TestCase(300, false)]
    [TestCase(404, false)]
    [TestCase(500, false)]
    public void SuccessIsTheTwoHundreds(int status, bool expected) =>
        Check.Equal(expected, ResponseWith(status: status).IsSuccess, $"{status}");

    [Test("A JSON path walks objects and array indexes")]
    public void JsonPathNavigates()
    {
        var response = ResponseWith(body: """
            {"data":{"customer":{"id":42,"email":"a@b.test"},"items":[{"sku":"ABC"},{"sku":"DEF"}]}}
            """);

        Check.Equal("42", response.JsonAt("data.customer.id")!.Value.GetRawText(), "a nested property");
        Check.Equal("a@b.test", response.JsonAt("data.customer.email")!.Value.GetString()!, "a nested string");
        Check.Equal("DEF", response.JsonAt("data.items.1.sku")!.Value.GetString()!, "an array index mid-path");
        Check.True(response.JsonAt("")!.Value.TryGetProperty("data", out _), "an empty path is the root");
    }

    [Test("A JSON path that leads nowhere is nothing, not an error")]
    public void MissingJsonPathIsNull()
    {
        var response = ResponseWith(body: """{"data":{"items":[{"sku":"ABC"}]},"total":3}""");

        Check.True(response.JsonAt("data.missing") is null, "a property that is not there");
        Check.True(response.JsonAt("data.items.7") is null, "an index past the end");
        Check.True(response.JsonAt("total.0") is null, "an index into something that is not an array");
        Check.True(response.JsonAt("total.amount") is null, "a property on something that is not an object");
    }

    [Test("A body that is not JSON fails the same way whichever way it is read")]
    public void InvalidJsonFailsTheSameWayEverywhere()
    {
        // JsonAt used to let System.Text.Json's own exception out, which says the input was not
        // JSON and nothing about which call produced it — the one thing needed to act on it.
        var response = ResponseWith(body: "<html>502 Bad Gateway</html>");

        foreach (var (read, how) in new (Func<object?> Read, string How)[]
        {
            (() => response.JsonAt("data.id"), "reading a path"),
            (() => response.Json<Order>(), "deserializing the whole body"),
        })
        {
            var failure = Check.Throws<PreceptAssertionException>(() => read(), how);

            Check.Contains("did not return valid JSON", failure.Message, $"{how}: the same sentence");
            Check.Contains("GET https://api.test/v1/orders", failure.Message, $"{how}: the request line");
            Check.Contains("502 Bad Gateway", failure.Message, $"{how}: and what came back");
            Check.True(failure.InnerException is System.Text.Json.JsonException, $"{how}: the parser's own error is kept underneath");
        }
    }

    [Test("An empty body reads as a failure naming the call, not as a parser error")]
    public void EmptyBodyFailsWithTheExchange()
    {
        // What a 204 looks like to a test that assumed there would be a document.
        var failure = Check.Throws<PreceptAssertionException>(
            () => ResponseWith(status: 204, body: string.Empty).JsonAt("id"),
            "there is nothing to navigate");

        Check.Contains("GET https://api.test/v1/orders did not return valid JSON", failure.Message, "the call that returned nothing");
    }

    [Test("An assertion over a body that is not JSON says so rather than reporting a missing field")]
    public async Task JsonAssertionsOverANonJsonBody()
    {
        var response = ResponseWith(status: 502, body: "<html>502 Bad Gateway</html>");

        var atPath = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).ToHaveJsonValueAsync("status", "Shipped"),
            "the gateway answered, the service did not");

        Check.Contains("did not return valid JSON", atPath.Message, "the real problem, not 'nothing there'");

        var narrowed = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).JsonAt("status").ToBeEqualAsync("Shipped"),
            "and the same through a narrowed subject");

        Check.Contains("did not return valid JSON", narrowed.Message, "the same failure either way");
    }

    [Test("A body that is not the JSON the test asked for fails with the body in hand")]
    public void InvalidJsonFailsWithTheExchange()
    {
        var response = ResponseWith(body: "<html>502 Bad Gateway</html>");

        var failure = Check.Throws<PreceptAssertionException>(
            () => response.Json<Order>(),
            "an HTML error page is not an Order");

        Check.Contains("GET https://api.test/v1/orders", failure.Message, "the request line, so the call is identifiable");
        Check.Contains("502 Bad Gateway", failure.Message, "and what actually came back");
        Check.Contains("Order", failure.Message, "and the type that was expected");
    }

    [Test("A JSON null where an object was expected is a failure, not a null reference later")]
    public void JsonNullFails()
    {
        var failure = Check.Throws<PreceptAssertionException>(
            () => ResponseWith(body: "null").Json<Order>(),
            "the deserializer returns null and the test would otherwise fail somewhere else");

        Check.Contains("JSON null", failure.Message, "the message says what it found");
    }

    [Test("A body that is the JSON asked for binds case-insensitively")]
    public void JsonBinds()
    {
        var order = ResponseWith(body: """{"Sku":"ABC","Quantity":2}""").Json<Order>();

        Check.Equal("ABC", order.Sku, "however the service cased it");
        Check.Equal(2, order.Quantity, "bound");
    }

    [Test("Headers are matched however they are cased")]
    public void HeadersAreCaseInsensitive()
    {
        var response = ResponseWith(headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = "application/json",
            ["X-Request-Id"] = "req-1",
        });

        Check.Equal("req-1", response.Headers["x-request-id"], "the casing a test writes need not match the wire");
    }

    [Test("Response and content headers arrive as one set")]
    public async Task ResponseAndContentHeadersAreMerged()
    {
        var endpoint = new FakeEndpoint
        {
            Decorate = message => message.Headers.TryAddWithoutValidation("X-Request-Id", "req-1"),
        };

        await RequestFor(HttpMethod.Get, "orders", endpoint).SendAsync();
        var response = await RequestFor(HttpMethod.Get, "orders", endpoint).SendAsync();

        Check.Equal("req-1", response.Headers["X-Request-Id"], "a response header");
        Check.Contains("application/json", response.Headers["Content-Type"], "and a content header, without the test knowing which is which");
    }

    // ---------------------------------------------------------------------------------------
    // What the test log gets
    // ---------------------------------------------------------------------------------------

    [Test("The exchange is logged into the running test, not the console")]
    public async Task ExchangeIsLoggedIntoTheTest()
    {
        var (context, scope) = EnterTest();
        using (scope)
        {
            await RequestFor(HttpMethod.Post, "orders", new FakeEndpoint { Body = """{"id":7}""" })
                .WithJsonBody(new { sku = "ABC" })
                .SendAsync();
        }

        var log = string.Join(Environment.NewLine, context.Messages);

        Check.Contains("POST https://api.test/v1/orders -> 200", log, "the request line and the status");
        Check.Contains("""request body: {"sku":"ABC"}""", log, "what was sent");
        Check.Contains("""response body: {"id":7}""", log, "and what came back");
    }

    [Test("Payload logging can be turned off without losing the request line")]
    public async Task PayloadsCanBeSuppressed()
    {
        var (context, scope) = EnterTest();
        using (scope)
        {
            await RequestFor(
                    HttpMethod.Post,
                    "orders",
                    new FakeEndpoint { Body = """{"token":"secret"}""" },
                    settings: new PreceptApiSettings { LogPayloads = false })
                .WithJsonBody(new { password = "hunter2" })
                .SendAsync();
        }

        var log = string.Join(Environment.NewLine, context.Messages);

        Check.Contains("POST https://api.test/v1/orders -> 200", log, "the call is still traceable");
        Check.False(log.Contains("hunter2", StringComparison.Ordinal), "but a credential in the body is not written down");
        Check.False(log.Contains("secret", StringComparison.Ordinal), "nor one in the answer");
    }

    [Test("Request logging can be turned off altogether")]
    public async Task RequestsCanBeSuppressed()
    {
        // LogPayloads only ever covered the bodies, so a suite that turned it off still had a line
        // per call it had no way to remove. This one removes the line, and the bodies with it even
        // where LogPayloads was left on: a body under no request line says nothing of which call.
        var (context, scope) = EnterTest();
        using (scope)
        {
            await RequestFor(
                    HttpMethod.Post,
                    "orders",
                    new FakeEndpoint { Body = """{"id":7}""" },
                    settings: new PreceptApiSettings { LogRequests = false })
                .WithJsonBody(new { sku = "ABC" })
                .SendAsync();
        }

        Check.Equal(0, context.Messages.Count, "nothing about the request reaches the test log");
    }

    [Test("Request and payload logging are on unless turned off")]
    public void LoggingDefaults()
    {
        var settings = new PreceptApiSettings();

        Check.True(settings.LogRequests, "a failing API test is read by the calls it made");
        Check.True(settings.LogPayloads, "and by what was sent and answered");
    }

    [Test("A body too large for a report is truncated and says so")]
    public async Task LongBodiesAreTruncated()
    {
        var (context, scope) = EnterTest();
        using (scope)
        {
            await RequestFor(HttpMethod.Get, "orders", new FakeEndpoint { Body = new string('x', 4_050) }).SendAsync();
        }

        var logged = context.Messages.Single(m => m.Contains("response body", StringComparison.Ordinal));

        Check.Contains("... (50 more characters)", logged, "the reader is told how much was cut");
        Check.True(logged.Length < 4_200, "and the report is not swamped by one response");
    }

    [Test("A call made where no test is running logs nowhere rather than failing")]
    public async Task NoContextIsNotAFailure()
    {
        var response = await OutsideAnyTestAsync(
            () => RequestFor(HttpMethod.Get, "orders", new FakeEndpoint()).SendAsync());

        Check.Equal(HttpStatusCode.OK, response.StatusCode, "a call from a global hook still works");
    }

    [Test("A request started where no test is running says so")]
    public async Task RestOutsideATestIsAnActionableFailure()
    {
        var failure = await OutsideAnyTestAsync(
            () => Check.Throws<InvalidOperationException>(() => Rest.Get("orders"), "no test to log into"));

        Check.Contains("No test is running", failure.Message, "the reason");
        Check.Contains("Precept.Api", failure.Message, "and which module said it");
    }

    [Test("A request started without the module registered says how to register it")]
    public void RestWithoutRegistrationNamesItsRegistration()
    {
        var context = new PreceptTestContext(
            "api-1", "an API test", "Precept.Tests.ApiTests", "Calls", [],
            new ServiceCollection().BuildServiceProvider(), CancellationToken.None);

        using (PreceptTestContext.Enter(context))
        {
            var failure = Check.Throws<InvalidOperationException>(
                () => Rest.Get("orders"),
                "AddPreceptApi was never called");

            Check.Contains("AddPreceptApi", failure.Message, "the call to add to IPreceptStartup");
        }
    }

    // ---------------------------------------------------------------------------------------
    // Assertions
    // ---------------------------------------------------------------------------------------

    [Test("A status assertion that holds is silent")]
    public async Task PassingStatusAssertions()
    {
        var response = ResponseWith(status: 201);

        await Assert.That(response).ToHaveStatusAsync(201);
        await Assert.That(response).ToHaveStatusAsync(HttpStatusCode.Created);
        await Assert.That(response).ToBeSuccessfulAsync();
        await Assert.That(response).Not.ToHaveStatusAsync(500);
    }

    [Test("A failing assertion carries the request and the body")]
    public async Task FailureCarriesTheExchange()
    {
        var response = ResponseWith(status: 500, body: """{"error":"nope"}""");

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).ToHaveStatusAsync(200),
            "500 is not 200");

        Check.Equal(
            "Expected response to have status 200 OK, but found 500 InternalServerError."
                + Environment.NewLine + "GET https://api.test/v1/orders"
                + Environment.NewLine + """Body: {"error":"nope"}""",
            failure.Message,
            "the first question about a bad response is what it said");
    }

    [Test("A negated assertion negates the sentence too")]
    public async Task NegationReachesTheMessage()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(ResponseWith(status: 200)).Not.ToBeSuccessfulAsync(),
            "a success where none was wanted");

        Check.Contains("not to be successful, but found 200 OK", failure.Message, "the message reads as the test does");
    }

    [Test("A JSON value assertion compares a string unquoted and anything else raw")]
    public async Task JsonValueAssertions()
    {
        var response = ResponseWith(body: """{"status":"Shipped","total":42,"paid":true}""");

        await Assert.That(response).ToHaveJsonValueAsync("status", "Shipped");
        await Assert.That(response).ToHaveJsonValueAsync("total", "42");
        await Assert.That(response).ToHaveJsonValueAsync("paid", "true");

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).ToHaveJsonValueAsync("status", "Delivered"),
            "the order has not been delivered");

        Check.Contains(
            "to have \"Delivered\" at 'status', but found \"Shipped\"",
            failure.Message,
            "both values, at the path");
    }

    [Test("A JSON path that is not there says so rather than comparing against nothing")]
    public async Task MissingJsonValueSaysNothingThere()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(ResponseWith(body: """{"status":"Shipped"}""")).ToHaveJsonValueAsync("tracking.id", "T1"),
            "the field is absent");

        Check.Contains("but found nothing there", failure.Message, "an absent field reads differently from a wrong one");
    }

    [Test("A header assertion reports what the response did carry")]
    public async Task HeaderAssertions()
    {
        var response = ResponseWith(headers: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Content-Type"] = "application/json",
            ["X-Request-Id"] = "req-1",
        });

        await Assert.That(response).ToHaveHeaderAsync("X-Request-Id");
        await Assert.That(response).ToHaveHeaderAsync("X-Request-Id", "req-1");

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).ToHaveHeaderAsync("X-Correlation-Id"),
            "the header is not there");

        Check.Contains("but found only Content-Type, X-Request-Id", failure.Message, "the names it did have, to spot a typo");
    }

    [Test("A body assertion looks inside the text")]
    public async Task BodyAssertions()
    {
        var response = ResponseWith(body: """{"tracking":"T-1234"}""");

        await Assert.That(response).ToContainAsync("tracking");
        await Assert.That(response).Not.ToContainAsync("error");

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).ToContainAsync("refund"),
            "the word is not in the body");

        Check.Contains("""to contain "refund", but found it did not""", failure.Message, "the body follows on the detail line");
    }

    [Test("A duration assertion measures the exchange")]
    public async Task DurationAssertions()
    {
        var response = ResponseWith(duration: TimeSpan.FromMilliseconds(1_500));

        await Assert.That(response).ToRespondWithinAsync(TimeSpan.FromSeconds(2));

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).ToRespondWithinAsync(TimeSpan.FromSeconds(1)),
            "it took longer than the budget");

        Check.Contains("to respond within 1000 ms, but found 1500 ms", failure.Message, "both numbers in the same unit");
    }

    [Test("Narrowing to a part of the response names that part in the failure")]
    public async Task NarrowedSubjectsAreNamed()
    {
        var response = ResponseWith(status: 404, body: """{"customer":{"email":"a@b.test"}}""");

        await Assert.That(response).Status().ToBeEqualAsync(HttpStatusCode.NotFound);
        await Assert.That(response).JsonAt("customer.email").ToEndWithAsync("@b.test");
        await Assert.That(response).Body().ToContainAsync("customer");
        await Assert.That(response).Duration().ToBeLessThanAsync(TimeSpan.FromMinutes(1));

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).JsonAt("customer.email").ToBeEqualAsync("c@d.test"),
            "a different address");

        Check.Contains("Expected response at 'customer.email' to be equal to", failure.Message, "the path is part of the subject's name");
    }

    [Test("A response body deserialized as a type carries the type into the subject's name")]
    public async Task JsonSubjectIsNamedByItsType()
    {
        var response = ResponseWith(body: """{"sku":"ABC","quantity":2}""");

        await Assert.That(response).Json<Order>().Not.ToBeNullAsync();

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).Json<Order>().Map(o => o.Quantity, "quantity").ToBeEqualAsync(3),
            "the order is for two");

        Check.Contains("Expected response as Order quantity to be equal to 3, but found 2", failure.Message, "the whole path reads as a sentence");
    }

    // ---------------------------------------------------------------------------------------
    // XML: a data contract out, a data contract or an XPath back
    // ---------------------------------------------------------------------------------------

    [Test("An XML body is written by its data contract and typed as XML")]
    public async Task XmlBodyIsWrittenByItsContract()
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(HttpMethod.Post, "orders", endpoint)
            .WithXmlBody(new XmlOrder { Sku = "ABC", Quantity = 2 })
            .SendAsync();

        Check.Contains("<order", endpoint.Last.Body, "the contract's root name");
        Check.Contains("xmlns=\"urn:precept:test\"", endpoint.Last.Body, "the contract's namespace, not the CLR default");
        Check.Contains("<sku>ABC</sku><quantity>2</quantity>", endpoint.Last.Body, "members in contract order, not alphabetical");
        Check.Contains("application/xml", endpoint.Last.ContentType, "and declared as XML");
    }

    [Test("The serializer's own settings pass through to an XML body")]
    public async Task XmlSerializerSettingsPassThrough()
    {
        var endpoint = new FakeEndpoint();
        var dictionary = new XmlDictionary();
        await RequestFor(HttpMethod.Post, "orders", endpoint)
            .WithXmlBody(new XmlOrder { Sku = "ABC" }, new DataContractSerializerSettings
            {
                RootName = dictionary.Add("purchase"),
                RootNamespace = dictionary.Add("urn:other"),
            })
            .SendAsync();

        Check.Contains("<purchase", endpoint.Last.Body, "the root the settings asked for");
        Check.Contains("xmlns=\"urn:other\"", endpoint.Last.Body, "in the namespace they asked for");
    }

    [Test("An XML request body reaches the test log like any other")]
    public async Task XmlBodyIsLogged()
    {
        var (context, scope) = EnterTest();
        using (scope)
        {
            await RequestFor(HttpMethod.Post, "orders", new FakeEndpoint())
                .WithXmlBody(new XmlOrder { Sku = "ABC", Quantity = 2 })
                .SendAsync();
        }

        var log = string.Join(Environment.NewLine, context.Messages);

        Check.Contains("request body: ", log, "the body is written down");
        Check.Contains("<sku>ABC</sku>", log, "as the XML that was sent");
    }

    [Test("An XML body is read by its data contract")]
    public void XmlBodyIsReadByItsContract()
    {
        var order = ResponseWith(body: OrderXml).Xml<XmlOrder>();

        Check.Equal("ABC", order.Sku, "an element");
        Check.Equal(2, order.Quantity, "a typed element");
    }

    [Test("A body that is not XML fails the same way whichever way it is read")]
    public void InvalidXmlFailsTheSameWayEverywhere()
    {
        var response = ResponseWith(body: """{"json":true}""", xmlNamespaces: TestNamespaces);

        foreach (var (read, how) in new (Func<object?> Read, string How)[]
        {
            (() => response.XmlAt("/t:order/t:sku"), "reading a path"),
            (() => response.Xml<XmlOrder>(), "deserializing the whole body"),
        })
        {
            var failure = Check.Throws<PreceptAssertionException>(() => read(), how);

            Check.Contains("did not return valid XML", failure.Message, $"{how}: the same sentence");
            Check.Contains("GET https://api.test/v1/orders", failure.Message, $"{how}: the request line");
            Check.Contains("""{"json":true}""", failure.Message, $"{how}: and what came back");
            Check.True(failure.InnerException is XmlException, $"{how}: the parser's own error is kept underneath");
        }
    }

    [Test("A body that is XML but not the contract asked for fails with the body in hand")]
    public void WrongXmlContractFailsWithTheBody()
    {
        var failure = Check.Throws<PreceptAssertionException>(
            () => ResponseWith(body: "<other xmlns=\"urn:precept:test\" />").Xml<XmlOrder>(),
            "the root is not the contract's");

        Check.Contains("did not return valid XML for XmlOrder", failure.Message, "the type that was asked for");
        Check.Contains("GET https://api.test/v1/orders", failure.Message, "the request line");
        Check.Contains("<other", failure.Message, "and what came back");
        Check.True(failure.InnerException is SerializationException, "the serializer's own error is kept underneath");
    }

    [Test("An XPath reads elements, attributes and what a function returns")]
    public void XPathNavigates()
    {
        var response = ResponseWith(body: OrderXml, xmlNamespaces: TestNamespaces);

        Check.Equal("ABC", response.XmlAt("/t:order/t:sku")!, "an element's text");
        Check.Equal("42", response.XmlAt("/t:order/@number")!, "an attribute");
        Check.Equal("DEF", response.XmlAt("/t:order/t:lines/t:line[2]/@sku")!, "an attribute of a positioned element");
        Check.Equal("2", response.XmlAt("count(/t:order/t:lines/t:line)")!, "a number, as text");
    }

    [Test("An XPath that leads nowhere is nothing, not an error")]
    public void MissingXPathIsNull()
    {
        var response = ResponseWith(body: OrderXml, xmlNamespaces: TestNamespaces);

        Check.True(response.XmlAt("/t:order/t:missing") is null, "an element that is not there");
        Check.True(response.XmlAt("/t:order/@missing") is null, "an attribute that is not there");
        // XPath has no default namespace, which is why the prefixes are configurable at all: a data
        // contract's XML is always namespaced, and an unprefixed path matches nothing in it.
        Check.True(response.XmlAt("/order/sku") is null, "an unprefixed path into a namespaced document");
    }

    [Test("An XPath with a prefix nothing declared says which setting declares them")]
    public void UndeclaredPrefixNamesTheSetting()
    {
        var failure = Check.Throws<PreceptAssertionException>(
            () => ResponseWith(body: OrderXml, xmlNamespaces: TestNamespaces).XmlAt("/x:order"),
            "no such prefix");

        Check.Contains("'x'", failure.Message, "the prefix");
        Check.Contains("Api:XmlNamespaces", failure.Message, "and where to declare it");
    }

    [Test("The namespace prefixes in the settings reach the response through the request")]
    public async Task NamespacesReachTheResponse()
    {
        var response = await RequestFor(
                HttpMethod.Get,
                "orders",
                new FakeEndpoint { Body = OrderXml },
                settings: new PreceptApiSettings { XmlNamespaces = { ["t"] = "urn:precept:test" } })
            .SendAsync();

        Check.Equal("ABC", response.XmlAt("/t:order/t:sku")!, "the prefix from the settings resolves");
    }

    [Test("The namespace prefixes bind from the Api section")]
    public void XmlNamespacesBindFromTheApiSection()
    {
        var settings = PreceptSettings.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection([new KeyValuePair<string, string?>("Api:XmlNamespaces:t", "urn:precept:test")])
            .Build());

        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddPreceptApi();

        using var provider = services.BuildServiceProvider();

        Check.Equal("urn:precept:test", provider.GetRequiredService<PreceptApiSettings>().XmlNamespaces["t"], "bound");
    }

    [Test("An XML value assertion compares what an XPath selects, as text")]
    public async Task XmlValueAssertions()
    {
        var response = ResponseWith(body: OrderXml, xmlNamespaces: TestNamespaces);

        await Assert.That(response).ToHaveXmlValueAsync("/t:order/t:sku", "ABC");
        await Assert.That(response).ToHaveXmlValueAsync("/t:order/@number", "42");
        await Assert.That(response).ToHaveXmlValueAsync("count(/t:order/t:lines/t:line)", "2");

        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).ToHaveXmlValueAsync("/t:order/t:sku", "DEF"),
            "a different sku");

        Check.Contains(
            "to have \"DEF\" at '/t:order/t:sku', but found \"ABC\"",
            failure.Message,
            "both values, at the path");
    }

    [Test("An XPath that is not there says so rather than comparing against nothing")]
    public async Task MissingXmlValueSaysNothingThere()
    {
        var failure = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(ResponseWith(body: OrderXml, xmlNamespaces: TestNamespaces)).ToHaveXmlValueAsync("/t:order/t:tracking", "T1"),
            "the element is absent");

        Check.Contains("but found nothing there", failure.Message, "an absent element reads differently from a wrong one");
    }

    [Test("Narrowing to an XPath or a data contract names it in the failure")]
    public async Task XmlSubjectsAreNamed()
    {
        var response = ResponseWith(body: OrderXml, xmlNamespaces: TestNamespaces);

        await Assert.That(response).XmlAt("/t:order/t:sku").ToStartWithAsync("A");
        await Assert.That(response).Xml<XmlOrder>().Not.ToBeNullAsync();

        var atPath = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).XmlAt("/t:order/t:sku").ToBeEqualAsync("DEF"),
            "a different sku");
        var asType = await Check.ThrowsAsync<PreceptAssertionException>(
            () => Assert.That(response).Xml<XmlOrder>().Map(o => o.Quantity, "quantity").ToBeEqualAsync(3),
            "the order is for two");

        Check.Contains("Expected response at '/t:order/t:sku' to be equal to", atPath.Message, "the path is part of the subject's name");
        Check.Contains("Expected response as XmlOrder quantity to be equal to 3, but found 2", asType.Message, "the whole path reads as a sentence");
    }

    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Runs <paramref name="work"/> where no test is running. This suite runs on Precept, so there
    /// is always an ambient context on this thread — suppressing the flow is what puts a call where
    /// a global hook or a stray background thread would make it, which is the case the module's
    /// "no test is running" failures are written for.
    /// </summary>
    /// <remarks>
    /// The task is started inside the suppression and awaited outside it: an <c>await</c> inside
    /// resumes on another thread, and <see cref="AsyncFlowControl"/> can only be undone on the one
    /// that created it.
    /// </remarks>
    private static Task<T> OutsideAnyTestAsync<T>(Func<Task<T>> work)
    {
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(work);
        }
    }

    private static Task<T> OutsideAnyTestAsync<T>(Func<T> work)
    {
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(work);
        }
    }

    private sealed class Order
    {
        public string Sku { get; set; } = string.Empty;

        public int Quantity { get; set; }
    }

    /// <summary>
    /// A contract with its own namespace and an explicit member order — the two things a data
    /// contract has to say for its XML to match a service's schema rather than the serializer's
    /// defaults, and therefore the two things a test of the XML path has to show being honoured.
    /// </summary>
    [DataContract(Name = "order", Namespace = "urn:precept:test")]
    private sealed class XmlOrder
    {
        [DataMember(Name = "sku", Order = 1)]
        public string Sku { get; set; } = string.Empty;

        [DataMember(Name = "quantity", Order = 2)]
        public int Quantity { get; set; }
    }

    /// <summary>An order as the service would answer it: the contract's elements plus what the contract does not model.</summary>
    private const string OrderXml =
        """<order xmlns="urn:precept:test" number="42"><sku>ABC</sku><quantity>2</quantity><lines><line sku="ABC" /><line sku="DEF" /></lines></order>""";

    private static readonly Dictionary<string, string> TestNamespaces = new() { ["t"] = "urn:precept:test" };

    private static ApiRequest RequestFor(
        HttpMethod method,
        string path,
        FakeEndpoint endpoint,
        PreceptApiSettings? settings = null,
        string? baseUrl = BaseUrl)
    {
        var client = new HttpClient(endpoint) { BaseAddress = baseUrl is null ? null : new Uri(baseUrl) };

        return new ApiRequest(client, settings ?? new PreceptApiSettings(), method, path);
    }

    private static async Task<FakeEndpoint> SendAsync(HttpMethod method, string path)
    {
        var endpoint = new FakeEndpoint();
        await RequestFor(method, path, endpoint).SendAsync();
        return endpoint;
    }

    /// <summary>A completed exchange, built without the call that would have produced it.</summary>
    private static ApiResponse ResponseWith(
        int status = 200,
        string body = "{}",
        IReadOnlyDictionary<string, string>? headers = null,
        TimeSpan? duration = null,
        IReadOnlyDictionary<string, string>? xmlNamespaces = null)
    {
        var namespaces = new XmlNamespaceManager(new NameTable());
        foreach (var (prefix, uri) in xmlNamespaces ?? new Dictionary<string, string>())
        {
            namespaces.AddNamespace(prefix, uri);
        }

        return new(
            (HttpStatusCode)status,
            body,
            headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            duration ?? TimeSpan.FromMilliseconds(12),
            new Uri("https://api.test/v1/orders"),
            HttpMethod.Get,
            namespaces);
    }

    /// <summary>Enters an ambient test context the way the runner does, so the module can log into it.</summary>
    private static (PreceptTestContext Context, IDisposable Scope) EnterTest()
    {
        var context = new PreceptTestContext(
            "api-1",
            "an API test",
            "Precept.Tests.ApiTests",
            "Calls",
            [],
            new ServiceCollection().BuildServiceProvider(),
            CancellationToken.None);

        return (context, PreceptTestContext.Enter(context));
    }

    /// <summary>
    /// Stands in for the service under test. The exchange is recorded as plain values rather than as
    /// the message itself, because <see cref="ApiRequest.SendAsync"/> disposes the message — and with
    /// it the content — before a test gets to look.
    /// </summary>
    private sealed class FakeEndpoint : HttpMessageHandler
    {
        public List<Exchange> Requests { get; } = [];

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        public string Body { get; init; } = "{}";

        /// <summary>Response-level headers to add, for the ones a reader cannot tell from content headers.</summary>
        public Action<HttpResponseMessage>? Decorate { get; init; }

        public Exchange Last => Requests[^1];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var headers = request.Headers
                .Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
                .ToDictionary(h => h.Key, h => string.Join(", ", h.Value), StringComparer.OrdinalIgnoreCase);

            Requests.Add(new Exchange(
                request.Method,
                request.RequestUri!,
                request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Content?.Headers.ContentType?.ToString() ?? string.Empty,
                headers));

            var response = new HttpResponseMessage(Status)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json"),
            };

            Decorate?.Invoke(response);
            return response;
        }
    }

    private sealed record Exchange(
        HttpMethod Method,
        Uri Uri,
        string Body,
        string ContentType,
        IReadOnlyDictionary<string, string> Headers);
}
