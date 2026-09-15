using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Precept.Tests;

/// <summary>
/// Covers the test data module: reading environment-specific data sets, expanding dynamic values,
/// creating and cleaning up data through factories, and leasing pooled records to one test at a time.
/// </summary>
[TestSuite("Test data")]
[TestCategory("unit")]
public class TestDataTests
{
    private sealed class TestUser
    {
        public string Username { get; set; } = string.Empty;

        public string Password { get; set; } = string.Empty;
    }

    private sealed class Vehicle
    {
        public string Vin { get; set; } = string.Empty;

        public string Plate { get; set; } = string.Empty;

        public int Year { get; set; }
    }

    private sealed class Client
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Email { get; set; } = string.Empty;
    }

    [TestDataSet("people")]
    private sealed class Person;

    private sealed class Company;

    private static TestDataStore StoreWith(params (string Path, string? Value)[] data) =>
        StoreWith(configure: null, data);

    private static TestDataStore StoreWith(
        Action<TestDataBuilder>? configure,
        params (string Path, string? Value)[] data) =>
        StoreWith(new PreceptSettings(), configure, data);

    private static TestDataStore StoreWith(
        PreceptSettings settings,
        Action<TestDataBuilder>? configure,
        params (string Path, string? Value)[] data)
    {
        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddPreceptTestData(builder =>
        {
            builder.Add(data.Select(d => new KeyValuePair<string, string?>(d.Path, d.Value)));
            configure?.Invoke(builder);
        });

        return services.BuildServiceProvider().GetRequiredService<TestDataStore>();
    }

    /// <summary>
    /// Enters an ambient test context, the way the runner does, so the per-test behaviour — cached
    /// items, cleanup, lease release — can be exercised without a real run.
    /// </summary>
    private static (PreceptTestContext Context, IDisposable Scope) EnterTest(TestDataStore store)
    {
        var services = new ServiceCollection();
        services.AddSingleton(store);

        var context = new PreceptTestContext(
            "test-1",
            "A test",
            "Precept.Tests.TestDataTests",
            "Scenario",
            [],
            services.BuildServiceProvider(),
            CancellationToken.None);

        return (context, PreceptTestContext.Enter(context));
    }

    [Test("An item binds onto a type from the set its name implies")]
    public void ItemBindsFromConventionalSet()
    {
        var store = StoreWith(
            ("users:admin:username", "admin@acme.test"),
            ("users:admin:password", "hunter2"));

        var admin = store.Get<TestUser>("admin");

        Check.Equal("admin@acme.test", admin.Username, "bound from users:admin");
        Check.Equal("hunter2", admin.Password, "bound from users:admin");
    }

    [Test("A full path reads across sets")]
    public void FullPathReadsAnySet()
    {
        var store = StoreWith(("vehicles:van:plate", "AB-123-CD"), ("vehicles:van:year", "2021"));

        var van = store.Get<Vehicle>("vehicles:van");

        Check.Equal("AB-123-CD", van.Plate, "bound from vehicles:van");
        Check.Equal(2021, van.Year, "non-string properties are converted");
    }

    [Test("The set name is the plural of the type name")]
    [TestCase(typeof(Vehicle), "Vehicles")]
    [TestCase(typeof(TestUser), "Users", DisplayName = "A Test prefix is dropped")]
    [TestCase(typeof(Company), "Companies", DisplayName = "A consonant before y becomes ies")]
    [TestCase(typeof(Person), "people", DisplayName = "TestDataSet wins over the convention")]
    public void SetNameConvention(Type type, string expected) =>
        Check.Equal(expected, StoreWith().SetNameFor(type), $"set for {type.Name}");

    [Test("An explicit mapping wins over the convention")]
    public void ExplicitMappingWins()
    {
        var store = StoreWith(builder => builder.Map<Vehicle>("fleet"), ("fleet:van:plate", "AB-123-CD"));

        Check.Equal("AB-123-CD", store.Get<Vehicle>("van").Plate, "read through the mapped set");
    }

    [Test("A single value is read by path")]
    public void ValueByPath()
    {
        var store = StoreWith(("users:admin:password", "hunter2"));

        Check.Equal("hunter2", store.Value("users:admin:password"), "raw value");
    }

    [Test("Every item in a set is read at once")]
    public void AllItemsInASet()
    {
        var store = StoreWith(
            ("users:admin:username", "admin"),
            ("users:driver:username", "driver"));

        var users = store.All<TestUser>();

        Check.Equal(2, users.Count, "both items");
        Check.Equal("admin", users[0].Username, "first item");
        Check.Equal("driver", users[1].Username, "second item");
    }

    [Test("A set written as an array is read the same way")]
    public void ArraySetIsRead()
    {
        var store = StoreWith(("drivers:0:username", "d1"), ("drivers:1:username", "d2"));

        Check.Equal(2, store.All<TestUser>("drivers").Count, "array items");
    }

    [Test("A missing item names what the set does have")]
    public void MissingItemIsExplained()
    {
        var store = StoreWith(("users:admin:username", "admin"), ("users:driver:username", "driver"));

        var error = Check.Throws<InvalidOperationException>(() => store.Get<TestUser>("admn"), "typo in the item name");

        Check.Contains("admin", error.Message, "the message lists the keys that exist");
        Check.Contains("driver", error.Message, "the message lists the keys that exist");
    }

    [Test("A missing set names the sets that exist")]
    public void MissingSetIsExplained()
    {
        var error = Check.Throws<InvalidOperationException>(
            () => StoreWith(("users:admin:username", "admin")).All<Vehicle>(),
            "no vehicles set");

        Check.Contains("Vehicles", error.Message, "names the set that was asked for");
        Check.Contains("users", error.Message, "names the sets that exist");
    }

    [Test("A file, its environment overlay and an environment variable stack up")]
    public void EnvironmentOverlayAndVariables()
    {
        var directory = Directory.CreateTempSubdirectory("precept-testdata").FullName;

        try
        {
            File.WriteAllText(
                Path.Combine(directory, "testdata.json"),
                """{"users":{"admin":{"username":"admin@local.test","password":"local"}}}""");

            File.WriteAllText(
                Path.Combine(directory, "testdata.staging.json"),
                """{"users":{"admin":{"username":"admin@staging.test"}}}""");

            var settings = PreceptSettings.FromConfiguration(new ConfigurationBuilder()
                .AddInMemoryCollection([
                    new("Environment", "staging"),
                    new("TestData:Directory", directory),
                ])
                .Build());

            var admin = StoreWith(settings, configure: null).Get<TestUser>("admin");

            Check.Equal("admin@staging.test", admin.Username, "the environment overlay wins");
            Check.Equal("local", admin.Password, "a property the overlay leaves out keeps the base file's value");

            var fromCode = StoreWith(settings, builder => builder.Add("users:admin:password", "from-code"))
                .Get<TestUser>("admin");

            Check.Equal("from-code", fromCode.Password, "a value added from code wins over the files");

            Environment.SetEnvironmentVariable("PRECEPT_TESTDATA__USERS__ADMIN__PASSWORD", "from-the-build");
            try
            {
                var overridden = StoreWith(settings, configure: null).Get<TestUser>("admin");

                Check.Equal("from-the-build", overridden.Password, "the environment variable wins over both files");
                Check.Equal("admin@staging.test", overridden.Username, "and leaves the rest alone");
            }
            finally
            {
                Environment.SetEnvironmentVariable("PRECEPT_TESTDATA__USERS__ADMIN__PASSWORD", null);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Test("The same path added twice from code keeps the last value")]
    public void LastValueAddedWins()
    {
        var store = StoreWith(
            builder => builder.Add("users:admin:password", "second"),
            ("users:admin:password", "first"));

        Check.Equal("second", store.Value("users:admin:password"), "a duplicate path overrides rather than throwing");
    }

    [Test("Dynamic tokens are expanded when the value is read")]
    public void TokensExpand()
    {
        var store = StoreWith(
            ("t:guid", "{{guid}}"),
            ("t:fixed", "{{random:10-10}}"),
            ("t:year", "{{now:yyyy}}"),
            ("t:today", "{{today}}"),
            ("t:yesterday", "{{yesterday}}"),
            ("t:tomorrow", "{{tomorrow:+1d}}"),
            ("t:padded", "id-{{digits:4}}-x"),
            ("t:reference", "{{ref:users:admin:username}}"),
            ("users:admin:username", "admin@acme.test"));

        Check.True(Guid.TryParse(store.Value("t:guid"), out _), "{{guid}} produces a guid");
        Check.Equal("10", store.Value("t:fixed"), "{{random}} respects an inclusive range");
        Check.Equal(DateTime.UtcNow.Year.ToString(), store.Value("t:year"), "{{now}} takes a format");

        var today = DateTime.ParseExact(store.Value("t:today"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        Check.Equal(DateTime.UtcNow.Date, today, "{{today}} is today's date with no time part");
        Check.Equal(today.AddDays(-1), DateTime.ParseExact(store.Value("t:yesterday"), "yyyy-MM-dd", CultureInfo.InvariantCulture), "{{yesterday}} is one day back");
        Check.Equal(today.AddDays(2), DateTime.ParseExact(store.Value("t:tomorrow"), "yyyy-MM-dd", CultureInfo.InvariantCulture), "{{tomorrow}} shifts like the others");
        Check.Equal("id-", store.Value("t:padded")[..3], "text before a token is kept");
        Check.Equal(9, store.Value("t:padded").Length, "and after it: 'id-' + four digits + '-x'");
        Check.Equal("admin@acme.test", store.Value("t:reference"), "{{ref}} reads another value");
    }

    [Test("An environment variable token falls back when the variable is not set")]
    public void EnvironmentTokenFallback()
    {
        var store = StoreWith(("t:build", "{{env:PRECEPT_TEST_NO_SUCH_VARIABLE|local}}"));

        Check.Equal("local", store.Value("t:build"), "the fallback after the pipe");
    }

    [Test("An unknown token is reported with the ones that exist")]
    public void UnknownTokenIsExplained()
    {
        var error = Check.Throws<InvalidOperationException>(
            () => StoreWith(("t:value", "{{nonsense}}")).Value("t:value"),
            "unknown token");

        Check.Contains("nonsense", error.Message, "names the token");
        Check.Contains("unique", error.Message, "lists the known tokens");
    }

    [Test("A token of the project's own is expanded like any built-in")]
    public void CustomToken()
    {
        var store = StoreWith(
            builder => builder.AddToken("vin", c => $"VIN-{c.Argument}"),
            ("vehicles:van:vin", "{{vin:BMW}}"));

        Check.Equal("VIN-BMW", store.Get<Vehicle>("van").Vin, "the registered token ran");
    }

    [Test("A reference that points back at itself is caught")]
    public void CircularReferenceIsCaught()
    {
        var store = StoreWith(("t:a", "{{ref:t:b}}"), ("t:b", "{{ref:t:a}}"));

        Check.Contains(
            "ref",
            Check.Throws<InvalidOperationException>(() => store.Value("t:a"), "a cycle").Message,
            "the message points at the reference");
    }

    [Test("Generated values stay the same for the length of one test")]
    public void GeneratedValuesAreStableWithinATest()
    {
        var store = StoreWith(("clients:new:email", "buyer-{{unique}}@acme.test"));
        var (_, scope) = EnterTest(store);

        using (scope)
        {
            var first = store.Get<Client>("new").Email;
            var second = store.Get<Client>("new").Email;
            var explicitlyNew = store.New<Client>("new").Email;

            Check.Equal(first, second, "the same item is returned for the rest of the test");
            Check.False(first == explicitlyNew, "New() generates a fresh one");
        }
    }

    [Test("Named unique values are independent of each other")]
    public void NamedUniqueValues()
    {
        var store = StoreWith(("t:buyer", "{{unique:buyer}}"), ("t:seller", "{{unique:seller}}"));
        var (_, scope) = EnterTest(store);

        using (scope)
        {
            Check.False(store.Value("t:buyer") == store.Value("t:seller"), "different names, different values");
            Check.Equal(store.Value("t:buyer"), store.Value("t:buyer"), "the same name is stable");
        }
    }

    [Test("A generator is remembered under a # name for the rest of the test")]
    public void MemoisedGenerator()
    {
        var store = StoreWith(
            ("t:code", "{{digits:6#code}}"),
            ("t:again", "X-{{digits:6#code}}"),
            ("t:other", "{{digits:6#other}}"),
            ("t:fresh", "{{digits:12}}"),
            ("t:nameless", "{{digits:6#}}"));
        var (_, scope) = EnterTest(store);

        using (scope)
        {
            var code = store.Value("t:code");

            Check.Equal(6, code.Length, "a remembered token expands as the plain one does");
            Check.Equal("X-" + code, store.Value("t:again"), "the same name gives the same value wherever it appears");
            Check.False(code == store.Value("t:other"), "a different name is a different value");
            Check.False(store.Value("t:fresh") == store.Value("t:fresh"), "and a token with no name is drawn afresh every time");
            Check.Contains(
                "names nothing",
                Check.Throws<InvalidOperationException>(() => store.Value("t:nameless"), "a bare '#'").Message,
                "a '#' with no name after it is a mistake, not an anonymous memo");
        }
    }

    [Test("{{run}} is one value for the whole run, whichever test asks")]
    public void RunToken()
    {
        var store = StoreWith(("t:run", "{{run}}"));
        var outsideATest = store.Value("t:run");
        var (_, scope) = EnterTest(store);

        using (scope)
        {
            Check.Equal(outsideATest, store.Value("t:run"), "a test sees the value the run has");
            Check.Equal(outsideATest, store.New<string>("t:run"), "and so does a fresh scope");
        }

        Check.Equal(8, outsideATest.Length, "eight characters, like {{unique}}");
        Check.False(outsideATest == StoreWith(("t:run", "{{run}}")).Value("t:run"), "another store is another run");
    }

    [Test("Domain generators: a choice, a decimal, a boolean, a date in a range, hex and upper case")]
    public void DomainGenerators()
    {
        var store = StoreWith(
            ("t:colour", "{{pick:red|green|blue}}"),
            ("t:price", "{{decimal:1.00-99.99}}"),
            ("t:whole", "{{decimal:5-5}}"),
            ("t:flag", "{{bool}}"),
            ("t:birth", "{{date:-80y:-18y}}"),
            ("t:fixed", "{{date:2024-03-01:2024-03-01:dd/MM/yyyy}}"),
            ("t:hex", "{{hex:8}}"),
            ("t:code", "{{alphanumeric:5:upper}}"));

        Check.True(new[] { "red", "green", "blue" }.Contains(store.Value("t:colour")), "{{pick}} chooses one of the options");

        var price = store.Value("t:price");
        var parsed = decimal.Parse(price, CultureInfo.InvariantCulture);
        Check.True(parsed >= 1.00m && parsed <= 99.99m, "{{decimal}} stays inside the range");
        Check.Equal(2, price.Length - price.IndexOf('.', StringComparison.Ordinal) - 1, "with the decimal places the bounds were written with");
        Check.Equal("5", store.Value("t:whole"), "and none when they had none");

        Check.True(store.Value("t:flag") is "true" or "false", "{{bool}} is one or the other, spelled the way JSON spells them");

        var today = DateTime.UtcNow.Date;
        var birth = DateTime.ParseExact(store.Value("t:birth"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        Check.True(birth >= today.AddYears(-80) && birth <= today.AddYears(-18), "{{date}} lands between its two offsets");
        Check.Equal("01/03/2024", store.Value("t:fixed"), "{{date}} takes absolute bounds and a format");

        var hex = store.Value("t:hex");
        Check.True(hex.Length == 8 && hex.All(char.IsAsciiHexDigitLower), "{{hex}} is lower-case hexadecimal");

        var code = store.Value("t:code");
        Check.True(code.Length == 5 && code.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c)), "':upper' upper-cases the text");
    }

    [Test("Calendar offsets go through the calendar")]
    public void CalendarOffsets()
    {
        var store = StoreWith(
            ("t:year", "{{today:-1y}}"),
            ("t:month", "{{today:+1M}}"),
            ("t:week", "{{today:-1w}}"));
        var today = DateTime.UtcNow.Date;

        Check.Equal(today.AddYears(-1), Read("t:year"), "a year back is the same date last year, leap days or not");
        Check.Equal(today.AddMonths(1), Read("t:month"), "'M' is a month, where 'm' is a minute");
        Check.Equal(today.AddDays(-7), Read("t:week"), "'w' is a week");

        DateTime Read(string path) =>
            DateTime.ParseExact(store.Value(path), "yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    [Test("A value or a template is read as a typed scalar, invariantly")]
    public void TypedScalars()
    {
        var store = StoreWith(
            ("t:quantity", "{{random:7-7}}"),
            ("t:price", "{{decimal:1.50-1.50}}"),
            ("t:flag", "true"),
            ("t:when", "{{today:-18y}}"));
        var today = DateTime.UtcNow.Date;

        // A culture that writes a decimal comma is the one that would break a parse left to the
        // machine; the conversion must not care where the run happens.
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            Check.Equal(7, store.Value<int>("t:quantity"), "a value is expanded and then read as an int");
            Check.Equal(1.50m, store.Value<decimal>("t:price"), "a decimal is read with a point, whatever the machine writes");
            Check.True(store.Value<bool>("t:flag"), "a bool");
            Check.Equal(DateOnly.FromDateTime(today.AddYears(-18)), store.Value<DateOnly>("t:when"), "a date token becomes a DateOnly");

            Check.Equal(7, store.Resolve<int>("{{random:7-7}}"), "a template of your own is resolved and then read as an int");
            Check.Equal(1.50m, store.Resolve<decimal>("{{decimal:1.50-1.50}}"), "invariantly, like a value");
            Check.Equal(today.AddDays(2), store.Resolve<DateTime>("{{tomorrow:+1d}}"), "a DateTime from a date token");
            Check.Equal("7 items", store.Resolve<string>("{{random:7-7}} items"), "and a string is the same as Resolve");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Check.Contains(
            "Template 'Age {{random:7-7}}' resolved to 'Age 7', which is not a valid 'Int32'",
            Check.Throws<InvalidOperationException>(() => store.Resolve<int>("Age {{random:7-7}}"), "text that is not a number").Message,
            "the message names the template and what it became, not just the failed parse");
        Check.Contains(
            "Test data at 't:quantity' is",
            Check.Throws<InvalidOperationException>(() => store.Value<Guid>("t:quantity"), "a number is not a guid").Message,
            "and a value is reported against its path");
    }

    [Test("A backslash keeps the braces literal")]
    public void EscapedBraces()
    {
        var store = StoreWith(("t:template", @"Hello \{{name}}, {{digits:2}}"));

        var value = store.Value("t:template");

        Check.True(value.StartsWith("Hello {{name}}, ", StringComparison.Ordinal), "the escaped token is copied without its backslash");
        Check.Equal(18, value.Length, "and the token after it still expands");
    }

    [Test("Created data is removed when the test ends")]
    public async Task FactoryCleanupRunsWithTheTest()
    {
        var deleted = new List<string>();

        var store = StoreWith(
            builder => builder.Factory<Client>(
                create: (_, template) =>
                {
                    template.Id = "srv-1";
                    return Task.FromResult(template);
                },
                delete: (_, client) =>
                {
                    deleted.Add(client.Id);
                    return Task.CompletedTask;
                }),
            ("clients:new:name", "Acme {{unique}}"));

        var (context, scope) = EnterTest(store);

        using (scope)
        {
            var client = await store.CreateAsync<Client>("new");

            Check.Equal("srv-1", client.Id, "the factory's result is returned");
            Check.Contains("Acme ", client.Name, "the template came from the data set");
            Check.Equal(0, deleted.Count, "nothing is removed while the test is running");

            await context.DisposeResourcesAsync();
        }

        Check.Equal(1, deleted.Count, "the factory's delete ran when the test ended");
        Check.Equal("srv-1", deleted[0], "with what was created");
    }

    [Test("GetOrCreate creates once per test, Create creates every time")]
    public async Task GetOrCreateIsOncePerTest()
    {
        var created = 0;

        var store = StoreWith(builder => builder.Factory<Client>((_, template) =>
        {
            template.Id = $"srv-{++created}";
            return Task.FromResult(template);
        }));

        var (_, scope) = EnterTest(store);

        using (scope)
        {
            var first = await store.GetOrCreateAsync<Client>();
            var second = await store.GetOrCreateAsync<Client>();
            await store.CreateAsync<Client>();

            Check.Equal(first.Id, second.Id, "the scenario's second ask returns the first client");
            Check.Equal(2, created, "CreateAsync still creates another one");
        }
    }

    [Test("Run-scoped data is created once and removed when the store is disposed")]
    public async Task SharedDataLivesForTheRun()
    {
        var created = 0;
        var deleted = 0;

        var store = StoreWith(builder => builder.Factory<Client>(
            create: (_, template) =>
            {
                template.Id = $"srv-{++created}";
                return Task.FromResult(template);
            },
            delete: (_, _) =>
            {
                deleted++;
                return Task.CompletedTask;
            }));

        var first = await store.SharedAsync<Client>();
        var second = await store.SharedAsync<Client>();

        Check.Equal(first.Id, second.Id, "one instance for the whole run");
        Check.Equal(1, created, "created only once");
        Check.Equal(0, deleted, "kept until the run ends");

        await store.DisposeAsync();

        Check.Equal(1, deleted, "removed when the run ends");
    }

    [Test("A missing factory says how to register one")]
    public async Task MissingFactoryIsExplained()
    {
        try
        {
            await StoreWith().CreateAsync<Client>();
        }
        catch (InvalidOperationException ex)
        {
            Check.Contains("AddPreceptTestData", ex.Message, "the message says where to register it");
            return;
        }

        throw new PreceptAssertionException("Expected CreateAsync to fail without a registered factory.");
    }

    [Test("A pooled item is held until it is released")]
    public async Task PoolLeasesExclusively()
    {
        var store = StoreWith(("drivers:0:username", "d1"), ("drivers:1:username", "d2"));

        var first = await store.LeaseAsync<TestUser>("drivers");
        var second = await store.LeaseAsync<TestUser>("drivers");

        Check.False(first.Value.Username == second.Value.Username, "two leases never hand out the same item");

        var exhausted = await Check.ThrowsAsync<PreceptInconclusiveException>(
            () => store.LeaseAsync<TestUser>("drivers", TimeSpan.FromMilliseconds(50)),
            "every item is already leased");

        Check.Contains("pool", exhausted.Message, "the message explains what ran out");

        await first.DisposeAsync();

        var third = await store.LeaseAsync<TestUser>("drivers", TimeSpan.FromMilliseconds(50));
        Check.Equal(first.Value.Username, third.Value.Username, "the released item comes back around");

        await second.DisposeAsync();
        await third.DisposeAsync();
    }

    [Test("A lease is released when the test ends")]
    public async Task LeaseIsReleasedWithTheTest()
    {
        var store = StoreWith(("drivers:0:username", "d1"));
        var (context, scope) = EnterTest(store);

        using (scope)
        {
            var lease = await store.LeaseAsync<TestUser>("drivers");
            Check.Equal("d1", lease.Value.Username, "the only item in the pool");

            await context.DisposeResourcesAsync();
        }

        var next = await store.LeaseAsync<TestUser>("drivers", TimeSpan.FromMilliseconds(50));
        Check.Equal("d1", next.Value.Username, "available again once the test that held it ended");
    }

    [Test("The facade explains itself when the module was never registered")]
    public void UnregisteredModuleIsExplained()
    {
        var empty = new ServiceCollection().BuildServiceProvider();

        Check.Contains(
            "AddPreceptTestData",
            Check.Throws<InvalidOperationException>(() => TestData.From(empty), "not registered").Message,
            "the message says how to register the module");
    }
}
