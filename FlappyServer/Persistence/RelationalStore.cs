using FlappyCore;
using FlappyServer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace FlappyServer.Persistence;

internal sealed class RelationalStore(GameDatabase database, string name) : SnapshotStore
{
    internal GameDatabase Database => database;
    private bool marked;
    internal void ResetMarker() => marked = false;
    public readonly EntityRows<FlappyAccount, string> Accounts = new(r => r.Name);
    public readonly EntityRows<FlappySession, (string, long)> Sessions = new(r => (r.Account, r.Position));
    public readonly EntityRows<FlappyChat, int> Chat = new(r => r.Id);
    public readonly EntityRows<FlappyChangelog, long> Changelog = new(r => r.Id);
    public readonly EntityRows<FlappyCrew, string> Crews = new(r => r.Crew);
    public readonly EntityRows<FlappyGameplay, string> Gameplay = new(r => r.Mode);
    public readonly EntityRows<FlappyScore, (int, string)> Scores = new(r => (r.Mode, r.Name));
    public readonly EntityRows<FlappyRating, string> RatingsRows = new(r => r.Name);
    public readonly EntityRows<FlappySetting, string> Settings = new(r => r.Player);
    public readonly EntityRows<FlappyStat, bool> Global = new(r => r.Singleton);
    public readonly EntityRows<FlappyPlayerStat, string> Players = new(r => r.Player);

    public T Query<T>(Func<FlappyDbContext, T> query) => database.Read(query);
    public override string? Read() => throw new NotSupportedException("Use typed relational reads.");
    public override void Write(string snapshot) => throw new NotSupportedException("Use typed relational writes.");

    internal FlappyStoreState StoreState(FlappyDbContext db) =>
        db.FlappyStoreStates.Find(name) ?? db.FlappyStoreStates.Add(new FlappyStoreState { Name = name }).Entity;

    public bool Save(Func<FlappyDbContext, Action> stage) => database.Read(db =>
    {
        using var tx = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
        var accept = stage(db);
        if (!marked) StoreState(db);
        db.SaveChanges();
        tx?.Commit();
        accept();
        marked = true;
        return true;
    });

    public override IReadOnlyList<Ratings.Duel> ReadHistory(string player, long offset, int limit) =>
        offset > int.MaxValue ? [] : Query(db => db.FlappyRankedDuels
            .Where(d => d.PlayerOne == player || d.PlayerTwo == player)
            .OrderByDescending(d => d.WhenUtc).ThenByDescending(d => d.Id).Skip((int)offset).Take(limit)
            .Select(d => new Ratings.Duel(d.Id, d.WhenUtc, d.PlayerOne, d.PlayerTwo, (Ratings.DuelOutcome)d.Outcome,
                d.PlayerOneBefore, d.PlayerOneAfter, d.PlayerTwoBefore, d.PlayerTwoAfter)).ToList());

    public override Protocol.HeadToHead ReadHeadToHead(string player, string opponent) => Query(db =>
    {
        var groups = db.FlappyRankedDuels.Where(d => (d.PlayerOne == player && d.PlayerTwo == opponent)
            || (d.PlayerTwo == player && d.PlayerOne == opponent)).GroupBy(d => new { First = d.PlayerOne == player, d.Outcome })
            .Select(g => new { g.Key.First, g.Key.Outcome, Count = g.LongCount() }).ToList();
        long wins = 0, losses = 0;
        foreach (var g in groups)
        {
            var result = Ratings.ResultFor((Ratings.DuelOutcome)g.Outcome, g.First);
            if (result == "Win") wins += g.Count;
            if (result == "Loss") losses += g.Count;
        }
        return new Protocol.HeadToHead(wins, losses);
    });

    public override void RenameDuelPlayer(string oldName, string newName) => Query(db =>
    {
        using var tx = db.Database.CurrentTransaction == null ? db.Database.BeginTransaction() : null;
        db.FlappyRankedDuels.Where(d => d.PlayerOne == oldName).ExecuteUpdate(s => s.SetProperty(d => d.PlayerOne, newName));
        db.FlappyRankedDuels.Where(d => d.PlayerTwo == oldName).ExecuteUpdate(s => s.SetProperty(d => d.PlayerTwo, newName));
        tx?.Commit();
        return true;
    });
}
