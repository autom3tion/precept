# Startup

A project may declare one `IPreceptStartup` to register services and run assembly-wide setup:

```csharp
public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    {
        services.AddPreceptApi();
        services.AddPreceptWeb();
        services.AddPreceptData(cs => new NpgsqlConnection(cs));
    }

    public Task BeforeRunAsync(IServiceProvider services) => SeedReferenceDataAsync();
}
```

`ConfigureServices` is required — write it with an empty body if the suite registers nothing, since an explicit declaration is what stops a mistyped signature from compiling. `BeforeRunAsync` and `AfterRunAsync` are optional.

Anything registered here is resolvable from `PreceptTestContext.Current.Services`.

The run's container is disposed once `AfterRunAsync` has returned, so a singleton that implements
`IDisposable` or `IAsyncDisposable` — a container host, test data created for the whole run, a
client holding connections — gets its teardown without the project having to arrange it.
