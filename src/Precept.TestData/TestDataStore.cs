using System.Collections.Concurrent;
using System.ComponentModel;
using Microsoft.Extensions.Configuration;

namespace Precept;

/// <summary>
/// The run's test data: the loaded data sets, the tokens that make them dynamic, the factories that
/// create data in the system under test, and the pools that hand out scarce records one test at a
/// time.
/// </summary>
/// <remarks>
/// Registered as a singleton by <c>AddPreceptTestData</c>. Tests normally reach it through the
/// static <see cref="TestData"/> facade; take it by constructor injection in a step definition or
/// page object when you would rather have it explicit.
/// </remarks>
public sealed class TestDataStore : IAsyncDisposable
{
    private static int _instances;

    private readonly IServiceProvider _services;
    private readonly IReadOnlyDictionary<Type, string> _sets;
    private readonly IReadOnlyDictionary<Type, TestDataFactoryRegistration> _factories;
    private readonly IReadOnlyDictionary<string, TimeSpan> _poolTimeouts;

    /// <summary>
    /// Distinguishes this store's entries in the test context's property bag. A run has one store,
    /// but a project's own tests over its data may build several, and they must not read each
    /// other's cached items.
    /// </summary>
    private readonly int _id = Interlocked.Increment(ref _instances);

    private readonly TestDataScope _runScope = new();
    private readonly ConcurrentDictionary<Type, string> _setNames = new();
    private readonly ConcurrentDictionary<string, Lazy<TestDataPool>> _pools = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Task<object>>> _shared = new(StringComparer.Ordinal);
    private readonly ConcurrentStack<Func<Task>> _runCleanup = new();

    internal TestDataStore(
        IServiceProvider services,
        PreceptSettings settings,
        TestDataSettings options,
        IConfiguration data,
        IReadOnlyList<string> files,
        TestDataTokens tokens,
        IReadOnlyDictionary<Type, string> sets,
        IReadOnlyDictionary<Type, TestDataFactoryRegistration> factories,
        IReadOnlyDictionary<string, TimeSpan> poolTimeouts)
    {
        _services = services;
        _sets = sets;
        _factories = factories;
        _poolTimeouts = poolTimeouts;

        Settings = settings;
        Options = options;
        Data = data;
        Files = files;
        Tokens = tokens;
    }

    /// <summary>The run's settings, for tokens and callers that need the environment or a base URL.</summary>
    public PreceptSettings Settings { get; }

    /// <summary>How this store was configured.</summary>
    public TestDataSettings Options { get; }

    /// <summary>
    /// The raw data, after the files and environment variables were overlaid but before any token is
    /// expanded. Prefer <see cref="Get{T}"/>; this is here for the cases nothing anticipated.
    /// </summary>
    public IConfiguration Data { get; }

    /// <summary>The data files that were actually found and loaded, in the order they were applied.</summary>
    public IReadOnlyList<string> Files { get; }

    /// <summary>The token resolver, so a suite can add generators of its own after registration.</summary>
    public TestDataTokens Tokens { get; }

    /// <summary>The environment the data was loaded for — the same one Precept binds settings with.</summary>
    public string Environment => Settings.Environment;

    /// <summary>
    /// Where values that must agree across the whole run are remembered — what <c>{{run}}</c> is
    /// built on, and where a custom token can keep a value every test should share. It is also the
    /// scope reads use when no test is running.
    /// </summary>
    public TestDataScope RunScope => _runScope;

    /// <summary>
    /// Reads an item and binds it to <typeparamref name="T"/>, expanding any dynamic values it
    /// carries.
    /// </summary>
    /// <typeparam name="T">Shape to bind onto: a class with settable properties, or a record.</typeparam>
    /// <param name="key">
    /// Either a full path — <c>"users:admin"</c> — or just the item name, in which case the set is
    /// the one <typeparamref name="T"/> maps to.
    /// </param>
    /// <remarks>
    /// The result is remembered for the rest of the test, so asking twice returns the same item:
    /// generated values stay stable across the steps of one scenario, which is what makes
    /// <c>{{unique}}</c> usable in the first place. Use <see cref="New{T}"/> when a scenario needs a
    /// second, different one.
    /// </remarks>
    /// <example>
    /// <code>
    /// var admin = TestData.Get&lt;TestUser&gt;("admin");        // users:admin
    /// var van = TestData.Get&lt;Vehicle&gt;("vehicles:van");
    /// </code>
    /// </example>
    public T Get<T>(string key)
    {
        var path = PathFor<T>(key);

        if (PreceptTestContext.Current is not { } test)
        {
            return Read<T>(path, _runScope);
        }

        var slot = $"precept.testdata.{_id}.item.{typeof(T).FullName}|{path}";
        if (test.Get<object>(slot) is T cached)
        {
            return cached;
        }

        var item = Read<T>(path, ScopeFor(test));
        test.Set(slot, item);
        return item;
    }

    /// <summary>
    /// Reads another one, independent of the test's cached copy and of every other call: two
    /// <c>New&lt;Client&gt;("new")</c> in one scenario are two different clients, each with its own
    /// generated values.
    /// </summary>
    /// <example>
    /// <code>
    /// var buyer = TestData.New&lt;Client&gt;("new");
    /// var seller = TestData.New&lt;Client&gt;("new");   // a different name and email
    /// </code>
    /// </example>
    public T New<T>(string key) => Read<T>(PathFor<T>(key), new TestDataScope());

    /// <summary>Every item in a set, bound to <typeparamref name="T"/>.</summary>
    /// <param name="set">Set name; defaults to the one <typeparamref name="T"/> maps to.</param>
    /// <remarks>Works for both shapes a set can take: a JSON object keyed by name, and a JSON array.</remarks>
    public IReadOnlyList<T> All<T>(string? set = null)
    {
        var name = set ?? SetNameFor(typeof(T));
        var section = Data.GetSection(name);

        if (!section.Exists())
        {
            throw NoSet(name);
        }

        // Each item gets its own scope, so a set of templates that all say {{unique}} yields as many
        // different values as it has items.
        return [.. section.GetChildren().Select(child => Bind<T>(child, child.Path, new TestDataScope()))];
    }

    /// <summary>The item names in a set, in file order.</summary>
    public IReadOnlyList<string> Keys(string set)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(set);

        var section = Data.GetSection(set);
        return section.Exists() ? [.. section.GetChildren().Select(c => c.Key)] : throw NoSet(set);
    }

    /// <summary>Whether anything is configured at this path.</summary>
    public bool Contains(string path) => Data.GetSection(path).Exists();

    /// <summary>
    /// One value, by full path, with its tokens expanded — the quickest way to reach a single field
    /// from a step definition.
    /// </summary>
    /// <example>
    /// <code>var password = TestData.Value("users:admin:password");</code>
    /// </example>
    public string Value(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return ReadValue(path, depth: 0, CurrentScope());
    }

    /// <summary>
    /// One value, by full path, expanded and then read as <typeparamref name="T"/> — an
    /// <c>int</c>, a <c>decimal</c>, a <c>DateOnly</c>, an enum, anything with a text form.
    /// </summary>
    /// <remarks>
    /// The conversion is invariant, so <c>"1.50"</c> is one and a half on every machine, whatever
    /// its culture writes for a decimal point.
    /// </remarks>
    /// <example>
    /// <code>var quantity = TestData.Value&lt;int&gt;("orders:new:quantity");</code>
    /// </example>
    public T Value<T>(string path) => ConvertScalar<T>(Value(path), $"Test data at '{path}' is");

    /// <summary>
    /// Expands the tokens in a string of your own, without it having to come from a data file.
    /// Handy for turning a Gherkin argument into a dynamic value.
    /// </summary>
    /// <example>
    /// <code>
    /// [When("I register as {string}")]
    /// public Task Register(string email) =&gt; _api.RegisterAsync(TestData.Resolve(email));
    /// // Scenario: When I register as "buyer-{{unique}}@example.test"
    /// </code>
    /// </example>
    public string Resolve(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        return Tokens.Expand(template, this, depth: 0, CurrentScope());
    }

    /// <summary>
    /// Expands the tokens in a string of your own and reads the result as <typeparamref name="T"/>,
    /// for the step argument or table cell that is a number or a date once its token is expanded.
    /// </summary>
    /// <remarks>
    /// This is the step definition's job on purpose: a Gherkin argument reaches its definition
    /// exactly as the feature file wrote it, so Reqnroll's own conversion of typed parameters and
    /// tables is never second-guessed, and a step resolves only what it means to. The conversion is
    /// invariant, like <see cref="Value{T}"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// var born = TestData.Resolve&lt;DateOnly&gt;(row["birthDate"]);   // | birthDate       |
    ///                                                              // | {{today:-18y}} |
    /// </code>
    /// </example>
    public T Resolve<T>(string template) => ConvertScalar<T>(Resolve(template), $"Template '{template}' resolved to");

    /// <summary>
    /// Creates data in the system under test through the factory registered for
    /// <typeparamref name="T"/>, and removes it when the test ends.
    /// </summary>
    /// <param name="key">
    /// Data set item to use as the template, or <see langword="null"/> to start from a new instance.
    /// </param>
    /// <remarks>
    /// Every call creates another one. Cleanup is registered against the running test, so it happens
    /// after the after-scenario hook even if the test failed; outside a test — in
    /// <c>BeforeRunAsync</c>, say — it is deferred to the end of the run instead.
    /// </remarks>
    /// <example>
    /// <code>
    /// var client = await TestData.CreateAsync&lt;Client&gt;("new");
    /// </code>
    /// </example>
    public Task<T> CreateAsync<T>(string? key = null) => CreateAsync<T>(key, runScoped: false);

    /// <summary>
    /// The same as <see cref="CreateAsync{T}(string?)"/>, but only once per test: later calls with
    /// the same key return what the first one created.
    /// </summary>
    /// <remarks>
    /// This is what several Gherkin steps that each say "given an existing client" want — one client
    /// for the scenario, not one per step.
    /// </remarks>
    public Task<T> GetOrCreateAsync<T>(string? key = null)
    {
        if (PreceptTestContext.Current is not { } test)
        {
            return CreateAsync<T>(key);
        }

        var slot = $"precept.testdata.{_id}.created.{typeof(T).FullName}|{key}";
        if (test.Get<Task<T>>(slot) is { } existing)
        {
            return existing;
        }

        var created = CreateAsync<T>(key);
        test.Set(slot, created);
        return created;
    }

    /// <summary>
    /// Creates data once for the whole run and shares it with every test, removing it when the run
    /// ends.
    /// </summary>
    /// <remarks>
    /// For the expensive fixtures a suite sets up once — a tenant, a catalogue, a signed-up
    /// organisation. Cleanup is deliberately not tied to the test that happened to ask first, which
    /// would otherwise delete it out from under everything that follows. Tests must treat shared
    /// data as read-only: they run in parallel, and nothing isolates one scenario's edits from
    /// another's.
    /// </remarks>
    public async Task<T> SharedAsync<T>(string? key = null)
    {
        var slot = $"{typeof(T).FullName}|{key}";

        var lazy = _shared.GetOrAdd(slot, _ => new Lazy<Task<object>>(
            async () => (object)(await CreateAsync<T>(key, runScoped: true).ConfigureAwait(false))!,
            LazyThreadSafetyMode.ExecutionAndPublication));

        return (T)await lazy.Value.ConfigureAwait(false);
    }

    /// <summary>
    /// Takes one item from a pool for the length of the test, waiting if every item is in use.
    /// </summary>
    /// <param name="set">Pool name; defaults to the set <typeparamref name="T"/> maps to.</param>
    /// <param name="timeout">
    /// How long to wait. Defaults to the pool's registered timeout, then to
    /// <see cref="TestDataSettings.LeaseTimeoutMilliseconds"/>.
    /// </param>
    /// <remarks>
    /// The lease is released when the test ends, so a scenario that throws does not take an account
    /// down with it. Dispose it earlier to give the item back sooner.
    /// </remarks>
    /// <exception cref="PreceptInconclusiveException">Nothing came free within the timeout.</exception>
    public async Task<TestDataLease<T>> LeaseAsync<T>(string? set = null, TimeSpan? timeout = null)
    {
        var name = set ?? SetNameFor(typeof(T));

        var pool = _pools.GetOrAdd(name, n => new Lazy<TestDataPool>(
            () => new TestDataPool(n, typeof(T), [.. All<T>(n).Select(item => (object)item!)]),
            LazyThreadSafetyMode.ExecutionAndPublication)).Value;

        if (pool.ItemType != typeof(T))
        {
            throw new InvalidOperationException(
                $"The '{name}' test data pool hands out {pool.ItemType.Name}, but this lease asked for {typeof(T).Name}. " +
                "A pool binds its items once, so every lease of it must use the same type.");
        }

        var wait = timeout
            ?? (_poolTimeouts.TryGetValue(name, out var registered) ? registered : (TimeSpan?)null)
            ?? TimeSpan.FromMilliseconds(Options.LeaseTimeoutMilliseconds);

        var token = PreceptTestContext.Current?.CancellationToken ?? CancellationToken.None;
        var lease = new TestDataLease<T>(pool, (T)await pool.AcquireAsync(wait, token).ConfigureAwait(false));

        // Released with the test rather than at the end of a using block, because a scenario that
        // fails half way through must not keep a scarce account checked out for the rest of the run.
        PreceptTestContext.Current?.RegisterForDisposal(lease);
        PreceptTestContext.Current?.Log($"Leased 1 of {pool.Size} from the '{name}' test data pool.");

        return lease;
    }

    /// <summary>
    /// The set a type reads from: an explicit mapping, then a <see cref="TestDataSetAttribute"/>,
    /// then the type's own name — <c>Vehicle</c> gives <c>Vehicles</c>, <c>TestUser</c> gives
    /// <c>Users</c>, <c>Company</c> gives <c>Companies</c>. Lookups are case-insensitive, so a file
    /// written in lower case matches.
    /// </summary>
    public string SetNameFor(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return _setNames.GetOrAdd(type, t =>
            _sets.TryGetValue(t, out var mapped) ? mapped : ConventionalSetName(t));
    }

    /// <summary>
    /// Pluralises a type name into a set name. Only the rules that earn their keep: enough for
    /// <c>Vehicle</c>, <c>Company</c> and <c>Address</c>, and an explicit mapping for the rest.
    /// </summary>
    internal static string ConventionalSetName(Type type)
    {
        if (type.GetCustomAttributes(typeof(TestDataSetAttribute), inherit: true) is [TestDataSetAttribute attribute, ..])
        {
            return attribute.Set;
        }

        return ConventionalSetName(type.Name);
    }

    /// <summary>
    /// The same rules over a bare type name, for a caller that has the name but not the type — the
    /// MCP server answering "which set will this read?" about a project it is not running.
    /// </summary>
    internal static string ConventionalSetName(string typeName)
    {
        var name = typeName.AsSpan();

        foreach (var prefix in (ReadOnlySpan<string>)["Precept", "Test"])
        {
            if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal))
            {
                name = name[prefix.Length..];
                break;
            }
        }

        foreach (var suffix in (ReadOnlySpan<string>)["TestData", "Data", "Fixture", "Dto", "Model", "Record"])
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
            {
                name = name[..^suffix.Length];
                break;
            }
        }

        var singular = name.ToString();
        const string Vowels = "aeiou";

        if (singular.Length > 1 && singular.EndsWith('y') && !Vowels.Contains(char.ToLowerInvariant(singular[^2])))
        {
            return string.Concat(singular.AsSpan(0, singular.Length - 1), "ies");
        }

        if (singular.EndsWith('s') || singular.EndsWith('x') || singular.EndsWith('z') ||
            singular.EndsWith("ch", StringComparison.OrdinalIgnoreCase) ||
            singular.EndsWith("sh", StringComparison.OrdinalIgnoreCase))
        {
            return singular + "es";
        }

        return singular + "s";
    }

    /// <summary>Reads a raw value at a path and expands its tokens. Used by <c>{{ref:...}}</c>.</summary>
    internal string ReadValue(string path, int depth, TestDataScope scope)
    {
        var raw = Data[path] ?? throw NoItem(path);
        return Tokens.Expand(raw, this, depth, scope);
    }

    /// <summary>Runs the cleanup that was deferred to the end of the run.</summary>
    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        while (_runCleanup.TryPop(out var cleanup))
        {
            try
            {
                await cleanup().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The run is over and there is no test left to fail; losing the report over a
                // teardown that could not reach the environment would help nobody.
                Console.Error.WriteLine($"[Precept] Cleaning up run-scoped test data failed: {ex.Message}");
            }
        }
    }

    private async Task<T> CreateAsync<T>(string? key, bool runScoped)
    {
        var registration = _factories.TryGetValue(typeof(T), out var found)
            ? found
            : throw new InvalidOperationException(
                $"No test data factory is registered for '{typeof(T).Name}'. Add one in your IPreceptStartup: " +
                $"services.AddPreceptTestData(data => data.Factory<{typeof(T).Name}>(create, delete)). " +
                $"Registered factories: {(_factories.Count == 0 ? "none" : string.Join(", ", _factories.Keys.Select(t => t.Name)))}.");

        var request = new TestDataRequest(_services, key, this);

        // A fresh scope per creation: two clients created from the same template must not end up
        // with the same generated name.
        var template = key is null ? NewInstance<T>() : New<T>(key);

        var created = (T)await registration.Create(request, template!).ConfigureAwait(false);
        var label = $"{typeof(T).Name}{(key is null ? string.Empty : $" '{key}'")}";

        if (registration.Delete is { } delete)
        {
            RegisterCleanup(label, () => delete(request, created!), runScoped);
        }

        PreceptTestContext.Current?.Log($"Created test data: {label}{(runScoped ? " (shared for the run)" : string.Empty)}.");
        return created;
    }

    private string PathFor<T>(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        return key.Contains(':', StringComparison.Ordinal) ? key : $"{SetNameFor(typeof(T))}:{key}";
    }

    private T Read<T>(string path, TestDataScope scope)
    {
        var section = Data.GetSection(path);
        return section.Exists() ? Bind<T>(section, path, scope) : throw NoItem(path);
    }

    /// <summary>
    /// The scope generated values are memoised in: one per test, so everything a scenario reads
    /// agrees with itself, and one per run for code with no test around it.
    /// </summary>
    private TestDataScope CurrentScope() =>
        PreceptTestContext.Current is { } test ? ScopeFor(test) : _runScope;

    private TestDataScope ScopeFor(PreceptTestContext test)
    {
        var slot = $"precept.testdata.{_id}.scope";
        if (test.Get<TestDataScope>(slot) is { } existing)
        {
            return existing;
        }

        var scope = new TestDataScope();
        test.Set(slot, scope);
        return scope;
    }

    private T Bind<T>(IConfigurationSection section, string path, TestDataScope scope)
    {
        // A leaf: the item is a single value rather than an object, as in a set of plain strings.
        if (section.Value is { } scalar && !section.GetChildren().Any())
        {
            return ConvertScalar<T>(Tokens.Expand(scalar, this, depth: 0, scope), $"Test data at '{path}' is");
        }

        // Tokens are expanded on the flattened key/value pairs and rebound from those, so nesting
        // and arrays keep working without this having to walk the object graph itself.
        var expanded = section
            .AsEnumerable(makePathsRelative: true)
            .Where(pair => pair.Value is not null)
            .Select(pair => new KeyValuePair<string, string?>(pair.Key, Tokens.Expand(pair.Value!, this, depth: 0, scope)));

        var bound = new ConfigurationBuilder().AddInMemoryCollection(expanded).Build().Get<T>();

        return bound ?? throw new InvalidOperationException(
            $"Test data at '{path}' could not be bound to '{typeof(T).Name}'. " +
            "The type needs a parameterless constructor with settable properties, or a constructor whose " +
            "parameters match the keys in the data.");
    }

    /// <param name="value">The expanded text.</param>
    /// <param name="subject">
    /// How the message names where the text came from — <c>Test data at 'x' is</c> or
    /// <c>Template 'x' resolved to</c> — so a bad value is reported against the file or the step
    /// that wrote it.
    /// </param>
    private static T ConvertScalar<T>(string value, string subject)
    {
        if (typeof(T) == typeof(string))
        {
            return (T)(object)value;
        }

        // The same converter configuration binding uses, so a value reads the same whether it is a
        // field of a bound object or asked for on its own — and invariant, because a test data file
        // is written once and read on machines with any culture.
        var converter = TypeDescriptor.GetConverter(typeof(T));
        if (!converter.CanConvertFrom(typeof(string)))
        {
            throw new InvalidOperationException(
                $"{subject} '{value}', which cannot be read as '{typeof(T).Name}': that type has no conversion from text.");
        }

        try
        {
            return (T)converter.ConvertFromInvariantString(value)!;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException)
        {
            throw new InvalidOperationException(
                $"{subject} '{value}', which is not a valid '{typeof(T).Name}'.", ex);
        }
    }

    private static T NewInstance<T>()
    {
        try
        {
            return Activator.CreateInstance<T>();
        }
        catch (MissingMethodException ex)
        {
            throw new InvalidOperationException(
                $"Creating a '{typeof(T).Name}' without a data set key needs a public parameterless constructor. " +
                "Pass a key so the template is bound from the data instead.", ex);
        }
    }

    private void RegisterCleanup(string description, Func<Task> cleanup, bool runScoped)
    {
        if (!runScoped && PreceptTestContext.Current is { } test)
        {
            test.RegisterForDisposal(new TestDataCleanup(description, cleanup, test));
            return;
        }

        _runCleanup.Push(cleanup);
    }

    private InvalidOperationException NoSet(string set) =>
        new($"There is no '{set}' test data set. Sets found: {Describe(Data.GetChildren().Select(c => c.Key))}. " +
            $"Data files loaded: {Describe(Files)}.");

    private InvalidOperationException NoItem(string path)
    {
        var separator = path.LastIndexOf(':');
        if (separator <= 0)
        {
            return NoSet(path);
        }

        var parent = path[..separator];
        var section = Data.GetSection(parent);

        return section.Exists()
            ? new InvalidOperationException(
                $"There is no test data at '{path}'. The '{parent}' set has: " +
                $"{Describe(section.GetChildren().Select(c => c.Key))}. " +
                $"Data files loaded: {Describe(Files)}.")
            : NoSet(parent);
    }

    private static string Describe(IEnumerable<string> values)
    {
        var list = values.ToArray();
        return list.Length == 0 ? "none" : string.Join(", ", list);
    }

    /// <summary>Ties one factory's teardown to the test that asked for the data.</summary>
    private sealed class TestDataCleanup : IAsyncDisposable
    {
        private readonly string _description;
        private readonly Func<Task> _cleanup;
        private readonly PreceptTestContext _test;

        public TestDataCleanup(string description, Func<Task> cleanup, PreceptTestContext test)
        {
            _description = description;
            _cleanup = cleanup;
            _test = test;
        }

        public async ValueTask DisposeAsync()
        {
            await _cleanup().ConfigureAwait(false);
            _test.Log($"Removed test data: {_description}.");
        }
    }
}

/// <summary>
/// Where generated values are remembered so that everything read together agrees: one scope per
/// test, and a new one for every <see cref="TestDataStore.New{T}"/>.
/// </summary>
/// <remarks>
/// This is what makes <c>{{unique}}</c> useful rather than merely random — a username and the email
/// beside it resolve to the same suffix because they were read in the same scope.
/// </remarks>
public sealed class TestDataScope
{
    private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.Ordinal);

    /// <summary>Generates a value the first time a name is asked for, and reuses it after that.</summary>
    public string Value(string name, Func<string> generate)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(generate);

        return _values.GetOrAdd(name, _ => generate());
    }
}

/// <summary>What a factory is told about the data it is being asked to create.</summary>
/// <param name="Services">The run's services — an API client, a database, whatever creation needs.</param>
/// <param name="Key">The data set item the template came from, or <see langword="null"/>.</param>
/// <param name="Store">The store, for a factory that needs to read further data.</param>
public sealed record TestDataRequest(IServiceProvider Services, string? Key, TestDataStore Store)
{
    /// <summary>The test that asked, or <see langword="null"/> for run-scoped data.</summary>
    public PreceptTestContext? Test => PreceptTestContext.Current;
}

/// <summary>A registered create/delete pair, kept untyped so the store can hold them all together.</summary>
internal sealed record TestDataFactoryRegistration(
    Func<TestDataRequest, object, Task<object>> Create,
    Func<TestDataRequest, object, Task>? Delete);

/// <summary>
/// Names the data set a type reads from, when the conventional plural of its name is not it.
/// </summary>
/// <example>
/// <code>
/// [TestDataSet("people")]
/// public sealed class TestUser { }
/// </code>
/// </example>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct, Inherited = true)]
public sealed class TestDataSetAttribute : Attribute
{
    /// <param name="set">Set name, as it appears in the data files.</param>
    public TestDataSetAttribute(string set)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(set);
        Set = set;
    }

    /// <summary>The set name.</summary>
    public string Set { get; }
}
