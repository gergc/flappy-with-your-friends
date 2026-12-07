using System.Text.Json;

namespace FlappyServer;

/// <summary>
/// All-time best-score leaderboard, persisted as a small JSON file so it
/// survives restarts (mount a volume in Docker to keep it across containers).
/// One entry per player name; a resubmitted lower score is ignored.
/// Never throws: a scoreboard problem must not take the game down.
/// </summary>
public class Leaderboard
{
    public const int MaxScore = 999_999;

    public sealed class Entry
    {
        public string Name { get; set; } = "";
        public int Score { get; set; }
        public DateTime WhenUtc { get; set; }
    }

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, Entry> _best = new(StringComparer.OrdinalIgnoreCase);

    public Leaderboard(string? path = null)
    {
        _path = path
            ?? Environment.GetEnvironmentVariable("LEADERBOARD_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "leaderboard.json");
        Load();
    }

    /// <summary>Record a score, keeping the best per player.</summary>
    public void Submit(string name, int score)
    {
        name = Normalize(name);
        if (name.Length == 0 || score < 0 || score > MaxScore) return;

        lock (_lock)
        {
            if (_best.TryGetValue(name, out var cur) && cur.Score >= score) return;
            _best[name] = new Entry { Name = name, Score = score, WhenUtc = DateTime.UtcNow };
            Save();
        }
    }

    public List<Entry> Top(int n)
    {
        lock (_lock)
        {
            return _best.Values
                .OrderByDescending(e => e.Score)
                .ThenBy(e => e.WhenUtc)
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
            var list = JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(_path));
            if (list is null) return;
            foreach (var e in list)
            {
                if (string.IsNullOrWhiteSpace(e.Name)) continue;
                var name = Normalize(e.Name);
                _best[name] = new Entry
                {
                    Name = name,
                    Score = Math.Clamp(e.Score, 0, MaxScore),
                    WhenUtc = e.WhenUtc == default ? DateTime.UtcNow : e.WhenUtc,
                };
            }
        }
        catch { /* corrupt or unreadable file: start fresh rather than crash */ }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(
                _best.Values.ToList(),
                new JsonSerializerOptions { WriteIndented = true });
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* best effort — never crash the server over the scoreboard */ }
    }
}