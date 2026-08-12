using Microsoft.Extensions.Configuration;

namespace Precept;

/// <summary>
/// Declares what a suite's test data is made of: which files hold it, how types map onto sets, the
/// generators the data may use, how records are created in the system under test, and which sets are
/// pools rather than free-for-all.
/// </summary>
/// <example>
/// <code>
/// services.AddPreceptTestData(data =&gt; data
///     .AddJsonFile("vehicles.json")
///     .Map&lt;Person&gt;("users")
///     .AddToken("vin", c =&gt; Vin.Generate())
///     .Factory&lt;Client&gt;(
///         create: async (r, client) =&gt; (await Rest.Post("/clients").WithJsonBody(client).SendAsync()).As&lt;Client&gt;(),
///         delete: (r, client) =&gt; Rest.Delete($"/clients/{client.Id}").SendAsync())
///     .Pool&lt;TestUser&gt;("drivers"));
/// </code>
/// </example>
public sealed class TestDataBuilder
{
    private readonly List<string> _files = [];
    private readonly List<KeyValuePair<string, string?>> _inMemory = [];
    private readonly Dictionary<Type, string> _sets = [];
    private readonly Dictionary<Type, TestDataFactoryRegistration> _factories = [];
    private readonly Dictionary<string, TimeSpan> _poolTimeouts = new(StringComparer.OrdinalIgnoreCase);

    internal TestDataBuilder(PreceptSettings settings)
    {
        Settings = settings;
        Options = settings.GetSection<TestDataSettings>();
    }

    /// <summary>The run's settings, so registration can branch on the environment.</summary>
    public PreceptSettings Settings { get; }

    /// <summary>The module's own settings, bound from the <c>TestData</c> section of <c>precept.json</c>.</summary>
    public TestDataSettings Options { get; }

    /// <summary>The token resolver these data files will be read through.</summary>
    public TestDataTokens Tokens { get; } = new();

    /// <summary>
    /// Loads another data file, along with its <c>{file}.{environment}.json</c> overlay. Missing
    /// files are not an error, which is what lets an environment add data the others do not have.
    /// </summary>
    /// <param name="path">Path to the file, relative to <see cref="TestDataSettings.Directory"/> unless rooted.</param>
    public TestDataBuilder AddJsonFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        _files.Add(path);
        return this;
    }

    /// <summary>
    /// Adds data from code. Applied after the files, so it wins over them, and still overridable by
    /// <c>PRECEPT_TESTDATA__*</c> environment variables.
    /// </summary>
    /// <example>
    /// <code>data.Add("users:admin:password", Vault.Read("admin-password"));</code>
    /// </example>
    public TestDataBuilder Add(string path, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        _inMemory.Add(new KeyValuePair<string, string?>(path, value));
        return this;
    }

    /// <summary>Adds several values from code, in configuration key form.</summary>
    public TestDataBuilder Add(IEnumerable<KeyValuePair<string, string?>> values)
    {
        ArgumentNullException.ThrowIfNull(values);

        _inMemory.AddRange(values);
        return this;
    }

    /// <summary>
    /// Points a type at a set, for when the conventional plural of its name is not the name in the
    /// data files.
    /// </summary>
    /// <example>
    /// <code>data.Map&lt;Person&gt;("users");</code>
    /// </example>
    public TestDataBuilder Map<T>(string set)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(set);

        _sets[typeof(T)] = set;
        return this;
    }

    /// <summary>Registers a <c>{{token}}</c> of your own. See <see cref="TestDataTokens.Add"/>.</summary>
    public TestDataBuilder AddToken(string name, Func<TestDataTokenContext, string> expand)
    {
        Tokens.Add(name, expand);
        return this;
    }

    /// <summary>
    /// Teaches the module how to create <typeparamref name="T"/> in the system under test, and how to
    /// remove it afterwards.
    /// </summary>
    /// <param name="create">
    /// Given the template read from the data set, creates the real thing and returns it — usually
    /// with the identifier the system assigned.
    /// </param>
    /// <param name="delete">
    /// Removes what <paramref name="create"/> made. Optional, but without it every run leaves data
    /// behind. Called after the test's after-scenario hook, whatever the verdict.
    /// </param>
    /// <remarks>
    /// Creation goes through the suite's own client — an API call, a database insert, a gRPC
    /// request — because only the suite knows what "a client exists" means. The module owns the
    /// lifetime, not the mechanics.
    /// </remarks>
    public TestDataBuilder Factory<T>(
        Func<TestDataRequest, T, Task<T>> create,
        Func<TestDataRequest, T, Task>? delete = null)
    {
        ArgumentNullException.ThrowIfNull(create);

        _factories[typeof(T)] = new TestDataFactoryRegistration(
            async (request, template) => (object)(await create(request, (T)template).ConfigureAwait(false))!,
            delete is null ? null : (request, value) => delete(request, (T)value));

        return this;
    }

    /// <summary>
    /// Declares a set as a pool, and how long a test waits for one of its items.
    /// </summary>
    /// <param name="set">Set name; defaults to the set <typeparamref name="T"/> maps to.</param>
    /// <param name="timeout">
    /// Wait before giving up. Defaults to <see cref="TestDataSettings.LeaseTimeoutMilliseconds"/>.
    /// </param>
    /// <remarks>
    /// Only needed to set the timeout: <see cref="TestData.LeaseAsync{T}"/> builds a pool out of any
    /// set on first use. Declaring a pool deliberately does not change where
    /// <typeparamref name="T"/> is read from otherwise — a suite whose pool of <c>drivers</c> holds
    /// the same shape as its <c>users</c> must still find <c>users:admin</c> where it left it. Use
    /// <see cref="Map{T}"/> for that.
    /// </remarks>
    public TestDataBuilder Pool<T>(string? set = null, TimeSpan? timeout = null)
    {
        var name = set ?? (_sets.TryGetValue(typeof(T), out var mapped) ? mapped : TestDataStore.ConventionalSetName(typeof(T)));

        _poolTimeouts[name] = timeout ?? TimeSpan.FromMilliseconds(Options.LeaseTimeoutMilliseconds);
        return this;
    }

    /// <summary>
    /// Builds the store: data files first, then the environment overlay for each, then values added
    /// from code, and finally <c>PRECEPT_TESTDATA__*</c> environment variables.
    /// </summary>
    internal TestDataStore Build(IServiceProvider services)
    {
        var directory = Path.GetFullPath(
            Path.IsPathRooted(Options.Directory)
                ? Options.Directory
                : Path.Combine(AppContext.BaseDirectory, Options.Directory));

        var configuration = new ConfigurationBuilder();
        var loaded = new List<string>();

        foreach (var file in Options.Files.Concat(_files).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = Path.IsPathRooted(file) ? file : Path.Combine(directory, file);

            AddFile(configuration, loaded, path);

            if (Options.EnvironmentOverlay)
            {
                var overlay = Path.Combine(
                    Path.GetDirectoryName(path) ?? directory,
                    $"{Path.GetFileNameWithoutExtension(path)}.{Settings.Environment}{Path.GetExtension(path)}");

                AddFile(configuration, loaded, overlay);
            }
        }

        if (_inMemory.Count > 0)
        {
            // The in-memory provider throws on a duplicate key, so the same path added twice — a
            // default and then an override — is collapsed here, last one winning, the way another
            // configuration source layered on top would behave.
            var deduplicated = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, value) in _inMemory)
            {
                deduplicated[path] = value;
            }

            configuration.AddInMemoryCollection(deduplicated);
        }

        // The prefix carries a ':' rather than the '__' it is written with, because the provider
        // rewrites '__' into ':' before it compares: PRECEPT_TESTDATA__USERS__ADMIN__PASSWORD
        // arrives here as PRECEPT_TESTDATA:USERS:ADMIN:PASSWORD and lands on users:admin:password.
        // That is how a password stays out of the data files and in the build's secret store.
        configuration.AddEnvironmentVariables("PRECEPT_TESTDATA:");

        return new TestDataStore(
            services,
            Settings,
            Options,
            configuration.Build(),
            loaded,
            Tokens,
            _sets,
            _factories,
            _poolTimeouts);
    }

    private static void AddFile(IConfigurationBuilder configuration, List<string> loaded, string path)
    {
        configuration.AddJsonFile(path, optional: true, reloadOnChange: false);

        if (File.Exists(path))
        {
            loaded.Add(path);
        }
    }
}
