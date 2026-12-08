using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using FlappyCore;

namespace FlappyServer;

/// <summary>
/// The one-and-only lobby: every browser connects over WebSocket, readies
/// up, and plays synchronized rounds together. Same JSON protocol the old
/// TCP server spoke (minus discovery/directory), relayed over /ws.
/// </summary>
public class GameHub
{
    private readonly Action<string> _log;
    private readonly Leaderboard _leaderboard;
    private readonly Accounts _accounts;
    /// <summary>
    /// Multiplayer input/state update rate cap, per client: at most this many
    /// flap messages per second are replayed into the authoritative sim. The
    /// ghost broadcast runs slower (5 Hz) and clients interpolate.
    /// </summary>
    private const int MaxUpdatesPerSecond = 20;
    /// <summary>Ghost snapshots go out this often (5 Hz); clients smooth between them.</summary>
    private const int GhostIntervalMs = 200;

    private readonly object _lock = new();
    private readonly List<Client> _clients = new();
    private bool _roundActive;
    /// <summary>Increments per round so the sim-loop task can spot it was superseded.</summary>
    private int _roundId;
    /// <summary>Seed of the in-progress (or last) round, for mid-round joiners
    /// catching up to a live course.</summary>
    private long _roundSeed;

    private sealed class Client
    {
        public required WebSocket Ws;
        public required string Name;
        /// <summary>Server-verified account name; null for guests (no XP/level).</summary>
        public string? AccountName;
        /// <summary>Account level (0 for guests) and equipped skin, snapshotted at join.</summary>
        public int Level;
        public string Skin = Skins.DefaultId;
        public int Score;
        public bool Finished;
        public bool Ready;
        /// <summary>
        /// True while the client took part in the current round. Players who
        /// join mid-round don't block round-end: the results screen used to
        /// hang forever when a late joiner never finished.
        /// </summary>
        public bool InRound;
        /// <summary>
        /// True = spectator slot: watching the round live without playing.
        /// Spectators never ready up, never block round start, and get no
        /// authoritative sim (no XP, no score, no ghost of their own).
        /// </summary>
        public bool Spectator;

        // ---- server-authoritative simulation ----
        /// <summary>The server's own copy of this player's bird, run from the
        /// round's shared seed. Positions, deaths and scores come from here —
        /// client-reported positions are never trusted (anti-cheat).</summary>
        public GameSim? Sim;
        /// <summary>server sim frame - client sim frame, estimated from the
        /// first flap of the round so flaps land on the matching tick.</summary>
        public long? FlapAlign;
        /// <summary>Flap targets (server-sim frames), kept sorted; applied as
        /// the sim steps through them.</summary>
        public readonly List<long> PendingFlaps = new();
        /// <summary>Arrival times (ms) of recent flaps, for the 20/s cap.</summary>
        public readonly List<long> FlapLog = new();

        private readonly SemaphoreSlim _send = new(1, 1);

        public async Task SendAsync(string json)
        {
            if (Ws.State != WebSocketState.Open) return;
            await _send.WaitAsync();
            try
            {
                await Ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch { /* client vanished; receive loop will clean up */ }
            finally { _send.Release(); }
        }

        // ---- coalescing ghost delivery ----
        // Ghost snapshots are STATE, not events: only the newest one matters.
        // Each client keeps a one-slot mailbox — EnqueueGhost overwrites any
        // snapshot that hasn't gone out yet, and a single drain task always
        // sends the latest. A slow socket therefore delays only ITS delivery:
        // the 5 Hz broadcast never waits on it, and stale snapshots coalesce
        // away instead of piling up behind a stalled send. (The old
        // sequential fan-out let one stalled client block the broadcast task,
        // whose IsCompleted gate then skipped ghost ticks for EVERYONE —
        // with 7+ players on mixed connections that meant everybody's ghosts
        // stuttered and death flags landed late.)
        private string? _ghostPending;
        private Task? _ghostDraining;
        private readonly object _ghostGate = new();

        public void EnqueueGhost(string json)
        {
            lock (_ghostGate)
            {
                _ghostPending = json;
                if (_ghostDraining is null || _ghostDraining.IsCompleted)
                    _ghostDraining = DrainGhostAsync();
            }
        }

        private async Task DrainGhostAsync()
        {
            while (true)
            {
                string? json;
                lock (_ghostGate) { json = _ghostPending; _ghostPending = null; }
                if (json is null) return;
                await SendAsync(json);
            }
        }
    }

    public GameHub(Action<string> log, Leaderboard leaderboard, Accounts accounts)
    {
        _log = log;
        _leaderboard = leaderboard;
        _accounts = accounts;
    }

    public int PlayerCount() { lock (_lock) return _clients.Count; }

    public async Task HandleAsync(WebSocket ws, string? accountName = null)
    {
        Client? client = null;
        try
        {
            // First message must be "join".
            var first = await ReceiveTextAsync(ws);
            var join = Protocol.Deserialize(first ?? "");
            if (join is not Protocol.JoinMsg j || string.IsNullOrWhiteSpace(j.Name))
            {
                await SendRaw(ws, Protocol.Serialize(new Protocol.ErrorMsg { Reason = "Invalid join." }));
                return;
            }

            lock (_lock)
            {
                if (_clients.Count < Protocol.MaxPlayers)
                {
                    // Signed-in clients join under their server-verified account
                    // name; only guests use the name from the join message.
                    var name = (string.IsNullOrWhiteSpace(accountName) ? j.Name : accountName).Trim();
                    if (name.Length > 16) name = name[..16];
                    client = new Client { Ws = ws, Name = name };
                    // Joining while a round is in progress lands in the
                    // spectator slot: watch now, "join next game" when ready.
                    client.Spectator = _roundActive;
                    if (!string.IsNullOrWhiteSpace(accountName))
                    {
                        // Level + equipped skin come from the account, never the client.
                        client.AccountName = accountName;
                        var profile = _accounts.GetProfile(accountName);
                        if (profile is not null) { client.Level = profile.Level; client.Skin = profile.Skin; }
                    }
                    _clients.Add(client);
                }
            }

            if (client is null)
            {
                await SendRaw(ws, Protocol.Serialize(new Protocol.ErrorMsg { Reason = "Server full." }));
                return;
            }

            await client.SendAsync(Protocol.Serialize(new Protocol.JoinedMsg { PlayerId = 0, RoundDelayMs = 6000 }));
            _log($"'{client.Name}' joined. ({PlayerCount()} online)");
            BroadcastLobby();

            // Mid-round joiner (spectator slot): hand them the live course so
            // they can watch it from the first pipe they're about to see, not
            // from an empty field. Frame > 0 tells the client to fast-forward
            // its own replica sim to the server's current tick.
            Protocol.RoundStartMsg? catchUp = null;
            lock (_lock)
            {
                if (_roundActive)
                {
                    var frame = _clients.Where(c => c.Sim is not null)
                        .Select(c => c.Sim!.Frame).DefaultIfEmpty(0).Min();
                    catchUp = new Protocol.RoundStartMsg { Seed = _roundSeed, StartYOffset = 0, Frame = frame };
                }
            }
            if (catchUp is not null)
                await client.SendAsync(Protocol.Serialize(catchUp));

            _ = TryStartRoundAsync();

            string? line;
            while ((line = await ReceiveTextAsync(ws)) != null)
            {
                var msg = Protocol.Deserialize(line);
                switch (msg)
                {
                    case Protocol.StartRoundMsg:
                        _ = TryStartRoundAsync();
                        break;
                    case Protocol.ReadyMsg r:
                        lock (_lock)
                        {
                            client.Ready = r.Ready;
                            if (r.Spectate && !_roundActive)
                            {
                                // Take the spectator slot between rounds: drop
                                // out of the previous round's state so nothing
                                // stale lingers (a leftover sim would keep
                                // broadcasting ghosts, InRound would hang
                                // round-end).
                                client.Spectator = true;
                                client.Sim = null;
                                client.InRound = false;
                                client.Score = 0;
                                client.Finished = false;
                            }
                            else if (!r.Spectate)
                            {
                                // Normal ready toggle, or "join next game"
                                // coming out of the spectator slot.
                                client.Spectator = false;
                            }
                        }
                        BroadcastLobby();
                        if (r.Ready && !r.Spectate) _ = TryStartRoundAsync();
                        break;
                    case Protocol.FlapMsg f:
                        // Relay flaps so everyone hears every player's quack.
                        var flapRelay = Protocol.Serialize(new Protocol.FlapMsg { Name = client.Name, F = f.F });
                        foreach (var c in Snapshot())
                            if (!ReferenceEquals(c, client)) await c.SendAsync(flapRelay);
                        // Authoritative input: replay the flap into the server's
                        // own sim (rate-capped). Positions/scores/deaths are
                        // computed HERE — a cheating client cannot claim a
                        // position, only ask to flap (at most 20 times/second).
                        EnqueueFlap(client, f.F);
                        break;
                    case Protocol.PingMsg p:
                        // Latency probe: echo it so the client can measure the
                        // one-way delay (ghost staleness) instead of guessing.
                        await client.SendAsync(Protocol.Serialize(new Protocol.PongMsg { T = p.T }));
                        break;
                    // Client-reported scores and ghost positions are ignored on
                    // purpose: the server's simulation is the only source of
                    // truth for where birds are and what they scored.
                }
            }
        }
        catch { /* client vanished */ }
        finally
        {
            if (client != null)
            {
                lock (_lock) _clients.Remove(client);
                _log($"'{client.Name}' left. ({PlayerCount()} online)");
                BroadcastLobby();
                _ = CheckRoundEndAsync();
                _ = TryStartRoundAsync(); // the departed player may have been the blocker
            }
            try { ws.Dispose(); } catch { }
        }
    }

    // ---------------- round flow ----------------

    private async Task TryStartRoundAsync()
    {
        long seed;
        var startOffsets = new List<(Client C, int Offset)>();
        int round;
        lock (_lock)
        {
            // Spectators watch but don't play: they never ready up and never
            // block a round from starting. With only spectators connected
            // there is nothing to play, so no round starts.
            var players = _clients.Where(c => !c.Spectator).ToList();
            if (_roundActive || players.Count == 0 || !players.All(c => c.Ready)) return;
            _roundActive = true;
            round = ++_roundId;
            // 32-bit seed, never a full 64-bit one: the seed crosses the wire
            // as a JSON number, and browsers parse JSON numbers as float64 —
            // exact only up to 2^53. A 64-bit seed loses its low bits in
            // JSON.parse, so every client's mulberry32 stream (seeded from the
            // low 32 bits) diverged from the server's authoritative sim: the
            // client flew one pipe course while the server killed the bird on
            // another — "perfect pipe threading still dies in MP". The sim only
            // ever consumes 32 bits (GameSim.MakeRngSeed), so masking loses
            // nothing and the value survives the round trip bit-for-bit.
            seed = (uint)Random.Shared.NextInt64();
            _roundSeed = seed;
            // Only players present at round start can block round-end; anyone
            // who joins mid-round spectates until the next one.
            foreach (var c in players)
            {
                c.Score = 0; c.Finished = false; c.Ready = false; c.InRound = true;
                // Server-side truth: each bird gets its own start-height offset
                // (so they don't stack up), chosen and shared by the server —
                // never randomized client-side. The server sim runs with the
                // same seed + offset, and the same mulberry32 PRNG as the web
                // client, so every sim sees the identical course.
                var offset = Random.Shared.Next(-30, 31);
                var sim = new GameSim(seed) { StartYOffset = offset, Spectate = true };
                sim.BeginMultiplayerRound(seed);
                c.Sim = sim;
                c.FlapAlign = null;
                c.PendingFlaps.Clear();
                c.FlapLog.Clear();
                startOffsets.Add((c, offset));
            }
            // A former player who moved to the spectator slot between rounds
            // must not linger in the old round's state.
            foreach (var c in _clients.Where(c => c.Spectator))
            {
                c.Sim = null; c.InRound = false; c.Score = 0; c.Finished = false;
            }
        }
        _log($"Round starting (seed {seed}).");
        // Each player is told its OWN start offset (the server's choice).
        foreach (var (c, offset) in startOffsets)
            await c.SendAsync(Protocol.Serialize(new Protocol.RoundStartMsg { Seed = seed, StartYOffset = offset }));
        // Spectators get the seed too (their offset/frame are unused) so their
        // replica course scrolls in sync with the round they're watching.
        foreach (var c in Snapshot().Where(c => c.Spectator))
            await c.SendAsync(Protocol.Serialize(new Protocol.RoundStartMsg { Seed = seed }));
        // Ready flags just reset for the new round — push a fresh lobby so
        // every client's roster/ready-up screen clears them immediately.
        BroadcastLobby();
        _ = RunRoundSimsAsync(round);
    }

    /// <summary>
    /// Steps every in-round player's authoritative sim in real time (240 Hz
    /// ticks, flaps applied on their target frame), broadcasts ghost snapshots
    /// at 5 Hz, and settles scores/deaths the moment a bird dies. This is what
    /// makes multiplayer positions server-side: clients only ever send flap
    /// commands.
    /// </summary>
    private async Task RunRoundSimsAsync(int round)
    {
        var watch = Stopwatch.StartNew();
        long lastGhostMs = -GhostIntervalMs;   // send a snapshot right away
        while (_roundActive && round == _roundId)
        {
            await Task.Delay(8);
            long targetFrame = (long)(watch.Elapsed.TotalSeconds * GameSim.TickRate);
            bool someoneFinished = false;

            foreach (var c in Snapshot())
            {
                var sim = c.Sim;
                if (sim is null) continue;

                int guard = 0;
                while (sim.Frame < targetFrame && guard++ < GameSim.TickRate)
                {
                    ApplyDueFlaps(c, sim.Frame);
                    sim.Step();
                }
                ApplyDueFlaps(c, sim.Frame);   // flaps that arrived "late"

                if (sim.State == GameSim.Phase.Dead && !c.Finished)
                {
                    // Death + score are decided by the server's sim, never the
                    // client's claim.
                    lock (_lock) { c.Finished = true; c.Score = sim.Score; }
                    _leaderboard.Submit(c.Name, sim.Score);
                    someoneFinished = true;
                }
            }

            long nowMs = watch.ElapsedMilliseconds;
            if (nowMs - lastGhostMs >= GhostIntervalMs)
            {
                lastGhostMs = nowMs;
                // Fire-and-forget per client: EnqueueGhost only writes a slot
                // and (maybe) starts that client's own drain task, so the
                // authoritative sim never blocks on a slow socket — and one
                // stalled client can't skip ghost ticks for the others.
                BroadcastGhosts();
            }

            if (someoneFinished) _ = CheckRoundEndAsync();
        }
    }

    /// <summary>Replay flaps whose target frame has been reached into the sim.</summary>
    private void ApplyDueFlaps(Client c, long frame)
    {
        if (c.PendingFlaps.Count == 0) return;
        lock (_lock)
        {
            while (c.PendingFlaps.Count > 0 && c.PendingFlaps[0] <= frame)
            {
                c.PendingFlaps.RemoveAt(0);
                c.Sim?.Flap();
            }
        }
    }

    /// <summary>
    /// Queue a flap for replay into the client's authoritative sim. Flaps are
    /// rate-capped (MaxUpdatesPerSecond per second — excess is dropped, which
    /// also defeats spam/cheat floods), and replayed at the sim frame matching
    /// the client's timestamp so server and client birds stay in step.
    /// </summary>
    private void EnqueueFlap(Client client, long clientFrame)
    {
        long now = Environment.TickCount64;
        lock (_lock)
        {
            var sim = client.Sim;
            if (sim is null || sim.State == GameSim.Phase.Dead) return;

            // 20-updates-per-second cap: drop anything beyond the last second.
            // The web client caps itself at 18/s (see flapInput) — strictly
            // stricter than this — so a flap the client accepts can never be
            // dropped here by a sliding-window edge disagreement between the
            // two machines' clocks: the predictor is always the binding cap,
            // and both sims drop the same flaps.
            client.FlapLog.RemoveAll(t => now - t >= 1000);
            if (client.FlapLog.Count >= MaxUpdatesPerSecond) return;
            client.FlapLog.Add(now);

            // Map the client's flap onto the server's sim timeline. The offset
            // folds in network latency and the round-start skew (a constant,
            // absorbed into the estimate); see FlapAlignTracker for how jumps
            // (the client catching its world up) are re-anchored instantly.
            var align = FlapAlignTracker.Step(client.FlapAlign, sim.Frame - clientFrame);
            client.FlapAlign = align;
            if (align.HasValue && client.PendingFlaps.Count < 64)
            {
                client.PendingFlaps.Add(clientFrame + align.Value);
                client.PendingFlaps.Sort();
            }
        }
    }

    /// <summary>Send every in-round player's current position to the others (5 Hz).</summary>
    private void BroadcastGhosts()
    {
        var players = Snapshot().Where(c => c.Sim is not null).ToList();
        foreach (var c in players)
        {
            var sim = c.Sim!;
            var json = Protocol.Serialize(new Protocol.GhostMsg
            {
                Name = c.Name,
                Y = (int)Math.Round(sim.BirdY),
                Dead = sim.State == GameSim.Phase.Dead,
                Score = sim.Score,
                X = Math.Round(sim.DeathWorldX ?? sim.WorldX),
                Frame = sim.Frame,
                Skin = c.Skin,
            });
            // Everyone — INCLUDING the owner. The server's sim is the only
            // source of truth for death, and a client whose local sim drifts
            // (dropped flaps, a lagging tab) would otherwise never learn its
            // bird died here. Clients reconcile on their own ghost's dead flag.
            // Delivery is coalesced per client (latest snapshot wins), so a
            // stalled socket only ever delays its own ghosts.
            foreach (var o in Snapshot())
                o.EnqueueGhost(json);
        }
    }

    private async Task CheckRoundEndAsync()
    {
        bool allDone, nobodyInRound = false;
        lock (_lock)
        {
            if (_roundActive && _clients.Count == 0) _roundActive = false;
            var players = _clients.Where(c => c.InRound).ToList();
            if (_roundActive && players.Count == 0)
            {
                // Everybody who took part in the round left and only mid-round
                // joiners remain: close the round, or _roundActive would block
                // every future round forever.
                _roundActive = false;
                nobodyInRound = true;
            }
            allDone = _roundActive && players.Count > 0 && players.All(c => c.Finished);
        }
        if (nobodyInRound) { BroadcastLobby(); return; }
        if (!allDone) return;

        // Small settle delay so late score messages arrive.
        await Task.Delay(750);
        lock (_lock)
        {
            var players = _clients.Where(c => c.InRound).ToList();
            if (!_roundActive || players.Count == 0 || !players.All(c => c.Finished)) return;
            _roundActive = false;
        }

        // Credit the round's XP to everyone who took part (accounts only;
        // guests have no progression). Done before standings so the levels
        // shown already include this round's earnings.
        foreach (var c in Snapshot().Where(c => c.InRound && c.AccountName is not null))
        {
            var award = _accounts.AwardXp(c.AccountName, c.Score);
            if (award is not null) c.Level = award.LevelAfter;
        }

        var standings = Snapshot().Where(c => c.InRound).OrderByDescending(c => c.Score).Select(c => new Protocol.PlayerInfo
        {
            PlayerId = 0,
            Name = c.Name,
            Score = c.Score,
            Finished = c.Finished,
            Level = c.AccountName is null ? null : c.Level,
            Skin = c.AccountName is null ? null : c.Skin,
        }).ToList();

        _log("Round over. " + string.Join(", ", standings.Select(s => $"{s.Name}: {s.Score}")));
        var msg = Protocol.Serialize(new Protocol.RoundResultMsg { Standings = standings, NextRoundInMs = 8000 });
        foreach (var c in Snapshot()) await c.SendAsync(msg);

        // Auto next round if anyone is still connected.
        if (PlayerCount() > 0)
        {
            await Task.Delay(8000);
            _ = TryStartRoundAsync();
        }
    }

    // ---------------- helpers ----------------

    private List<Client> Snapshot() { lock (_lock) return _clients.ToList(); }

    private static async Task SendRaw(WebSocket ws, string json)
    {
        try { await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None); }
        catch { }
    }

    /// <summary>Read one text message, reassembling fragmented frames.</summary>
    private static async Task<string?> ReceiveTextAsync(WebSocket ws)
    {
        var sb = new StringBuilder();
        while (true)
        {
            var buf = new byte[16 * 1024];
            WebSocketReceiveResult res;
            try { res = await ws.ReceiveAsync(buf, CancellationToken.None); }
            catch { return null; }
            if (res.MessageType == WebSocketMessageType.Close) return null;
            sb.Append(Encoding.UTF8.GetString(buf, 0, res.Count));
            if (res.EndOfMessage) return sb.ToString();
        }
    }

    private void BroadcastLobby()
    {
        var players = Snapshot().Select(c => new Protocol.PlayerInfo
        {
            Name = c.Name,
            Score = c.Score,
            Finished = c.Finished,
            Ready = c.Ready,
            Level = c.AccountName is null ? null : c.Level,
            Skin = c.AccountName is null ? null : c.Skin,
            Spectator = c.Spectator,
        }).ToList();
        var msg = Protocol.Serialize(new Protocol.LobbyMsg { Players = players });
        foreach (var c in Snapshot()) _ = c.SendAsync(msg);
    }
}

/// <summary>
/// Tracks the offset between a client's sim frame and the server's, so flap
/// commands (which carry the CLIENT's frame number) can be replayed into the
/// server's authoritative sim at the matching tick. The offset is dominated
/// by a constant — round-start skew + network latency — but it JUMPS whenever
/// the client catches its world up (fast-forward / hidden-tab catch-up burst
/// shift the client's frame numbers mid-round).
///
/// The first sample bootstraps the estimate; small drifts fold in with a
/// gentle EMA; a change bigger than <see cref="SnapThreshold"/> SNAPS instead
/// of easing. Easing toward a jump is what made the server's bird diverge
/// from the one the player actually flew: a 600-tick catch-up left flaps
/// landing up to ~420 ticks (1.75 s) early for ~10 flaps while the EMA
/// converged — enough to thread different gaps, so the server killed birds
/// that were flown cleanly and the players' ghosts "fell out of the sky"
/// (the 7-player playtest desync). Snapping re-anchors within ONE flap of
/// any jump, and the snap threshold sits far above per-flap latency jitter
/// (±~30 ticks) so healthy tracking never false-snaps.
/// </summary>
public static class FlapAlignTracker
{
    /// <summary>Ticks. A bigger implied-offset change is a frame-number jump, not drift.</summary>
    public const long SnapThreshold = 96;
    /// <summary>
    /// Hard bound on the offset (2 s of sim): a bogus or wildly stale frame
    /// number can never steer a flap further from its true tick.
    /// </summary>
    public const long ClampTicks = 480;

    /// <summary>
    /// Fold one (serverFrame - clientFrame) sample into the running offset.
    /// Returns the new estimate (never null after the first call).
    /// </summary>
    public static long? Step(long? current, long implied)
    {
        long v = Math.Clamp(implied, -ClampTicks, ClampTicks);
        if (current is null) return v;                       // bootstrap
        if (Math.Abs(v - current.Value) > SnapThreshold) return v;  // snap: the client's frames jumped
        return current.Value + (long)Math.Round(0.2 * (v - current.Value));
    }
}