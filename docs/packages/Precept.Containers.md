# Precept.Containers

Docker-backed dependencies for Precept runs, through [Testcontainers](https://testcontainers.com/).
A service is started once per run, on first use, and the tests are handed its address.

```bash
dotnet add package Precept.Containers
```

```csharp
services.AddPreceptContainers(host => host.Register(
    "greeter",
    "my/greeter:latest",
    c => c.WithPortBinding(5000, true)
          .WithWaitStrategy(Wait.ForUnixContainer().UntilInternalTcpPortIsAvailable(5000)),
    addressOverride: settings.Configuration["Greeter:Address"]));
```

`addressOverride` is the point of the module. When it is set, no container starts and the tests
are handed that address instead. The same suite then runs against a throwaway container on a
developer's machine and against a deployed environment in CI, with the environment overlay
deciding which, and no `if` in the tests.

---

Part of **[Precept](https://autom3tion.github.io/precept-docs/)**, a .NET 10 test framework built on Microsoft.Testing.Platform.
Full documentation: [containers](https://autom3tion.github.io/precept-docs/containers.html#containers) ·
[environments](https://autom3tion.github.io/precept-docs/environments.html#environments) ·
[startup](https://autom3tion.github.io/precept-docs/startup.html#startup)
