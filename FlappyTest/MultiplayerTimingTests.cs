using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using FlappyCore;
using FlappyServer;

internal static class MultiplayerTimingTests
{
    public static async Task CheckSlowPeer(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var pilot = new TestSocket();
        using var slow = new TestSocket();
        var blockStart = slow.BlockNext("roundStart");
        var blockSnapshot = slow.BlockNext("roundState");
        var dir = Directory.CreateTempSubdirectory("flappy-timing-");
        var hub = new GameHub(_ => { }, new Leaderboard(Path.Combine(dir.FullName, "scores.json")),
            new Accounts(Path.Combine(dir.FullName, "accounts.json")));
        var sessions = new[] { hub.HandleAsync(pilot), hub.HandleAsync(slow) };

        try
        {
            pilot.Input(new Protocol.JoinMsg { Version = Protocol.MultiplayerVersion, Name = "Pilot" });
            var pilotId = (await pilot.Receive("joined", timeout.Token)).GetProperty("playerId").GetInt32();
            pilot.Input(new Protocol.ReadyMsg { Ready = true });
            var waiting = await pilot.Receive("lobby", timeout.Token,
                m => m.GetProperty("players")[0].GetProperty("ready").GetBoolean());
            bool startedAlone = false;
            using (var alone = new CancellationTokenSource(TimeSpan.FromMilliseconds(700)))
            {
                try { await pilot.Receive("roundStart", alone.Token); startedAlone = true; }
                catch (OperationCanceledException) when (alone.IsCancellationRequested) { }
            }
            check(!startedAlone && waiting.GetProperty("minPlayers").GetInt32() == 2,
                "one ready Race player waits for a second participant");

            slow.Input(new Protocol.JoinMsg { Version = Protocol.MultiplayerVersion, Name = "Slow" });
            var slowId = (await slow.Receive("joined", timeout.Token)).GetProperty("playerId").GetInt32();
            slow.Input(new Protocol.ReadyMsg { Ready = true });

            var start = await pilot.Receive("roundStart", timeout.Token);
            await blockStart.Entered.Task.WaitAsync(timeout.Token);
            int round = start.GetProperty("roundId").GetInt32();
            const int flapFrame = GameSim.CountdownTicks + 24;
            await pilot.Receive("roundState", timeout.Token, s => Frame(s) >= GameSim.CountdownTicks - 85);
            await Task.Delay(100, timeout.Token);
            pilot.Input(new Protocol.FlapMsg { RoundId = round, Seq = 1, Frame = flapFrame });
            pilot.Input(new Protocol.FlapMsg { RoundId = round, Seq = 1, Frame = flapFrame + 5 });
            pilot.Input(new Protocol.FlapMsg { RoundId = round, Seq = 2, Frame = int.MaxValue });
            pilot.Input(new Protocol.PingMsg { T = 17 });
            await pilot.Receive("pong", timeout.Token);

            var before = await pilot.Receive("roundState", timeout.Token);
            check(Frame(before) <= flapFrame && Bird(before, pilotId).GetProperty("inputAck").GetInt32() == 0
                && !Bird(before, pilotId).TryGetProperty("flapFrame", out _),
                "a rejected later sequence cannot acknowledge a scheduled flap early");

            var applied = await pilot.Receive("roundState", timeout.Token, s => Frame(s) > flapFrame);
            var bird = Bird(applied, pilotId);
            long seed = start.GetProperty("seed").GetInt64();
            var reference = new GameSim(seed) { StartYOffset = start.GetProperty("startYOffset").GetInt32() };
            reference.BeginMultiplayerRound(seed);
            while (reference.Frame < Frame(applied))
            {
                if (reference.Frame == flapFrame) reference.Flap();
                reference.Step();
            }
            check(bird.GetProperty("inputAck").GetInt32() == 2
                && bird.GetProperty("flapFrame").GetInt32() == flapFrame
                && Math.Abs(bird.GetProperty("y").GetDouble() - reference.BirdY) < 1e-8
                && Math.Abs(bird.GetProperty("v").GetDouble() - reference.BirdV) < 1e-8,
                "the server applied the flap at its requested tick while another socket's roundStart was blocked");
            check(Math.Abs(bird.GetProperty("angle").GetDouble() - reference.BirdAngle) < 1e-8,
                "snapshots report the authoritative pitch at the same tick as position and velocity");

            // An otherwise valid input that misses its target is played at the next
            // unstepped server frame. The ack covers the physics that actually ran.
            pilot.Input(new Protocol.FlapMsg { RoundId = round, Seq = 3, Frame = Frame(applied) - 12 });
            var late = await pilot.Receive("roundState", timeout.Token,
                s => Bird(s, pilotId).GetProperty("inputAck").GetInt32() == 3);
            check(Bird(late, pilotId).GetProperty("v").GetDouble() < -250,
                "a late flap within the allowed window is applied and acknowledged");

            blockStart.Release.TrySetResult();
            var delayedStart = await slow.Receive("roundStart", timeout.Token);
            check(delayedStart.GetProperty("startAtMs").GetInt64() == start.GetProperty("startAtMs").GetInt64(),
                "a late recipient sees the same countdown epoch");
            await blockSnapshot.Entered.Task.WaitAsync(timeout.Token);
            await Task.Delay(250, timeout.Token);
            blockSnapshot.Release.TrySetResult();
            var inFlight = await slow.Receive("roundState", timeout.Token);
            var latest = await slow.Receive("roundState", timeout.Token);
            check(Frame(latest) - Frame(inFlight) >= GameSim.TickRate / 6
                && latest.GetProperty("players").EnumerateArray()
                    .Select(p => p.GetProperty("playerId").GetInt32()).ToHashSet().SetEquals(new[] { pilotId, slowId }),
                "a blocked peer resumes with a complete recent checkpoint covering every player");
            await Task.Delay(80, timeout.Token);
            check(slow.SoundsSent == 0, "a recovered socket does not replay expired flap sounds");
        }
        finally
        {
            pilot.Dispose();
            slow.Dispose();
            await Task.WhenAll(sessions).WaitAsync(timeout.Token);
            dir.Delete(recursive: true);
        }
    }

    public static async Task CheckEndurance(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        var token = timeout.Token;
        using var first = new TestSocket();
        using var second = new TestSocket();
        using var spectator = new TestSocket();
        var store = Directory.CreateTempSubdirectory("flappy-endurance-");
        var leaderboard = new Leaderboard(Path.Combine(store.FullName, "scores.json"));
        var recordsPath = Path.Combine(store.FullName, "endurance.json");
        var crew = CrewRecords.Key([("Pilot", "Pilot"), (null, "Crew")]);
        check(crew == CrewRecords.Key([(null, "crew"), ("pilot", "PILOT")])
            && crew != CrewRecords.Key([(null, "Pilot"), (null, "Crew")]),
            "crew records normalize join order and case and distinguish accounts from guests");
        File.WriteAllText(recordsPath, JsonSerializer.Serialize(new Dictionary<string, int> { [crew] = 4 }));
        var records = new CrewRecords(recordsPath);
        check(records.Best(crew) == 4 && records.Top(10).Count == 0,
            "the legacy score file keeps the private crew best without inventing its roster");
        var accounts = new Accounts(Path.Combine(store.FullName, "accounts.json"));
        accounts.Signup("Pilot", "test");
        accounts.AddAdmin("Pilot");
        using var stats = new Stats(Path.Combine(store.FullName, "flaps.json"));
        var hub = new GameHub(_ => { }, leaderboard, accounts, records, stats);
        var sessions = new[] { hub.HandleAsync(first, "Pilot"), hub.HandleAsync(second), hub.HandleAsync(spectator) };
        async Task<int> Join(TestSocket socket, string name)
        {
            socket.Input(new Protocol.JoinMsg { Name = name, Version = Protocol.MultiplayerVersion });
            return (await socket.Receive("joined", token)).GetProperty("playerId").GetInt32();
        }

        try
        {
            int firstId = await Join(first, "Pilot");
            int secondId = await Join(second, "Crew");
            int spectatorId = await Join(spectator, "Watcher");
            spectator.Input(new Protocol.ReadyMsg { Spectate = true });
            await spectator.Receive("lobby", token,
                m => m.GetProperty("players").EnumerateArray().Any(p => p.GetProperty("spectator").GetBoolean()));
            second.Input(new Protocol.SetModeMsg { Mode = Protocol.Endurance });
            second.Input(new Protocol.ReadyMsg { Ready = true });
            var lobby = await first.Receive("lobby", token, m => m.GetProperty("players").EnumerateArray().Any(p =>
                p.GetProperty("playerId").GetInt32() == secondId && p.GetProperty("ready").GetBoolean()));
            check(lobby.GetProperty("mode").GetString() == Protocol.Race, "only the lobby host can change the mode");
            first.Input(new Protocol.SetModeMsg { Mode = Protocol.Endurance });
            lobby = await first.Receive("lobby", token, m => m.GetProperty("mode").GetString() == Protocol.Endurance);
            check(lobby.GetProperty("players").EnumerateArray().All(p => !p.GetProperty("ready").GetBoolean()),
                "a mode change resets readiness");

            first.Input(new Protocol.ReadyMsg { Ready = true });
            second.Input(new Protocol.ReadyMsg { Ready = true });
            var start = await first.Receive("roundStart", token);
            await second.Receive("roundStart", token);
            var watch = await spectator.Receive("roundStart", token);
            var initial = await first.Receive("roundState", token);
            int roundId = start.GetProperty("roundId").GetInt32();
            check(start.GetProperty("mode").GetString() == Protocol.Endurance && watch.GetProperty("spectating").GetBoolean()
                && Pilot(initial) == firstId && Epoch(initial) == 1 && initial.GetProperty("players").GetArrayLength() == 1,
                "Endurance has one shared bird, an initial pilot, and a spectator slot");
            check(initial.GetProperty("team").GetProperty("bestScore").GetInt32() == 4,
                "Endurance loads the starting crew's best without including spectators");

            first.Input(new Protocol.PassControlMsg { RoundId = roundId, ControlEpoch = 1, PlayerId = spectatorId });
            second.Input(new Protocol.PassControlMsg { RoundId = roundId, ControlEpoch = 1, PlayerId = firstId });
            first.Input(new Protocol.PassControlMsg { RoundId = roundId, ControlEpoch = 1, PlayerId = secondId });
            var passed = await first.Receive("roundState", token, s => Epoch(s) >= 2);
            check(Epoch(passed) == 2 && Pilot(passed) == secondId && Frame(passed) < GameSim.CountdownTicks,
                "only the current pilot can pass to a teammate, including during countdown");
            check(Bird(initial, firstId).GetProperty("admin").GetBoolean()
                && !Bird(passed, firstId).GetProperty("admin").GetBoolean(),
                "the shared bird wears a crown only while piloted by an admin");

            const int planned = GameSim.CountdownTicks + 26;
            await second.Receive("roundState", token, s => Frame(s) >= GameSim.CountdownTicks - 45);
            second.Input(new Protocol.FlapMsg { RoundId = roundId, ControlEpoch = 2, Seq = 1, Frame = planned });
            second.Input(new Protocol.PassControlMsg { RoundId = roundId, ControlEpoch = 2, PlayerId = firstId });
            await first.Receive("roundState", token, s => Epoch(s) == 3);
            var canceled = await first.Receive("roundState", token, s => Frame(s) > planned);
            check(Pilot(canceled) == firstId && Bird(canceled, firstId).GetProperty("inputAck").GetInt32() == 0
                && Bird(canceled, firstId).GetProperty("v").GetDouble() > 0
                && !Bird(canceled, firstId).TryGetProperty("flapFrame", out _),
                "handoff clears a future flap from the old pilot and keeps the same bird");

            first.Input(new Protocol.FlapMsg { RoundId = roundId, ControlEpoch = 1, Seq = 1, Frame = Frame(canceled) });
            spectator.Input(new Protocol.FlapMsg { RoundId = roundId, ControlEpoch = 3, Seq = 1, Frame = Frame(canceled) });
            first.Input(new Protocol.PingMsg { T = 38 });
            spectator.Input(new Protocol.PingMsg { T = 39 });
            await first.Receive("pong", token);
            await spectator.Receive("pong", token);
            var unchanged = await first.Receive("roundState", token, s => Frame(s) > Frame(canceled));
            check(Bird(unchanged, firstId).GetProperty("inputAck").GetInt32() == 0
                && Bird(unchanged, firstId).GetProperty("v").GetDouble() > 0,
                "stale epochs and spectator flaps cannot move the shared bird");
            first.Input(new Protocol.FlapMsg { RoundId = roundId, ControlEpoch = 3, Seq = 1, Frame = Frame(unchanged) });
            var flown = await first.Receive("roundState", token,
                s => Bird(s, firstId).GetProperty("inputAck").GetInt32() == 1 && Frame(s) > Frame(canceled));
            check(Bird(flown, firstId).GetProperty("v").GetDouble() < 0
                && Bird(flown, firstId).GetProperty("flapFrame").GetInt32() >= Frame(unchanged),
                "only a flap in the pilot’s current control epoch changes the shared bird");
            check(stats.Flaps == 1 && stats.GetUser("Pilot")?.Flaps == 1 && stats.GetUser("Crew") is null,
                "Endurance totals include only applied flaps and credit the active pilot");

            first.Dispose();
            var takeover = await second.Receive("roundState", token, s => Epoch(s) == 4);
            check(Pilot(takeover) == secondId && Bird(takeover, firstId).GetProperty("inputAck").GetInt32() == 0
                && Frame(takeover) >= Frame(flown), "pilot disconnect hands off without restarting the run");
            var result = await spectator.Receive("roundResult", token);
            var state = result.GetProperty("state");
            var crashed = Bird(state, firstId);
            var impact = crashed.GetProperty("impact");
            double edge = impact.GetProperty("edgeY").GetDouble();
            double y = impact.GetProperty("y").GetDouble();
            bool matchesCollision = impact.GetProperty("surface").GetString() switch
            {
                "ground" => edge == GameSim.WorldHeight - GameSim.GroundHeight && y + GameSim.BirdRadius >= edge,
                "ceiling" => edge == 0 && y + GameSim.BirdRadius < edge,
                "upperPipe" => impact.TryGetProperty("pipeX", out _) && y - GameSim.BirdRadius < edge,
                "lowerPipe" => impact.TryGetProperty("pipeX", out _) && y + GameSim.BirdRadius > edge,
                _ => false,
            };
            check(matchesCollision && impact.GetProperty("x").GetDouble() == crashed.GetProperty("x").GetDouble()
                && state.GetProperty("team").GetProperty("bestScore").GetInt32() == 4 && records.Best(crew) == 4,
                "the authoritative team crash includes the impact and preserves the starting crew's best");
            var published = new CrewRecords(recordsPath).Top(10);
            check(published.Count == 1 && published[0].Score == 4
                && published[0].Members.SequenceEqual(new[] { "Crew", "Pilot" }),
                "the completed run makes the earlier crew score public with the original two pilots");
            check(state.GetProperty("players").GetArrayLength() == 1
                && crashed.TryGetProperty("deathFrame", out _)
                && result.GetProperty("standings").EnumerateArray().Select(p => p.GetProperty("playerId").GetInt32())
                    .SequenceEqual(new[] { secondId })
                && leaderboard.Top(10).Count == 0, "one crash ends the team run and leaves the Race leaderboard alone");
        }
        finally
        {
            first.Dispose();
            second.Dispose();
            spectator.Dispose();
            await Task.WhenAll(sessions).WaitAsync(token);
            stats.Dispose();
            store.Delete(recursive: true);
        }
    }

    private static int Frame(JsonElement state) => state.GetProperty("frame").GetInt32();
    private static int Epoch(JsonElement state) => state.GetProperty("team").GetProperty("controlEpoch").GetInt32();
    private static int Pilot(JsonElement state) => state.GetProperty("team").GetProperty("pilotId").GetInt32();

    private static JsonElement Bird(JsonElement state, int id) =>
        state.GetProperty("players").EnumerateArray().Single(p => p.GetProperty("playerId").GetInt32() == id);

    private sealed class SendBlock
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class TestSocket : WebSocket
    {
        private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
        private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>();
        private readonly Dictionary<string, SendBlock> _blocks = new();
        private int _soundsSent;
        public int SoundsSent => Volatile.Read(ref _soundsSent);

        public SendBlock BlockNext(string type)
        {
            var block = new SendBlock();
            _blocks.Add(type, block);
            return block;
        }

        public void Input(Protocol.Message message) => _incoming.Writer.TryWrite(Protocol.Serialize(message));

        public async Task<JsonElement> Receive(string type, CancellationToken token, Func<JsonElement, bool>? predicate = null)
        {
            while (true)
            {
                using var json = JsonDocument.Parse(await _outgoing.Reader.ReadAsync(token));
                var message = json.RootElement;
                if (message.GetProperty("type").GetString() == type && (predicate?.Invoke(message) ?? true))
                    return message.Clone();
            }
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken token)
        {
            if (!await _incoming.Reader.WaitToReadAsync(token) || !_incoming.Reader.TryRead(out var input))
                return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
            int count = Encoding.UTF8.GetBytes(input.AsSpan(), buffer.AsSpan());
            return new WebSocketReceiveResult(count, WebSocketMessageType.Text, true);
        }

        public override async Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType type, bool end, CancellationToken token)
        {
            string text = Encoding.UTF8.GetString(buffer);
            using var json = JsonDocument.Parse(text);
            string name = json.RootElement.GetProperty("type").GetString()!;
            if (name == "flapSound") Interlocked.Increment(ref _soundsSent);
            if (_blocks.Remove(name, out var block))
            {
                block.Entered.TrySetResult();
                await block.Release.Task.WaitAsync(token);
            }
            _outgoing.Writer.TryWrite(text);
        }

        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken token) => Task.CompletedTask;
        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken token) => Task.CompletedTask;
        public override void Abort() => Dispose();
        public override void Dispose() => _incoming.Writer.TryComplete();
    }
}
