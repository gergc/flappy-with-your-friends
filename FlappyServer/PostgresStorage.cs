using Npgsql;
using System.Text.Json;

namespace FlappyServer;

// JSON is used to batch values across the Npgsql connection and read legacy
// backups. Every persisted field has a PostgreSQL type, with sessions in a
// separate child table. No JSON or JSONB columns are used.
internal sealed class PostgresStorage : IDisposable
{
    private readonly NpgsqlConnection _lease;
    private readonly object _gate = new();

    public PostgresStorage(string connectionString)
    {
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
            using var transaction = _lease.BeginTransaction();
            using var setup = new NpgsqlCommand(Schema, _lease, transaction);
            setup.ExecuteNonQuery();
            transaction.Commit();
        }
        catch
        {
            _lease.Dispose();
            throw;
        }
    }

    public SnapshotStore Open(string name, string legacyFile) => new PostgresSnapshot(this, name, legacyFile);

    public void Dispose()
    {
        lock (_gate)
            _lease.Dispose();
    }

    private sealed class PostgresSnapshot(PostgresStorage database, string name, string legacyFile) : SnapshotStore
    {
        private bool _import;
        private readonly Table _table = Tables[name];

        public override string? Read()
        {
            lock (database._gate)
            {
                using var command = new NpgsqlCommand(
                    $"SELECT ({_table.ReadSql}), EXISTS (SELECT FROM flappy_store_state WHERE name = $1)", database._lease);
                command.Parameters.Add(new NpgsqlParameter { Value = name });
                using var reader = command.ExecuteReader();
                reader.Read();
                if (reader.GetBoolean(1)) return reader.GetString(0);
            }
            var directory = Environment.GetEnvironmentVariable("FLAPPY_IMPORT_DIR");
            if (string.IsNullOrWhiteSpace(directory)) return null;
            var file = Path.Combine(directory, legacyFile);
            try
            {
                var snapshot = File.ReadAllText(file);
                _import = true;
                return snapshot;
            }
            catch (FileNotFoundException) { return null; }
        }

        public override void CompleteImport(Func<string> snapshot)
        {
            if (!_import) return;
            Write(snapshot());
            _import = false;
            ServerLog.Info($"Imported {legacyFile} into PostgreSQL.");
        }

        public override IReadOnlyList<Ratings.Duel> ReadHistory(string player, long offset, int limit)
        {
            lock (database._gate)
            {
                using var command = new NpgsqlCommand("""
                    SELECT "Id", "WhenUtc", "PlayerOne", "PlayerTwo", "Outcome",
                           "PlayerOneBefore", "PlayerOneAfter", "PlayerTwoBefore", "PlayerTwoAfter"
                    FROM flappy_ranked_duels WHERE "PlayerOne" = $1 OR "PlayerTwo" = $1
                    ORDER BY "WhenUtc" DESC, "Id" DESC LIMIT $2 OFFSET $3
                    """, database._lease);
                command.Parameters.Add(new NpgsqlParameter { Value = player });
                command.Parameters.Add(new NpgsqlParameter { Value = limit });
                command.Parameters.Add(new NpgsqlParameter { Value = offset });
                using var reader = command.ExecuteReader();
                var duels = new List<Ratings.Duel>();
                while (reader.Read())
                    duels.Add(new(reader.GetGuid(0), reader.GetDateTime(1), reader.GetString(2), reader.GetString(3),
                        (Ratings.DuelOutcome)reader.GetInt32(4), reader.GetDouble(5), reader.GetDouble(6),
                        reader.GetDouble(7), reader.GetDouble(8)));
                return duels;
            }
        }

        public override FlappyCore.Protocol.HeadToHead ReadHeadToHead(string player, string opponent)
        {
            lock (database._gate)
            {
                using var command = new NpgsqlCommand("""
                    SELECT "PlayerOne" = $1, "Outcome", count(*)
                    FROM flappy_ranked_duels
                    WHERE ("PlayerOne" = $1 AND "PlayerTwo" = $2)
                       OR ("PlayerTwo" = $1 AND "PlayerOne" = $2)
                    GROUP BY 1, 2
                    """, database._lease);
                command.Parameters.Add(new NpgsqlParameter { Value = player });
                command.Parameters.Add(new NpgsqlParameter { Value = opponent });
                using var reader = command.ExecuteReader();
                long wins = 0, losses = 0;
                while (reader.Read())
                {
                    var result = Ratings.ResultFor((Ratings.DuelOutcome)reader.GetInt32(1), reader.GetBoolean(0));
                    if (result == "Win") wins += reader.GetInt64(2);
                    if (result == "Loss") losses += reader.GetInt64(2);
                }
                return new(wins, losses);
            }
        }

        public override void Write(string snapshot) => Write(snapshot, null);

        public override bool TryWriteDuel(string snapshot, Ratings.Duel duel) => Write(snapshot, duel);

        // Admin rename: the duel rows keep their identity, only the player
        // names inside them follow the account to its new name.
        public override void RenameDuelPlayer(string oldName, string newName)
        {
            lock (database._gate)
            {
                foreach (var column in new[] { "PlayerOne", "PlayerTwo" })
                {
                    using var command = new NpgsqlCommand(
                        $"UPDATE flappy_ranked_duels SET \"{column}\" = $2 WHERE \"{column}\" = $1", database._lease);
                    command.Parameters.Add(new NpgsqlParameter { Value = oldName });
                    command.Parameters.Add(new NpgsqlParameter { Value = newName });
                    command.ExecuteNonQuery();
                }
            }
        }

        private bool Write(string snapshot, Ratings.Duel? duel)
        {
            // Use the session holding the lock for every write. If this
            // connection is lost, an older process cannot overwrite a new writer.
            lock (database._gate)
            {
                try
                {
                    var connection = database._lease;
                    using var transaction = connection.BeginTransaction();
                    if (duel is not null)
                    {
                        using var insert = new NpgsqlCommand("""
                            INSERT INTO flappy_ranked_duels
                            SELECT * FROM json_populate_record(NULL::flappy_ranked_duels, $1::json)
                            ON CONFLICT ("Id") DO NOTHING
                            """, connection, transaction);
                        insert.Parameters.Add(new NpgsqlParameter { Value = JsonSerializer.Serialize(duel) });
                        if (insert.ExecuteNonQuery() == 0) return false;
                    }
                    using var command = new NpgsqlCommand(_table.WriteSql, connection, transaction);
                    command.Parameters.Add(new NpgsqlParameter("snapshot", snapshot));
                    command.ExecuteNonQuery();
                    using var mark = new NpgsqlCommand(
                        "INSERT INTO flappy_store_state VALUES ($1) ON CONFLICT DO NOTHING", connection, transaction);
                    mark.Parameters.Add(new NpgsqlParameter { Value = name });
                    mark.ExecuteNonQuery();
                    transaction.Commit();
                    return true;
                }
                catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
                {
                    ServerLog.Error($"PostgreSQL save failed for {name}: {ex.Message}");
                    throw new IOException($"PostgreSQL save failed for {name}.", ex);
                }
            }
        }
    }

    private sealed record Table(string ReadSql, string WriteSql);

    private static Table List(string table, string order) => new(
        $"SELECT coalesce(json_agg(t ORDER BY {order}), '[]')::text FROM {table} t",
        $"DELETE FROM {table}; INSERT INTO {table} SELECT * FROM json_populate_recordset(NULL::{table}, @snapshot::json)");

    private static Table Map(string table, string key, string snapshot = "to_jsonb(t)") => new(
        $"SELECT coalesce(json_object_agg(t.{key}, ({snapshot}) - '{key}'), '{{}}')::text FROM {table} t",
        $"""
        DELETE FROM {table};
        INSERT INTO {table}
        SELECT r.* FROM jsonb_each(@snapshot::jsonb) e
        CROSS JOIN LATERAL jsonb_populate_record(NULL::{table}, e.value || jsonb_build_object('{key}', e.key)) r
        """);

    private static readonly Dictionary<string, Table> Tables = new()
    {
        ["Leaderboard"] = List("flappy_scores", """ "Mode", "Name" """),
        ["Ratings"] = List("flappy_ratings", """ "Name" """),
        ["Chat"] = List("flappy_chat", """ "Id" """),
        ["Changelog"] = List("flappy_changelog", """ "Id" DESC """),
        ["Settings"] = Map("flappy_settings", "player",
            """to_jsonb(t) || jsonb_build_object('ChangelogReadId', coalesce(t."ChangelogReadId", 0))"""),
        ["CrewRecords"] = Map("flappy_crews", "crew"),
        ["Gameplay"] = Map("flappy_gameplay", "mode"),
        ["Accounts"] = new(
            """
            SELECT coalesce(json_agg(to_jsonb(a) || jsonb_build_object(
                'Banned', coalesce(a."Banned", false), 'Sessions',
                (SELECT coalesce(json_agg(json_build_object('TokenHash', s."TokenHash", 'CreatedUtc', s."CreatedUtc")
                    ORDER BY s.position), '[]') FROM flappy_sessions s WHERE s.account = a."Name"))), '[]')::text
            FROM flappy_accounts a
            """,
            """
            DELETE FROM flappy_accounts;
            INSERT INTO flappy_accounts SELECT * FROM json_populate_recordset(NULL::flappy_accounts, @snapshot::json);
            INSERT INTO flappy_sessions
            SELECT a.value->>'Name', s.ordinality, s.value->>'TokenHash', (s.value->>'CreatedUtc')::timestamptz
            FROM json_array_elements(@snapshot::json) a
            CROSS JOIN LATERAL json_array_elements(a.value->'Sessions') WITH ORDINALITY s
            """),
        ["Stats"] = new(
            """
            SELECT json_build_object('flaps', coalesce((SELECT flaps FROM flappy_stats), 0), 'users',
                (SELECT coalesce(json_object_agg(t.player, row_to_json(t)::jsonb - 'player'), '{}')
                    FROM flappy_player_stats t))::text
            """,
            """
            INSERT INTO flappy_stats (flaps) VALUES ((@snapshot::json->>'flaps')::bigint)
            ON CONFLICT (singleton) DO UPDATE SET flaps = excluded.flaps;
            DELETE FROM flappy_player_stats;
            INSERT INTO flappy_player_stats
            SELECT r.* FROM jsonb_each(@snapshot::jsonb->'users') e
            CROSS JOIN LATERAL jsonb_populate_record(NULL::flappy_player_stats,
                e.value || jsonb_build_object('player', e.key)) r
            """),
    };

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS flappy_store_state (name text PRIMARY KEY);
        CREATE TABLE IF NOT EXISTS flappy_accounts (
            "Name" text PRIMARY KEY, "PasswordHash" text NOT NULL, "Xp" bigint NOT NULL,
            "Skin" text NOT NULL, "Accessories" integer NOT NULL, "Admin" boolean NOT NULL
        );
        -- Older builds omit the ban flag when saving accounts. Treat those rows as unbanned.
        ALTER TABLE flappy_accounts ADD COLUMN IF NOT EXISTS "Banned" boolean;
        CREATE TABLE IF NOT EXISTS flappy_sessions (
            account text REFERENCES flappy_accounts ("Name") ON DELETE CASCADE, position bigint,
            "TokenHash" text NOT NULL, "CreatedUtc" timestamptz NOT NULL,
            PRIMARY KEY (account, position)
        );
        CREATE TABLE IF NOT EXISTS flappy_chat (
            "Id" integer PRIMARY KEY, "Name" text NOT NULL, "Text" text NOT NULL,
            "WhenUtc" timestamptz NOT NULL, "Level" integer
        );
        CREATE TABLE IF NOT EXISTS flappy_changelog (
            "Id" bigint PRIMARY KEY, "Title" text NOT NULL, "Body" text NOT NULL, "PublishedUtc" timestamptz NOT NULL
        );
        CREATE TABLE IF NOT EXISTS flappy_scores (
            "Mode" integer, "Name" text, "Score" integer NOT NULL, "WhenUtc" timestamptz NOT NULL,
            PRIMARY KEY ("Mode", "Name")
        );
        CREATE TABLE IF NOT EXISTS flappy_ratings (
            "Name" text PRIMARY KEY, "Rating" double precision NOT NULL,
            "Rd" double precision NOT NULL, "Vol" double precision NOT NULL, "Games" integer NOT NULL
        );
        CREATE TABLE IF NOT EXISTS flappy_ranked_duels (
            "Id" uuid PRIMARY KEY, "WhenUtc" timestamptz NOT NULL,
            "PlayerOne" text NOT NULL, "PlayerTwo" text NOT NULL,
            "Outcome" integer NOT NULL CHECK ("Outcome" BETWEEN 0 AND 4),
            "PlayerOneBefore" double precision NOT NULL, "PlayerOneAfter" double precision NOT NULL,
            "PlayerTwoBefore" double precision NOT NULL, "PlayerTwoAfter" double precision NOT NULL
        );
        CREATE INDEX IF NOT EXISTS flappy_ranked_duels_player_one
            ON flappy_ranked_duels ("PlayerOne", "WhenUtc" DESC, "Id" DESC);
        CREATE INDEX IF NOT EXISTS flappy_ranked_duels_player_two
            ON flappy_ranked_duels ("PlayerTwo", "WhenUtc" DESC, "Id" DESC);
        CREATE TABLE IF NOT EXISTS flappy_crews (
            crew text PRIMARY KEY, "Score" integer NOT NULL, "Members" text[], "WhenUtc" timestamptz
        );
        CREATE TABLE IF NOT EXISTS flappy_settings (
            player text PRIMARY KEY, "Music" integer NOT NULL, "Sfx" integer NOT NULL, "Fps" boolean NOT NULL,
            "LiveScores" boolean NOT NULL, "FlapSounds" boolean NOT NULL, "Muted" boolean NOT NULL
        );
        ALTER TABLE flappy_settings ADD COLUMN IF NOT EXISTS "OtherFlapSounds" boolean;
        UPDATE flappy_settings SET "OtherFlapSounds" = "FlapSounds" WHERE "OtherFlapSounds" IS NULL;
        ALTER TABLE flappy_settings ALTER COLUMN "OtherFlapSounds" SET NOT NULL;
        ALTER TABLE flappy_settings ADD COLUMN IF NOT EXISTS "HideRankedHistory" boolean NOT NULL DEFAULT false;
        -- Older containers omit this field when rewriting their settings snapshot.
        ALTER TABLE flappy_settings ADD COLUMN IF NOT EXISTS "ChangelogReadId" bigint DEFAULT 0;
        ALTER TABLE flappy_settings ALTER COLUMN "ChangelogReadId" DROP NOT NULL;
        CREATE TABLE IF NOT EXISTS flappy_gameplay (
            mode text PRIMARY KEY, "startSpeed" double precision NOT NULL, "maxSpeed" double precision NOT NULL,
            "speedGain" double precision NOT NULL, "pipesPerLevel" integer NOT NULL,
            "startGap" double precision NOT NULL, "minGap" double precision NOT NULL,
            "gapReduction" double precision NOT NULL, "pipeMargin" double precision NOT NULL,
            "maxGapShift" double precision NOT NULL, "minGapShift" double precision NOT NULL, "pipeWidth" double precision NOT NULL,
            "startSpacing" double precision NOT NULL, "minSpacing" double precision NOT NULL,
            "spacingReduction" double precision NOT NULL, "firstPipeLead" double precision NOT NULL,
            "gravity" double precision NOT NULL, "flapStrength" double precision NOT NULL, "maxFallSpeed" double precision NOT NULL,
            "birdX" double precision NOT NULL, "startY" double precision NOT NULL, "startYSpread" integer NOT NULL
        );
        CREATE TABLE IF NOT EXISTS flappy_stats (
            singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton), flaps bigint NOT NULL
        );
        CREATE TABLE IF NOT EXISTS flappy_player_stats (
            player text PRIMARY KEY, flaps bigint NOT NULL, rounds integer NOT NULL,
            wins integer NOT NULL, pipes bigint NOT NULL
        );
        """;
}
