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
    private readonly object _lock = new();
    private readonly List<Client> _clients = new();
    private bool _roundActive;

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
                        client.Ready = r.Ready;
                        BroadcastLobby();
                        if (r.Ready) _ = TryStartRoundAsync();
                        break;
                    case Protocol.ScoreMsg s:
                        lock (_lock) { client.Score = s.Score; client.Finished = s.Finished; }
                        _leaderboard.Submit(client.Name, s.Score);
                        _ = CheckRoundEndAsync();
                        break;
                    case Protocol.FlapMsg:
                        // Relay flaps so everyone hears every player's quack.
                        var flapRelay = Protocol.Serialize(new Protocol.FlapMsg { Name = client.Name });
                        foreach (var c in Snapshot())
                            if (!ReferenceEquals(c, client)) await c.SendAsync(flapRelay);
                        break;
                    case Protocol.GhostMsg g:
                        var relay = Protocol.Serialize(new Protocol.GhostMsg
                        {
                            Name = client.Name,
                            Y = g.Y,
                            Dead = g.Dead,
                            Score = g.Score,
                            X = g.X,
                            // Server-side truth: the ghost wears the skin the
                            // account has equipped, whatever the client claims.
                            Skin = client.Skin,
                        });
                        foreach (var c in Snapshot())
                            if (!ReferenceEquals(c, client)) await c.SendAsync(relay);
                        break;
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
        lock (_lock)
        {
            if (_roundActive || _clients.Count == 0 || !_clients.All(c => c.Ready)) return;
            _roundActive = true;
            // Only players present at round start can block round-end; anyone
            // who joins mid-round spectates until the next one.
            foreach (var c in _clients) { c.Score = 0; c.Finished = false; c.Ready = false; c.InRound = true; }
        }
        var seed = Random.Shared.NextInt64();
        _log($"Round starting (seed {seed}).");
        var msg = Protocol.Serialize(new Protocol.RoundStartMsg { Seed = seed });
        foreach (var c in Snapshot()) await c.SendAsync(msg);
    }

    private async Task CheckRoundEndAsync()
    {
        bool allDone;
        lock (_lock)
        {
            if (_roundActive && _clients.Count == 0) _roundActive = false;
            var players = _clients.Where(c => c.InRound).ToList();
            allDone = _roundActive && players.Count > 0 && players.All(c => c.Finished);
        }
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
        }).ToList();
        var msg = Protocol.Serialize(new Protocol.LobbyMsg { Players = players });
        foreach (var c in Snapshot()) _ = c.SendAsync(msg);
    }
}