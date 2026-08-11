using Grpc.Net.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Precept.Grpc;

/// <summary>gRPC settings, bound from the <c>Grpc</c> section of <c>precept.json</c>.</summary>
public sealed class PreceptGrpcSettings
{
    /// <summary>Default server address, for example <c>https://localhost:5001</c>.</summary>
    public string? Address { get; set; }

    /// <summary>Default deadline applied to calls that do not set one, in milliseconds.</summary>
    public int DeadlineMilliseconds { get; set; } = 30_000;

    /// <summary>Allow HTTP/2 without TLS. Needed for plaintext gRPC endpoints in test environments.</summary>
    public bool AllowInsecure { get; set; } = true;

    /// <summary>Largest response message accepted, in bytes.</summary>
    public int MaxReceiveMessageSize { get; set; } = 4 * 1024 * 1024;

    /// <summary>Record request and response messages in the test log.</summary>
    public bool LogMessages { get; set; } = true;
}

/// <summary>
/// Owns the run's gRPC channels. A channel manages an HTTP/2 connection and is expensive to build,
/// so one per address is shared across tests; per-test isolation comes from call metadata, not from
/// separate connections.
/// </summary>
public sealed class GrpcChannelFactory : IAsyncDisposable
{
    private readonly PreceptGrpcSettings _settings;
    private readonly Dictionary<string, GrpcChannel> _channels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    public GrpcChannelFactory(PreceptGrpcSettings settings) =>
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    /// <summary>The settings this factory was built with.</summary>
    public PreceptGrpcSettings Settings => _settings;

    /// <summary>Returns the channel for <paramref name="address"/>, creating it on first use.</summary>
    public GrpcChannel GetChannel(string? address = null)
    {
        var target = address ?? _settings.Address
            ?? throw new InvalidOperationException(
                "No gRPC address configured. Set Grpc.Address in precept.json or pass one explicitly.");

        lock (_gate)
        {
            if (_channels.TryGetValue(target, out var existing))
            {
                return existing;
            }

            var options = new GrpcChannelOptions
            {
                MaxReceiveMessageSize = _settings.MaxReceiveMessageSize,
            };

            if (_settings.AllowInsecure && target.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                // Plaintext HTTP/2 has to be opted into explicitly; without this the handler
                // negotiates HTTP/1.1 and every call fails with a protocol error.
                options.HttpHandler = new SocketsHttpHandler
                {
                    EnableMultipleHttp2Connections = true,
                };
            }

            var channel = GrpcChannel.ForAddress(target, options);
            _channels[target] = channel;
            return channel;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        GrpcChannel[] channels;
        lock (_gate)
        {
            channels = _channels.Values.ToArray();
            _channels.Clear();
        }

        foreach (var channel in channels)
        {
            await channel.ShutdownAsync().ConfigureAwait(false);
            channel.Dispose();
        }
    }
}

/// <summary>Registers the gRPC module.</summary>
public static class PreceptGrpcServiceCollectionExtensions
{
    /// <summary>
    /// Adds gRPC testing. Call this from your <see cref="IPreceptStartup"/>.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Optional overrides applied after the settings are bound.</param>
    public static IServiceCollection AddPreceptGrpc(
        this IServiceCollection services,
        Action<PreceptGrpcSettings>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(provider =>
        {
            var settings = new PreceptGrpcSettings();
            configure?.Invoke(settings);
            return settings;
        });

        services.AddSingleton<GrpcChannelFactory>();
        return services;
    }
}
