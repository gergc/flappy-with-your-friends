using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using System.Text.Json;

namespace FlappyServer;

/// <summary>
/// All-time best scores persist in PostgreSQL.
/// One best per player and mode. Untagged scores still count toward all-time.
/// The boards are users-only: callers pass an include filter (registered
/// account names) so guest scores stored before that policy stopped landing
/// new ones never surface. Never throws: a scoreboard problem must not take
/// the game down.
/// </summary>
public class Leaderboard
{
    public const int MaxScore = 999_999;

    // Numeric values are stored in PostgreSQL.
    public enum ScoreMode { Legacy = 0, SinglePlayerEasy = 1, Multiplayer = 2, SinglePlayerHard = 3 }
    public sealed record Entry(string Name, int Score, DateTime WhenUtc);
    private sealed record StoredEntry(string Name, int Score, DateTime WhenUtc, ScoreMode Mode = ScoreMode.Legacy);

    private readonly SnapshotStore _store;
    private readonly object _lock = new();
    private readonly Dictionary<ScoreMode, Dictionary<string, Entry>> _best =
        Enum.GetValues<ScoreMode>().ToDictionary(mode => mode, _ => new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase));

    public Leaderboard() : this(new MemorySnapshot()) { }

    internal Leaderboard(SnapshotStore store)
    {
        _store = store;
        Load();
        _store.CompleteImport(() => JsonSerializer.Serialize(_best.SelectMany(board => board.Value.Values.Select(e => new StoredEntry(e.Name, e.Score, e.WhenUtc, board.Key)))));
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
            if (_store is RelationalStore rows)
            {
                var key = board.GetValueOrDefault(name)?.Name ?? name;
                var row = rows.Query(db => RoundWrites.Best(db,key,(int)mode,score,DateTime.UtcNow));
                rows.Scores.Remember(row);
                board[key] = new Entry(row.Name,row.Score,row.WhenUtc);
                return;
            }
            board[name] = new Entry(name, score, DateTime.UtcNow);
            Save();
        }
    }

    /// <summary>
    /// Admin edit: overwrite one player's best in a mode — or remove the
    /// entry when score is null — bypassing the keep-the-best rule. Invalid
    /// names or out-of-range scores are ignored.
    /// </summary>
    public void SetScore(string name, int? score, ScoreMode mode)
    {
        name = Normalize(name);
        if (name.Length == 0 || !_best.ContainsKey(mode)) return;
        if (score is { } value && (value < 0 || value > MaxScore)) return;
        lock (_lock)
        {
            var board = _best[mode];
            if (score is { } best) board[name] = new Entry(name, best, DateTime.UtcNow);
            else board.Remove(name);
            Save();
        }
    }

    /// <summary>
    /// Move one player's bests to a new name (admin rename). When the new
    /// name already carries an entry on a board — a guest score stored under
    /// that name — the two merge, keeping the higher best.
    /// </summary>
    public void Rename(string oldName, string newName)
    {
        oldName = Normalize(oldName);
        newName = Normalize(newName);
        if (oldName.Length == 0 || newName.Length == 0) return;
        if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)) return;
        lock (_lock)
        {
            var changed = false;
            foreach (var board in _best.Values)
            {
                if (!board.TryGetValue(oldName, out var entry)) continue;
                board.Remove(oldName);
                var keep = !board.TryGetValue(newName, out var existing)
                    || entry.Score > existing.Score
                    || (entry.Score == existing.Score && entry.WhenUtc < existing.WhenUtc);
                if (keep) board[newName] = new Entry(newName, entry.Score, entry.WhenUtc);
                changed = true;
            }
            if (changed) Save();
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

    internal object SyncRoot => _lock;
    internal void ReloadAfterRollback()
    {
        foreach (var board in _best.Values) board.Clear();
        if (_store is RelationalStore store) store.ResetMarker();
        Load();
    }

    private void Load()
    {
        try
        {
            if (_store is RelationalStore rows)
            {
                foreach (var r in rows.Query(rows.Scores.Load))
                    if (_best.TryGetValue((ScoreMode)r.Mode, out var scores))
                        scores[r.Name] = new Entry(r.Name,r.Score,r.WhenUtc);
                return;
            }
            if (_store.Read() is not { } snapshot) return;
            var list = JsonSerializer.Deserialize<List<StoredEntry>>(snapshot);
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
        catch when (_store.IsFixture) { /* corrupt or unreadable fixture: start fresh rather than crash */ }
    }

    private void Save()
    {
        try
        {
            var entries = _best.SelectMany(board => board.Value.Values
                .Select(e => new StoredEntry(e.Name, e.Score, e.WhenUtc, board.Key)));
            if (_store is RelationalStore rows)
                rows.Save(db => rows.Scores.Stage(db, entries.Select(r => new FlappyScore { Mode = (int)r.Mode, Name = r.Name, Score = r.Score, WhenUtc = r.WhenUtc })));
            else _store.Write(JsonSerializer.Serialize(entries));
        }
        catch { /* best effort — never crash the server over the scoreboard */ }
    }
}
