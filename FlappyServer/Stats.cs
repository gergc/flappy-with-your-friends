using System.Text.Json;

namespace FlappyServer;

/// <summary>
/// Live server counters shown on the main menu: the all-time flap total
/// (applied multiplayer flaps and reported single-player flaps, persisted
/// to a small JSON file so it survives restarts — mount a volume in Docker, mirroring
/// ACCOUNTS_FILE / CHAT_FILE; see FLAPS_FILE) and the number of users
/// online right now. The same file also carries the per-player counters
/// behind the profile page (flaps flown, MP rounds played, race wins, pipes
/// cleared). The totals are incremented in memory and written to disk on a
/// short debounce, so a busy server never touches the file per flap. Never
/// throws: a stats problem must not take the game down.
/// </summary>
public sealed class Stats : IDisposable
{
    /// <summary>How often pending flap increments hit the disk.</summary>
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(2);

    private readonly string _path;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _flusher;
    private int _disposed;

    private long _flaps;         // in-memory truth (Interlocked; never locked)
    private long _savedFlaps;    // last value written to disk
    private int _viewers;        // open chat streams = users attached right now (Interlocked)

    // Per-player counters (the profile page): flaps flown, MP rounds played,
    // race wins, pipes cleared. Keyed by display name, case-insensitive — the
    // same name the leaderboards use. Persisted alongside the flap total in
    // the same file (one debounced flush covers both).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, UserCounters> _users = new(StringComparer.OrdinalIgnoreCase);
    private long _userRevision;
    private long _savedUserRevision;

    // Presence fallback: a browser behind a proxy (or one that refuses to
    // hold SSE) never opens the chat stream, but the main-menu plate keeps
    // polling /api/stats every few seconds while the menu is up. Treat a
    // recent poll as "still online" so the counter never sits at 0 while
    // someone is plainly looking at it.
    private const long PollWindowMs = 15_000;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _pollers = new();

    public Stats(string? path = null)
    {
        _path = Path.GetFullPath(path
            ?? Environment.GetEnvironmentVariable("FLAPS_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "flaps.json"));
        Load();
        _flusher = Task.Run(FlushLoopAsync);
    }

    /// <summary>All-time registered flap total (survives restarts).</summary>
    public long Flaps => Interlocked.Read(ref _flaps);

    /// <summary>
    /// Users attached right now: one open chat stream per browser tab
    /// (main menu or game — the stream rides along with the page). Callers
    /// pair this with the live WebSocket player count for networks where
    /// the stream never opened.
    /// </summary>
    public int Viewers => Volatile.Read(ref _viewers);

    /// <summary>Track an open (or closed) chat stream for the online counter.</summary>
    public void AddViewers(int count) => Interlocked.Add(ref _viewers, count);

    /// <summary>Immutable snapshot of one player's counters.</summary>
    public sealed record UserStats(long Flaps, int Rounds, int Wins, long Pipes);

    /// <summary>Mutable per-player counters (Interlocked; read via Snapshot).</summary>
    private sealed class UserCounters
    {
        public long Flaps;
        public int Rounds;
        public int Wins;
        public long Pipes;
        public UserStats Snapshot() => new(
            Interlocked.Read(ref Flaps), Volatile.Read(ref Rounds),
            Volatile.Read(ref Wins), Interlocked.Read(ref Pipes));
    }

    /// <summary>Register flaps in the server total and the player's profile.</summary>
    public void RecordFlaps(string? name, int count = 1)
    {
        count = Math.Clamp(count, 0, 100_000);
        if (count == 0) return;
        Interlocked.Add(ref _flaps, count);
        if (string.IsNullOrWhiteSpace(name)) return;
        var displayName = name.Trim();
        if (displayName.Length > Accounts.MaxNameLength) displayName = displayName[..Accounts.MaxNameLength];
        var stat = _users.GetOrAdd(displayName, _ => new UserCounters());
        Interlocked.Add(ref stat.Flaps, count);
        Interlocked.Increment(ref _userRevision);
    }

    /// <summary>Record one completed MP round for a player: rounds +1, race
    /// pipes added, race win flagged. Endurance contributes the round only.</summary>
    public void RecordRound(string? name, int score, bool won)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var stat = _users.GetOrAdd(name.Trim(), _ => new UserCounters());
        Interlocked.Increment(ref stat.Rounds);
        if (score > 0) Interlocked.Add(ref stat.Pipes, score);
        if (won) Interlocked.Increment(ref stat.Wins);
        Interlocked.Increment(ref _userRevision);
    }

    /// <summary>Snapshot of one player's counters, or null when unknown.</summary>
    public UserStats? GetUser(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return _users.TryGetValue(name.Trim(), out var stat) ? stat.Snapshot() : null;
    }

    /// <summary>Stamp a client that just polled /api/stats (the presence
    /// signal of a tab whose SSE died). Key: account name when signed in,
    /// else the remote IP.</summary>
    public void NotePoll(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        var now = Environment.TickCount64;
        _pollers[key] = now;
        foreach (var (k, t) in _pollers)   // one entry per active tab: sweep is cheap
            if (now - t > PollWindowMs) _pollers.TryRemove(k, out _);
    }

    /// <summary>Clients that polled /api/stats within the presence window.</summary>
    public int Pollers()
    {
        var now = Environment.TickCount64;
        int n = 0;
        foreach (var (k, t) in _pollers)
        {
            if (now - t > PollWindowMs) _pollers.TryRemove(k, out _);
            else n++;
        }
        return n;
    }

    /// <summary>Write any pending increments to disk now (the debounced
    /// flusher and tests/shutdown call this; safe to call any time).</summary>
    public void Flush()
    {
        lock (_lock)
        {
            long snapshot = Flaps;
            long userRevision = Interlocked.Read(ref _userRevision);
            if (snapshot == _savedFlaps && userRevision == _savedUserRevision) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var tmp = _path + ".tmp";
                var payload = new
                {
                    flaps = snapshot,
                    users = _users.ToDictionary(kv => kv.Key, kv =>
                    {
                        var s = kv.Value.Snapshot();
                        return new { flaps = s.Flaps, rounds = s.Rounds, wins = s.Wins, pipes = s.Pipes };
                    }),
                };
                File.WriteAllText(tmp, JsonSerializer.Serialize(payload));
                File.Move(tmp, _path, overwrite: true);
                _savedFlaps = snapshot;
                _savedUserRevision = userRevision;
            }
            catch { /* best effort — never crash the server over the counter */ }
        }
    }

    private async Task FlushLoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(FlushInterval);
            while (await timer.WaitForNextTickAsync(_cts.Token)) Flush();
        }
        catch (OperationCanceledException) { /* disposed */ }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(_path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            if (doc.RootElement.TryGetProperty("flaps", out var flaps)
                && flaps.TryGetInt64(out long value) && value > 0)
            {
                Interlocked.Exchange(ref _flaps, value);
                _savedFlaps = value;
            }
            if (doc.RootElement.TryGetProperty("users", out var users)
                && users.ValueKind == JsonValueKind.Object)
            {
                foreach (var u in users.EnumerateObject())
                {
                    if (ReadCounters(u.Value) is { } counters) _users[u.Name] = counters;
                }
            }
        }
        catch { /* corrupt or unreadable file: start fresh rather than crash */ }
    }

    private static UserCounters? ReadCounters(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var c = new UserCounters();
        if (e.TryGetProperty("flaps", out var f) && f.TryGetInt64(out var fl) && fl > 0) c.Flaps = fl;
        if (e.TryGetProperty("rounds", out var r) && r.TryGetInt32(out var ro) && ro > 0) c.Rounds = ro;
        if (e.TryGetProperty("wins", out var w) && w.TryGetInt32(out var wi) && wi > 0) c.Wins = wi;
        if (e.TryGetProperty("pipes", out var p) && p.TryGetInt64(out var pi) && pi > 0) c.Pipes = pi;
        return c;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        try { _flusher.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        Flush();
        _cts.Dispose();
    }
}
