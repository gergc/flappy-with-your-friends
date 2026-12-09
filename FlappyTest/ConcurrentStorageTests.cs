using FlappyServer;
using FlappyServer.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class ConcurrentStorageTests
{
    internal static void Run(string connection, Action<bool, string> check)
    {
        var duel = Guid.NewGuid();
        var firstWriter = Guid.NewGuid();
        var secondWriter = Guid.NewGuid();
        var player = "WorkerOne";
        void Write(Guid writer, int score)
        {
            using var db = FlappyDbFactory.Open(connection);
            SessionWrites.Open(db, "Matt", writer.ToString(), DateTime.UtcNow);
            RoundWrites.Best(db, player, 2, score, DateTime.UtcNow);
            RoundWrites.Duel(db, duel, player, "WorkerTwo", Ratings.DuelOutcome.PlayerOneWin);
            var change = new CounterBatches.Delta(player, score, 0, 0, 0, false);
            CounterBatches.Apply(db, writer, 1, score, [change]);
            CounterBatches.Apply(db, writer, 1, score, [change]);
        }
        Parallel.Invoke(() => Write(firstWriter, 3), () => Write(secondWriter, 7));
        using var verify = FlappyDbFactory.Open(connection);
        check(verify.FlappySessions.Count(s => s.TokenHash == firstWriter.ToString() || s.TokenHash == secondWriter.ToString()) == 2,
            "Concurrent logins preserve both sessions");
        check(verify.FlappyScores.Single(s => s.Name == player).Score == 7, "Concurrent scores preserve the higher result");
        check(verify.FlappyPlayerStats.Single(s => s.Player == player).Flaps == 10, "Concurrent and retried counter batches add exactly once");
        check(verify.FlappyRankedDuels.Count(d => d.Id == duel) == 1 && verify.FlappyRatings.Single(r => r.Name == player).Games == 1,
            "Concurrent ranked finalization applies one result");
    }
}
