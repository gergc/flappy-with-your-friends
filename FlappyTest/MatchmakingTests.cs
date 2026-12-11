using System.Text.Json;
using FlappyCore;
using FlappyServer;

/// <summary>
/// Competitive matchmaking: the matchmaker queues signed-in players and
/// spins up as many lobbies as the queue needs instead of everyone sharing
/// one. Close ratings are matched together; a player who has waited past the
/// (test-shortened) widen window gives up on close matches and is dealt into
/// the nearest lobby; a lobby left short-handed by a departure is topped up
/// from the queue; emptied lobbies are retired.
/// </summary>
internal static class MatchmakingTests
{
    public static async Task Check(Action<bool, string> check)
    {
        await CloseRatingsMatchWithoutWaiting(check);
        await FarRatingsWaitThenWiden(check);
        await GuestIsRefused(check);
        await SlowAndIdleSockets(check);
        await AsManyLobbiesAsNeeded(check);
        await ThirdPlayerWaitsForOpponent(check);
        await QueueCancellationReleasesAccount(check);
        await ShortHandedLobbyIsToppedUp(check, closeRating: true);
        await ShortHandedLobbyIsToppedUp(check, closeRating: false);
        await EmptyLobbiesAreRetired(check);
        await DuelResult(check, forfeit: true);
        await DuelResult(check, forfeit: false);
        await CountdownDeparture(check);
        await ReadyRoomDeparture(check, moderated: false);
        await ReadyRoomDeparture(check, moderated: true);
        await ModeratedDeparture(check);
    }

    private static async Task SlowAndIdleSockets(Action<bool, string> check)
    {
        var store = Store(("Slow", 1500), ("Alice", 1500), ("Bob", 1500));
        using var mm = NewMatchmaker(store, TimeSpan.FromMinutes(1));
        using var slow = new MultiplayerTimingTests.TestSocket();
        using var idle = new MultiplayerTimingTests.TestSocket();
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var sending = slow.BlockNext("matchmaking");
        var stalled = mm.AcceptAsync(idle, "Idle");
        var sessions = new[] { mm.AcceptAsync(slow, "Slow"), mm.AcceptAsync(alice, "Alice"), mm.AcceptAsync(bob, "Bob"), stalled };
        try
        {
            slow.Input(Join("Slow"));
            await sending.Entered.Task.WaitAsync(timeout.Token);
            alice.Input(Join("Alice")); bob.Input(Join("Bob"));
            using var quick = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await alice.Receive("joined", quick.Token);
            await bob.Receive("joined", quick.Token);
            check(!sending.Release.Task.IsCompleted, "two healthy equal-rated ranked sockets match while a third status send is blocked");
            sending.Release.TrySetResult();
            await stalled.WaitAsync(timeout.Token);
            check(true, "ranked admission expires an idle socket before it can enter the queue");
        }
        finally
        {
            sending.Release.TrySetResult();
            await CleanUpAsync(mm, store, timeout.Token, [slow, idle, alice, bob], sessions);
        }
    }

    // ---- 1. two nearby ratings fly together right away ----
    private static async Task CloseRatingsMatchWithoutWaiting(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var store = Store(("Alice", 1500), ("Bob", 1800));
        // Widen far beyond the test: if they match at all, it was the close
        // match that did it, not the give-up path.
        using var mm = NewMatchmaker(store, widenAfter: TimeSpan.FromSeconds(30));
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        var sessions = new[]
        {
            mm.AcceptAsync(alice, "Alice"), mm.AcceptAsync(bob, "Bob"),
        };
        try
        {
            alice.Input(Join("Alice"));
            bob.Input(Join("Bob"));
            var joinedA = await alice.Receive("joined", timeout.Token);
            var joinedB = await bob.Receive("joined", timeout.Token);
            check(joinedA.GetProperty("playerId").GetInt32() != joinedB.GetProperty("playerId").GetInt32(),
                "matchmaker places both players in a lobby with distinct IDs");
            var roster = await alice.Receive("lobby", timeout.Token,
                m => m.GetProperty("players").GetArrayLength() == 2);
            check(Names(roster).SetEquals(new[] { "Alice", "Bob" }),
                "ratings exactly 300 Elo apart match before the search widens");
        }
        finally { await CleanUpAsync(mm, store, timeout.Token, [alice, bob], sessions); }
    }

    // ---- 2. far-apart ratings wait, then the search widens ----
    private static async Task FarRatingsWaitThenWiden(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var store = Store(("Alice", 1500), ("Bob", 1800.1));
        using var mm = NewMatchmaker(store, widenAfter: TimeSpan.FromMilliseconds(800));
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        var sessions = new[]
        {
            mm.AcceptAsync(alice, "Alice"), mm.AcceptAsync(bob, "Bob"),
        };
        try
        {
            alice.Input(Join("Alice"));
            // Establish Alice as the first waiter, independently of task scheduling.
            await alice.Receive("matchmaking", timeout.Token);
            await Task.Delay(150, timeout.Token);
            bob.Input(Join("Bob"));

            // Just outside the window, nobody is placed yet.
            bool placedEarly;
            using (var early = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
            {
                try { await alice.Receive("joined", early.Token); placedEarly = true; }
                catch (OperationCanceledException) when (early.IsCancellationRequested) { placedEarly = false; }
            }
            check(!placedEarly && Matchmaker.DefaultWidenAfter == TimeSpan.FromSeconds(30),
                "ratings over 300 Elo apart wait for the 30-second widening rule");

            // The queued player is told the search is running — and that it
            // widened once the wait ran out.
            var status = await alice.Receive("matchmaking", timeout.Token,
                m => m.GetProperty("widened").GetBoolean());
            check(status.GetProperty("queued").GetInt32() >= 2 && status.GetProperty("waitingMs").GetInt64() >= 800,
                "the matchmaking status carries the queue size and the wait before it widened");

            // Past the window, the nearest opponents win whatever the gap.
            await alice.Receive("joined", timeout.Token);
            await bob.Receive("joined", timeout.Token);
            var roster = await bob.Receive("lobby", timeout.Token,
                m => m.GetProperty("players").GetArrayLength() == 2);
            check(Names(roster).SetEquals(new[] { "Alice", "Bob" }),
                "after the widen window the far-apart pair is dealt into one lobby");
        }
        finally { await CleanUpAsync(mm, store, timeout.Token, [alice, bob], sessions); }
    }

    // ---- 3. the Competitive track stays accounts-only ----
    private static async Task GuestIsRefused(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var store = Store(("Alice", 1500));
        using var mm = NewMatchmaker(store, widenAfter: TimeSpan.FromSeconds(30));
        using var guest = new MultiplayerTimingTests.TestSocket();
        var session = mm.AcceptAsync(guest, null);
        try
        {
            guest.Input(Join("Guest"));
            var refused = await guest.Receive("error", timeout.Token);
            check(refused.GetProperty("reason").GetString()!.Contains("signed-in"),
                "the matchmaker refuses guest joins on the competitive track");
        }
        finally { await CleanUpAsync(mm, store, timeout.Token, [guest], [session]); }
    }

    // ---- 4. two rating bands run as two lobbies ----
    private static async Task AsManyLobbiesAsNeeded(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var store = Store(("Alice", 1500), ("Bob", 1510), ("Cara", 2100), ("Dan", 2110));
        using var mm = NewMatchmaker(store, widenAfter: TimeSpan.FromSeconds(30));
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        using var cara = new MultiplayerTimingTests.TestSocket();
        using var dan = new MultiplayerTimingTests.TestSocket();
        Task[] sessions =
        [
            mm.AcceptAsync(alice, "Alice"), mm.AcceptAsync(bob, "Bob"),
            mm.AcceptAsync(cara, "Cara"), mm.AcceptAsync(dan, "Dan"),
        ];
        try
        {
            // The low band matches first; only then do the high band join —
            // so the split is deterministic, not a race between formation ticks.
            alice.Input(Join("Alice"));
            bob.Input(Join("Bob"));
            await alice.Receive("joined", timeout.Token);
            await bob.Receive("joined", timeout.Token);
            cara.Input(Join("Cara"));
            dan.Input(Join("Dan"));
            await cara.Receive("joined", timeout.Token);
            await dan.Receive("joined", timeout.Token);

            var low = await alice.Receive("lobby", timeout.Token,
                m => m.GetProperty("players").GetArrayLength() == 2);
            var high = await cara.Receive("lobby", timeout.Token,
                m => m.GetProperty("players").GetArrayLength() == 2);
            check(Names(low).SetEquals(new[] { "Alice", "Bob" }) && Names(high).SetEquals(new[] { "Cara", "Dan" }),
                "two far-apart rating bands run as two separate lobbies");
            check(mm.LobbyCount() == 2, "the matchmaker runs one lobby per matched band");
        }
        finally { await CleanUpAsync(mm, store, timeout.Token, [alice, bob, cara, dan], sessions); }
    }

    private static async Task ThirdPlayerWaitsForOpponent(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var store = Store(("Alice", 1500), ("Bob", 1505), ("Cara", 1510), ("Dan", 1515));
        using var mm = NewMatchmaker(store, widenAfter: TimeSpan.FromSeconds(30));
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        using var cara = new MultiplayerTimingTests.TestSocket();
        using var dan = new MultiplayerTimingTests.TestSocket();
        var sessions = new[]
        {
            mm.AcceptAsync(alice, "Alice"), mm.AcceptAsync(bob, "Bob"), mm.AcceptAsync(cara, "Cara"), mm.AcceptAsync(dan, "Dan"),
        };
        try
        {
            alice.Input(Join("Alice"));
            bob.Input(Join("Bob"));
            await alice.Receive("joined", timeout.Token);
            await bob.Receive("joined", timeout.Token);
            var pair = await alice.Receive("lobby", timeout.Token, m => m.GetProperty("players").GetArrayLength() == 2);
            check(pair.GetProperty("players").EnumerateArray().All(p => !p.GetProperty("isNpc").GetBoolean()),
                "ranked admission seats only human participants");
            cara.Input(Join("Cara"));
            await cara.Receive("matchmaking", timeout.Token, m => m.GetProperty("queued").GetInt32() == 1);
            check(Names(pair).SetEquals(new[] { "Alice", "Bob" }) && mm.LobbyCount() == 1 && mm.PlayerCount() == 3 && mm.QueueCount() == 1,
                "a third player waits instead of turning a Competitive pair into a larger lobby");
            dan.Input(Join("Dan"));
            await cara.Receive("joined", timeout.Token);
            await dan.Receive("joined", timeout.Token);
            var roster = await cara.Receive("lobby", timeout.Token,
                m => m.GetProperty("players").GetArrayLength() == 2);
            check(Names(roster).SetEquals(new[] { "Cara", "Dan" }) && mm.LobbyCount() == 2,
                "the next pair gets a separate Competitive 1v1 lobby");
        }
        finally { await CleanUpAsync(mm, store, timeout.Token, [alice, bob, cara, dan], sessions); }
    }

    private static async Task QueueCancellationReleasesAccount(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var store = Store(("Alice", 1500));
        using var mm = NewMatchmaker(store, widenAfter: TimeSpan.FromSeconds(30));
        using var waiting = new MultiplayerTimingTests.TestSocket();
        using var duplicate = new MultiplayerTimingTests.TestSocket();
        using var retry = new MultiplayerTimingTests.TestSocket();
        var sessions = new[] { mm.AcceptAsync(waiting, "Alice"), mm.AcceptAsync(duplicate, "ALICE"), mm.AcceptAsync(retry, "Alice") };
        try
        {
            waiting.Input(Join("Alice"));
            await waiting.Receive("matchmaking", timeout.Token);
            duplicate.Input(Join("ALICE"));
            var error = await duplicate.Receive("error", timeout.Token);
            check(error.GetProperty("reason").GetString()!.Contains("already in Competitive"),
                "the same account cannot take both seats in Competitive");
            waiting.Dispose();
            await sessions[0].WaitAsync(timeout.Token);
            retry.Input(Join("Alice"));
            await retry.Receive("matchmaking", timeout.Token);
            check(mm.PlayerCount() == 1 && mm.LobbyCount() == 0,
                "canceling a Competitive search releases the queue spot and allows rejoining");
        }
        finally { await CleanUpAsync(mm, store, timeout.Token, [waiting, duplicate, retry], sessions); }
    }

    // ---- 6. a lobby left with one player is topped up, not stranded ----
    private static async Task ShortHandedLobbyIsToppedUp(Action<bool, string> check, bool closeRating)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var store = Store(("Alice", 1500), ("Bob", 1800), ("Cara", closeRating ? 2100 : 1499.9));
        using var mm = NewMatchmaker(store, widenAfter: TimeSpan.FromSeconds(closeRating ? 30 : 1));
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        using var cara = new MultiplayerTimingTests.TestSocket();
        Task[] sessions =
        [
            mm.AcceptAsync(alice, "Alice"), mm.AcceptAsync(bob, "Bob"), mm.AcceptAsync(cara, "Cara"),
        ];
        try
        {
            alice.Input(Join("Alice"));
            bob.Input(Join("Bob"));
            await alice.Receive("joined", timeout.Token);
            await bob.Receive("joined", timeout.Token);

            // A player who already readied can leave the waiting room without a pre-ready forfeit.
            alice.Input(new Protocol.ReadyMsg { Ready = true });
            await alice.Receive("lobby", timeout.Token, m => m.GetProperty("players").EnumerateArray()
                .Any(p => p.GetProperty("name").GetString() == "Alice" && p.GetProperty("ready").GetBoolean()));
            alice.Dispose();
            await bob.Receive("lobby", timeout.Token,
                m => m.GetProperty("players").GetArrayLength() == 1);

            cara.Input(Join("Cara"));
            if (!closeRating)
            {
                using var early = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
                bool matchedEarly;
                try { await cara.Receive("joined", early.Token); matchedEarly = true; }
                catch (OperationCanceledException) when (early.IsCancellationRequested) { matchedEarly = false; }
                check(!matchedEarly, "a replacement 300.1 Elo from the remaining player waits for widening");
            }
            await cara.Receive("joined", timeout.Token);
            var roster = await cara.Receive("lobby", timeout.Token,
                m => m.GetProperty("players").GetArrayLength() == 2);
            check(Names(roster).SetEquals(new[] { "Bob", "Cara" }) && mm.LobbyCount() == 1,
                closeRating ? "a replacement exactly 300 Elo from the remaining player matches immediately"
                            : "a short-handed lobby accepts a distant replacement after widening");
        }
        finally { await CleanUpAsync(mm, store, timeout.Token, [alice, bob, cara], sessions); }
    }

    // ---- 7. emptied lobbies are retired ----
    private static async Task EmptyLobbiesAreRetired(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var store = Store(("Alice", 1500), ("Bob", 1520));
        using var mm = NewMatchmaker(store, widenAfter: TimeSpan.FromSeconds(30));
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        var sessions = new[]
        {
            mm.AcceptAsync(alice, "Alice"), mm.AcceptAsync(bob, "Bob"),
        };
        try
        {
            alice.Input(Join("Alice"));
            bob.Input(Join("Bob"));
            await alice.Receive("joined", timeout.Token);
            await bob.Receive("joined", timeout.Token);
            check(mm.LobbyCount() == 1, "the matched pair runs in one live lobby");

            alice.Dispose();
            bob.Dispose();
            await Task.Delay(400, timeout.Token);   // a few formation ticks
            check(mm.LobbyCount() == 0 && mm.PlayerCount() == 0,
                "a lobby whose last player left is retired, keeping the lobby count at zero while idle");
        }
        finally { await CleanUpAsync(mm, store, timeout.Token, [alice, bob], sessions); }
    }

    private static async Task ReadyRoomDeparture(Action<bool, string> check, bool moderated)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var store = new DuelSnapshot();
        var ratings = new Ratings(store);
        var hub = new GameHub(_ => { }, new Leaderboard(), new Accounts(), ratings: ratings);
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        var a = hub.HandleAsync(alice, "Alice", moderated: () => moderated);
        var b = hub.HandleAsync(bob, "Bob");
        try
        {
            alice.Input(Join("Alice"));
            bob.Input(Join("Bob"));
            await alice.Receive("lobby", token, m => m.GetProperty("players").GetArrayLength() == 2);
            await bob.Receive("lobby", token, m => m.GetProperty("players").GetArrayLength() == 2);
            alice.Dispose();
            if (moderated)
            {
                await bob.Receive("lobby", token, m => m.GetProperty("players").GetArrayLength() == 1);
                check(store.Duels.Count == 0 && ratings.Games("Bob") == 0 && hub.CanTopUp,
                    "administrative disconnection from a ranked ready room leaves ratings untouched");
                return;
            }
            var result = await bob.Receive("roundResult", token);
            check(result.GetProperty("rankedRecord").GetProperty("wins").GetInt32() == 1
                && ratings.Get("Alice").Rating < Glicko2State.DefaultRating && ratings.Games("Bob") == 1
                && !hub.CanTopUp, "leaving a matched ready room before ready forfeits once and closes the duel");
        }
        finally
        {
            alice.Dispose();
            bob.Dispose();
            await Task.WhenAll(a, b).WaitAsync(token);
        }
    }

    private static async Task ModeratedDeparture(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var store = new DuelSnapshot();
        var ratings = new Ratings(store);
        var hub = new GameHub(_ => { }, new Leaderboard(), new Accounts(), ratings: ratings);
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        var a = hub.HandleAsync(alice, "Alice", moderated: () => true);
        var b = hub.HandleAsync(bob, "Bob");
        try
        {
            await ReadyPair(alice, bob, timeout.Token);
            await bob.Receive("roundState", timeout.Token, m => m.GetProperty("frame").GetInt32() > GameSim.CountdownTicks);
            alice.Dispose();
            await bob.Receive("roundCanceled", timeout.Token);
            check(store.Duels.Count == 0 && ratings.Games("Alice") == 0 && hub.CanTopUp,
                "administrative disconnection cancels a ranked game without a forfeit or Elo change");
        }
        finally
        {
            alice.Dispose();
            bob.Dispose();
            await Task.WhenAll(a, b).WaitAsync(timeout.Token);
        }
    }

    private static async Task DuelResult(Action<bool, string> check, bool forfeit)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var store = new DuelSnapshot();
        var ratings = new Ratings(store);
        var hub = new GameHub(_ => { }, new Leaderboard(), new Accounts(), ratings: ratings);
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        var a = hub.HandleAsync(alice, "Alice");
        var b = hub.HandleAsync(bob, "Bob");
        try
        {
            int quitterId = await ReadyPair(alice, bob, token);
            await bob.Receive("roundState", token, m => forfeit
                ? m.GetProperty("frame").GetInt32() >= GameSim.CountdownTicks
                : m.GetProperty("players").EnumerateArray().All(p =>
                    p.TryGetProperty("deathFrame", out var death) && death.ValueKind == JsonValueKind.Number));
            // For normal completion, disconnect after both runs died but
            // before the delayed results. Their scores still decide the duel.
            alice.Dispose();
            var result = await bob.Receive("roundResult", token);
            await Task.WhenAll(a, b).WaitAsync(token);
            var duel = store.Duels.Single();
            var standings = result.GetProperty("standings");
            var record = result.GetProperty("rankedRecord");
            check(record.GetProperty("wins").GetInt64() == (forfeit ? 1 : 0)
                && record.GetProperty("losses").GetInt64() == 0,
                "the completed duel is included in the surviving player's head-to-head record");
            if (forfeit)
            {
                check(result.GetProperty("forfeitedPlayerId").GetInt32() == quitterId
                    && standings[0].GetProperty("name").GetString() == "Bob"
                    && duel.Outcome == Ratings.DuelOutcome.PlayerOneForfeit
                    && ratings.Get("Alice").Rating < 1500 && ratings.Get("Bob").Rating > 1500,
                    "in-progress departure awards a rated win to the remaining player and sends the result");
            }
            else
            {
                check(duel.Outcome == Ratings.DuelOutcome.Draw && standings.GetArrayLength() == 2,
                    "a disconnect during the results delay preserves the completed duel's score-based draw");
            }
            check(duel.PlayerOne == "Alice" && duel.PlayerTwo == "Bob" && duel.WhenUtc.Kind == DateTimeKind.Utc
                && duel.PlayerOneBefore == 1500 && duel.PlayerTwoBefore == 1500
                && duel.PlayerOneAfter == ratings.Get("Alice").Rating
                && duel.PlayerTwoAfter == ratings.Get("Bob").Rating,
                "duel record carries stable account names, UTC timestamp and both Elo changes");
            var duplicate = ratings.ApplyDuel(duel.Id, "Alice", "Bob", Ratings.DuelOutcome.PlayerOneWin);
            check(duplicate is null && store.Duels.Count == 1 && ratings.Games("Alice") == 1 && ratings.Games("Bob") == 1,
                "duplicate finalization leaves both ratings and the original duel record intact");
        }
        finally
        {
            alice.Dispose();
            bob.Dispose();
            await Task.WhenAll(a, b).WaitAsync(token);
        }
    }

    private static async Task CountdownDeparture(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var store = new DuelSnapshot();
        var ratings = new Ratings(store);
        var hub = new GameHub(_ => { }, new Leaderboard(), new Accounts(), ratings: ratings);
        using var alice = new MultiplayerTimingTests.TestSocket();
        using var bob = new MultiplayerTimingTests.TestSocket();
        var a = hub.HandleAsync(alice, "Alice");
        var b = hub.HandleAsync(bob, "Bob");
        try
        {
            await ReadyPair(alice, bob, token);
            alice.Dispose();
            await bob.Receive("roundCanceled", token);
            check(hub.CanTopUp && store.Duels.Count == 0 && ratings.Games("Alice") == 0 && ratings.Games("Bob") == 0,
                "a ranked countdown departure leaves an open seat and does not change ratings");
        }
        finally
        {
            alice.Dispose();
            bob.Dispose();
            await Task.WhenAll(a, b).WaitAsync(token);
        }
    }

    private static async Task<int> ReadyPair(MultiplayerTimingTests.TestSocket alice,
        MultiplayerTimingTests.TestSocket bob, CancellationToken token)
    {
        alice.Input(Join("Alice"));
        var joined = await alice.Receive("joined", token);
        bob.Input(Join("Bob"));
        await bob.Receive("joined", token);
        alice.Input(new Protocol.ReadyMsg { Ready = true });
        bob.Input(new Protocol.ReadyMsg { Ready = true });
        await bob.Receive("roundStart", token);
        return joined.GetProperty("playerId").GetInt32();
    }

    private sealed class DuelSnapshot : SnapshotStore
    {
        public List<Ratings.Duel> Duels { get; } = [];
        public override bool IsFixture => true;
        public override string? Read() => null;
        public override void Write(string snapshot) { }

        public override bool TryWriteDuel(string snapshot, Ratings.Duel duel)
        {
            if (!base.TryWriteDuel(snapshot, duel)) return false;
            Duels.Add(duel);
            return true;
        }
    }

    // ---- helpers ----

    private static Protocol.JoinMsg Join(string name) =>
        new() { Name = name, Version = Protocol.MultiplayerVersion };

    private static HashSet<string> Names(JsonElement lobby) =>
        lobby.GetProperty("players").EnumerateArray().Select(p => p.GetProperty("name").GetString()!).ToHashSet();

    /// <summary>A temp store with the given pre-seeded Glicko-2 ratings
    /// (the match judges on the rating a player brings to the queue).</summary>
    private static DirectoryInfo Store(params (string Name, double Rating)[] players)
    {
        var dir = Directory.CreateTempSubdirectory("flappy-matchmaking-");
        File.WriteAllText(Path.Combine(dir.FullName, "ratings.json"), JsonSerializer.Serialize(players.Select(p => new
        {
            Name = p.Name, Rating = p.Rating, Rd = 350.0, Vol = 0.06, Games = 5,
        })));
        return dir;
    }

    private static Matchmaker NewMatchmaker(DirectoryInfo store, TimeSpan widenAfter) =>
        new(_ => { }, new Leaderboard(new TestSnapshot(Path.Combine(store.FullName, "scores.json"))),
            new Accounts(new TestSnapshot(Path.Combine(store.FullName, "accounts.json"))),
            ratings: new Ratings(new TestSnapshot(Path.Combine(store.FullName, "ratings.json"))),
            widenAfter: widenAfter, tick: TimeSpan.FromMilliseconds(60));

    /// <summary>Disposes the sockets, lets every session unwind, then stops
    /// the matchmaker and removes the temp store.</summary>
    private static async Task CleanUpAsync(Matchmaker mm, DirectoryInfo store, CancellationToken token,
        IDisposable[] sockets, Task[] sessions)
    {
        foreach (var socket in sockets) socket.Dispose();
        foreach (var session in sessions) await session.WaitAsync(token);
        mm.Dispose();
        store.Delete(recursive: true);
    }
}
