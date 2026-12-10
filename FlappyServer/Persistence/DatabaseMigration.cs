using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace FlappyServer.Persistence;

internal static class DatabaseMigration
{
    internal const string Genesis = "20261209191558_Genesis";

    public static void Run(string connectionString, string? target)
    {
        using var db = FlappyDbFactory.Open(connectionString);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        db.Database.OpenConnection();
        using var guard = new NpgsqlCommand("SELECT pg_try_advisory_lock(710241835129)", connection);
        if (guard.ExecuteScalar() is not true)
            throw new InvalidOperationException("Drain the active Flappy server or retry after the other migrator finishes.");
        try
        {
            ApplyUnderLease(db, target);
        }
        finally
        {
            using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(710241835129)", connection);
            unlock.ExecuteScalar();
        }
    }

    internal static void ApplyUnderLease(FlappyDbContext db, string? target = null)
    {
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.PostgreSqlVersion.Major < 18)
            throw new InvalidOperationException("Flappy requires PostgreSQL 18 or newer.");
        var migrations = db.Database.GetMigrations().ToArray();
        if (target != null && !migrations.Contains(target))
            throw new ArgumentException("Use a known migration ID at or after Genesis.");
        var applied = db.Database.GetAppliedMigrations().ToArray();
        if (!applied.SequenceEqual(migrations.Take(applied.Length)))
            throw new InvalidOperationException("Database migration history does not match this image.");
        if (target == null && applied.Length == migrations.Length) return;

        Console.WriteLine($"Migrating the Flappy database from {applied.LastOrDefault() ?? "an unversioned schema"} to {target ?? migrations[^1]}.");
        if (applied.Length == 0) AdoptExisting(db, connection);
        db.GetService<IMigrator>().Migrate(target);
    }

    private static string Resource(string name)
    {
        using var stream = typeof(DatabaseMigration).Assembly.GetManifestResourceStream("FlappyServer.Persistence." + name)
            ?? throw new InvalidOperationException("Missing embedded schema resource " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void AdoptExisting(FlappyDbContext db, NpgsqlConnection connection)
    {
        using var tx = connection.BeginTransaction();
        using var catalog = new NpgsqlCommand(Resource("GenesisCatalog.sql"), connection, tx);
        var actual = new HashSet<string>(StringComparer.Ordinal);
        using (var rows = catalog.ExecuteReader())
            while (rows.Read()) actual.Add(rows.GetString(0));
        if (actual.Count == 0) return;

        var expected = Resource("GenesisCatalog.txt").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (!actual.SetEquals(expected))
            throw new InvalidOperationException("Genesis schema mismatch. Missing: " +
                string.Join(", ", expected.Except(actual)) + ". Unexpected: " + string.Join(", ", actual.Except(expected)));

        var history = db.GetService<IHistoryRepository>();
        var sql = history.GetCreateIfNotExistsScript() + history.GetInsertScript(new HistoryRow(Genesis, ProductInfo.GetVersion()));
        using var adopt = new NpgsqlCommand(sql, connection, tx);
        adopt.ExecuteNonQuery();
        tx.Commit();
    }
}
