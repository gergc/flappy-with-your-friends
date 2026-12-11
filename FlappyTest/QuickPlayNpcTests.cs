using System.Collections.Concurrent;
using FlappyCore;
using FlappyServer;
using Socket = MultiplayerTimingTests.TestSocket;

internal static class QuickPlayNpcTests
{
    private sealed class DifficultyRolls : Random
    {
        public int Calls;
        public override int Next(int minValue, int maxValue)
        {
            return minValue + Interlocked.Increment(ref Calls) % (maxValue - minValue);
        }
    }

    public static async Task Check(Action<bool, string> check)
    {
        var fast = GameplayTuning.Race with { StartSpeed = 650, MaxSpeed = 650, StartSpacing = 160,
            MinSpacing = 160, PipesPerLevel = 1, StartGap = 90, MinGap = 60 };
        foreach (var tuning in new[] { GameplayTuning.Race, fast, fast with { Gravity = 2200, FlapStrength = 80, MinGap = 42, PipesPerLevel = 50 } })
        {
            for (int target = 5; target <= 30; target++)
            {
                var sim = new GameSim(target, tuning) { NpcTargetScore = target, NpcMissHigh = target % 2 == 0, Spectate = true };
                sim.BeginMultiplayerRound(target);
                while (sim.State != GameSim.Phase.Dead && sim.Frame < 100_000)
                {
                    if (sim.WantsNpcFlap()) sim.Flap();
                    sim.Step();
                }
                if (sim.State != GameSim.Phase.Dead || sim.Score != target || sim.Flaps == 0 ||
                    sim.Impact?.Surface is not ("upperPipe" or "lowerPipe" or "ground" or "ceiling"))
                    throw new InvalidOperationException($"NPC target {target}: score {sim.Score}, difficulty level {sim.Level}, phase {sim.State}");
            }
        }
        check(true, "all 26 NPC rolls reach their target pipe score and die by score 30 at 1, 4 and 50 pipes per difficulty level");

        foreach (int extra in new[] { 0, 3, 5, 40 })
        {
            var sim = new GameSim(13, fast) { NpcTargetScore = 3, NpcMissHigh = extra % 2 == 0 };
            sim.BeginMultiplayerRound(13);
            while (sim.State != GameSim.Phase.Dead && sim.Frame < 100_000)
            {
                if (sim.Score == 2) sim.FinishNpcAfter(extra);
                if (sim.WantsNpcFlap()) sim.Flap();
                sim.Step();
            }
            check(sim.State == GameSim.Phase.Dead && sim.Score == Math.Min(30, 2 + extra),
                $"NPC clears the selected {extra} extra pipes within the absolute score cap");
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = timeout.Token;
        var accounts = new Accounts();
        accounts.Signup("NPC Bird 1", "unrelated-account-password");
        var board = new Leaderboard();
        using var stats = new Stats();
        var settings = new GameplaySettings();
        settings.SaveNpcs(NpcTuning.Default with { Names = "NPC Bird 1\nPip\nWren" });
        settings.Save(Protocol.Race, fast);
        var rolls = new DifficultyRolls();
        var pool = new UnrankedLobbies((mode, editable) => new GameHub(_ => { }, board, accounts, stats: stats,
            gameplay: settings, initialMode: mode, allowModeChanges: editable) { NpcDifficultyRandom = rolls });
        var peers = new ConcurrentDictionary<string, (Socket Socket, Task Session)>();

        async Task<Socket> Join(string name)
        {
            var socket = new Socket();
            peers[name] = (socket, pool.AcceptAsync(socket, null, token));
            socket.Input(new Protocol.JoinMsg { Name = name, Version = Protocol.MultiplayerVersion });
            await socket.Receive("joined", token);
            return socket;
        }
        async Task Leave(string name)
        {
            var (socket, session) = peers[name];
            socket.Dispose();
            await session.WaitAsync(token);
        }
        void Count(int humans, int bots)
        {
            var players = pool.ActiveGames().SelectMany(g => g.Players).ToArray();
            check(players.Count(p => p.IsNpc) == bots && players.Count(p => !p.IsNpc) == humans
                && pool.QuickPlayPlayerCount() == humans, $"Quick Play has {humans} humans and {bots} NPCs");
        }

        try
        {
            var pilot = await Join("Pilot");
            Count(1, 3);
            check(pool.ActiveGames().Single().Players.Where(p => p.IsNpc).Select(p => p.Name).ToHashSet()
                .SetEquals(["NPC Bird 1", "Pip", "Wren"]), "NPCs use distinct configured names while choices remain");
            for (int i = 2; i <= 4; i++) { await Join($"P{i}"); Count(i, 4 - i); }
            for (int i = 4; i >= 2; i--) { await Leave($"P{i}"); Count(i - 1, 5 - i); }
            pilot.Input(new Protocol.ReadyMsg { Ready = true });
            await pilot.Receive("roundStart", token);
            check(rolls.Calls == 3, "race start independently rolls a difficulty for each NPC");
            var newcomer = await Join("Late");
            var lateStart = await newcomer.Receive("roundStart", token);
            check(lateStart.GetProperty("spectating").GetBoolean(), "a late human takes priority and spectates the active race");
            Count(2, 2);
            await Leave("Late");
            Count(1, 3);
            check(pool.ActiveGames().Single().Players.Count(p => p.IsNpc && p.Spectator) == 1,
                "a replacement NPC waits for the next round");
            var result = await pilot.Receive("roundResult", token);
            var bots = result.GetProperty("standings").EnumerateArray().Where(p => p.GetProperty("isNpc").GetBoolean()).ToArray();
            int lastHumanScore = result.GetProperty("standings").EnumerateArray().Single(p => !p.GetProperty("isNpc").GetBoolean()).GetProperty("score").GetInt32();
            check(bots.Length == 2 && bots.All(b => b.GetProperty("score").GetInt32() - lastHumanScore is >= 3 and <= 5 && b.GetProperty("finished").GetBoolean())
                && result.GetProperty("state").GetProperty("players").EnumerateArray().Count(p => p.GetProperty("isNpc").GetBoolean()) == 2,
                "only participating NPCs appear in final snapshots and standings with their simulated scores");
            check(board.Top(20).Count == 0 && stats.Flaps == 0 && bots.All(b => stats.GetUser(b.GetProperty("name").GetString()) is null)
                && accounts.GetProfile("NPC Bird 1")?.Xp == 0 && accounts.GetWallet("NPC Bird 1")?.Coins == 0,
                "NPC scores, flaps and rounds stay out of persistent records, even with a same-named account");
            pilot.Input(new Protocol.ReadyMsg { Ready = true });
            await pilot.Receive("roundStart", token);
            check(rolls.Calls == 6, "the rematch rolls three fresh difficulties including the former spectator");

            // Hold seats between registry admission and hub attachment. This is
            // the race in which overflow can open while NPCs are still flying.
            var admission = Enumerable.Range(0, Protocol.MaxPlayers).Select(_ => pool.Reserve(null).Item1!).ToArray();
            try
            {
                check(admission.DistinctBy(seat => seat.Hub).Count() == 2
                    && pool.ActiveGames().Single().Players.All(p => !p.IsNpc),
                    "registering overflow evicts live NPCs before the pending humans attach");
                await pilot.Receive("roundState", token, state => state.GetProperty("players").GetArrayLength() == 1);
            }
            finally { foreach (var seat in admission) seat.Dispose(); }
            Count(1, 3);
            check(rolls.Calls == 6 && pool.ActiveGames().Single().Players.Count(p => p.IsNpc && p.Spectator) == 3,
                "restoring eligibility mid-race queues fallback birds for the next race");

            await Task.WhenAll(Enumerable.Range(2, 8).Select(i => Task.Run(() => Join($"P{i}"))));
            Count(9, 0);
            var rooms = pool.ActiveGames();
            check(rooms.Select(g => g.Players.Length).Order().SequenceEqual(new[] { 1, Protocol.MaxPlayers }),
                "concurrent human joins fill all eight seats before creating overflow");
            var primary = rooms.Single(g => g.Players.Any(p => p.Name == "Pilot"));
            var overflow = rooms.Single(g => g.Id != primary.Id);
            foreach (var p in primary.Players.Where(p => p.Name != "Pilot")) await Leave(p.Name);
            Count(2, 0);
            await Leave(overflow.Players.Single().Name);
            Count(1, 3);
            check(pool.ActiveGames().Single().Players.Where(p => p.IsNpc).All(p => p.Spectator),
                "closing the second session restores NPC seats without inserting racers mid-round");
            var hub = pool.FindGame(primary.Id)!;
            await Leave("Pilot");
            Count(0, 0);
            check(pool.FindGame(primary.Id) is null && !hub.GetLobbyStatus().InProgress && hub.GetLobbyStatus().Players == 0,
                "the final human disconnect retires the session and cancels its race");

            var finalPilot = await Join("FinalPilot");
            finalPilot.Input(new Protocol.ReadyMsg { Spectate = true });
            await finalPilot.Receive("lobby", token, l => l.GetProperty("players").EnumerateArray()
                .Any(p => !p.GetProperty("isNpc").GetBoolean() && p.GetProperty("spectator").GetBoolean()));
            await Task.Delay(350, token);
            var finalHub = pool.FindGame(pool.ActiveGames().Single().Id)!;
            check(!finalHub.GetLobbyStatus().InProgress, "NPCs cannot start a race by themselves");
            finalPilot.Input(new Protocol.ReadyMsg { Ready = true });
            await finalPilot.Receive("roundState", token, state => state.GetProperty("players").GetArrayLength() == 4);
            await Leave("FinalPilot");
            Count(0, 0);
            check(finalHub.GetLobbyStatus() is { InProgress: false, Players: 0 },
                "disconnecting the only human cancels the round even with three active NPC racers");

            var custom = NpcTuning.Default with { OneHuman = 1, TwoHumans = 0, MinScore = 2, MaxScore = 2 };
            var testPilot = await Join("TuningPilot");
            settings.SaveNpcs(custom);
            pool.RefreshNpcSettings();
            Count(1, 1);
            await Join("TuningPeer");
            Count(2, 0);
            await Leave("TuningPeer");
            Count(1, 1);
            testPilot.Input(new Protocol.ReadyMsg { Ready = true });
            await testPilot.Receive("roundStart", token);
            settings.SaveNpcs(custom with { MinScore = 45, MaxScore = 50 });
            pool.RefreshNpcSettings();
            var tunedResult = await testPilot.Receive("roundResult", token);
            check(tunedResult.GetProperty("standings").EnumerateArray().Single(p => p.GetProperty("isNpc").GetBoolean())
                .GetProperty("score").GetInt32() == 2, "NPCs retain their saved race-start bounds through a mid-race settings edit");
            settings.SaveNpcs(custom with { Enabled = false });
            pool.RefreshNpcSettings();
            Count(1, 0);
            check(custom.ReactionTicks(2) == custom.FastReaction &&
                NpcTuning.Default.ReactionTicks(5) == 13 && NpcTuning.Default.ReactionTicks(30) == 1,
                "configured reaction times interpolate across score targets and handle equal limits");
        }
        finally
        {
            foreach (var peer in peers.Values) peer.Socket.Dispose();
            await Task.WhenAll(peers.Values.Select(p => p.Session)).WaitAsync(TimeSpan.FromSeconds(3));
        }
    }
}
