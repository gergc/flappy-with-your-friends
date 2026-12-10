using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using System.Text.Json;
using FlappyCore;

namespace FlappyServer;

/// <summary>
/// Competitive ratings persist in PostgreSQL as one Glicko-2 entry per account.
/// Both players' rating changes and their duel result are committed together.
/// </summary>
public class Ratings
{
    public sealed class Entry
    {
        public string Name { get; set; } = "";
        public double Rating { get; set; } = Glicko2State.DefaultRating;
        public double Rd { get; set; } = Glicko2State.DefaultRd;
        public double Vol { get; set; } = Glicko2State.DefaultVol;
        /// <summary>Rated rounds played — 0 marks an unrated account.</summary>
        public int Games { get; set; }
    }

    /// <summary>One account's rating movement across a round.</summary>
    public sealed record Update(Glicko2State Before, Glicko2State After, BirdRank RankBefore, BirdRank RankAfter)
    {
        public double Delta => Math.Round(After.Rating - Before.Rating, 1);
    }

    /// <summary>One row of the competitive leaderboard.</summary>
    public sealed record LeaderEntry(string Name, double Rating, string Rank, int Games);

    internal enum DuelOutcome
    {
        Draw = 0,
        PlayerOneWin = 1,
        PlayerTwoWin = 2,
        PlayerOneForfeit = 3,
        PlayerTwoForfeit = 4,
    }
    internal sealed record Duel(Guid Id, DateTime WhenUtc, string PlayerOne, string PlayerTwo, DuelOutcome Outcome,
        double PlayerOneBefore, double PlayerOneAfter, double PlayerTwoBefore, double PlayerTwoAfter);

    public sealed record HistoryEntry(DateTime WhenUtc, string Opponent, string Result, bool Forfeit,
        double EloBefore, double EloAfter);
    public sealed record HistoryPage(IReadOnlyList<HistoryEntry> Matches, int Page, bool HasNext);

    internal static string ResultFor(DuelOutcome outcome, bool isPlayerOne) => outcome switch
    {
        DuelOutcome.Draw => "Draw",
        DuelOutcome.PlayerOneWin or DuelOutcome.PlayerTwoForfeit => isPlayerOne ? "Win" : "Loss",
        _ => isPlayerOne ? "Loss" : "Win",
    };

    internal Protocol.HeadToHead HeadToHead(string player, string opponent)
    {
        lock (_lock) return _store.ReadHeadToHead(player, opponent);
    }

    internal HistoryPage History(string player, int page)
    {
        const int pageSize = 10;
        page = Math.Max(1, page);
        lock (_lock)
        {
            var duels = _store.ReadHistory(player, ((long)page - 1) * pageSize, pageSize + 1);
            var matches = duels.Take(pageSize).Select(duel =>
            {
                var first = duel.PlayerOne == player;
                return new HistoryEntry(duel.WhenUtc, first ? duel.PlayerTwo : duel.PlayerOne,
                    ResultFor(duel.Outcome, first),
                    duel.Outcome is DuelOutcome.PlayerOneForfeit or DuelOutcome.PlayerTwoForfeit,
                    Math.Floor(first ? duel.PlayerOneBefore : duel.PlayerTwoBefore),
                    Math.Floor(first ? duel.PlayerOneAfter : duel.PlayerTwoAfter));
            }).ToArray();
            return new(matches, page, duels.Count > pageSize);
        }
    }

    private const int MaxNameLength = 16;

    private long _rankVersion;
    public long RankVersion => Interlocked.Read(ref _rankVersion);

    private readonly SnapshotStore _store;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public Ratings() : this(new MemorySnapshot()) { }

    internal Ratings(SnapshotStore store)
    {
        _store = store;
        Load();
        _store.CompleteImport(() => JsonSerializer.Serialize(_entries.Values.ToList()));
    }

    /// <summary>A player's current state; brand-new (unrated) players get the fresh defaults.</summary>
    public Glicko2State Get(string? name)
    {
        name = CleanName(name);
        if (name.Length == 0) return Glicko2State.Fresh;
        lock (_lock)
        {
            return _entries.TryGetValue(name, out var entry)
                ? new Glicko2State(entry.Rating, entry.Rd, entry.Vol)
                : Glicko2State.Fresh;
        }
    }

    internal void SetRating(string name, double value)
    {
        lock (_lock)
        {
            Entry updated;
            if (_store is RelationalStore rows)
            {
                var row = rows.Query(db => RoundWrites.SetRating(db, name, value));
                rows.RatingsRows.Remember(row);
                updated = new Entry { Name = name, Rating = row.Rating, Rd = row.Rd, Vol = row.Vol, Games = row.Games };
            }
            else
            {
                var previous = Get(name);
                updated = new Entry { Name = name, Rating = value, Rd = previous.Rd, Vol = previous.Vol, Games = Games(name) };
                var entries = new Dictionary<string, Entry>(_entries, StringComparer.OrdinalIgnoreCase) { [name] = updated };
                _store.Write(JsonSerializer.Serialize(entries.Values));
            }
            _entries[name] = updated;
            Interlocked.Increment(ref _rankVersion);
        }
    }

    public int Games(string? name)
    {
        name = CleanName(name);
        lock (_lock) return name.Length > 0 && _entries.TryGetValue(name, out var entry) ? entry.Games : 0;
    }

    internal (Update One, Update Two)? ApplyDuel(Guid id, string playerOne, string playerTwo, DuelOutcome outcome)
    {
        lock (_lock)
        {
            if (_store is RelationalStore rows)
            {
                var result = rows.Query(db => RoundWrites.Duel(db,id,playerOne,playerTwo,outcome));
                if (result == null) return null;
                foreach (var r in new[] { result.First, result.Second })
                {
                    rows.RatingsRows.Remember(r);
                    _entries[r.Name] = new Entry { Name = r.Name, Rating = r.Rating, Rd = r.Rd, Vol = r.Vol, Games = r.Games };
                }
                if (result.One.RankBefore != result.One.RankAfter || result.Two.RankBefore != result.Two.RankAfter)
                    Interlocked.Increment(ref _rankVersion);
                return (result.One,result.Two);
            }
            var oneBefore = Get(playerOne);
            var twoBefore = Get(playerTwo);
            double score = ScoreFor(outcome);
            var one = Calculate(oneBefore, twoBefore, score);
            var two = Calculate(twoBefore, oneBefore, 1 - score);
            var oneEntry = ToEntry(playerOne, one.After);
            var twoEntry = ToEntry(playerTwo, two.After);
            var entries = new Dictionary<string, Entry>(_entries, StringComparer.OrdinalIgnoreCase)
            {
                [playerOne] = oneEntry,
                [playerTwo] = twoEntry,
            };
            var duel = new Duel(id, DateTime.UtcNow, playerOne, playerTwo, outcome,
                one.Before.Rating, one.After.Rating, two.Before.Rating, two.After.Rating);
            bool added = _store.TryWriteDuel(JsonSerializer.Serialize(entries.Values.ToList()), duel);
            if (!added) return null;

            _entries[playerOne] = oneEntry;
            _entries[playerTwo] = twoEntry;
            if (one.RankBefore != one.RankAfter || two.RankBefore != two.RankAfter)
                Interlocked.Increment(ref _rankVersion);
            return (one, two);
        }
    }

    private Entry ToEntry(string name, Glicko2State state) => new()
    {
        Name = name, Rating = state.Rating, Rd = state.Rd, Vol = state.Vol, Games = Games(name) + 1,
    };

    internal static double ScoreFor(DuelOutcome outcome) => outcome switch
            {
                DuelOutcome.Draw => 0.5,
                DuelOutcome.PlayerOneWin or DuelOutcome.PlayerTwoForfeit => 1,
                _ => 0,
            };

    internal static Update Calculate(Glicko2State before, Glicko2State opponent, double score)
    {
        var after = before.Update([(opponent, score)]);
        after = after with { Rating = Math.Round(after.Rating, 1) };
        return new(before, after, BirdRanks.For(before.Rating), BirdRanks.For(after.Rating));
    }

    /// <summary>
    /// Apply one rated round for `name` against the given opponents (outcome
    /// 1 = win, 0.5 = draw, 0 = loss) and persist the result. A solo "round"
    /// (no opponents) still counts the game but cannot move the rating.
    /// </summary>
    public Update ApplyRound(string? name, IReadOnlyList<(Glicko2State Opponent, double Outcome)> matches)
    {
        name = CleanName(name);
        if (name.Length == 0) throw new ArgumentException("A rated round needs an account name.", nameof(name));
        lock (_lock)
        {
            if (!_entries.TryGetValue(name, out var entry))
            {
                entry = new Entry { Name = name };
                _entries[name] = entry;
            }
            var before = new Glicko2State(entry.Rating, entry.Rd, entry.Vol);
            var after = before.Update(matches);
            entry.Rating = Math.Round(after.Rating, 1);
            entry.Rd = after.Rd;
            entry.Vol = after.Vol;
            entry.Games++;
            Save();
            var rankBefore = BirdRanks.For(before.Rating);
            var rankAfter = BirdRanks.For(after.Rating);
            if (rankBefore != rankAfter) Interlocked.Increment(ref _rankVersion);
            return new Update(before, after, rankBefore, rankAfter);
        }
    }

    /// <summary>
    /// Move a player's rating entry to a new name (admin rename) and carry
    /// their duel history rows across with it, so the competitive record
    /// follows the account.
    /// </summary>
    public void Rename(string oldName, string newName)
    {
        oldName = CleanName(oldName);
        newName = CleanName(newName);
        if (oldName.Length == 0 || newName.Length == 0) return;
        if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)) return;
        lock (_lock)
        {
            _store.RenameDuelPlayer(oldName, newName);
            if (_entries.TryGetValue(oldName, out var entry))
            {
                _entries.Remove(oldName);
                entry.Name = newName;
                _entries[newName] = entry;
                Save();
            }
        }
    }

    /// <summary>The top ratings, highest first (the competitive leaderboard).</summary>
    public List<LeaderEntry> Top(int n)
    {
        lock (_lock)
        {
            return _entries.Values.Where(e => e.Games > 0)
                .OrderByDescending(e => e.Rating)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Take(n)
                // Keep the displayed whole number in the same tier as the underlying rating.
                .Select(e => new LeaderEntry(e.Name, Math.Floor(e.Rating), BirdRanks.For(e.Rating).Name, e.Games))
                .ToList();
        }
    }

    private static string CleanName(string? name)
    {
        var s = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length > MaxNameLength ? s[..MaxNameLength] : s;
    }

    private static bool SaveRatings(RelationalStore rows, IEnumerable<Entry> entries) =>
        rows.Save(db => rows.RatingsRows.Stage(db, entries.Select(r => new FlappyRating { Name = r.Name, Rating = r.Rating, Rd = r.Rd, Vol = r.Vol, Games = r.Games })));

    internal object SyncRoot => _lock;
    internal void ReloadAfterRollback()
    {
        _entries.Clear();
        if (_store is RelationalStore store) store.ResetMarker();
        Load();
    }

    private void Load()
    {
        try
        {
            if (_store is RelationalStore rows)
            {
                foreach (var r in rows.Query(rows.RatingsRows.Load))
                    _entries.Add(r.Name,new Entry { Name = r.Name, Rating = r.Rating, Rd = r.Rd, Vol = r.Vol, Games = r.Games });
                return;
            }
            if (_store.Read() is not { } snapshot) return;
            var list = JsonSerializer.Deserialize<List<Entry>>(snapshot);
            if (list is null) return;
            foreach (var entry in list)
            {
                var name = CleanName(entry.Name);
                if (name.Length == 0) continue;
                if (!double.IsFinite(entry.Rating) || entry.Rating < 0) entry.Rating = Glicko2State.DefaultRating;
                if (!double.IsFinite(entry.Rd) || entry.Rd <= 0) entry.Rd = Glicko2State.DefaultRd;
                if (!double.IsFinite(entry.Vol) || entry.Vol <= 0) entry.Vol = Glicko2State.DefaultVol;
                entry.Name = name;
                entry.Games = Math.Max(0, entry.Games);
                _entries[name] = entry;
            }
        }
        catch when (_store.IsFixture) { /* corrupt or unreadable fixture: start fresh rather than crash */ }
    }

    private void Save()
    {
        try
        {
            if (_store is RelationalStore rows)
                SaveRatings(rows, _entries.Values);
            else _store.Write(JsonSerializer.Serialize(_entries.Values.ToList()));
        }
        catch { /* a failed save costs the round's rating movement, never the server */ }
    }
}
