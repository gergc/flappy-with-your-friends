using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using System.Text.Json;

namespace FlappyServer;

/// <summary>
/// Live presence and debounced PostgreSQL persistence for global and per-player counters.
/// </summary>
public sealed class Stats : IDisposable
{
    /// <summary>How often pending flap increments reach PostgreSQL.</summary>
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(2);

    private readonly SnapshotStore _store;
    private readonly object _lock = new();
    internal object CounterGate { get; } = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _flusher;
    private int _disposed;

    private long _flaps;         // in-memory truth (Interlocked; never locked)
    private CounterBatches _batches = new();
    private long _savedFlaps;    // last value written to PostgreSQL
    private int _viewers;        // open chat streams = users attached right now (Interlocked)

    // Per-player counters (the profile page): flaps flown, MP rounds played,
    // race wins, pipes cleared. Keyed by display name, case-insensitive — the
    // same name the leaderboards use. Persisted alongside the flap total in
    // PostgreSQL (one debounced flush covers both).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, UserCounters> _users = new(StringComparer.OrdinalIgnoreCase);
    private long _userRevision;
    private long _savedUserRevision;

    // Presence fallback: a browser behind a proxy (or one that refuses to
    // hold SSE) never opens the chat stream, but the main-menu plate keeps
    // polling /api/stats every few seconds while the menu is up. Treat a
    // recent poll as "still online" so the counter never sits at 0 while
    // someone is plainly looking at it.
    private const long PollWindowMs = 15_000;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Time, string? Session)> _pollers = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, string> _sessions = new();
    private long _nextConnection;

    public Stats() : this(new MemorySnapshot()) { }

    internal Stats(SnapshotStore store)
    {
        _store = store;
        Load();
        _store.CompleteImport(() => JsonSerializer.Serialize(new { flaps = Flaps, users = _users.ToDictionary(e => e.Key, e => e.Value.Snapshot()) }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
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

    public long OpenPresence(string? session)
    {
        if (string.IsNullOrEmpty(session)) return 0;
        var id = Interlocked.Increment(ref _nextConnection);
        _sessions[id] = session;
        return id;
    }

    public void ClosePresence(long id)
    {
        if (id != 0) _sessions.TryRemove(id, out _);
    }

    public string[] OnlineAccounts(Accounts accounts) =>
        _sessions.Values.Concat(RecentPolls().Select(poll => poll.Session))
            .OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(accounts.ResolveSession).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();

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
        lock (CounterGate)
        {
            count = Math.Clamp(count, 0, 100_000);
            if (count == 0) return;
            Interlocked.Add(ref _flaps, count);
            if (string.IsNullOrWhiteSpace(name)) return;
            var displayName = name.Trim();
            var stat = _users.GetOrAdd(displayName, _ => new UserCounters());
            Interlocked.Add(ref stat.Flaps, count);
            Interlocked.Increment(ref _userRevision);
        }
    }

    /// <summary>Record one completed MP round for a player: rounds +1, race
    /// pipes added, race win flagged. Endurance contributes the round only.</summary>
    public void RecordRound(string? name, int score, bool won)
    {
        lock (CounterGate)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            var stat = _users.GetOrAdd(name.Trim(), _ => new UserCounters());
            Interlocked.Increment(ref stat.Rounds);
            if (score > 0) Interlocked.Add(ref stat.Pipes, score);
            if (won) Interlocked.Increment(ref stat.Wins);
            Interlocked.Increment(ref _userRevision);
        }
    }

    /// <summary>Move one player's counters to a new name (admin rename);
    /// counters already stored under the new name absorb the old ones.</summary>
    public void RenameUser(string oldName, string newName)
    {
        oldName = (oldName ?? "").Trim();
        newName = (newName ?? "").Trim();
        if (oldName.Length == 0 || newName.Length == 0) return;
        if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)) return;
        if (_users.TryRemove(oldName, out var counters))
        {
            var target = _users.GetOrAdd(newName, _ => new UserCounters());
            Interlocked.Add(ref target.Flaps, Interlocked.Read(ref counters.Flaps));
            Interlocked.Add(ref target.Rounds, Volatile.Read(ref counters.Rounds));
            Interlocked.Add(ref target.Wins, Volatile.Read(ref counters.Wins));
            Interlocked.Add(ref target.Pipes, Interlocked.Read(ref counters.Pipes));
            Interlocked.Increment(ref _userRevision);
        }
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
    public void NotePoll(string key, string? session)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        _pollers[key] = (Environment.TickCount64, session);
    }

    /// <summary>Clients that polled /api/stats within the presence window.</summary>
    public int Pollers() => RecentPolls().Count();

    private IEnumerable<(long Time, string? Session)> RecentPolls()
    {
        var now = Environment.TickCount64;
        foreach (var poll in _pollers)
        {
            if (now - poll.Value.Time > PollWindowMs) _pollers.TryRemove(poll);
            else yield return poll.Value;
        }
    }

    /// <summary>Write any pending increments to PostgreSQL now (the debounced
    /// flusher and tests/shutdown call this; safe to call any time).</summary>
    public void Flush(bool requireSuccess = false)
    {
        lock (_lock)
        {
            long snapshot = Flaps;
            long userRevision = Interlocked.Read(ref _userRevision);
            if (snapshot == _savedFlaps && userRevision == _savedUserRevision) return;
            try
            {
                if (_store is RelationalStore rows)
                {
                    (_savedFlaps, _savedUserRevision) = _batches.Flush(rows,_savedFlaps,snapshot,userRevision,
                        () => _users.ToDictionary(e => e.Key,e => e.Value.Snapshot(),StringComparer.OrdinalIgnoreCase));
                    return;
                }
                var payload = new
                {
                    flaps = snapshot,
                    users = _users.ToDictionary(kv => kv.Key, kv =>
                    {
                        var s = kv.Value.Snapshot();
                        return new { flaps = s.Flaps, rounds = s.Rounds, wins = s.Wins, pipes = s.Pipes };
                    }),
                };
                _store.Write(JsonSerializer.Serialize(payload));
                _savedFlaps = snapshot;
                _savedUserRevision = userRevision;
            }
            catch (Exception ex)
            {
                ServerLog.Error($"Counter flush failed and will be retried: {ex.GetBaseException().Message}");
                if (requireSuccess) throw;
            }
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

    internal void ForgetDevices(IEnumerable<string> expired)
    {
        foreach (var key in expired)
        {
            _users.TryRemove(key, out _);
            _batches.Forget(key);
        }
    }

    internal object SyncRoot => _lock;
    internal void ReloadAfterRollback()
    {
        _users.Clear(); _batches = new(); _savedFlaps = _flaps = _savedUserRevision = _userRevision = 0;
        if (_store is RelationalStore store) store.ResetMarker();
        Load();
    }

    private void Load()
    {
        try
        {
            if (_store is RelationalStore rows)
            {
                _savedFlaps = _flaps = rows.Query(rows.Global.Load).SingleOrDefault()?.Flaps ?? 0;
                foreach (var r in rows.Query(rows.Players.Load))
                {
                    _users[r.Player] = new UserCounters { Flaps = r.Flaps, Rounds = r.Rounds, Wins = r.Wins, Pipes = r.Pipes };
                    _batches.Seed(r.Player, _users[r.Player].Snapshot());
                }
                return;
            }
            if (_store.Read() is not { } snapshot) return;
            using var doc = JsonDocument.Parse(snapshot);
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
        catch when (_store.IsFixture) { /* corrupt or unreadable fixture: start fresh rather than crash */ }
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
