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

Each `AddPrecept…` binds that module's own section of `precept.json` and takes a callback for
anything the file cannot say — a base address the startup only learns at run time, a secret read
from a vault rather than committed:

```csharp
services.AddPreceptApi(api => api.BaseUrl = stub.BaseUrl);
services.AddPreceptWeb(web => web.Headless = false);
```

The callback runs when the settings are first resolved rather than here, so it may close over
something this method has only just created. The `settings` parameter carries the run's own settings
— parallelism, retries, the environment, the filter — and [not a module's](configuration.md#where-a-section-comes-from); read one of those with `settings.GetSection<T>()` if a decision here depends on it.

Anything registered here is resolvable from `PreceptTestContext.Current.Services`.

The run's container is disposed once `AfterRunAsync` has returned, so a singleton that implements
`IDisposable` or `IAsyncDisposable` — a container host, test data created for the whole run, a
client holding connections — gets its teardown without the project having to arrange it.
