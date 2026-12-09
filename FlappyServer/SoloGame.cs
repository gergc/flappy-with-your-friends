using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using FlappyCore;

namespace FlappyServer;

/// <summary>One authoritative run per socket. Only a server collision can finalize it.</summary>
internal sealed class SoloGame(Leaderboard leaderboard, Accounts accounts, Stats stats,
    GameplaySettings gameplay, string version)
{
    private const int SnapshotMs = 50;
    private int _nextRunId;
    private readonly ConcurrentDictionary<int, GameHub.AdminGame> _activeRuns = new();

    public GameHub.AdminGame[] ActiveGames() => _activeRuns.Values.ToArray();

    public async Task PlayAsync(WebSocket socket, string? account, CancellationToken requestAborted)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        using var joinTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        joinTimeout.CancelAfter(TimeSpan.FromSeconds(10));
        Task<string?>? input = null;
        int? activeRunId = null;
        try
        {
            var line = await GameHub.ReceiveTextAsync(socket, joinTimeout.Token);
            if (line is null) return;
            var join = Protocol.Deserialize(line) as Protocol.SoloJoinMsg;
            if (join?.Difficulty is not ("easy" or "hard") || join.Build != version)
            {
                await GameHub.SendErrorAsync(socket, "Solo play requires the current game build and a valid difficulty. Reload to play.");
                return;
            }

            string? name = account ?? GuestName(join.Name);
            var tuning = gameplay.ForMode(join.Difficulty);
            long seed = Random.Shared.NextInt64(1L << 32);
            int startYOffset = Random.Shared.Next(-tuning.StartYSpread, tuning.StartYSpread + 1);
            int roundId = Interlocked.Increment(ref _nextRunId);
            var sim = new GameSim(seed, tuning) { StartYOffset = startYOffset, WideViewport = true };
            sim.Reset();
            await SendAsync(socket, new { type = "soloStart", roundId, seed, tuning, startYOffset }, lifetime.Token);

            // Wait for the opening flap before starting the simulation clock.
            using var readyTimeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            readyTimeout.CancelAfter(TimeSpan.FromMinutes(5));
            while (true)
            {
                var readyLine = await GameHub.ReceiveTextAsync(socket, readyTimeout.Token);
                if (readyLine is null) return;
                if (Protocol.Deserialize(readyLine) is Protocol.FlapMsg { Seq: 1, ControlEpoch: 0 } flap
                    && flap.RoundId == roundId)
                    break;
            }

            long startedAt = Environment.TickCount64;
            long nextSnapshot = startedAt;
            int ack = 1;
            int flapFrame = 0;
            var recent = new Queue<int>();
            FlapRate.TryAccept(recent, 0);
            sim.Flap();
            activeRunId = roundId;
            _activeRuns[roundId] = new($"solo-{roundId}", join.Difficulty, Ranked: false, Private: false,
                InProgress: true, Players: [new(name ?? "Guest", Spectator: false, Admin: accounts.IsAdmin(account))]);

            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(8));
            var tick = timer.WaitForNextTickAsync(lifetime.Token).AsTask();
            input = GameHub.ReceiveTextAsync(socket, lifetime.Token);
            while (!lifetime.IsCancellationRequested)
            {
                await Task.WhenAny(input, tick);
                // A known close wins over an outstanding simulation tick.
                string? command = null;
                if (input.IsCompleted)
                {
                    command = await input;
                    if (command is null) return;
                    input = GameHub.ReceiveTextAsync(socket, lifetime.Token);
                }

                long now = Environment.TickCount64;
                long target = Math.Min((now - startedAt) * GameSim.TickRate / 1000, (long)sim.Frame + GameSim.TickRate);
                while (sim.Frame < target && sim.State == GameSim.Phase.Playing) sim.Step();
                if (sim.State == GameSim.Phase.Dead)
                {
                    _activeRuns.TryRemove(roundId, out _);
                    // Only this loop can commit, and it exits after the terminal
                    // state. Sending the result is independent of saving it.
                    if (lifetime.IsCancellationRequested || (input.IsCompleted && await input is null)) return;
                    var result = SaveResult(sim, join.Difficulty, account, name);
                    await SendAsync(socket, new { type = "soloResult", state = Capture(), result }, lifetime.Token);
                    using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Run over", closeTimeout.Token);
                    await input.WaitAsync(closeTimeout.Token);
                    return;
                }

                if (command is not null && Protocol.Deserialize(command) is Protocol.FlapMsg flap
                    && flap.RoundId == roundId && flap.ControlEpoch == 0 && flap.Seq > 0 && flap.Seq - 1 == ack)
                {
                    ack = flap.Seq;
                    if (FlapRate.TryAccept(recent, sim.Frame))
                    {
                        sim.Flap();
                        flapFrame = sim.Frame;
                    }
                }
                if (now >= nextSnapshot)
                {
                    await SendAsync(socket, new { type = "soloState", state = Capture() }, lifetime.Token);
                    nextSnapshot = now + SnapshotMs;
                }
                if (tick.IsCompleted)
                {
                    await tick;
                    tick = timer.WaitForNextTickAsync(lifetime.Token).AsTask();
                }
            }

            Protocol.RoundStateMsg Capture() => new()
            {
                RoundId = roundId, Frame = sim.Frame, ServerTimeMs = Environment.TickCount64,
                Course = sim.CaptureCourse(),
                Players = [new(0, name ?? "", Skins.DefaultId, sim.WorldX, sim.BirdY, sim.BirdV, sim.BirdAngle,
                    sim.Score, sim.State == GameSim.Phase.Dead ? sim.Frame : null, ack, sim.Impact, FlapFrame: flapFrame)],
            };
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // An interrupted run has no result unless its collision already committed.
        }
        finally
        {
            if (activeRunId is int id) _activeRuns.TryRemove(id, out _);
            lifetime.Cancel();
            if (input is not null)
            {
                try { await input; }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) { }
            }
        }
    }

    private static string? GuestName(string? name) =>
        name is { Length: 9 } && name.StartsWith("Bird", StringComparison.Ordinal)
            && name.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0 ? name : null;

    private object SaveResult(GameSim sim, string difficulty, string? account, string? name)
    {
        var mode = difficulty == "hard" ? Leaderboard.ScoreMode.SinglePlayerHard : Leaderboard.ScoreMode.SinglePlayerEasy;
        if (account is not null) leaderboard.Submit(account, sim.Score, mode);
        stats.RecordFlaps(name, sim.Flaps);
        var award = accounts.AwardXp(account, sim.Score);
        var board = account is null ? null : new
        {
            best = leaderboard.Best(account, mode)?.Score,
            top = leaderboard.Top(1, mode, accounts.IsRegistered).FirstOrDefault()?.Score,
            rank = leaderboard.Rank(account, mode, accounts.IsRegistered),
        };
        return new
        {
            score = sim.Score, flaps = sim.Flaps, level = sim.Level, board,
            progress = award is null ? null : new
            {
                award.XpGained, award.LevelBefore, level = award.LevelAfter, award.XpIntoLevel, award.XpForNextLevel,
            },
        };
    }

    private static async Task SendAsync(WebSocket socket, object message, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message, Protocol.Json).AsMemory(),
            WebSocketMessageType.Text, true, timeout.Token);
    }
}
