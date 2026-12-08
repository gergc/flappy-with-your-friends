using System.Net.WebSockets;
using System.Text;
using FlappyCore;

namespace FlappyServer;

/// <summary>Runs the authoritative simulation for the multiplayer lobby.</summary>
public sealed class GameHub(Action<string> log, Leaderboard leaderboard, Accounts accounts)
{
    private const int CountdownLeadMs = 600;
    private const int ReadyGraceMs = 250;
    private const int SnapshotIntervalMs = 50;
    private const int ResultsDelayFrames = GameSim.TickRate * 3 / 4;
    private const int MaxFlapsPerSecond = 20;
    private const int MaxAheadFrames = 96;
    private const int MaxLateFrames = 60;

    private readonly object _gate = new();
    private readonly List<Client> _clients = new();
    private int _nextPlayerId;
    private int _nextRoundId;
    private Round? _round;
    private bool _startScheduled;

    private sealed class Client(int id, string name, string? accountName, GameOutbox outbox)
    {
        public int Id { get; } = id;
        public string Name { get; } = name;
        public string? AccountName { get; } = accountName;
        public GameOutbox Outbox { get; } = outbox;
        public string Skin = Skins.DefaultId;
        public int? Level;
        public bool Spectator;
        public bool Ready;
        public int Score;
        public bool Finished;

        public Protocol.PlayerInfo Info() => new()
        {
            PlayerId = Id, Name = Name, Level = Level, Skin = Skin,
            Spectator = Spectator, Ready = Ready, Score = Score, Finished = Finished,
        };
    }

    private sealed class Round(int id, long seed, long startAtMs)
    {
        public int Id { get; } = id;
        public long Seed { get; } = seed;
        public long StartAtMs { get; } = startAtMs;
        public int Frame;
        public int? ResultsFrame;
        public long LastSnapshotMs = startAtMs - CountdownLeadMs;
        public readonly Dictionary<int, Racer> Racers = new();
    }

    private readonly record struct Input(int Seq, int Frame);

    private sealed class Racer(Client client, GameSim sim)
    {
        public Client Client { get; } = client;
        public GameSim Sim { get; } = sim;
        public int? DeathFrame;
        public int LastReceived;
        public int LastScheduledFrame;
        public Task ScoreWrite = Task.CompletedTask;
        public readonly Queue<Input> Pending = new();
        public readonly Queue<int> Recent = new();

        // Rejected inputs have no pending entry. A later rejection must never
        // acknowledge an earlier input that is still waiting for its tick.
        public int InputAck => Pending.TryPeek(out var next) ? next.Seq - 1 : LastReceived;

        public Protocol.BirdState Snapshot() => new(Client.Id, Client.Name, Client.Skin,
            Sim.DeathWorldX ?? Sim.WorldX, Sim.BirdY, Sim.BirdV, Sim.BirdAngle, Sim.Score, DeathFrame, InputAck);
    }

    public int PlayerCount() { lock (_gate) return _clients.Count; }

    public async Task HandleAsync(WebSocket socket, string? accountName = null)
    {
        using var outbox = new GameOutbox(socket);
        Client? client = null;
        Task writer = Task.CompletedTask;
        try
        {
            var first = Protocol.Deserialize(await ReceiveTextAsync(socket, outbox.Token) ?? "");
            if (first is not Protocol.JoinMsg join || string.IsNullOrWhiteSpace(join.Name))
            {
                await SendErrorAsync(socket, "Invalid join.");
                return;
            }
            if (join.Version != Protocol.MultiplayerVersion)
            {
                await SendErrorAsync(socket, "Multiplayer updated. Reload the page to join.");
                return;
            }

            var name = (accountName ?? join.Name).Trim();
            if (name.Length > 16) name = name[..16];
            var profile = accountName is null ? null : accounts.GetProfile(accountName);
            lock (_gate)
            {
                if (_clients.Count < Protocol.MaxPlayers)
                {
                    client = new Client(++_nextPlayerId, name, accountName, outbox)
                    {
                        Spectator = _round is not null,
                        Level = profile?.Level,
                        Skin = profile?.Skin ?? Skins.DefaultId,
                    };
                    _clients.Add(client);
                    Send(client, new Protocol.JoinedMsg { PlayerId = client.Id, Version = Protocol.MultiplayerVersion });
                    BroadcastLobby(client);
                    if (_round is { } round)
                    {
                        SendStart(client, round);
                        outbox.Publish(Protocol.Serialize(Capture(round)));
                    }
                }
            }

            if (client is null)
            {
                await SendErrorAsync(socket, "Server full.");
                return;
            }
            writer = outbox.WriteAsync();
            log($"'{client.Name}' joined. ({PlayerCount()} online)");

            while (await ReceiveTextAsync(socket, outbox.Token) is { } line)
            {
                var message = Protocol.Deserialize(line);
                lock (_gate)
                {
                    switch (message)
                    {
                        case Protocol.StartRoundMsg:
                            TryStartRound();
                            break;
                        case Protocol.ReadyMsg ready:
                            if (!ready.Spectate || _round is null)
                            {
                                client.Spectator = ready.Spectate;
                                client.Ready = ready.Ready && !ready.Spectate;
                            }
                            BroadcastLobby();
                            TryStartRound();
                            break;
                        case Protocol.FlapMsg flap:
                            ReceiveFlap(client, flap);
                            break;
                        case Protocol.PingMsg ping:
                            Send(client, new Protocol.PongMsg { T = ping.T, ServerTimeMs = Environment.TickCount64 });
                            break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The socket closed or its writer timed out.
        }
        finally
        {
            outbox.Stop();
            if (client is not null)
            {
                lock (_gate)
                {
                    _clients.Remove(client);
                    if (_round is { } round && round.Racers.Remove(client.Id) && round.Racers.Count == 0)
                    {
                        _round = null;
                        var canceled = Protocol.Serialize(new Protocol.RoundCanceledMsg { RoundId = round.Id });
                        foreach (var peer in _clients) peer.Outbox.Control(canceled, roundBoundary: true);
                    }
                    BroadcastLobby();
                    TryStartRound();
                }
                log($"'{client.Name}' left. ({PlayerCount()} online)");
            }
            await writer;
        }
    }

    // All round state and outbox enqueues are serialized by _gate. Each socket
    // has its own writer and no network await runs under this lock.
    private void TryStartRound()
    {
        if (_round is not null || _startScheduled) return;
        if (!_clients.Any(c => !c.Spectator) || _clients.Any(c => !c.Spectator && !c.Ready)) return;
        _startScheduled = true;
        _ = StartAfterReadyWindowAsync();
    }

    private async Task StartAfterReadyWindowAsync()
    {
        // Ready and Join Next arrive on different sockets. Give in-flight
        // roster changes a short window before committing the round membership.
        await Task.Delay(ReadyGraceMs);
        lock (_gate)
        {
            _startScheduled = false;
            StartRoundIfReady();
        }
    }

    private void StartRoundIfReady()
    {
        if (_round is not null) return;
        var players = _clients.Where(c => !c.Spectator).ToArray();
        if (players.Length == 0 || players.Any(c => !c.Ready)) return;

        var round = new Round(++_nextRoundId, (uint)Random.Shared.NextInt64(),
            Environment.TickCount64 + CountdownLeadMs);
        _round = round;
        foreach (var client in _clients)
        {
            client.Score = 0;
            client.Finished = false;
            client.Ready = false;
            if (!client.Spectator)
            {
                var sim = new GameSim(round.Seed) { StartYOffset = Random.Shared.Next(-30, 31), Spectate = true };
                sim.BeginMultiplayerRound(round.Seed);
                round.Racers.Add(client.Id, new Racer(client, sim));
            }
            SendStart(client, round);
        }
        BroadcastLobby();
        Publish(round);
        log($"Round {round.Id} starting (seed {round.Seed}).");
        _ = RunRoundAsync(round);
    }

    private static void SendStart(Client client, Round round)
    {
        round.Racers.TryGetValue(client.Id, out var racer);
        Send(client, new Protocol.RoundStartMsg
        {
            RoundId = round.Id, Seed = round.Seed, StartAtMs = round.StartAtMs,
            ServerTimeMs = Environment.TickCount64, Spectating = racer is null,
            StartYOffset = (int)(racer?.Sim.StartYOffset ?? 0),
        }, roundBoundary: true);
    }

    private void ReceiveFlap(Client client, Protocol.FlapMsg flap)
    {
        if (_round is not { } round || flap.RoundId != round.Id
            || !round.Racers.TryGetValue(client.Id, out var racer)
            || flap.Seq <= 0 || flap.Seq - 1 != racer.LastReceived)
            return;

        racer.LastReceived = flap.Seq;
        if (racer.DeathFrame is not null || flap.Frame < GameSim.CountdownTicks
            || flap.Frame < (long)round.Frame - MaxLateFrames || flap.Frame > (long)round.Frame + MaxAheadFrames)
            return;

        // Late input runs at the next unstepped frame. Preserve sequence order
        // when a clock adjustment or a burst would otherwise reorder targets.
        int frame = Math.Max(Math.Max(flap.Frame, round.Frame), racer.LastScheduledFrame);
        while (racer.Recent.TryPeek(out int previous) && frame - previous >= GameSim.TickRate)
            racer.Recent.Dequeue();
        if (racer.Recent.Count >= MaxFlapsPerSecond) return;

        racer.LastScheduledFrame = frame;
        racer.Recent.Enqueue(frame);
        racer.Pending.Enqueue(new Input(flap.Seq, frame));
    }

    private async Task RunRoundAsync(Round round)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(8));
        Task[] scoreWrites = [];
        while (await timer.WaitForNextTickAsync())
        {
            lock (_gate)
            {
                if (_round != round) return;
                long now = Environment.TickCount64;
                long clockFrame = Math.Max(0, (now - round.StartAtMs) * GameSim.TickRate / 1000);
                long target = Math.Min(clockFrame, (long)round.Frame + GameSim.TickRate);
                while (round.Frame < target)
                {
                    Step(round);
                    if (round.ResultsFrame is null && round.Racers.Values.All(r => r.DeathFrame is not null))
                        round.ResultsFrame = round.Frame + ResultsDelayFrames;
                    if (round.Frame >= round.ResultsFrame) break;
                }

                if (round.Frame >= round.ResultsFrame)
                {
                    scoreWrites = round.Racers.Values.Select(r => r.ScoreWrite).ToArray();
                    Publish(round);
                    break;
                }
                if (now - round.LastSnapshotMs >= SnapshotIntervalMs)
                {
                    round.LastSnapshotMs = now;
                    Publish(round);
                }
            }
        }

        await Task.WhenAll(scoreWrites);
        lock (_gate)
        {
            if (_round != round) return;
            var state = Capture(round);
            foreach (var racer in round.Racers.Values)
            {
                var client = racer.Client;
                var award = accounts.AwardXp(client.AccountName, racer.Sim.Score);
                if (award is not null) client.Level = award.LevelAfter;
            }

            var standings = round.Racers.Values.Select(r => r.Client.Info()).OrderByDescending(p => p.Score).ToList();
            var result = Protocol.Serialize(new Protocol.RoundResultMsg
            {
                State = state, Standings = standings, NextRoundInMs = 8000,
            });
            foreach (var client in _clients) client.Outbox.Control(result, roundBoundary: true);
            log("Round over. " + string.Join(", ", standings.Select(p => $"{p.Name}: {p.Score}")));
            _round = null;
            BroadcastLobby();
            TryStartRound();
        }
    }

    private void Step(Round round)
    {
        foreach (var racer in round.Racers.Values)
        {
            bool flapped = false;
            while (racer.Pending.TryPeek(out var input) && input.Frame <= round.Frame)
            {
                racer.Pending.Dequeue();
                if (racer.Sim.State == GameSim.Phase.Playing)
                {
                    racer.Sim.Flap();
                    flapped = true;
                }
            }
            if (flapped)
            {
                var sound = Protocol.Serialize(new Protocol.FlapSoundMsg { RoundId = round.Id });
                foreach (var peer in _clients)
                    if (peer != racer.Client) peer.Outbox.PlaySound(sound);
            }

            racer.Sim.Step();
            if (racer.DeathFrame is null && racer.Sim.State == GameSim.Phase.Dead)
            {
                racer.DeathFrame = racer.Sim.Frame;
                racer.Pending.Clear();
                racer.Client.Finished = true;
                int score = racer.Client.Score = racer.Sim.Score;
                racer.ScoreWrite = Task.Run(() => leaderboard.Submit(racer.Client.Name, score));
            }
        }
        round.Frame++;
    }

    private static Protocol.RoundStateMsg Capture(Round round) => new()
    {
        RoundId = round.Id, Frame = round.Frame, ServerTimeMs = Environment.TickCount64,
        Course = round.Racers.Values.First().Sim.CaptureCourse(),
        Players = round.Racers.Values.Select(r => r.Snapshot()).ToArray(),
    };

    private void Publish(Round round)
    {
        var json = Protocol.Serialize(Capture(round));
        foreach (var client in _clients) client.Outbox.Publish(json);
    }

    private void BroadcastLobby(Client? newcomer = null)
    {
        var json = Protocol.Serialize(new Protocol.LobbyMsg { Players = _clients.Select(c => c.Info()).ToList() });
        foreach (var client in _clients)
        {
            if (client == newcomer) client.Outbox.Control(json, roundBoundary: false);
            else client.Outbox.Lobby(json);
        }
    }

    private static void Send(Client client, Protocol.Message message, bool roundBoundary = false) =>
        client.Outbox.Control(Protocol.Serialize(message), roundBoundary);

    private static async Task SendErrorAsync(WebSocket socket, string reason)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var bytes = Encoding.UTF8.GetBytes(Protocol.Serialize(new Protocol.ErrorMsg { Reason = reason }));
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, timeout.Token);
    }

    private static async Task<string?> ReceiveTextAsync(WebSocket socket, CancellationToken token)
    {
        // A complete input or join fits comfortably in this buffer. Decode
        // once, after all fragments arrive, to preserve split UTF-8 characters.
        var buffer = new byte[4096];
        int length = 0;
        while (length < buffer.Length)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(length), token);
            if (result.MessageType != WebSocketMessageType.Text) return null;
            length += result.Count;
            if (result.EndOfMessage) return Encoding.UTF8.GetString(buffer, 0, length);
        }
        return null;
    }
}
