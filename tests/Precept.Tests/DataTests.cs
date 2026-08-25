using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Precept.Data;

namespace Precept.Tests;

/// <summary>
/// Covers the data module: which connection string a database name resolves to, how one connection
/// is shared by a test and closed with it, what a query makes of the rows it read, and the
/// transaction that is always rolled back.
/// </summary>
/// <remarks>
/// Driven against SQLite in-memory rather than a fake connection. Precept.Data is provider-agnostic
/// and does almost nothing on its own — what it has to get right is how a real ADO.NET provider
/// behaves: a rollback that really discards, a DBNull arriving as null, a provider's own integer
/// type converting to the one the step asked for. A fake would only assert what the module already
/// believes. The database is private to each connection and disappears with it, so there is nothing
/// to clean up between tests.
/// </remarks>
[TestSuite("Data")]
[TestCategory("unit")]
public class DataTests
{
    // ---------------------------------------------------------------------------------------
    // Resolving a database name
    // ---------------------------------------------------------------------------------------

    [Test("A named database resolves to its connection string, not its name")]
    public void ConnectionStringIsResolvedByName()
    {
        string? seen = null;
        var source = new DbConnectionSource(
            SettingsWith(("Default", "Data Source=primary"), ("Reporting", "Data Source=warehouse")),
            connectionString =>
            {
                seen = connectionString;
                return new SqliteConnection("Data Source=:memory:");
            });

        using var connection = source.Create("Reporting");

        Check.Equal("Data Source=warehouse", seen!, "the factory is handed the connection string");
    }

    [Test("A database name is matched however it is cased")]
    public void DatabaseNamesAreCaseInsensitive()
    {
        string? seen = null;
        var source = new DbConnectionSource(
            SettingsWith(("Reporting", "Data Source=warehouse")),
            cs => { seen = cs; return new SqliteConnection("Data Source=:memory:"); });

        using var connection = source.Create("reporting");

        Check.Equal("Data Source=warehouse", seen!, "the casing in a step need not match precept.json");
    }

    [Test("An unknown database says which ones are configured")]
    public void UnknownDatabaseListsTheKnownOnes()
    {
        var source = new DbConnectionSource(
            SettingsWith(("Default", "Data Source=primary"), ("Reporting", "Data Source=warehouse")),
            _ => new SqliteConnection("Data Source=:memory:"));

        var failure = Check.Throws<InvalidOperationException>(
            () => source.Create("Audit"),
            "there is no Audit database");

        Check.Contains("'Audit'", failure.Message, "the name that was asked for");
        Check.Contains("Default, Reporting", failure.Message, "and the ones that exist, so a typo is visible");
        Check.Contains("ConnectionStrings", failure.Message, "and where to add it");
    }

    [Test("No databases at all reads as such rather than as an empty list")]
    public void NoDatabasesConfiguredSaysSo()
    {
        var source = new DbConnectionSource(SettingsWith(), _ => new SqliteConnection("Data Source=:memory:"));

        var failure = Check.Throws<InvalidOperationException>(
            () => source.Create("Default"),
            "the module was registered but never configured");

        Check.Contains("none are configured", failure.Message, "which is a different mistake from a misspelled name");
    }

    [Test("Connection strings are read from the root of precept.json")]
    public void ConnectionStringsBindFromTheRoot()
    {
        // ConnectionStrings is the deliberate exception to settings living in their own module's
        // section: it stays where the .NET convention puts it.
        var settings = PreceptSettings.FromConfiguration(new ConfigurationBuilder()
            .AddInMemoryCollection([
                new KeyValuePair<string, string?>("ConnectionStrings:Default", "Data Source=primary"),
            ])
            .Build());

        Check.Equal("Data Source=primary", settings.ConnectionStrings["default"], "bound, and matched case-insensitively");
    }

    [Test("The module registers a connection source built from the run's settings")]
    public void ModuleRegistersTheSource()
    {
        var services = new ServiceCollection();
        services.AddSingleton(SettingsWith(("Default", "Data Source=primary")));
        services.AddPreceptData(_ => new SqliteConnection("Data Source=:memory:"));

        using var provider = services.BuildServiceProvider();

        Check.True(provider.GetService<DbConnectionSource>() is not null, "resolvable from the container");
    }

    // ---------------------------------------------------------------------------------------
    // The connection a test gets
    // ---------------------------------------------------------------------------------------

    [Test("One test gets one open connection, however often it asks")]
    public async Task ConnectionIsOpenedOnceAndShared()
    {
        var opened = 0;
        var (context, scope) = EnterTest(onCreate: () => opened++);

        using (scope)
        {
            var first = await Db.ConnectionAsync();
            var second = await Db.ConnectionAsync();

            Check.True(ReferenceEquals(first, second), "the second ask gets the connection the first opened");
            Check.Equal(1, opened, "and no second connection was made");
            Check.Equal(System.Data.ConnectionState.Open, first.State, "opened on first use");

            await context.DisposeResourcesAsync();
            Check.Equal(System.Data.ConnectionState.Closed, first.State, "and closed when the test ends");
        }
    }

    [Test("Each named database gets its own connection")]
    public async Task NamedDatabasesAreSeparateConnections()
    {
        var (_, scope) = EnterTest(("Default", ":memory:"), ("Reporting", ":memory:"));

        using (scope)
        {
            var primary = await Db.ConnectionAsync();
            var warehouse = await Db.ConnectionAsync("Reporting");

            Check.False(ReferenceEquals(primary, warehouse), "a query against one does not run against the other");
        }
    }

    [Test("Used outside a test, the module says so rather than throwing a null reference")]
    public async Task NoTestIsAnActionableFailure()
    {
        var failure = await OutsideAnyTestAsync(() => Db.ConnectionAsync());

        Check.Contains("No test is running", failure.Message, "the reason");
        Check.Contains("Precept.Data", failure.Message, "and which module said it");
    }

    [Test("Used without being registered, the module says how to register it")]
    public async Task UnregisteredModuleNamesItsRegistration()
    {
        var context = new PreceptTestContext(
            "data-1", "a data test", "Precept.Tests.DataTests", "Queries", [],
            new ServiceCollection().BuildServiceProvider(), CancellationToken.None);

        using (PreceptTestContext.Enter(context))
        {
            var failure = await Check.ThrowsAsync<InvalidOperationException>(
                () => Db.ConnectionAsync(),
                "AddPreceptData was never called");

            Check.Contains("AddPreceptData", failure.Message, "the call to add to IPreceptStartup");
        }
    }

    // ---------------------------------------------------------------------------------------
    // Running statements
    // ---------------------------------------------------------------------------------------

    [Test("A statement reports the rows it changed, with its parameters bound by name")]
    public async Task ExecuteBindsParametersAndCountsRows()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();

            var affected = await Db.ExecuteAsync(
                "update orders set status = @status where customer = @customer",
                ("@status", "Shipped"),
                ("@customer", "acme"));

            Check.Equal(2, affected, "acme has two orders and globex's is untouched");
            Check.Equal(1L, await Db.ScalarAsync<long>("select count(*) from orders where status = 'Pending'"), "globex's");
        }
    }

    [Test("A parameter carrying null is sent as SQL NULL, not skipped")]
    public async Task NullParametersBecomeDbNull()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();

            await Db.ExecuteAsync("insert into orders (customer, status, total) values (@c, @s, @t)",
                ("@c", "initech"), ("@s", "Pending"), ("@t", null));

            Check.Equal(1L, await Db.ScalarAsync<long>("select count(*) from orders where total is null"), "stored as NULL");
        }
    }

    [Test("A scalar is converted to the type the step asked for")]
    public async Task ScalarConvertsToTheRequestedType()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();

            // SQLite hands back Int64 and Double whatever the column says, which is exactly the
            // provider difference the conversion exists to absorb.
            Check.Equal(3, await Db.ScalarAsync<int>("select count(*) from orders"), "an int, from the provider's long");
            Check.Equal(3L, await Db.ScalarAsync<long>("select count(*) from orders"), "or a long, unchanged");
            Check.Equal("acme", await Db.ScalarAsync<string>("select customer from orders order by id"), "a string");
            Check.Equal(19.5m, await Db.ScalarAsync<decimal>("select total from orders order by id"), "a decimal, from the provider's double");
        }
    }

    [Test("A scalar over no rows, or over NULL, is the type's default")]
    public async Task ScalarWithoutAValueIsDefault()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();

            Check.Equal(0, await Db.ScalarAsync<int>("select id from orders where customer = 'nobody'"), "no rows");
            Check.True(await Db.ScalarAsync<string?>("select customer from orders where 1 = 0") is null, "no rows, reference type");
            Check.True(await Db.ScalarAsync<int?>("select nullif(1, 1)") is null, "a SQL NULL into a nullable");
        }
    }

    // ---------------------------------------------------------------------------------------
    // Reading rows
    // ---------------------------------------------------------------------------------------

    [Test("A query comes back as column maps, matched however the columns are cased")]
    public async Task QueryReturnsCaseInsensitiveColumnMaps()
    {
        var (context, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();

            var rows = await Db.QueryAsync("select customer, status from orders where customer = @c order by id", ("@c", "acme"));

            Check.Equal(2, rows.Count, "acme's orders");
            Check.Equal("acme", (string)rows[0]["CUSTOMER"]!, "the casing a Gherkin table uses need not match the schema");
            Check.Equal("Pending", (string)rows[0]["status"]!, "nor the casing the query used");
            Check.Contains("Query returned 2 row(s).", string.Join("|", context.Messages), "and the read is traceable from the report");
        }
    }

    [Test("A NULL column arrives as null rather than as DBNull")]
    public async Task NullColumnsAreNull()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();
            await Db.ExecuteAsync("insert into orders (customer, status, total) values ('initech', 'Pending', null)");

            var row = (await Db.QueryAsync("select total from orders where customer = 'initech'")).Single();

            Check.True(row["total"] is null, "a step comparing against null does not have to know about DBNull");
        }
    }

    [Test("A query that matches nothing is an empty list, not a failure")]
    public async Task EmptyQueryIsAnEmptyList()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();

            Check.Equal(0, (await Db.QueryAsync("select * from orders where customer = 'nobody'")).Count, "no rows");
        }
    }

    [Test("A row count assertion names both numbers and the query that produced them")]
    public async Task RowCountAssertion()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();

            await Db.ShouldReturnRowCountAsync("select * from orders where customer = @c", 2, ("@c", "acme"));

            var failure = await Check.ThrowsAsync<PreceptAssertionException>(
                () => Db.ShouldReturnRowCountAsync("select * from orders where customer = @c", 5, ("@c", "acme")),
                "acme has two orders, not five");

            Check.Contains("Expected 5 row(s) but the query returned 2", failure.Message, "both numbers");
            Check.Contains("SQL: select * from orders where customer = @c", failure.Message, "and the query, so it can be run by hand");
        }
    }

    // ---------------------------------------------------------------------------------------
    // The transaction that never commits
    // ---------------------------------------------------------------------------------------

    [Test("Writes inside a rolled-back transaction are visible inside it and gone after")]
    public async Task TransactionIsRolledBack()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();

            await Db.InRolledBackTransactionAsync(async transaction =>
            {
                await using var command = transaction.Connection!.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "insert into orders (customer, status, total) values ('initech', 'Pending', 1)";
                await command.ExecuteNonQueryAsync();

                await using var count = transaction.Connection!.CreateCommand();
                count.Transaction = transaction;
                count.CommandText = "select count(*) from orders";
                Check.Equal(4L, (long)(await count.ExecuteScalarAsync())!, "the system under test sees its own write");
            });

            Check.Equal(3L, await Db.ScalarAsync<long>("select count(*) from orders"), "and nothing survived the test");
        }
    }

    [Test("A failure inside the transaction still rolls it back, and still reaches the test")]
    public async Task TransactionRollsBackOnFailure()
    {
        var (_, scope) = EnterTest();

        using (scope)
        {
            await SeedAsync();

            var failure = await Check.ThrowsAsync<InvalidOperationException>(
                () => Db.InRolledBackTransactionAsync(async transaction =>
                {
                    await using var command = transaction.Connection!.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "delete from orders";
                    await command.ExecuteNonQueryAsync();

                    throw new InvalidOperationException("the step failed after writing");
                }),
                "the work threw and the test must see why");

            Check.Equal("the step failed after writing", failure.Message, "the original failure, not a cleanup one");
            Check.Equal(3L, await Db.ScalarAsync<long>("select count(*) from orders"), "and the delete was discarded");
        }
    }

    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Runs <paramref name="work"/> where no test is running. This suite runs on Precept, so there
    /// is always an ambient context on this thread — suppressing the flow is what puts a call where
    /// a global hook or a stray background thread would make it, which is the case these failures
    /// are written for.
    /// </summary>
    /// <remarks>
    /// The task is started inside the suppression and awaited outside it: an <c>await</c> inside
    /// resumes on another thread, and <see cref="AsyncFlowControl"/> can only be undone on the one
    /// that created it.
    /// </remarks>
    private static Task<InvalidOperationException> OutsideAnyTestAsync(Func<Task> work)
    {
        using (ExecutionContext.SuppressFlow())
        {
            return Task.Run(() =>
                Check.ThrowsAsync<InvalidOperationException>(work, "there is no test to hang this on"));
        }
    }

    private static PreceptSettings SettingsWith(params (string Name, string ConnectionString)[] databases)
    {
        var settings = PreceptSettings.FromConfiguration(new ConfigurationBuilder().Build());

        foreach (var (name, connectionString) in databases)
        {
            settings.ConnectionStrings[name] = connectionString;
        }

        return settings;
    }

    private static async Task SeedAsync()
    {
        await Db.ExecuteAsync("""
            create table orders (
                id integer primary key autoincrement,
                customer text not null,
                status text not null,
                total real
            )
            """);

        await Db.ExecuteAsync("""
            insert into orders (customer, status, total) values
                ('acme', 'Pending', 19.5),
                ('acme', 'Pending', 4.25),
                ('globex', 'Pending', 100.0)
            """);
    }

    private static (PreceptTestContext Context, IDisposable Scope) EnterTest(
        params (string Name, string File)[] databases) =>
        EnterTest(onCreate: null, databases);

    private static (PreceptTestContext Context, IDisposable Scope) EnterTest(
        Action? onCreate,
        params (string Name, string File)[] databases)
    {
        var settings = SettingsWith(databases.Length == 0
            ? [("Default", "Data Source=:memory:")]
            : [.. databases.Select(d => (d.Name, $"Data Source={d.File}"))]);

        var services = new ServiceCollection();
        services.AddSingleton(settings);
        services.AddPreceptData(connectionString =>
        {
            onCreate?.Invoke();
            return new SqliteConnection(connectionString);
        });

        var context = new PreceptTestContext(
            "data-1",
            "a data test",
            "Precept.Tests.DataTests",
            "Queries",
            [],
            services.BuildServiceProvider(),
            CancellationToken.None);

        return (context, new TestScope(context));
    }

    /// <summary>
    /// Leaves the ambient context and then disposes what the test opened, in that order — the same
    /// order the runner uses, and the one that lets a disposal assert against an already-closed
    /// connection without a second context being entered underneath it.
    /// </summary>
    private sealed class TestScope(PreceptTestContext context) : IDisposable
    {
        private readonly IDisposable _ambient = PreceptTestContext.Enter(context);

        public void Dispose()
        {
            _ambient.Dispose();
            context.DisposeResourcesAsync().GetAwaiter().GetResult();
        }
    }
}
