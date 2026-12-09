using FlappyServer.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace FlappyServer.Persistence;

internal static class SessionWrites
{
    internal static List<FlappySession>? Open(FlappyDbContext db, string name, string hash, DateTime now)
    {
        using var tx = db.Database.BeginTransaction();
        var account = db.FlappyAccounts.FromSqlInterpolated(
            $"SELECT * FROM flappy_accounts WHERE \"Name\"={name} FOR UPDATE").AsNoTracking().AsEnumerable().SingleOrDefault();
        if (account == null || account.Banned == true) return null;
        var sessions = db.FlappySessions.Where(s => s.Account == name).OrderBy(s => s.Position).ToList();
        var session = new FlappySession
        {
            Account = name,
            Position = (sessions.LastOrDefault()?.Position ?? 0) + 1,
            TokenHash = hash,
            CreatedUtc = now
        };
        sessions.Add(session);
        db.FlappySessions.Add(session);
        var expired = Math.Max(0, sessions.Count - Accounts.MaxSessionsPerAccount);
        db.RemoveRange(sessions.Take(expired));
        sessions.RemoveRange(0, expired);
        db.SaveChanges();
        tx.Commit();
        return sessions;
    }
}
