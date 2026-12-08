using System.Text.Json;

namespace FlappyServer;

/// <summary>
/// All-time best-score leaderboard, persisted as a small JSON file so it
/// survives restarts (mount a volume in Docker to keep it across containers).
/// One best per player and mode. Untagged scores still count toward all-time.
/// The boards are users-only: callers pass an include filter (registered
/// account names) so guest scores stored before that policy stopped landing
/// new ones never surface. Never throws: a scoreboard problem must not take
/// the game down.
/// </summary>
public class Leaderboard
{
    public const int MaxScore = 999_999;

    // Numeric values are stored in the leaderboard file.
    public enum ScoreMode { Legacy = 0, SinglePlayerEasy = 1, Multiplayer = 2, SinglePlayerHard = 3 }
    public sealed record Entry(string Name, int Score, DateTime WhenUtc);
    private sealed record StoredEntry(string Name, int Score, DateTime WhenUtc, ScoreMode Mode = ScoreMode.Legacy);

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<ScoreMode, Dictionary<string, Entry>> _best =
        Enum.GetValues<ScoreMode>().ToDictionary(mode => mode, _ => new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase));

    public Leaderboard(string? path = null)
    {
        _path = Path.GetFullPath(path
            ?? Environment.GetEnvironmentVariable("LEADERBOARD_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "leaderboard.json"));
        Load();
    }

    /// <summary>Record a score, keeping the best per player.</summary>
    public void Submit(string name, int score, ScoreMode mode)
    {
        name = Normalize(name);
        if (name.Length == 0 || score < 0 || score > MaxScore) return;

        lock (_lock)
        {
            var board = _best[mode];
            if (board.TryGetValue(name, out var cur) && cur.Score >= score) return;
            board[name] = new Entry(name, score, DateTime.UtcNow);
            Save();
        }
    }

    /// <summary>One player's best score in a mode, or null when they have
    /// none (the profile page reads this per player).</summary>
    public Entry? Best(string name, ScoreMode mode)
    {
        name = Normalize(name);
        if (name.Length == 0) return null;
        lock (_lock) return _best[mode].GetValueOrDefault(name);
    }

    /// <summary>1-based position of a player's best on a (filtered) board, or
    /// null when they have no entry. Same ordering as <see cref="Top"/>.</summary>
    public int? Rank(string name, ScoreMode mode, Func<string, bool>? include = null)
    {
        name = Normalize(name);
        if (name.Length == 0) return null;
        lock (_lock)
        {
            IEnumerable<Entry> entries = _best[mode].Values;
            if (include is not null) entries = entries.Where(e => include(e.Name));
            int rank = 1;
            foreach (var e in entries
                .OrderByDescending(e => e.Score)
                .ThenBy(e => e.WhenUtc)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)) return rank;
                rank++;
            }
            return null;
        }
    }

    public List<Entry> Top(int n, ScoreMode? mode = null, Func<string, bool>? include = null)
    {
        lock (_lock)
        {
            IEnumerable<Entry> entries = mode is { } category
                ? _best[category].Values
                : _best.Values.SelectMany(board => board.Values);
            if (include is not null) entries = entries.Where(e => include(e.Name));
            return entries
                .OrderByDescending(e => e.Score)
                .ThenBy(e => e.WhenUtc)
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Take(n)
                .ToList();
        }
    }

    private static string Normalize(string name)
    {
        name = name.Trim();
        return name.Length > 16 ? name[..16] : name;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var list = JsonSerializer.Deserialize<List<StoredEntry>>(File.ReadAllText(_path));
            if (list is null) return;
            foreach (var e in list)
            {
                if (string.IsNullOrWhiteSpace(e.Name) || !_best.TryGetValue(e.Mode, out var board)) continue;
                var name = Normalize(e.Name);
                var entry = new Entry(name, Math.Clamp(e.Score, 0, MaxScore),
                    e.WhenUtc == default ? DateTime.UtcNow : e.WhenUtc);
                if (!board.TryGetValue(name, out var best) || entry.Score > best.Score ||
                    (entry.Score == best.Score && entry.WhenUtc < best.WhenUtc))
                    board[name] = entry;
            }
        }
        catch { /* corrupt or unreadable file: start fresh rather than crash */ }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var entries = _best.SelectMany(board => board.Value.Values
                .Select(e => new StoredEntry(e.Name, e.Score, e.WhenUtc, board.Key)));
            var json = JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true });
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* best effort — never crash the server over the scoreboard */ }
    }
}
