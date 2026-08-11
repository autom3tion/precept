using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.DependencyInjection;

namespace Precept.Containers;

/// <summary>
/// Starts the containers a run depends on and hands out their addresses. Containers are started once
/// per run, not once per test: a container start costs seconds, which no suite can afford per
/// scenario.
/// </summary>
/// <remarks>
/// A configured address always wins over starting a container, so the same suite runs against a
/// throwaway container locally and against a deployed environment in CI without changing the tests.
/// </remarks>
public sealed class ContainerHost : IAsyncDisposable
{
    private readonly Dictionary<string, ContainerRegistration> _registrations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IContainer> _started = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Declares a container the run may need.</summary>
    /// <param name="name">Key used to look the container up later.</param>
    /// <param name="image">Docker image, for example <c>postgres:17-alpine</c>.</param>
    /// <param name="configure">Ports, environment, wait strategy and anything else the image needs.</param>
    /// <param name="addressOverride">
    /// When set, no container starts and this address is used instead — the escape hatch for running
    /// against a real environment.
    /// </param>
    public ContainerHost Register(
        string name,
        string image,
        Func<ContainerBuilder, ContainerBuilder>? configure = null,
        string? addressOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(image);

        _registrations[name] = new ContainerRegistration(image, configure, addressOverride);
        return this;
    }

    /// <summary>
    /// Returns the address of the named dependency, starting its container on first use.
    /// </summary>
    /// <param name="name">The name it was registered under.</param>
    /// <param name="containerPort">Port inside the container to map back to the host.</param>
    /// <param name="scheme">URI scheme for the returned address.</param>
    public async Task<string> AddressAsync(string name, int containerPort, string scheme = "http")
    {
        var registration = _registrations.TryGetValue(name, out var found)
            ? found
            : throw new InvalidOperationException(
                $"No container named '{name}' is registered. Known: {(_registrations.Count == 0 ? "none" : string.Join(", ", _registrations.Keys))}.");

        if (registration.AddressOverride is { } configured)
        {
            return configured;
        }

        var container = await StartAsync(name, registration).ConfigureAwait(false);
        return $"{scheme}://{container.Hostname}:{container.GetMappedPublicPort(containerPort)}";
    }

    /// <summary>Returns the running container, starting it on first use.</summary>
    public async Task<IContainer> GetAsync(string name)
    {
        var registration = _registrations.TryGetValue(name, out var found)
            ? found
            : throw new InvalidOperationException($"No container named '{name}' is registered.");

        return await StartAsync(name, registration).ConfigureAwait(false);
    }

    private async Task<IContainer> StartAsync(string name, ContainerRegistration registration)
    {
        if (_started.TryGetValue(name, out var running))
        {
            return running;
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_started.TryGetValue(name, out running))
            {
                return running;
            }

            var builder = new ContainerBuilder(registration.Image);
            var container = (registration.Configure?.Invoke(builder) ?? builder).Build();

            try
            {
                await container.StartAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Could not start the '{name}' container. Is Docker running? " +
                    $"Set the address in precept.json to run against an existing environment instead. ({ex.Message})", ex);
            }

            _started[name] = container;
            return container;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        foreach (var container in _started.Values)
        {
            try
            {
                await container.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[Precept] Stopping a test container failed: {ex.Message}");
            }
        }

        _started.Clear();
        _gate.Dispose();
    }

    private sealed record ContainerRegistration(
        string Image,
        Func<ContainerBuilder, ContainerBuilder>? Configure,
        string? AddressOverride);
}

/// <summary>Registers the containers module.</summary>
public static class PreceptContainersServiceCollectionExtensions
{
    /// <summary>
    /// Adds Docker-backed dependencies. Call this from your <see cref="IPreceptStartup"/> and declare
    /// what the run needs.
    /// </summary>
    /// <example>
    /// <code>
    /// services.AddPreceptContainers(host => host.Register(
    ///     "greeter",
    ///     "my/greeter:latest",
    ///     c => c.WithPortBinding(5000, true)
    ///           .WithWaitStrategy(Wait.ForUnixContainer().UntilPortIsAvailable(5000)),
    ///     addressOverride: settings.Grpc.Address));
    /// </code>
    /// </example>
    public static IServiceCollection AddPreceptContainers(
        this IServiceCollection services,
        Action<ContainerHost>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(_ =>
        {
            var host = new ContainerHost();
            configure?.Invoke(host);
            return host;
        });

        return services;
    }
}
