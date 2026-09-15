using Microsoft.Extensions.DependencyInjection;

namespace Precept;

/// <summary>
/// The entry point step definitions and tests use to reach the suite's test data: the users,
/// clients, vehicles and anything else a scenario needs to exist before it can start.
/// </summary>
/// <remarks>
/// <para>
/// Data lives in <c>testdata.json</c> beside the test binary, overlaid by
/// <c>testdata.{environment}.json</c> and then by <c>PRECEPT_TESTDATA__*</c> environment variables,
/// so the same scenario runs against a local stub, a staging system and a shared test environment
/// without a line of it changing — and so no password has to be committed.
/// </para>
/// <para>
/// Values may be dynamic. <c>{{unique}}</c>, <c>{{guid}}</c>, <c>{{now:+2d:yyyy-MM-dd}}</c> and
/// tokens of your own are expanded when the data is read, which is what keeps a suite from tripping
/// over its own uniqueness constraints on the second run.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // testdata.json
/// // { "users": { "admin": { "username": "admin@acme.test", "password": "{{env:ADMIN_PASSWORD}}" } } }
///
/// [Binding]
/// public class SignInSteps(SignInPage page)
/// {
///     [Given("I am signed in as the admin")]
///     public Task SignIn()
///     {
///         var admin = TestData.Get&lt;TestUser&gt;("admin");
///         return page.SignInAsync(admin.Username, admin.Password);
///     }
/// }
/// </code>
/// </example>
public static class TestData
{
    private static TestDataStore? _ambient;

    /// <summary>
    /// The run's store. Resolved from the running test's services, falling back to the one this
    /// process registered.
    /// </summary>
    /// <exception cref="InvalidOperationException">The module was never registered.</exception>
    public static TestDataStore Store
    {
        get
        {
            if (PreceptTestContext.Current?.Services.GetService(typeof(TestDataStore)) is TestDataStore fromTest)
            {
                return fromTest;
            }

            return _ambient ?? throw new InvalidOperationException(
                "Precept.TestData is not registered. Call services.AddPreceptTestData() from your IPreceptStartup.");
        }
    }

    /// <summary>
    /// The store from a service provider, for code that runs outside a test — an
    /// <see cref="IPreceptStartup.BeforeRunAsync"/> that seeds an environment, for example.
    /// </summary>
    public static TestDataStore From(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return (TestDataStore?)services.GetService(typeof(TestDataStore))
            ?? throw new InvalidOperationException(
                "Precept.TestData is not registered. Call services.AddPreceptTestData() from your IPreceptStartup.");
    }

    /// <inheritdoc cref="TestDataStore.Get{T}"/>
    public static T Get<T>(string key) => Store.Get<T>(key);

    /// <inheritdoc cref="TestDataStore.New{T}"/>
    public static T New<T>(string key) => Store.New<T>(key);

    /// <inheritdoc cref="TestDataStore.All{T}"/>
    public static IReadOnlyList<T> All<T>(string? set = null) => Store.All<T>(set);

    /// <inheritdoc cref="TestDataStore.Keys"/>
    public static IReadOnlyList<string> Keys(string set) => Store.Keys(set);

    /// <inheritdoc cref="TestDataStore.Contains"/>
    public static bool Contains(string path) => Store.Contains(path);

    /// <inheritdoc cref="TestDataStore.Value(string)"/>
    public static string Value(string path) => Store.Value(path);

    /// <inheritdoc cref="TestDataStore.Value{T}(string)"/>
    public static T Value<T>(string path) => Store.Value<T>(path);

    /// <inheritdoc cref="TestDataStore.Resolve(string)"/>
    public static string Resolve(string template) => Store.Resolve(template);

    /// <inheritdoc cref="TestDataStore.Resolve{T}(string)"/>
    public static T Resolve<T>(string template) => Store.Resolve<T>(template);

    /// <inheritdoc cref="TestDataStore.CreateAsync{T}(string?)"/>
    public static Task<T> CreateAsync<T>(string? key = null) => Store.CreateAsync<T>(key);

    /// <inheritdoc cref="TestDataStore.GetOrCreateAsync{T}"/>
    public static Task<T> GetOrCreateAsync<T>(string? key = null) => Store.GetOrCreateAsync<T>(key);

    /// <inheritdoc cref="TestDataStore.SharedAsync{T}"/>
    public static Task<T> SharedAsync<T>(string? key = null) => Store.SharedAsync<T>(key);

    /// <inheritdoc cref="TestDataStore.LeaseAsync{T}"/>
    public static Task<TestDataLease<T>> LeaseAsync<T>(string? set = null, TimeSpan? timeout = null) =>
        Store.LeaseAsync<T>(set, timeout);

    /// <summary>
    /// Remembers the store the process built, so the facade works in code that has no test context
    /// and no service provider to hand.
    /// </summary>
    internal static void Attach(TestDataStore store) => _ambient = store;
}

/// <summary>Registers the test data module.</summary>
public static class PreceptTestDataServiceCollectionExtensions
{
    /// <summary>
    /// Adds test data management: data sets loaded from <c>testdata.json</c> and its environment
    /// overlays, dynamic value tokens, factories that create and remove data in the system under
    /// test, and pools that lease scarce records to one test at a time.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">
    /// Optional registration: extra files, type-to-set mappings, custom tokens, factories and pools.
    /// Everything has a default, so a suite whose data is plain JSON needs no callback at all.
    /// </param>
    /// <example>
    /// <code>
    /// public void ConfigureServices(IServiceCollection services, PreceptSettings settings)
    /// {
    ///     services.AddPreceptTestData();
    ///
    ///     // or, with a factory that creates real records through the API:
    ///     services.AddPreceptTestData(data => data.Factory&lt;Client&gt;(
    ///         create: async (request, client) => await CreateClientAsync(client),
    ///         delete: (request, client) => DeleteClientAsync(client.Id)));
    /// }
    /// </code>
    /// </example>
    public static IServiceCollection AddPreceptTestData(
        this IServiceCollection services,
        Action<TestDataBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(provider =>
        {
            // GetService, not GetRequiredService: the module stays usable in a bare container — a
            // project's own unit tests over its page objects, for example — where it falls back to
            // default settings and the local environment.
            var settings = provider.GetService<PreceptSettings>() ?? new PreceptSettings();

            var builder = new TestDataBuilder(settings);
            configure?.Invoke(builder);

            var store = builder.Build(provider);
            TestData.Attach(store);
            return store;
        });

        return services;
    }
}
