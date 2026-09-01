using System.Data;
using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;

namespace Precept.Data;

/// <summary>
/// Database access for tests: seeding fixtures, and asserting against what the system under test
/// actually wrote.
/// </summary>
/// <remarks>
/// Precept deliberately does not depend on a specific ADO.NET provider. The test project registers the
/// one it uses, so the same module serves SQL Server, PostgreSQL, MySQL or SQLite.
/// </remarks>
/// <example>
/// <code>
/// // In IPreceptStartup:
/// services.AddPreceptData(cs => new NpgsqlConnection(cs));
///
/// // In a step:
/// var count = await Db.ScalarAsync&lt;long&gt;("select count(*) from orders where customer = @c", ("c", "acme"));
/// </code>
/// </example>
public static class Db
{
    /// <summary>
    /// The connection for the current test on the named database, opened on first use and closed
    /// when the test ends.
    /// </summary>
    /// <param name="database">
    /// Key into <see cref="PreceptSettings.ConnectionStrings"/>. Defaults to <c>Default</c>.
    /// </param>
    public static async Task<DbConnection> ConnectionAsync(string database = "Default")
    {
        var test = PreceptTestContext.Current
            ?? throw new InvalidOperationException(
                "No test is running. Precept.Data can only be used from inside a test, step or scenario hook.");

        var key = $"precept.data.connection.{database}";
        if (test.Get<DbConnection>(key) is { } existing)
        {
            return existing;
        }

        var factory = test.Services.GetService(typeof(DbConnectionSource)) as DbConnectionSource
            ?? throw new InvalidOperationException(
                "Precept.Data is not registered. Call services.AddPreceptData(...) from your IPreceptStartup.");

        var connection = factory.Create(database);
        await connection.OpenAsync(test.CancellationToken).ConfigureAwait(false);

        test.Set(key, connection);
        test.RegisterForDisposal(connection);
        return connection;
    }

    /// <summary>Runs a statement and returns the number of rows affected.</summary>
    public static async Task<int> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = await CreateCommandAsync(sql, "Default", parameters).ConfigureAwait(false);
        return await command.ExecuteNonQueryAsync(Token()).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a query and returns the first column of the first row, converted to
    /// <typeparamref name="T"/> — which absorbs the provider's own types, so a <c>count(*)</c> that
    /// SQLite hands back as a <see cref="long"/> still reads as the <see cref="int"/> a step asked
    /// for. A query that matched nothing, or whose value was NULL, yields the type's default.
    /// </summary>
    public static async Task<T> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = await CreateCommandAsync(sql, "Default", parameters).ConfigureAwait(false);
        var value = await command.ExecuteScalarAsync(Token()).ConfigureAwait(false);

        if (value is null || value is DBNull)
        {
            return default!;
        }

        return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Runs a query and returns every row as a case-insensitive column/value map — the shape that
    /// compares naturally against a Gherkin data table.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> QueryAsync(
        string sql,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = await CreateCommandAsync(sql, "Default", parameters).ConfigureAwait(false);
        await using var reader = await command.ExecuteReaderAsync(Token()).ConfigureAwait(false);

        var rows = new List<IReadOnlyDictionary<string, object?>>();

        while (await reader.ReadAsync(Token()).ConfigureAwait(false))
        {
            var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
            {
                row[reader.GetName(i)] = await reader.IsDBNullAsync(i, Token()).ConfigureAwait(false)
                    ? null
                    : reader.GetValue(i);
            }

            rows.Add(row);
        }

        PreceptTestContext.Current?.Log($"Query returned {rows.Count} row(s).");
        return rows;
    }

    /// <summary>Asserts that a query returns exactly <paramref name="expected"/> rows.</summary>
    public static async Task ShouldReturnRowCountAsync(
        string sql,
        int expected,
        params (string Name, object? Value)[] parameters)
    {
        var rows = await QueryAsync(sql, parameters).ConfigureAwait(false);
        if (rows.Count != expected)
        {
            throw new PreceptAssertionException(
                $"Expected {expected} row(s) but the query returned {rows.Count}.{Environment.NewLine}SQL: {sql}");
        }
    }

    /// <summary>Runs the test's work inside a transaction that is always rolled back.</summary>
    /// <remarks>
    /// The most reliable way to keep a shared test database clean: the system under test sees the
    /// writes, and nothing survives the test.
    /// </remarks>
    public static async Task InRolledBackTransactionAsync(Func<DbTransaction, Task> work, string database = "Default")
    {
        ArgumentNullException.ThrowIfNull(work);

        var connection = await ConnectionAsync(database).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(Token()).ConfigureAwait(false);

        try
        {
            await work(transaction).ConfigureAwait(false);
        }
        finally
        {
            await transaction.RollbackAsync(Token()).ConfigureAwait(false);
        }
    }

    private static async Task<DbCommand> CreateCommandAsync(
        string sql,
        string database,
        (string Name, object? Value)[] parameters)
    {
        var connection = await ConnectionAsync(database).ConfigureAwait(false);

        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandType = CommandType.Text;

        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }

        return command;
    }

    private static CancellationToken Token() => PreceptTestContext.Current?.CancellationToken ?? CancellationToken.None;
}

/// <summary>Creates connections for the databases the test project has configured.</summary>
public sealed class DbConnectionSource
{
    private readonly PreceptSettings _settings;
    private readonly Func<string, DbConnection> _connectionFactory;

    public DbConnectionSource(PreceptSettings settings, Func<string, DbConnection> connectionFactory)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
    }

    /// <summary>Creates an unopened connection to the named database.</summary>
    public DbConnection Create(string database)
    {
        if (!_settings.ConnectionStrings.TryGetValue(database, out var connectionString))
        {
            var known = _settings.ConnectionStrings.Count == 0
                ? "none are configured"
                : string.Join(", ", _settings.ConnectionStrings.Keys);

            throw new InvalidOperationException(
                $"No connection string named '{database}'. Add one under ConnectionStrings in precept.json ({known}).");
        }

        return _connectionFactory(connectionString);
    }
}

/// <summary>Registers the data module.</summary>
public static class PreceptDataServiceCollectionExtensions
{
    /// <summary>
    /// Adds database access, using <paramref name="connectionFactory"/> to build connections from a
    /// connection string.
    /// </summary>
    /// <example>
    /// <code>services.AddPreceptData(cs =&gt; new SqlConnection(cs));</code>
    /// </example>
    public static IServiceCollection AddPreceptData(
        this IServiceCollection services,
        Func<string, DbConnection> connectionFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connectionFactory);

        services.AddSingleton(provider => new DbConnectionSource(
            provider.GetRequiredService<PreceptSettings>(),
            connectionFactory));

        return services;
    }
}
