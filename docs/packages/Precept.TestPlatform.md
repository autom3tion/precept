# Precept.TestPlatform

Precept is a test framework built specifically for end-to-end testing on .NET. It runs on [Microsoft.Testing.Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro)
(MTP). This package is its test runner: it implements MTP's `ITestFramework`, so Precept controls
how tests are discovered, scheduled, retried and reported, while the platform runs them under
`dotnet test`, `dotnet run` and IDE test explorers, and writes HTML and TRX reports.

**A test project starts here.** This package brings in `Precept.Core`, makes the project an
executable and generates its entry point. There is no `Main` and no `OutputType` to write.

```bash
dotnet add package Precept.TestPlatform
```

```csharp
[TestSuite("Checkout")]
public class CheckoutTests
{
    [Test("A customer can check out")]
    [Retry(2, DelayMilliseconds = 200)]
    public async Task Checkout()
    {
        var response = await Rest.Post("/orders")
            .WithJsonBody(new { sku = "ABC", quantity = 2 })
            .SendAsync();

        await Assert.That(response).ToHaveStatusAsync(HttpStatusCode.Created);
    }
}
```

The first build writes a commented `precept.json` into the project. That file, its
`precept.{environment}.json` overlays and `PRECEPT_*` environment variables configure the run.

On the .NET 10 SDK, `dotnet test` has to be told to use Microsoft.Testing.Platform. Put this
`global.json` at the repository root. The SDK reads it from the directory you run `dotnet test` in
and upward, not from the project's directory:

```json
{
  "test": {
    "runner": "Microsoft.Testing.Platform"
  }
}
```

Without it `dotnet test` fails with *"Testing with VSTest target is no longer supported"*. Running
the test binary directly with `dotnet run -- --list-tests` works either way.

---

Part of **[Precept](https://autom3tion.github.io/precept-docs/)**, a .NET 10 test framework built on Microsoft.Testing.Platform.
Full documentation: [installing](https://autom3tion.github.io/precept-docs/installing.html#installing) ·
[writing tests](https://autom3tion.github.io/precept-docs/writing-tests.html#writing-tests) ·
[running a suite](https://autom3tion.github.io/precept-docs/running.html#running) ·
[execution model](https://autom3tion.github.io/precept-docs/execution-model.html#execution-model) ·
[filtering](https://autom3tion.github.io/precept-docs/filtering.html#filtering) ·
[configuration](https://autom3tion.github.io/precept-docs/configuration.html#configuration)
