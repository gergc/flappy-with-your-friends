using System.Text.Json;

namespace FlappyServer;

/// <summary>
/// Live server counters shown on the main menu: the all-time flap total
/// (every flap the authoritative sim accepted, persisted to a small JSON
/// file so it survives restarts — mount a volume in Docker, mirroring
/// ACCOUNTS_FILE / CHAT_FILE; see FLAPS_FILE) and the number of users
/// online right now. The flap total is incremented in memory and written
/// to disk on a short debounce, so a busy server never touches the file
/// per flap. Never throws: a stats problem must not take the game down.
/// </summary>
public sealed class Stats : IDisposable
{
    /// <summary>How often pending flap increments hit the disk.</summary>
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(2);

    private readonly string _path;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _flusher;

    private long _flaps;         // in-memory truth (Interlocked; never locked)
    private long _savedFlaps;    // last value written to disk
    private int _viewers;        // open chat streams = users attached right now (Interlocked)

    // Presence fallback: a browser behind a proxy (or one that refuses to
    // hold SSE) never opens the chat stream, but the main-menu plate keeps
    // polling /api/stats every few seconds while the menu is up. Treat a
    // recent poll as "still online" so the counter never sits at 0 while
    // someone is plainly looking at it.
    private const long PollWindowMs = 15_000;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, long> _pollers = new();

    public Stats(string? path = null)
    {
        _path = path
            ?? Environment.GetEnvironmentVariable("FLAPS_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "flaps.json");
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

    /// <summary>Register one more flap (called by the authoritative sim).</summary>
    public void AddFlaps(int count = 1) => Interlocked.Add(ref _flaps, count);

    /// <summary>Track an open (or closed) chat stream for the online counter.</summary>
    public void AddViewers(int count) => Interlocked.Add(ref _viewers, count);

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
        long snapshot = Interlocked.Read(ref _flaps);
        lock (_lock)
        {
            if (snapshot == _savedFlaps) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(new { flaps = snapshot }));
                File.Move(tmp, _path, overwrite: true);
                _savedFlaps = snapshot;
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
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("flaps", out var flaps)
                && flaps.TryGetInt64(out long value) && value > 0)
            {
                Interlocked.Exchange(ref _flaps, value);
                _savedFlaps = value;
            }
        }
        catch { /* corrupt or unreadable file: start fresh rather than crash */ }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _flusher.Wait(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        Flush();
        _cts.Dispose();
    }
}