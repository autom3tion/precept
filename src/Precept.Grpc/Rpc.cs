using System.Diagnostics;
using Grpc.Core;
using Grpc.Net.Client;

namespace Precept.Grpc;

/// <summary>
/// Entry point for gRPC calls in a test: builds typed clients over the run's pooled channels and
/// records each call in the test log.
/// </summary>
/// <example>
/// <code>
/// var client = Rpc.Client&lt;Greeter.GreeterClient&gt;();
/// var reply = await Rpc.CallAsync(() =&gt; client.SayHelloAsync(new HelloRequest { Name = "World" }));
///
/// // Asserting a failure:
/// var status = await Rpc.ShouldFailAsync(
///     () =&gt; client.SayHelloAsync(new HelloRequest()), StatusCode.InvalidArgument);
/// </code>
/// </example>
public static class Rpc
{
    /// <summary>The channel for <paramref name="address"/>, or the configured default address.</summary>
    public static GrpcChannel Channel(string? address = null) => Factory().GetChannel(address);

    /// <summary>
    /// Builds a generated gRPC client over the channel. Generated clients all take a
    /// <see cref="ChannelBase"/>, so this works for any service compiled from a <c>.proto</c>.
    /// </summary>
    public static TClient Client<TClient>(string? address = null)
        where TClient : ClientBase<TClient> =>
        (TClient)Activator.CreateInstance(typeof(TClient), Channel(address))!;

    /// <summary>Default call options, carrying the configured deadline and the test's cancellation token.</summary>
    public static CallOptions Options(Metadata? headers = null, DateTime? deadline = null)
    {
        var settings = Factory().Settings;
        var test = PreceptTestContext.Current;

        return new CallOptions(
            headers: headers,
            deadline: deadline ?? (settings.DeadlineMilliseconds > 0
                ? DateTime.UtcNow.AddMilliseconds(settings.DeadlineMilliseconds)
                : null),
            cancellationToken: test?.CancellationToken ?? CancellationToken.None);
    }

    /// <summary>Awaits a unary call, logging its duration and outcome.</summary>
    public static async Task<TResponse> CallAsync<TResponse>(
        Func<AsyncUnaryCall<TResponse>> call,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(call))] string? description = null)
    {
        ArgumentNullException.ThrowIfNull(call);

        var test = PreceptTestContext.Current;
        var stopwatch = Stopwatch.StartNew();

        using var pending = call();

        try
        {
            var response = await pending.ResponseAsync.ConfigureAwait(false);
            stopwatch.Stop();

            test?.Log($"gRPC {Describe(description)} -> OK in {stopwatch.ElapsedMilliseconds} ms");

            if (Factory().Settings.LogMessages)
            {
                test?.Log($"  response: {Truncate(response?.ToString())}");
            }

            return response;
        }
        catch (RpcException ex)
        {
            stopwatch.Stop();
            test?.Log($"gRPC {Describe(description)} -> {ex.StatusCode} in {stopwatch.ElapsedMilliseconds} ms: {ex.Status.Detail}");
            throw;
        }
    }

    /// <summary>
    /// Asserts that a call fails with <paramref name="expected"/>, and returns the status so the test
    /// can go on to check the detail message or trailers.
    /// </summary>
    /// <exception cref="PreceptAssertionException">The call succeeded, or failed with a different code.</exception>
    public static async Task<Status> ShouldFailAsync<TResponse>(
        Func<AsyncUnaryCall<TResponse>> call,
        StatusCode expected,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(call))] string? description = null)
    {
        ArgumentNullException.ThrowIfNull(call);

        try
        {
            using var pending = call();
            await pending.ResponseAsync.ConfigureAwait(false);
        }
        catch (RpcException ex) when (ex.StatusCode == expected)
        {
            return ex.Status;
        }
        catch (RpcException ex)
        {
            throw new PreceptAssertionException(
                $"gRPC {Describe(description)} failed with {ex.StatusCode} ('{ex.Status.Detail}'), expected {expected}.");
        }

        throw new PreceptAssertionException(
            $"gRPC {Describe(description)} succeeded, but was expected to fail with {expected}.");
    }

    /// <summary>
    /// Reads a server streaming response into a list, stopping at <paramref name="maxItems"/> so a
    /// misbehaving server cannot hang the test forever.
    /// </summary>
    public static async Task<List<TResponse>> CollectAsync<TResponse>(
        AsyncServerStreamingCall<TResponse> call,
        int maxItems = 1000)
    {
        ArgumentNullException.ThrowIfNull(call);

        var token = PreceptTestContext.Current?.CancellationToken ?? CancellationToken.None;
        var items = new List<TResponse>();

        await foreach (var item in call.ResponseStream.ReadAllAsync(token).ConfigureAwait(false))
        {
            items.Add(item);

            if (items.Count >= maxItems)
            {
                PreceptTestContext.Current?.Log(
                    $"gRPC stream stopped after {maxItems} messages; the server was still sending.");
                break;
            }
        }

        PreceptTestContext.Current?.Log($"gRPC stream produced {items.Count} message(s).");
        return items;
    }

    private static GrpcChannelFactory Factory()
    {
        var test = PreceptTestContext.Current
            ?? throw new InvalidOperationException(
                "No test is running. Precept.Grpc can only be used from inside a test, step or scenario hook.");

        return test.Services.GetService(typeof(GrpcChannelFactory)) as GrpcChannelFactory
            ?? throw new InvalidOperationException(
                "Precept.Grpc is not registered. Call services.AddPreceptGrpc() from your IPreceptStartup.");
    }

    private static string Describe(string? description) =>
        string.IsNullOrWhiteSpace(description) ? "call" : description;

    private static string Truncate(string? value, int max = 2000) =>
        value is null ? "null" : value.Length <= max ? value : value[..max] + "...";
}

/// <summary>Assertions over a gRPC <see cref="Status"/>.</summary>
public static class GrpcStatusAssertions
{
    /// <summary>Asserts the status detail contains <paramref name="expected"/>.</summary>
    public static Status ShouldHaveDetailContaining(this Status status, string expected) =>
        status.Detail?.Contains(expected, StringComparison.OrdinalIgnoreCase) == true
            ? status
            : throw new PreceptAssertionException(
                $"Expected the gRPC status detail to contain '{expected}' but it was '{status.Detail}'.");
}
