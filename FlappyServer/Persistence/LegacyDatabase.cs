using Npgsql;


namespace FlappyServer.Persistence;

// Used only by an explicit one-off import into empty, migrated tables.
internal sealed class LegacyDatabase : IDisposable
{
    private readonly NpgsqlConnection _lease;
    private readonly string directory;

    private NpgsqlTransaction? _importTransaction;

    public LegacyDatabase(string connectionString, string directory)
    {
        this.directory = directory;
        var settings = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false };
        _lease = new NpgsqlConnection(settings.ConnectionString);
        try
        {
            _lease.Open();
            if (_lease.PostgreSqlVersion.Major < 18)
                throw new InvalidOperationException("Flappy requires PostgreSQL 18 or newer.");
            using var acquire = new NpgsqlCommand("SELECT pg_try_advisory_lock(710241835129)", _lease);
            if (acquire.ExecuteScalar() is not true)
                throw new InvalidOperationException("Another Flappy server is using this database.");
        }
        catch
        {
            _lease.Dispose();
            throw;
        }
    }

    internal void BeginImport()
    {
        _importTransaction = _lease.BeginTransaction();
        using var command = new NpgsqlCommand("SELECT EXISTS (" + string.Join(" UNION ALL ",
            new[] { "store_state", "accounts", "sessions", "scores", "ratings", "ranked_duels", "chat", "changelog", "crews", "settings", "gameplay", "stats", "player_stats", "guest_devices", "counter_writers" }
                .Select(table => $"SELECT 1 FROM flappy_{table}")) + ")", _lease, _importTransaction);
        if (command.ExecuteScalar() is true)
            throw new InvalidOperationException("Legacy import requires an empty migrated Flappy database.");
    }

    internal bool HasReceipt(string receipt)
    {
        using var command = new NpgsqlCommand("SELECT EXISTS (SELECT FROM flappy_store_state WHERE name=$1)", _lease);
        command.Parameters.AddWithValue(receipt);
        return (bool)command.ExecuteScalar()!;
    }

    internal void ValidateCount(string query, long expected, bool minimum = false)
    {
        using var command = new NpgsqlCommand(query, _lease, _importTransaction);
        var actual = Convert.ToInt64(command.ExecuteScalar());
        if (minimum ? actual < expected : actual != expected)
            throw new InvalidDataException($"Import verification failed for {query}. Expected {expected}, found {actual}.");
    }

    internal void RecordReceipt(string receipt)
    {
        using var command = new NpgsqlCommand("INSERT INTO flappy_store_state(name) VALUES ($1)", _lease, _importTransaction);
        command.Parameters.AddWithValue(receipt);
        command.ExecuteNonQuery();
    }

    internal void CommitImport()
    {
        _importTransaction!.Commit();
        _importTransaction.Dispose();
        _importTransaction = null;
    }

    public SnapshotStore Open(string name, string legacyFile) => new PostgresSnapshot(this, name, legacyFile);

    public void Dispose() => _lease.Dispose();

    private sealed class PostgresSnapshot(LegacyDatabase database, string name, string legacyFile) : SnapshotStore
    {
        private bool imported;

        public override string? Read()
        {
            try
            {
                var value = File.ReadAllText(Path.Combine(database.directory, legacyFile));
                imported = true;
                return value;
            }
            catch (FileNotFoundException) { return null; }
        }

        public override void CompleteImport(Func<string> snapshot)
        {
            if (imported) Write(snapshot());
        }

        public override void Write(string snapshot)
        {
            var tx = database._importTransaction ?? throw new InvalidOperationException("Import transaction required.");
            using var command = new NpgsqlCommand(Tables[name], database._lease, tx);
            command.Parameters.AddWithValue("snapshot", snapshot);
            command.ExecuteNonQuery();
            using var mark = new NpgsqlCommand("INSERT INTO flappy_store_state(name) VALUES ($1)", database._lease, tx);
            mark.Parameters.AddWithValue(name);
            mark.ExecuteNonQuery();
        }
    }

    private static string List(string table) =>
        $"INSERT INTO {table} SELECT * FROM json_populate_recordset(NULL::{table}, @snapshot::json)";

    private static string Map(string table, string key) => $"""
        INSERT INTO {table}
        SELECT r.* FROM jsonb_each(@snapshot::jsonb) e
        CROSS JOIN LATERAL jsonb_populate_record(NULL::{table}, e.value || jsonb_build_object('{key}', e.key)) r
        """;

    private static readonly Dictionary<string, string> Tables = new()
    {
        ["Leaderboard"] = List("flappy_scores"),
        ["Ratings"] = List("flappy_ratings"),
        ["Chat"] = List("flappy_chat"),
        ["Changelog"] = List("flappy_changelog"),
        ["Settings"] = Map("flappy_settings", "player"),
        ["CrewRecords"] = Map("flappy_crews", "crew"),
        ["Gameplay"] = Map("flappy_gameplay", "mode"),
        ["Accounts"] = """
            INSERT INTO flappy_accounts ("Name", "PasswordHash", "Xp", "Skin", "Accessories", "Admin", "Banned")
            SELECT "Name", "PasswordHash", "Xp", "Skin", "Accessories", "Admin", "Banned"
            FROM json_populate_recordset(NULL::flappy_accounts, @snapshot::json);
            INSERT INTO flappy_sessions
            SELECT a.value->>'Name', s.ordinality, s.value->>'TokenHash', (s.value->>'CreatedUtc')::timestamptz
            FROM json_array_elements(@snapshot::json) a
            CROSS JOIN LATERAL json_array_elements(a.value->'Sessions') WITH ORDINALITY s
            """,
        ["Stats"] = """
            INSERT INTO flappy_stats (flaps) VALUES ((@snapshot::json->>'flaps')::bigint)
            ON CONFLICT (singleton) DO UPDATE SET flaps = excluded.flaps;
            INSERT INTO flappy_player_stats
            SELECT r.* FROM jsonb_each(@snapshot::jsonb->'users') e
            CROSS JOIN LATERAL jsonb_populate_record(NULL::flappy_player_stats,
                e.value || jsonb_build_object('player', e.key)) r
            """,
    };

}
