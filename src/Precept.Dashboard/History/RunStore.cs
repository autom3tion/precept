using System.Globalization;
using Microsoft.Data.Sqlite;
using Precept.Dashboard.Projects;

namespace Precept.Dashboard.History;

/// <summary>
/// The dashboard's own copy of every run's results, in one SQLite file beside its address file. A
/// run's record lives beside the built app and goes with the next clean build, or when twenty newer
/// runs have been written; this is what makes a run last.
/// </summary>
/// <remarks>
/// One connection, used under one lock: the watcher writes and page commands read, and neither is
/// frequent enough to be worth a second connection and the locking rules that come with it.
/// </remarks>
internal sealed class RunStore : IDisposable
{
    public const string FileName = "dashboard.db";
    public const int SchemaVersion = 1;
    public const int DefaultRetentionDays = 90;

    public static readonly IReadOnlyList<int> AllowedRetentionDays = [30, 90, 180, 365];

    // SQLite's own codes for "this file is not one of mine".
    private const int Corrupt = 11;
    private const int NotADatabase = 26;

    private const string RetentionKey = "retentionDays";

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS runs (
            run_id TEXT PRIMARY KEY,
            project_path TEXT NOT NULL,
            assembly TEXT NOT NULL,
            environment TEXT NOT NULL,
            precept_version TEXT NOT NULL,
            test_count INTEGER NOT NULL,
            max_parallelism INTEGER NOT NULL,
            started_at INTEGER NOT NULL,
            ended_at INTEGER NOT NULL,
            finished INTEGER NOT NULL,
            detail TEXT NULL,
            passed INTEGER NOT NULL,
            failed INTEGER NOT NULL,
            skipped INTEGER NOT NULL,
            inconclusive INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS runs_by_start ON runs (started_at);
        CREATE INDEX IF NOT EXISTS runs_by_project ON runs (project_path, started_at);
        CREATE TABLE IF NOT EXISTS results (
            run_id TEXT NOT NULL REFERENCES runs (run_id) ON DELETE CASCADE,
            seq INTEGER NOT NULL,
            test_id TEXT NOT NULL,
            outcome TEXT NOT NULL,
            ended_at INTEGER NOT NULL,
            duration_ms INTEGER NOT NULL,
            attempts INTEGER NOT NULL,
            max_attempts INTEGER NOT NULL,
            json BLOB NOT NULL,
            PRIMARY KEY (run_id, seq));
        CREATE INDEX IF NOT EXISTS results_by_test ON results (test_id);
        CREATE TABLE IF NOT EXISTS artifacts (
            run_id TEXT NOT NULL REFERENCES runs (run_id) ON DELETE CASCADE,
            path TEXT NOT NULL,
            PRIMARY KEY (run_id, path));
        CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
        """;

    private const string RunColumns =
        "run_id, project_path, assembly, environment, precept_version, test_count, max_parallelism, started_at, ended_at, finished, detail, passed, failed, skipped, inconclusive";

    private readonly Lock _gate = new();
    private readonly SqliteConnection _connection;

    private RunStore(SqliteConnection connection) => _connection = connection;

    public static string PathBeside(string addressFile) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(addressFile))!, FileName);

    /// <summary>
    /// Opens the store, creating it if need be, or returns <see langword="null"/> with why. A file
    /// that is not a database is moved aside and a new store started, and <paramref name="problem"/>
    /// then says so although a store is returned. Never throws: a dashboard without history still
    /// follows runs.
    /// </summary>
    public static RunStore? TryOpen(string path, out string? problem)
    {
        problem = null;
        try
        {
            return Open(path, out problem);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode is Corrupt or NotADatabase)
        {
            var backup = path + ".bak";
            try
            {
                SqliteConnection.ClearAllPools();

                // An earlier backup is not written over: it may be the one worth having.
                if (File.Exists(backup))
                {
                    backup = $"{path}.{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.bak";
                }

                File.Move(path, backup);
                var store = Open(path, out _);
                problem = $"The run history in {path} could not be read ({ex.Message}). It was kept as {backup}, and history starts again from now.";
                return store;
            }
            catch (Exception again) when (again is SqliteException or IOException or UnauthorizedAccessException)
            {
                problem = $"The run history in {path} could not be read ({ex.Message}) and could not be replaced ({again.Message}). Runs are shown while the dashboard is open and not kept.";
                return null;
            }
        }
        catch (Exception ex)
        {
            // Everything, not a list of types: SQLite's native library failing to load arrives as a
            // TypeInitializationException, and whatever else can go wrong here, a dashboard without
            // history still follows runs.
            problem = $"The run history in {path} could not be opened ({(ex.InnerException ?? ex).Message}). Runs are shown while the dashboard is open and not kept.";
            return null;
        }
    }

    private static RunStore? Open(string path, out string? problem)
    {
        problem = null;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        // Made before SQLite touches it, so it is never, even for a moment, a file others can read:
        // it holds test logs and the paths of someone's code.
        if (!OperatingSystem.IsWindows() && !File.Exists(path))
        {
            using var created = new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        }

        // Not pooled: the file must be free to move the moment this connection is closed.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA foreign_keys = ON;");

            var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
            if (version > SchemaVersion)
            {
                connection.Dispose();
                problem = $"The run history in {path} was written by a newer dashboard. This one leaves it alone, shows runs while it is open and keeps none. Update the tool: dotnet tool update --global Precept.Dashboard.";
                return null;
            }

            Execute(connection, Schema);
            Execute(connection, $"PRAGMA user_version = {SchemaVersion};");
            return new RunStore(connection);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>How long a run is kept. Only a value in <see cref="AllowedRetentionDays"/> is taken.</summary>
    public int RetentionDays
    {
        get
        {
            lock (_gate)
            {
                using var command = Command("SELECT value FROM meta WHERE key = $key;", ("$key", RetentionKey));
                return command.ExecuteScalar() is string text
                       && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var days)
                       && AllowedRetentionDays.Contains(days)
                    ? days
                    : DefaultRetentionDays;
            }
        }

        set
        {
            if (!AllowedRetentionDays.Contains(value))
            {
                return;
            }

            lock (_gate)
            {
                using var command = Command(
                    "INSERT INTO meta (key, value) VALUES ($key, $value) ON CONFLICT (key) DO UPDATE SET value = excluded.value;",
                    ("$key", RetentionKey),
                    ("$value", value.ToString(CultureInfo.InvariantCulture)));
                command.ExecuteNonQuery();
            }
        }
    }

    /// <summary>Stores a run and its results, replacing whatever was stored under its id.</summary>
    public void Save(StoredRun run, IReadOnlyList<StoredResult> results)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();

            // The run's rows go first and take its results and artifacts with them: an import after a
            // fuller record replaces, it does not add.
            using (var delete = Command("DELETE FROM runs WHERE run_id = $id;", ("$id", run.RunId)))
            {
                delete.Transaction = transaction;
                delete.ExecuteNonQuery();
            }

            using (var insert = Command(
                $"INSERT INTO runs ({RunColumns}) VALUES ($id, $project, $assembly, $environment, $version, $count, $width, $started, $ended, $finished, $detail, $passed, $failed, $skipped, $inconclusive);",
                ("$id", run.RunId),
                ("$project", run.ProjectPath),
                ("$assembly", run.Assembly),
                ("$environment", run.Environment),
                ("$version", run.PreceptVersion),
                ("$count", run.TestCount),
                ("$width", run.MaxParallelism),
                ("$started", run.StartTime.ToUnixTimeMilliseconds()),
                ("$ended", run.EndTime.ToUnixTimeMilliseconds()),
                ("$finished", run.Finished ? 1 : 0),
                ("$detail", (object?)run.Detail ?? DBNull.Value),
                ("$passed", run.Passed),
                ("$failed", run.Failed),
                ("$skipped", run.Skipped),
                ("$inconclusive", run.Inconclusive)))
            {
                insert.Transaction = transaction;
                insert.ExecuteNonQuery();
            }

            for (var seq = 0; seq < results.Count; seq++)
            {
                var result = results[seq];
                using (var insert = Command(
                    "INSERT INTO results (run_id, seq, test_id, outcome, ended_at, duration_ms, attempts, max_attempts, json) VALUES ($id, $seq, $test, $outcome, $ended, $duration, $attempts, $max, $json);",
                    ("$id", run.RunId),
                    ("$seq", seq),
                    ("$test", result.TestId),
                    ("$outcome", result.Outcome),
                    ("$ended", result.EndTime.ToUnixTimeMilliseconds()),
                    ("$duration", result.DurationMs),
                    ("$attempts", result.Attempts),
                    ("$max", result.MaxAttempts),
                    ("$json", result.Json)))
                {
                    insert.Transaction = transaction;
                    insert.ExecuteNonQuery();
                }

                foreach (var path in result.Artifacts.Distinct(StringComparer.Ordinal))
                {
                    using var artifact = Command(
                        "INSERT OR IGNORE INTO artifacts (run_id, path) VALUES ($id, $path);", ("$id", run.RunId), ("$path", path));
                    artifact.Transaction = transaction;
                    artifact.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }
    }

    public bool Contains(string runId)
    {
        lock (_gate)
        {
            using var command = Command("SELECT 1 FROM runs WHERE run_id = $id;", ("$id", runId));
            return command.ExecuteScalar() is not null;
        }
    }

    public StoredRun? Find(string runId)
    {
        lock (_gate)
        {
            using var command = Command($"SELECT {RunColumns} FROM runs WHERE run_id = $id;", ("$id", runId));
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadRun(reader) : null;
        }
    }

    /// <summary>Runs, newest first.</summary>
    /// <param name="projectPath">Only this project's runs, or every run when null.</param>
    /// <param name="before">Only runs that started before this, or from the newest when null.</param>
    /// <param name="limit">How many at most.</param>
    public IReadOnlyList<StoredRun> List(string? projectPath, DateTimeOffset? before, int limit)
    {
        lock (_gate)
        {
            using var command = Command(
                $"""
                 SELECT {RunColumns} FROM runs
                 WHERE ($project IS NULL OR project_path = $project) AND ($before IS NULL OR started_at < $before)
                 ORDER BY started_at DESC, run_id LIMIT $limit;
                 """,
                ("$project", (object?)projectPath ?? DBNull.Value),
                ("$before", before is { } at ? at.ToUnixTimeMilliseconds() : DBNull.Value),
                ("$limit", limit));
            using var reader = command.ExecuteReader();
            var runs = new List<StoredRun>();
            while (reader.Read())
            {
                runs.Add(ReadRun(reader));
            }

            return runs;
        }
    }

    /// <summary>A run's <c>testFinished</c> messages, in the order the run wrote them.</summary>
    public IReadOnlyList<byte[]> Results(string runId)
    {
        lock (_gate)
        {
            using var command = Command("SELECT json FROM results WHERE run_id = $id ORDER BY seq;", ("$id", runId));
            using var reader = command.ExecuteReader();
            var results = new List<byte[]>();
            while (reader.Read())
            {
                results.Add((byte[])reader[0]);
            }

            return results;
        }
    }

    /// <summary>Whether <paramref name="runId"/> reported <paramref name="path"/>, spelled exactly so.</summary>
    public bool Reported(string runId, string path)
    {
        // The disk's own rule, as ArtifactEndpoint.PathComparer has it. NOCASE folds ASCII only, which
        // errs towards refusing a path, never towards serving one that was not reported.
        var collate = OperatingSystem.IsLinux() ? "" : " COLLATE NOCASE";
        lock (_gate)
        {
            using var command = Command(
                $"SELECT 1 FROM artifacts WHERE run_id = $id AND path = $path{collate};", ("$id", runId), ("$path", path));
            return command.ExecuteScalar() is not null;
        }
    }

    /// <summary>What a project's card shows: its newest run that reached its end.</summary>
    public LastRun? LatestOf(string projectPath)
    {
        lock (_gate)
        {
            using var command = Command(
                $"SELECT {RunColumns} FROM runs WHERE project_path = $project AND finished = 1 ORDER BY started_at DESC LIMIT 1;",
                ("$project", projectPath));
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var run = ReadRun(reader);
            return new LastRun(
                run.Passed, run.Failed, run.Skipped + run.Inconclusive, run.EndTime,
                string.IsNullOrEmpty(run.Environment) ? null : run.Environment, run.StartTime);
        }
    }

    /// <summary>Each test's newest result among a project's runs: a run of a few tests leaves the others' alone.</summary>
    public IReadOnlyList<StoredLatest> LatestResults(string projectPath)
    {
        lock (_gate)
        {
            using var command = Command(
                """
                SELECT test_id, run_id, started_at, outcome, ended_at, duration_ms, attempts, max_attempts FROM (
                    SELECT r.test_id, r.run_id, u.started_at, r.outcome, r.ended_at, r.duration_ms, r.attempts, r.max_attempts,
                           ROW_NUMBER() OVER (PARTITION BY r.test_id ORDER BY u.started_at DESC, r.seq DESC) AS newest
                    FROM results r JOIN runs u ON u.run_id = r.run_id
                    WHERE u.project_path = $project)
                WHERE newest = 1;
                """,
                ("$project", projectPath));
            using var reader = command.ExecuteReader();
            var latest = new List<StoredLatest>();
            while (reader.Read())
            {
                latest.Add(new StoredLatest(
                    reader.GetString(0), reader.GetString(1), Time(reader.GetInt64(2)), reader.GetString(3),
                    Time(reader.GetInt64(4)), reader.GetInt64(5), reader.GetInt32(6), reader.GetInt32(7)));
            }

            return latest;
        }
    }

    /// <summary>Drops every run that started more than <see cref="RetentionDays"/> before <paramref name="now"/>; returns how many.</summary>
    public int Prune(DateTimeOffset now)
    {
        var cutoff = now.AddDays(-RetentionDays).ToUnixTimeMilliseconds();
        lock (_gate)
        {
            using var command = Command("DELETE FROM runs WHERE started_at < $cutoff;", ("$cutoff", cutoff));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>For the test of an older dashboard meeting a newer store.</summary>
    internal void SetSchemaVersionForTest(int version)
    {
        lock (_gate)
        {
            Execute(_connection, $"PRAGMA user_version = {version};");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _connection.Dispose();
        }
    }

    private static StoredRun ReadRun(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetInt32(5),
        reader.GetInt32(6),
        Time(reader.GetInt64(7)),
        Time(reader.GetInt64(8)),
        reader.GetInt64(9) != 0,
        reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.GetInt32(11),
        reader.GetInt32(12),
        reader.GetInt32(13),
        reader.GetInt32(14));

    private static DateTimeOffset Time(long unixMilliseconds) => DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds);

    // Called with the gate held.
    private SqliteCommand Command(string sql, params (string Name, object Value)[] parameters)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
