# Migrating to Precept

This page is for moving an existing .NET suite to Precept: from NUnit, xUnit or MSTest, from
SpecFlow, or from a set of Selenium or RestSharp helpers. Most of it is renaming. Three things need
thought: what may run in parallel, where the settings go, and proving that no test got lost.

If the suite already runs on Reqnroll or SpecFlow, your feature files and step definitions stay as
they are. Start with [SpecFlow and Reqnroll](#specflow-and-reqnroll).

## Before you start

List every test in the old suite and keep the list. `dotnet test --list-tests` on the old project
prints it. At the end, each line has to be accounted for: moved, merged into another test, or
dropped for a reason you wrote down.

## Set up the project first

Get an empty Precept project working before you move a single test.

1. Create it from a [template](project-templates.md), or by hand from the
   [project file](installing.md#a-complete-test-project).
2. Put the `test` section into the [`global.json`](installing.md#global.json) at the root of the
   repository.
3. Write a [startup class](startup.md) that calls the `AddPrecept…` method of every module the suite
   needs. A module's settings are read only when it is registered.
4. Check that this works:

```bash
dotnet run --project Checkout.Tests -- --list-tests
```

## Move one class at a time

Take one class or one feature, rename what the [tables below](#what-to-replace-with-what) name,
build, and run it. Keep the test names and categories, so you can match the new list against the old
one.

**Make every test `async Task`, and await every assertion.** An assertion that is not awaited cannot
fail the test, whatever the value is. The build warns about one as
[`PRECEPT001`](assertions.md#a-missing-await):

```csharp
[Test]
public void Total() => Assert.That(order.Total).ToBeEqualAsync(42m);              // always passes

[Test]
public async Task Total() => await Assert.That(order.Total).ToBeEqualAsync(42m);  // fails when it should
```

After moving a class, build it and fix every `PRECEPT001` before you trust a green run.

Replace waits as you go. `Thread.Sleep`, `Task.Delay`, polling loops and `WebDriverWait` become one
of two things:

```csharp
// A value that turns up later.
await Assert.Eventually(() => orders.CountAsync()).ToBeEqualAsync(3);

// Something on a page. The assertion waits by itself.
await Assert.That(page.GetByRole(AriaRole.Heading)).ToHaveTextAsync("Thank you");
```

See [waiting for something to become true](assertions.md#waiting-for-something-to-become-true).

## Decide what may run in parallel

Precept runs test classes in parallel by default, and the tests inside a class one after another.
A suite that has always run one test at a time may depend on it without anybody knowing: a shared
static field, one database row, one user account.

Put `[NonParallelizable]` on the classes that share something, and fix them when you can. Lowering
`MaxParallelism` for the whole suite hides the problem and slows down every other test. See the
[execution model](execution-model.md).

## Move the configuration

| From | To |
| --- | --- |
| `appsettings.json`, `app.config` | [`precept.json`](configuration.md). Module settings go in the module's section, and the rest in [a section of your own](configuration.md#your-own-settings). |
| `appsettings.Staging.json` | [`precept.staging.json`](environments.md). On Linux the environment's name has to match the file's, capitals included: `Staging` does not find `precept.staging.json`, and a missing overlay is not an error. |
| Environment variables in a `.runsettings` file | The same file, passed with [`--precept-variables`](environment-variables.md#variables-from-a-file) |
| Any other setting in a `.runsettings` file | `precept.json`. Nothing else in a `.runsettings` file applies to a Precept run. |
| Passwords, tokens and keys | [`PRECEPT_*` variables](environment-variables.md) |
| `Environment.GetEnvironmentVariable` in test data | [`{{env:NAME}}`](test-data.md#dynamic-values) |

## Check nothing was lost

Compare `--list-tests` on the new project with the list you kept. Then run the whole suite, and sort
each failure: is it the product, the environment, or the move? Finally, delete the files that no
longer do anything, such as `specflow.json`, so that nobody edits them expecting an effect.

## What to replace with what

### Assertions

The assertions of the old framework go too, whichever it was:

| NUnit, xUnit or MSTest | Precept |
| --- | --- |
| `Assert.That(x, Is.EqualTo(y))`, `Assert.Equal(y, x)`, `Assert.AreEqual(y, x)` | `await Assert.That(x).ToBeEqualAsync(y)`. The actual value comes first. |
| `Assert.That(x, Is.True)`, `Assert.True(x)`, `Assert.IsTrue(x)` | `await Assert.That(x).ToBeTrueAsync()` |
| `Assert.That(x, Is.Not.Null)`, `Assert.NotNull(x)`, `Assert.IsNotNull(x)` | `await Assert.That(x).Not.ToBeNullAsync()` |
| `Assert.That(list, Does.Contain(i))`, `Assert.Contains(i, list)` | `await Assert.That(list).ToContainAsync(i)` |
| `Assert.Throws<T>(…)`, `Assert.ThrowsAsync<T>(…)`, `Assert.ThrowsException<T>(…)` | `await Assert.That(() => …).ToThrowAsync<T>()`, which returns the exception |

[Assertions](assertions.md#what-ships) lists the rest. `ToBeEqualAsync` uses the type's own equality,
so two lists with the same items are not equal. Compare them with `ToSatisfyAsync`:

```csharp
await Assert.That(actual).ToSatisfyAsync(items => items.SequenceEqual(expected), "hold the expected items");
```

### NUnit

| NUnit | Precept |
| --- | --- |
| `[TestFixture]` | `[TestSuite]`. Required: a class without it is never searched for tests. |
| `[Test]`, `[TestCase(…)]` | The same names |
| `[TestCase(…, TestName = "…")]` | `[TestCase(…, DisplayName = "…")]` |
| `[TestCase(…, ExpectedResult = 3)]` | Pass the expected value as one more argument and assert on it |
| `[SetUp]`, `[TearDown]` | `[BeforeTest]`, `[AfterTest]` |
| `[OneTimeSetUp]`, `[OneTimeTearDown]` | `[BeforeSuite]`, `[AfterSuite]`, on **static** methods |
| `[Category("x")]` | `[TestCategory("x")]` |
| `[Ignore("…")]`, `[NonParallelizable]` | The same names |
| `[CancelAfter(ms)]`, `[Timeout(ms)]` | `[Timeout(ms)]` |
| `[Retry(3)]` | `[Retry(2)]`. NUnit counts every try, and Precept counts the reruns. |
| `Assert.Ignore()`, `Assert.Inconclusive()` | `throw new PreceptIgnoreException()`, `throw new PreceptInconclusiveException()` |
| `Assert.Multiple(…)` | `await Assert.MultipleAsync(async () => { … })` |
| `TestContext.WriteLine(…)` | `PreceptTestContext.Current!.Log(…)` |
| `TestContext.AddTestAttachment(path)` | `PreceptTestContext.Current!.AddArtifact(path)` |
| `[TestCaseSource]`, `[Values]` | No counterpart. Write a `[TestCase]` per row, or loop inside one test. |
| `[Order]` | No counterpart. Make each test set up what it needs. |

A class has at most one hook of each kind, and a hook in a base class counts. NUnit runs a base
class's `[SetUp]` and then the derived one; Precept refuses to start. Keep one `[BeforeTest]` method
and call the others from it. A hook takes no parameters.

NUnit uses one instance of a class for all of its tests. Precept creates a new one for each test, so
a field set by one test is not there in the next.

### xUnit

| xUnit | Precept |
| --- | --- |
| A class with `[Fact]` methods | The same class with `[TestSuite]`, and `[Test]` methods |
| `[Theory]` with `[InlineData(…)]` | `[TestCase(…)]` |
| `[MemberData]`, `[ClassData]` | No counterpart. Write a `[TestCase]` per row, or loop inside one test. |
| `[Fact(Skip = "…")]` | `[Test]` with `[Ignore("…")]` |
| `IAsyncLifetime` | `[BeforeTest]` and `[AfterTest]` |
| Constructor and `Dispose` | Still work. `[BeforeTest]` and `[AfterTest]` do the same and can be asynchronous. |
| `IClassFixture<T>` | A static `[BeforeSuite]` method, or a singleton registered in [startup](startup.md) |
| `ICollectionFixture<T>` | A singleton registered in startup |
| `[Trait("Category", "x")]` | `[TestCategory("x")]` |
| `ITestOutputHelper.WriteLine(…)` | `PreceptTestContext.Current!.Log(…)` |

A Precept test class needs a constructor without parameters. Get a registered service with
`PreceptTestContext.Current!.Services` instead of asking for it in the constructor. Step definitions
are different, and [take their services in the constructor](dependency-injection.md).

### MSTest

| MSTest | Precept |
| --- | --- |
| `[TestClass]`, `[TestMethod]` | `[TestSuite]`, `[Test]` |
| `[DataRow(…)]` | `[TestCase(…)]` |
| `[DynamicData]` | No counterpart. Write a `[TestCase]` per row, or loop inside one test. |
| `[TestInitialize]`, `[TestCleanup]` | `[BeforeTest]`, `[AfterTest]` |
| `[ClassInitialize]`, `[ClassCleanup]` | `[BeforeSuite]`, `[AfterSuite]`, static and without parameters |
| `[AssemblyInitialize]`, `[AssemblyCleanup]` | `BeforeRunAsync` and `AfterRunAsync` in [startup](startup.md) |
| `[TestCategory("x")]`, `[Ignore]` | The same names |
| `[DoNotParallelize]` | `[NonParallelizable]` |

A class has at most one hook of each kind, and a hook in a base class counts. Where a base class and
a derived one both had `[TestInitialize]`, keep one `[BeforeTest]` method and call the other from it.

### SpecFlow and Reqnroll

| From | To |
| --- | --- |
| `SpecFlow.NUnit`, `SpecFlow.xUnit`, `Reqnroll.NUnit` and similar packages | [`Precept.Reqnroll`](Precept.Reqnroll.md) |
| `using TechTalk.SpecFlow` | `using Reqnroll` |
| `specflow.json`, `reqnroll.json` | The [`Reqnroll` section](writing-tests.md#configuring-reqnroll) of `precept.json` |
| `[Binding]` classes, step definitions, `[BeforeScenario]` and other hooks | Unchanged |
| `*.feature.cs` files in source control | Delete them and ignore the pattern. The build writes them. |

### FluentAssertions

| FluentAssertions | Precept |
| --- | --- |
| `x.Should().Be(y)` | `await Assert.That(x).ToBeEqualAsync(y)` |
| `x.Should().NotBeNull()` | `await Assert.That(x).Not.ToBeNullAsync()` |
| `x.Should().BeTrue()` | `await Assert.That(x).ToBeTrueAsync()` |
| `list.Should().Contain(item)` | `await Assert.That(list).ToContainAsync(item)` |
| `list.Should().HaveCount(3)` | `await Assert.That(list).ToHaveCountAsync(3)` |
| `act.Should().Throw<T>()` | `await Assert.That(act).ToThrowAsync<T>()` |
| `.Be(y, "the code is 10% off")` | `.Because("the code is 10% off")` in front of the assertion |
| `using (new AssertionScope())` | `await Assert.MultipleAsync(async () => { … })` |
| `x.Should().BeEquivalentTo(y)` | No counterpart. Compare the fields that matter inside `Assert.MultipleAsync`. |

### Selenium

| Selenium | Precept |
| --- | --- |
| Creating a driver in a setup method | `await Browser.StartAsync()` in a `[BeforeTest]` method or a [tagged hook](dependency-injection.md#starting-a-browser) |
| `driver.Quit()` | Nothing. The browser closes with the test. |
| `IWebDriver` in page objects | [`IPageContext`](dependency-injection.md#page-objects), read as `context.Page` |
| `FindElement(By.CssSelector("…"))` | `context.Page.Locator("…")`, or better, `GetByRole` and `GetByLabel` |
| `WebDriverWait` | An [assertion on the locator](assertions.md#on-a-page), which waits |

### Playwright's own test packages

| `Microsoft.Playwright.NUnit`, `.MSTest`, `.Xunit` | Precept |
| --- | --- |
| The `PageTest` base class | A page object, or `await Browser.StartAsync()` in the test |
| `await Expect(locator).ToBeVisibleAsync()` | `await Assert.That(locator).ToBeVisibleAsync()` |
| `BrowserName` in `.runsettings` | `Web:Browser` in `precept.json` |
| `LaunchOptions` | `Web:Headless`, `Web:Channel`, `Web:Args` |
| `ActionTimeout`, `NavigationTimeout` | `Web:TimeoutMilliseconds`, `Web:NavigationTimeoutMilliseconds` |
| `ExpectTimeout` | `Web:AssertionTimeoutMilliseconds` |

### RestSharp and HttpClient

| From | Precept |
| --- | --- |
| Creating a client with a base address | `Api:BaseUrl` in `precept.json` |
| Building and sending a request | `await Rest.Get("/orders/1").SendAsync()`, `await Rest.Post("/orders").WithJsonBody(order).SendAsync()` |
| `JsonConvert.DeserializeObject<T>(response.Content)` | `response.Json<T>()` |
| Asserting on the status code | `await Assert.That(response).ToBeSuccessfulAsync()`, `.ToHaveStatusAsync(…)` |
| Asserting on one field | `await Assert.That(response).JsonAt("status").ToBeEqualAsync("created")` |
