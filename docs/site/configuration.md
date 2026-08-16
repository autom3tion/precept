# Configuration

`precept.json` beside the test binary, overlaid in turn by `precept.{environment}.json` and `PRECEPT_*` environment variables — each one winning over the last:

```json
{
  "MaxParallelism": 8,
  "ParallelScope": "Class",
  "DefaultTimeoutMilliseconds": 60000,
  "Web": { "BaseUrl": "https://staging.example.com", "Browser": "chromium", "Headless": true },
  "Api": { "BaseUrl": "https://api.staging.example.com" },
  "ConnectionStrings": { "Default": "Host=localhost;Database=app" }
}
```

Comments and trailing commas are allowed in these files; .NET's JSON configuration provider skips them.

Every setting in these files can also be set from the environment — `Web:Headless` is
`PRECEPT_WEB__HEADLESS` — which is how a pipeline overrides a run and how a credential stays out of
source control. [Environment variables](environment-variables.md) is the complete
list, with each default.

`Precept.TestPlatform` copies `precept.json` and every `precept.*.json` beside it to the output directory, so adding one of these files is all there is to it — no `<None Update>` to write. Set `<EnablePreceptSettingsCopy>false</EnablePreceptSettingsCopy>` to take that over yourself; a file the project already gives `CopyToOutputDirectory` is left alone either way.

You do not have to write the first one. A project that builds with no `precept*.json` in it gets a commented `precept.json` from the package — created and copied to the output directory in that same build, then yours to edit and commit. The file is only ever written when the project has none at all, so an existing one is never touched and a suite that keeps nothing but an overlay is left alone. Deleting the file, though, is not remembered: the next build writes it again unless the project says otherwise.

```xml
<PropertyGroup>
  <EnablePreceptSettingsScaffold>false</EnablePreceptSettingsScaffold>
</PropertyGroup>
```

## Your own settings

Precept does not try to model everything a suite might need to configure — auth, tenants, feature flags, a service address. Put those in the same file under a section of your own, and bind them onto a class you write:

```json
{
  "Api": { "BaseUrl": "https://api.staging.example.com" },
  "Auth": { "TokenEndpoint": "https://id.example.com/token", "ClientId": "test-runner" }
}
```

```csharp
public sealed class AuthSettings
{
    public string? TokenEndpoint { get; set; }
    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    public int TimeoutMilliseconds { get; set; } = 10_000;
}

public sealed class Startup : IPreceptStartup
{
    public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    {
        services.AddPreceptSettings<AuthSettings>();
        services.AddSingleton<ITokenProvider, TokenProvider>();
    }
}
```

`AuthSettings` is then a singleton like any other, injected into step definitions, page objects and fixtures:

```csharp
[Binding]
public class AuthSteps(AuthSettings auth, ITokenProvider tokens) { }
```

The section name defaults to the type's name without a `Precept` prefix or a `Settings`/`Options` suffix — `AuthSettings` reads `"Auth"`. Pass one explicitly for anything else, including nested sections:

```csharp
services.AddPreceptSettings<AuthSettings>("Tenants:Primary");
services.AddPreceptSettings<AuthSettings>(configure: a => a.ClientSecret = Vault.Read("client-secret"));
```

Custom sections get the same treatment as the built-in ones: overlaid by `precept.{environment}.json`, then overridden by environment variables — `PRECEPT_AUTH__CLIENTSECRET` sets `Auth:ClientSecret`, which is how a secret stays out of source control. Properties absent from configuration keep their defaults, so a section is optional. A `configure` callback runs after binding and wins.

To read a section without registering it — to branch on it while wiring services, say — use `settings.GetSection<T>()`. The raw `IConfiguration` is on `settings.Configuration` if you need it.
