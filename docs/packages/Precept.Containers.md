# Precept.Containers

Docker-backed dependencies for Precept runs, via [Testcontainers](https://testcontainers.com/): start
a service once for the run, hand the tests its address, and tear it down afterwards.

```bash
dotnet add package Precept.Containers
```

```csharp
services.AddPreceptContainers(host => host.Register(
    "greeter",
    "my/greeter:latest",
    c => c.WithPortBinding(5000, true)
          .WithWaitStrategy(Wait.ForUnixContainer().UntilPortIsAvailable(5000)),
    addressOverride: settings.Api.BaseUrl));
```

`addressOverride` is the point of the module: when it is set, no container starts and the tests are
handed that address instead. The same suite then runs against a throwaway container on a developer's
machine and against a deployed environment in CI, with the environment overlay deciding which — and
no `if` in the tests.

---

Part of **[Precept](https://github.com/autom3tion/precept#readme)**, a .NET 10 test automation framework.
Full documentation: [containers](https://github.com/autom3tion/precept#containers) ·
[environments](https://github.com/autom3tion/precept#environments) ·
[startup](https://github.com/autom3tion/precept#startup)
