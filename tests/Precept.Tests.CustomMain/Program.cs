using Microsoft.Extensions.DependencyInjection;
using Precept;
using Precept.TestPlatform;

// No testAssembly, because finding this one is what CustomMainTests checks. The await makes Main async.
return await PreceptTestApplication.RunAsync(args);

public sealed class Greeting;

public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings) =>
        services.AddSingleton<Greeting>();
}

[TestSuite("Custom main")]
public class CustomMainSuite
{
    [Test("A service from the startup reaches the test")]
    public void StartupRan() =>
        PreceptTestContext.Current!.Services!.GetRequiredService<Greeting>();
}
