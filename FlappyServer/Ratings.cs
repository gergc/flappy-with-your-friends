using System.Text.Json;
using FlappyCore;

namespace FlappyServer;

/// <summary>
/// Competitive ratings: one Glicko-2 entry per account, persisted as a small
/// JSON file so ratings survive restarts and updates (mount a volume in
/// Docker — see RATINGS_FILE, mirroring ACCOUNTS_FILE / LEADERBOARD_FILE).
/// Every Competitive round ends in one <see cref="ApplyRound"/> per signed-in
/// participant, computed pairwise against the round's other participants.
/// Never throws: a ratings problem must not take the game down.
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

    private const int MaxNameLength = 16;

    private long _rankVersion;
    public long RankVersion => Interlocked.Read(ref _rankVersion);

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public Ratings(string? path = null)
    {
        _path = path
            ?? Environment.GetEnvironmentVariable("RATINGS_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "ratings.json");
        Load();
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

    public int Games(string? name)
    {
        name = CleanName(name);
        lock (_lock) return name.Length > 0 && _entries.TryGetValue(name, out var entry) ? entry.Games : 0;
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

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var list = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(_path));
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
        catch { /* corrupt or unreadable file: start fresh rather than crash */ }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(_entries.Values.ToList(), new JsonSerializerOptions { WriteIndented = true });
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* a failed save costs the round's rating movement, never the server */ }
    }
}
