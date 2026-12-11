using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using FlappyCore;
using FlappyServer;

internal static class MultiplayerTimingTests
{
    public static async Task CheckMajorityStart(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var first = new TestSocket();
        using var second = new TestSocket();
        using var idle = new TestSocket();
        var peers = new[] { first, second, idle };
        var accounts = new Accounts();
        accounts.Signup("CoinPilot", "test-pilot-password");
        foreach (bool multiplayer in new[] { false, true })
        {
            var before = accounts.GetWallet("CoinPilot")!.Coins;
            check(accounts.CoinProgress("CoinPilot", 1, 10, multiplayer)!.Earned == 0,
                "the live coin counter stays at the saved balance before pipe 11");
            var firstPipe = accounts.CoinProgress("CoinPilot", 1, 11, multiplayer)!;
            var bonus = accounts.CoinProgress("CoinPilot", 1, 35, multiplayer)!;
            var award = accounts.AwardXp("CoinPilot", 35, Guid.NewGuid(), multiplayer)!;
            check(firstPipe.Earned == (multiplayer ? 2 : 3) && bonus.Earned + award.LevelBonus == award.CoinsGained &&
                bonus.Balance == before + bonus.Earned && accounts.GetWallet("CoinPilot")!.Coins == bonus.Balance + award.LevelBonus,
                "live earnings include bonuses and settle exactly once");
        }

        var hub = new GameHub(_ => { }, new Leaderboard(), accounts) { MajorityWait = TimeSpan.FromMilliseconds(400) };
        var sessions = peers.Select(p => hub.HandleAsync(p)).ToArray();
        try
        {
            for (int i = 0; i < peers.Length; i++)
            {
                peers[i].Input(new Protocol.JoinMsg { Name = $"Pilot{i}", Version = Protocol.MultiplayerVersion });
                await peers[i].Receive("joined", timeout.Token);
            }
            first.Input(new Protocol.ReadyMsg { Ready = true });
            second.Input(new Protocol.ReadyMsg { Ready = true });
            await first.Receive("lobby", timeout.Token, m => m.TryGetProperty("autoStartAtMs", out _));
            first.Input(new Protocol.ReadyMsg());
            await first.Receive("lobby", timeout.Token, m => !m.TryGetProperty("autoStartAtMs", out _));
            await Task.Delay(hub.MajorityWait + TimeSpan.FromMilliseconds(50), timeout.Token);
            check(!hub.GetLobbyStatus().InProgress, "losing the majority cancels its scheduled start");
            for (int n = 1; n <= 3; n++)
            {
                first.Input(new Protocol.ReadyMsg { Ready = true });
                second.Input(new Protocol.ReadyMsg { Ready = true });
                await first.Receive("roundStart", timeout.Token);
                await first.Receive("roundResult", timeout.Token);
                var lobby = await first.Receive("lobby", timeout.Token);
                check(lobby.GetProperty("players").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Pilot2")
                    .GetProperty("spectator").GetBoolean() == (n == 3), $"idle slot after {n} majority-started rounds");
            }
            idle.Input(new Protocol.ReadyMsg { Ready = true });
            await idle.Receive("lobby", timeout.Token, m => m.GetProperty("players").EnumerateArray().Any(p =>
                p.GetProperty("name").GetString() == "Pilot2" && p.GetProperty("ready").GetBoolean() && !p.GetProperty("spectator").GetBoolean()));
            check(true, "an automatically spectating player can rejoin");
        }
        finally
        {
            foreach (var peer in peers) peer.Dispose();
            await Task.WhenAll(sessions);
        }
    }

    public static async Task CheckSlowPeer(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var pilot = new TestSocket();
        using var slow = new TestSocket();
        var blockStart = slow.BlockNext("roundStart");
        var blockSnapshot = slow.BlockNext("roundState");
        var dir = Directory.CreateTempSubdirectory("flappy-timing-");
        var hub = new GameHub(_ => { }, new Leaderboard(new TestSnapshot(Path.Combine(dir.FullName, "scores.json"))),
            new Accounts(new TestSnapshot(Path.Combine(dir.FullName, "accounts.json"))));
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
        var leaderboard = new Leaderboard(new TestSnapshot(Path.Combine(store.FullName, "scores.json")));
        var recordsPath = Path.Combine(store.FullName, "endurance.json");
        var crew = CrewRecords.Key([("Pilot", "Pilot"), (null, "Crew")]);
        check(crew == CrewRecords.Key([(null, "crew"), ("pilot", "PILOT")])
            && crew != CrewRecords.Key([(null, "Pilot"), (null, "Crew")]),
            "crew records normalize join order and case and distinguish accounts from guests");
        File.WriteAllText(recordsPath, JsonSerializer.Serialize(new Dictionary<string, int> { [crew] = 4 }));
        var records = new CrewRecords(new TestSnapshot(recordsPath));
        check(records.Best(crew) == 4 && records.Top(10).Count == 0,
            "the legacy score file keeps the private crew best without inventing its roster");
        var accountPath = Path.Combine(store.FullName, "accounts.json");
        File.WriteAllText(accountPath, """[{"Name":"Pilot","PasswordHash":"legacy-fixture"}]""");
        var accounts = new Accounts(new TestSnapshot(accountPath));
        accounts.AddAdmin("Pilot");
        using var stats = new Stats(new TestSnapshot(Path.Combine(store.FullName, "flaps.json")));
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
            check(state.GetProperty("courseStopFrame").GetInt32() == crashed.GetProperty("deathFrame").GetInt32()
                && Math.Abs(state.GetProperty("course").GetProperty("distance").GetDouble()
                    + start.GetProperty("tuning").GetProperty("birdX").GetDouble() - crashed.GetProperty("x").GetDouble()) < 1e-6,
                "Endurance keeps the course at the shared bird's impact through the results delay");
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
            var published = new CrewRecords(new TestSnapshot(recordsPath)).Top(10);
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

    /// <summary>
    /// The Competitive track: guests are refused, the lobby carries each
    /// account's bird rank, a finished Race round moves both players' Glicko-2
    /// ratings in opposite directions (the higher score wins the round's
    /// pairwise matches), and the movement persists to the ratings file.
    /// </summary>
    public static async Task CheckRanked(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var alice = new TestSocket();
        using var bob = new TestSocket();
        using var guest = new TestSocket();
        var store = Directory.CreateTempSubdirectory("flappy-ranked-");
        var ratingsPath = Path.Combine(store.FullName, "ratings.json");
        var leaderboard = new Leaderboard(new TestSnapshot(Path.Combine(store.FullName, "scores.json")));
        var accounts = new Accounts(new TestSnapshot(Path.Combine(store.FullName, "accounts.json")));
        accounts.Signup("Alice", "fixture-password");
        accounts.Signup("Bob", "fixture-password");
        var ratings = new Ratings(new TestSnapshot(ratingsPath));
        var hub = new GameHub(_ => { }, leaderboard, accounts, ratings: ratings);
        var sessions = new[]
        {
            hub.HandleAsync(alice, "Alice"), hub.HandleAsync(bob, "Bob"), hub.HandleAsync(guest),
        };

        try
        {
            // Guests have no rating to attach: the Competitive hub refuses them.
            guest.Input(new Protocol.JoinMsg { Name = "Guest", Version = Protocol.MultiplayerVersion });
            var refused = await guest.Receive("error", token);
            check(refused.GetProperty("reason").GetString()!.Contains("signed-in"),
                "the Competitive lobby refuses guest joins");

            async Task<int> Join(TestSocket socket, string name)
            {
                socket.Input(new Protocol.JoinMsg { Name = name, Version = Protocol.MultiplayerVersion });
                var joined = await socket.Receive("joined", token);
                return joined.GetProperty("playerId").GetInt32();
            }
            int aliceId = await Join(alice, "Alice");
            int bobId = await Join(bob, "Bob");

            // The Competitive lobby is Race-only: a mode change is ignored.
            alice.Input(new Protocol.SetModeMsg { Mode = Protocol.Endurance });
            var lobby = await alice.Receive("lobby", token,
                m => m.GetProperty("players").EnumerateArray().Any(p => p.GetProperty("playerId").GetInt32() == bobId));
            check(lobby.GetProperty("mode").GetString() == Protocol.Race,
                "the Competitive lobby stays in Race mode");
            var rated = lobby.GetProperty("players").EnumerateArray()
                .Single(p => p.GetProperty("playerId").GetInt32() == aliceId);
            check(rated.GetProperty("rating").GetDouble() == Glicko2State.DefaultRating
                && rated.GetProperty("rank").GetString() == "Toucan",
                "new competitive players start at the middle bird (Toucan, 1500)");

            alice.Input(new Protocol.ReadyMsg { Ready = true });
            bob.Input(new Protocol.ReadyMsg { Ready = true });
            var start = await alice.Receive("roundStart", token);
            // Bob's replica must use BOB's roundStart: the start-height offset
            // is chosen per player, so Alice's copy would desync his sim.
            var bobStart = await bob.Receive("roundStart", token);

            // Bob flies the round for real (same replica technique the timing
            // tests use); Alice never flaps and crashes at 0. Bob's higher
            // score must win him rating and cost Alice hers.
            using var flyCts = new CancellationTokenSource();
            var flying = FlyReplicaAsync(bob, bobStart, 7800, flyCts.Token);
            var result = await alice.Receive("roundResult", token);
            flyCts.Cancel();
            try { await flying; } catch { }

            var standings = result.GetProperty("standings").EnumerateArray().ToList();
            var finalState = result.GetProperty("state");
            var lastBird = finalState.GetProperty("players").EnumerateArray().MaxBy(p => p.GetProperty("deathFrame").GetInt32());
            check(finalState.GetProperty("courseStopFrame").GetInt32() == lastBird.GetProperty("deathFrame").GetInt32()
                && Math.Abs(finalState.GetProperty("course").GetProperty("distance").GetDouble()
                    + start.GetProperty("tuning").GetProperty("birdX").GetDouble() - lastBird.GetProperty("x").GetDouble()) < 1e-6,
                "the race course follows the survivor and stops exactly at the last impact");
            check(standings.Count == 2, "the competitive round completes with both players");
            var aliceRow = standings.Single(p => p.GetProperty("playerId").GetInt32() == aliceId);
            var bobRow = standings.Single(p => p.GetProperty("playerId").GetInt32() == bobId);
            check(bobRow.GetProperty("score").GetInt32() > aliceRow.GetProperty("score").GetInt32(),
                "Bob outscored Alice in the competitive round");
            check(bobRow.GetProperty("ratingDelta").GetDouble() > 0
                && aliceRow.GetProperty("ratingDelta").GetDouble() < 0
                && bobRow.GetProperty("rank").GetString() != null
                && aliceRow.GetProperty("rank").GetString() != null,
                "the winner climbs the ladder and the loser falls");

            // Competitive rounds are one-shot: once the standings land, the hub
            // closes both sockets and drops both players — the client's results
            // screen offers Return to Menu / Requeue instead of a rematch in
            // the same lobby.
            var kicked = await WaitUntilAsync(
                () => alice.CloseCalls > 0 && bob.CloseCalls > 0 && hub.PlayerCount() == 0,
                timeout.Token);
            check(kicked, "the competitive hub kicks both players out of the lobby when the round ends");

            // The movement is persisted and reloads with a fresh store.
            var reloaded = new Ratings(new TestSnapshot(ratingsPath));
            var aliceState = reloaded.Get("alice");   // case-insensitive, like every other store
            var bobState = reloaded.Get("Bob");
            check(reloaded.Games("Alice") == 1 && reloaded.Games("Bob") == 1
                && bobState.Rating > Glicko2State.DefaultRating
                && aliceState.Rating < Glicko2State.DefaultRating,
                "competitive ratings persist across a server restart");
            var board = reloaded.Top(10);
            check(board.Count == 2 && board[0].Name == "Bob" && board[1].Name == "Alice"
                && board[0].Rank == BirdRanks.For(bobState.Rating).Name,
                "the competitive leaderboard ranks the round's players");

            // The Unranked lobby (no ratings store) carries no rating fields.
            using var plain = new TestSocket();
            var plainHub = new GameHub(_ => { }, new Leaderboard(new TestSnapshot(Path.Combine(store.FullName, "scores2.json"))),
                new Accounts(new TestSnapshot(Path.Combine(store.FullName, "accounts2.json"))));
            var plainSession = plainHub.HandleAsync(plain);
            plain.Input(new Protocol.JoinMsg { Name = "Flyer", Version = Protocol.MultiplayerVersion });
            var plainLobby = await plain.Receive("lobby", token);
            var plainRow = plainLobby.GetProperty("players").EnumerateArray().Single();
            check(!plainRow.TryGetProperty("rating", out _) && !plainRow.TryGetProperty("rank", out _),
                "the Unranked lobby carries no competitive rating");
            plain.Dispose();
            await plainSession;
        }
        finally
        {
            alice.Dispose();
            bob.Dispose();
            guest.Dispose();
            await Task.WhenAll(sessions).WaitAsync(timeout.Token);
            store.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Flies one socket's bird for `flyMs` milliseconds of round time: a
    /// local replica of the authoritative sim (same seed, same inputs) drives
    /// flap sends, aimed at the next pipe's gap center. Identical inputs keep
    /// the replica in lockstep with the server, so the flown bird survives
    /// long enough to outscore a non-flying peer.
    /// </summary>
    private static async Task FlyReplicaAsync(TestSocket client, JsonElement start, int flyMs, CancellationToken ct)
    {
        var seed = start.GetProperty("seed").GetInt64();
        var roundId = start.GetProperty("roundId").GetInt32();
        var startAtMs = start.GetProperty("startAtMs").GetInt64();
        var replica = new GameSim(seed) { StartYOffset = start.GetProperty("startYOffset").GetInt32() };
        replica.BeginMultiplayerRound(seed);
        int seq = 0;
        var endAt = startAtMs + flyMs;
        while (Environment.TickCount64 < endAt && replica.State != GameSim.Phase.Dead && !ct.IsCancellationRequested)
        {
            await Task.Delay(4, ct);
            long target = (Environment.TickCount64 - startAtMs + 200) * GameSim.TickRate / 1000;
            while (replica.Frame < target && replica.State != GameSim.Phase.Dead)
            {
                if (replica.State == GameSim.Phase.Playing)
                {
                    var pipe = replica.Pipes.FirstOrDefault(p =>
                        p.X + GameSim.PipeWidth > GameSim.BirdX - GameSim.BirdRadius);
                    // Aim for the next gap's center with a wide hover band:
                    // re-flap early (v > -250) so climbs reach high gaps in
                    // time, and stop 25px under the center so the overshoot
                    // after the last flap stays inside the 160px gap.
                    double goal = pipe is null ? 300 : pipe.GapY + pipe.Gap / 2;
                    if (replica.BirdY > goal + 25 && replica.BirdV > -250)
                    {
                        replica.Flap();
                        client.Input(new Protocol.FlapMsg { RoundId = roundId, Seq = ++seq, Frame = replica.Frame });
                    }
                }
                replica.Step();
            }
        }
    }

    private static int Frame(JsonElement state) => state.GetProperty("frame").GetInt32();

    /// <summary>Polls a condition until it holds or the window expires.</summary>
    private static async Task<bool> WaitUntilAsync(Func<bool> condition, CancellationToken token, int timeoutMs = 3000)
    {
        long until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            if (condition()) return true;
            await Task.Delay(25, token);
        }
        return condition();
    }
    private static int Epoch(JsonElement state) => state.GetProperty("team").GetProperty("controlEpoch").GetInt32();
    private static int Pilot(JsonElement state) => state.GetProperty("team").GetProperty("pilotId").GetInt32();

    private static JsonElement Bird(JsonElement state, int id) =>
        state.GetProperty("players").EnumerateArray().Single(p => p.GetProperty("playerId").GetInt32() == id);

    internal sealed class SendBlock
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>In-memory WebSocket double shared with the matchmaking tests:
    /// scripted inputs in, server messages out, optional send blocking.</summary>
    internal sealed class TestSocket : WebSocket
    {
        private readonly Channel<string> _incoming = Channel.CreateUnbounded<string>();
        private readonly Channel<string> _outgoing = Channel.CreateUnbounded<string>();
        private readonly Dictionary<string, SendBlock> _blocks = new();
        private int _soundsSent;
        private int _closeCalls;
        public int SoundsSent => Volatile.Read(ref _soundsSent);
        /// <summary>How many times the server closed this socket normally —
        /// the Competitive track's end-of-round kick.</summary>
        public int CloseCalls => Volatile.Read(ref _closeCalls);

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
                var message = await ReceiveAny(token);
                if (message.GetProperty("type").GetString() == type && (predicate?.Invoke(message) ?? true))
                    return message;
            }
        }

        public async Task<JsonElement> ReceiveAny(CancellationToken token)
        {
            using var json = JsonDocument.Parse(await _outgoing.Reader.ReadAsync(token));
            return json.RootElement.Clone();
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
        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken token)
        {
            Interlocked.Increment(ref _closeCalls);
            _incoming.Writer.TryComplete();   // the server hung up: the session's reader unwinds
            return Task.CompletedTask;
        }
        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken token) => Task.CompletedTask;
        public override void Abort() => Dispose();
        public override void Dispose() => _incoming.Writer.TryComplete();
    }
}
