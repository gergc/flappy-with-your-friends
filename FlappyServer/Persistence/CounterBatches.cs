using Microsoft.EntityFrameworkCore;

namespace FlappyServer.Persistence;

internal sealed class CounterBatches
{
    internal sealed record Delta(string Player, long Flaps, int Rounds, int Wins, long Pipes, bool Remove);
    private sealed record Pending(long Sequence, long Total, long Revision, Dictionary<string, Stats.UserStats> Users,
        long GlobalDelta, List<Delta> Changes);
    private readonly Guid writer = Guid.NewGuid();
    private long sequence;
    private Dictionary<string, Stats.UserStats> saved = new(StringComparer.OrdinalIgnoreCase);
    private Pending? pending;

    public void Forget(string player) => saved.Remove(player);

    public void Seed(string player, Stats.UserStats counters) => saved.Add(player, counters);

    public (long Total, long Revision) Flush(RelationalStore store, long previousTotal, long total, long revision,
        Func<Dictionary<string, Stats.UserStats>> snapshot)
    {
        if (pending == null)
        {
            var users = snapshot();
            var changes = new List<Delta>();
            var zero = new Stats.UserStats(0, 0, 0, 0);
            foreach (var player in users.Keys.Union(saved.Keys, StringComparer.OrdinalIgnoreCase))
            {
                var before = saved.GetValueOrDefault(player, zero);
                var after = users.GetValueOrDefault(player, zero);
                if (before != after || !users.ContainsKey(player))
                    changes.Add(new(player, after.Flaps - before.Flaps, after.Rounds - before.Rounds,
                        after.Wins - before.Wins, after.Pipes - before.Pipes, !users.ContainsKey(player)));
            }
            pending = new(sequence + 1, total, revision, users, total - previousTotal, changes);
        }
        var batch = pending;
        store.Query(db => Apply(db, writer, batch.Sequence, batch.GlobalDelta, batch.Changes));
        saved = batch.Users;
        sequence = batch.Sequence;
        pending = null;
        return (batch.Total, batch.Revision);
    }

    internal static bool Apply(FlappyDbContext db, Guid writer, long sequence, long total, IReadOnlyList<Delta> changes)
    {
        using var tx = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
        var inserted = db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO flappy_counter_writers ("Id","Sequence") VALUES ({writer},{sequence})
            ON CONFLICT ("Id") DO UPDATE SET "Sequence" = EXCLUDED."Sequence"
            WHERE flappy_counter_writers."Sequence" < EXCLUDED."Sequence"
            """);
        if (inserted == 0) return false;
        db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO flappy_stats(singleton,flaps) VALUES (true,{total})
            ON CONFLICT(singleton) DO UPDATE SET flaps = flappy_stats.flaps + EXCLUDED.flaps
            """);
        foreach (var p in changes.OrderBy(p => p.Player, StringComparer.Ordinal))
        {
            db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO flappy_player_stats(player,flaps,rounds,wins,pipes) VALUES ({p.Player},{p.Flaps},{p.Rounds},{p.Wins},{p.Pipes})
                ON CONFLICT(player) DO UPDATE SET flaps=flappy_player_stats.flaps+EXCLUDED.flaps,
                    rounds=flappy_player_stats.rounds+EXCLUDED.rounds,wins=flappy_player_stats.wins+EXCLUDED.wins,
                    pipes=flappy_player_stats.pipes+EXCLUDED.pipes
                """);
            if (p.Remove) db.FlappyPlayerStats.Where(u => u.Player == p.Player && u.Flaps == 0 && u.Rounds == 0 &&
                u.Wins == 0 && u.Pipes == 0).ExecuteDelete();
        }
        db.Database.ExecuteSqlRaw("INSERT INTO flappy_store_state(name) VALUES ('Stats') ON CONFLICT DO NOTHING");
        tx?.Commit();
        return true;
    }
}
