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
            slow.Input(new Protocol.JoinMsg { Version = Protocol.MultiplayerVersion, Name = "Slow" });
            var pilotId = (await pilot.Receive("joined", timeout.Token)).GetProperty("playerId").GetInt32();
            var slowId = (await slow.Receive("joined", timeout.Token)).GetProperty("playerId").GetInt32();
            pilot.Input(new Protocol.ReadyMsg { Ready = true });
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
            check(Frame(before) <= flapFrame && Bird(before, pilotId).GetProperty("inputAck").GetInt32() == 0,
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

    private static int Frame(JsonElement state) => state.GetProperty("frame").GetInt32();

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
