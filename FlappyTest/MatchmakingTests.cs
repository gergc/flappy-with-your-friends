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
        await AsManyLobbiesAsNeeded(check);
        await ThirdPlayerWaitsForOpponent(check);
        await QueueCancellationReleasesAccount(check);
        await ShortHandedLobbyIsToppedUp(check);
        await EmptyLobbiesAreRetired(check);
    }

    // ---- 1. two nearby ratings fly together right away ----
    private static async Task CloseRatingsMatchWithoutWaiting(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var store = Store(("Alice", 1500), ("Bob", 1520));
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
                "nearby ratings (1500 vs 1520) match into one lobby without waiting for the widen");
        }
        finally { await CleanUpAsync(mm, store, timeout.Token, [alice, bob], sessions); }
    }

    // ---- 2. far-apart ratings wait, then the search widens ----
    private static async Task FarRatingsWaitThenWiden(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var store = Store(("Alice", 1500), ("Bob", 2100));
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
            bob.Input(Join("Bob"));

            // 600 rating points apart is no close match: nobody is placed yet.
            bool placedEarly;
            using (var early = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
            {
                try { await alice.Receive("joined", early.Token); placedEarly = true; }
                catch (OperationCanceledException) when (early.IsCancellationRequested) { placedEarly = false; }
            }
            check(!placedEarly, "far-apart ratings are NOT matched while the close-match window still applies");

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
            cara.Input(Join("Cara"));
            await cara.Receive("matchmaking", timeout.Token, m => m.GetProperty("queued").GetInt32() == 1);
            check(Names(pair).SetEquals(new[] { "Alice", "Bob" }) && mm.LobbyCount() == 1 && mm.PlayerCount() == 3,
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
    private static async Task ShortHandedLobbyIsToppedUp(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var store = Store(("Alice", 1500), ("Bob", 1510), ("Cara", 2050));
        using var mm = NewMatchmaker(store, widenAfter: TimeSpan.FromSeconds(30));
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

            // Alice leaves: Bob's lobby drops to one player.
            alice.Dispose();
            await bob.Receive("lobby", timeout.Token,
                m => m.GetProperty("players").GetArrayLength() == 1);

            // Cara (far from Bob's band) joins. She cannot form a close match,
            // but the short-handed lobby takes her instead of stranding Bob.
            cara.Input(Join("Cara"));
            await cara.Receive("joined", timeout.Token);
            var roster = await cara.Receive("lobby", timeout.Token,
                m => m.GetProperty("players").GetArrayLength() == 2);
            check(Names(roster).SetEquals(new[] { "Bob", "Cara" }) && mm.LobbyCount() == 1,
                "a departing player's lobby is topped up from the queue instead of stranding the last player");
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
