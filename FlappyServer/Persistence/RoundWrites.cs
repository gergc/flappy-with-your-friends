using FlappyCore;
using FlappyServer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace FlappyServer.Persistence;

internal static class RoundWrites
{
    internal static FlappyScore Best(FlappyDbContext db, string name, int mode, int score, DateTime when)
    {
        using var tx = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
        db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO flappy_scores ("Mode","Name","Score","WhenUtc") VALUES ({mode},{name},{score},{when})
            ON CONFLICT ("Mode","Name") DO UPDATE SET "Score"=EXCLUDED."Score", "WhenUtc"=EXCLUDED."WhenUtc"
            WHERE EXCLUDED."Score" > flappy_scores."Score"
            """);
        db.Database.ExecuteSqlRaw("INSERT INTO flappy_store_state(name) VALUES ('Leaderboard') ON CONFLICT DO NOTHING");
        var best = db.FlappyScores.AsNoTracking().Single(s => s.Mode == mode && s.Name == name);
        tx?.Commit();
        return best;
    }

    private static void LockRating(FlappyDbContext db, string name) =>
        db.Database.ExecuteSqlInterpolated($"SELECT pg_advisory_xact_lock(hashtextextended({name}, 317))");

    private static FlappyRating RatingForUpdate(FlappyDbContext db, string name) =>
        db.FlappyRatings.Find(name) ?? db.FlappyRatings.Add(new FlappyRating
        {
            Name = name,
            Rating = Glicko2State.DefaultRating,
            Rd = Glicko2State.DefaultRd,
            Vol = Glicko2State.DefaultVol
        }).Entity;

    internal static FlappyRating SetRating(FlappyDbContext db, string name, double value)
    {
        using var tx = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
        LockRating(db, name);
        var row = RatingForUpdate(db, name);
        row.Rating = value;
        db.Database.ExecuteSqlRaw("INSERT INTO flappy_store_state(name) VALUES ('Ratings') ON CONFLICT DO NOTHING");
        db.SaveChanges();
        tx?.Commit();
        return row;
    }

    internal sealed record DuelResult(FlappyRating First, FlappyRating Second, Ratings.Update One, Ratings.Update Two);

    internal static DuelResult? Duel(FlappyDbContext db, Guid id, string first, string second, Ratings.DuelOutcome outcome)
    {
        using var tx = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
        // Finalizations involving the same player must read the last committed rating in order.
        foreach (var name in new[] { first, second }.Order(StringComparer.Ordinal))
            LockRating(db, name);
        if (db.FlappyRankedDuels.Any(d => d.Id == id)) return null;
        var a = RatingForUpdate(db, first);
        var b = RatingForUpdate(db, second);
        var score = Ratings.ScoreFor(outcome);
        var beforeA = new Glicko2State(a.Rating, a.Rd, a.Vol);
        var beforeB = new Glicko2State(b.Rating, b.Rd, b.Vol);
        var one = Ratings.Calculate(beforeA, beforeB, score);
        var two = Ratings.Calculate(beforeB, beforeA, 1 - score);
        void Apply(FlappyRating r, Ratings.Update update)
        {
            r.Rating = update.After.Rating;
            r.Rd = update.After.Rd;
            r.Vol = update.After.Vol;
            r.Games++;
        }
        Apply(a, one);
        Apply(b, two);
        db.FlappyRankedDuels.Add(new()
        {
            Id = id,
            WhenUtc = DateTime.UtcNow,
            PlayerOne = first,
            PlayerTwo = second,
            Outcome = (int)outcome,
            PlayerOneBefore = beforeA.Rating,
            PlayerTwoBefore = beforeB.Rating,
            PlayerOneAfter = a.Rating,
            PlayerTwoAfter = b.Rating
        });
        db.Database.ExecuteSqlRaw("INSERT INTO flappy_store_state(name) VALUES ('Ratings') ON CONFLICT DO NOTHING");
        db.SaveChanges();
        tx?.Commit();
        return new(a, b, one, two);
    }
}
