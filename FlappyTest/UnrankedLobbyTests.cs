using System.Text.Json;
using FlappyCore;
using FlappyServer;
using Socket = MultiplayerTimingTests.TestSocket;

internal static class UnrankedLobbyTests
{
    public static async Task Check(Action<bool, string> check)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var store = Directory.CreateTempSubdirectory("flappy-unranked-");
        string PathFor(string name) => Path.Combine(store.FullName, name);
        var settings = new GameplaySettings(new TestSnapshot(PathFor("gameplay.json")));
        var coop = GameplayTuning.Endurance with { FirstPipeLead = 75 };
        settings.Save(Protocol.Endurance, coop);
        var accounts = new Accounts(new TestSnapshot(PathFor("accounts.json")));
        accounts.Signup("Matt", "fixture-password");
        var leaderboard = new Leaderboard(new TestSnapshot(PathFor("scores.json")));
        var records = new CrewRecords(new TestSnapshot(PathFor("crew.json")));
        var pool = new UnrankedLobbies(mode => new GameHub(_ => { }, leaderboard,
            accounts, records, gameplay: settings, initialMode: mode));
        var connections = new List<(Socket Socket, Task Session)>();
        Socket Connect(string name, Protocol.LobbySelection? lobby = null)
        {
            var socket = new Socket();
            var session = pool.AcceptAsync(socket, accountName: null, timeout.Token);
            socket.Input(new Protocol.JoinMsg { Name = name, Version = Protocol.MultiplayerVersion, Lobby = lobby });
            connections.Add((socket, session));
            return socket;
        }
        Task<JsonElement> Roster(Socket socket, int players) =>
            socket.Receive("lobby", timeout.Token, m => m.GetProperty("players").GetArrayLength() == players);

        try
        {
            var locked = Connect("Host", new(Mode: Protocol.Endurance, Private: true, Password: "crew-pass"));
            await Roster(locked, 1);
            var listing = pool.Browse().Single();
            check(listing.Private && listing.Mode == Protocol.Endurance && listing.Players == 1 &&
                listing.Settings == coop && !JsonSerializer.Serialize(listing).Contains("crew-pass"),
                "lobby browsing shows mode, population, and real settings for private rooms without exposing the password");

            var hub = pool.FindGame(listing.Id)!;
            var rejectedObserver = new Socket();
            connections.Add((rejectedObserver, hub.ObserveAsync(rejectedObserver, null, timeout.Token)));
            rejectedObserver.Input(new Protocol.JoinMsg { Name = "Matt", Version = Protocol.MultiplayerVersion });
            check((await rejectedObserver.Receive("error", timeout.Token)).GetProperty("reason").GetString()
                == "Sign in as an admin.", "a claimed admin name cannot grant private spectating");

            var observer = new Socket();
            connections.Add((observer, hub.ObserveAsync(observer, "Matt", timeout.Token)));
            observer.Input(new Protocol.JoinMsg { Name = "Matt", Version = Protocol.MultiplayerVersion });
            var observerJoined = await observer.Receive("joined", timeout.Token);
            await Roster(observer, 1);
            observer.Input(new Protocol.AdminStartMsg());
            observer.Input(new Protocol.ReadyMsg { Ready = true });
            observer.Input(new Protocol.PingMsg { T = 123 });
            await observer.Receive("pong", timeout.Token);
            var observedLobby = pool.ActiveGames().Single();
            check(observerJoined.GetProperty("playerId").GetInt32() == 0 && observedLobby.Private
                && observedLobby.Players.Select(p => p.Name).SequenceEqual(new[] { "Host" })
                && pool.PlayerCount() == 1 && !observedLobby.InProgress,
                "a private observer has no seat or player controls and stays out of the admin and player rosters");

            var quick = Connect("Quick");
            var race = await Roster(quick, 1);
            var publicRoom = pool.Browse().Single(lobby => !lobby.Private);
            check(race.GetProperty("mode").GetString() == Protocol.Race && publicRoom.Host == "Quick",
                "Quick Play creates a public Race lobby when the only existing room is private");

            var quickFriend = Connect("Friend");
            await Roster(quickFriend, 2);
            check(pool.Browse().Single(lobby => lobby.Id == publicRoom.Id).Players == 2,
                "Quick Play joins an existing public lobby with room");

            var denied = Connect("Wrong", new(Id: listing.Id, Password: "incorrect"));
            var failure = await denied.Receive("error", timeout.Token);
            check(failure.GetProperty("reason").GetString() == "Incorrect lobby password." &&
                pool.Browse().Single(lobby => lobby.Id == listing.Id).Players == 1,
                "a bad password cannot enter a private lobby or consume a seat");

            var crew = Connect("Crew", new(Id: listing.Id, Password: "crew-pass"));
            await Roster(crew, 2);
            locked.Input(new Protocol.ReadyMsg { Ready = true });
            crew.Input(new Protocol.ReadyMsg { Ready = true });
            var round = await crew.Receive("roundStart", timeout.Token);
            var observedRound = await observer.Receive("roundStart", timeout.Token);
            var checkpoint = await observer.Receive("roundState", timeout.Token);
            check(round.GetProperty("mode").GetString() == Protocol.Endurance &&
                pool.Browse().Single(lobby => lobby.Id == listing.Id).InProgress &&
                !pool.Browse().Single(lobby => lobby.Id == publicRoom.Id).InProgress,
                "a locked lobby opens its own Endurance round after both players ready up");
            check(observedRound.GetProperty("spectating").GetBoolean() &&
                observedRound.GetProperty("roundId").GetInt32() == round.GetProperty("roundId").GetInt32() &&
                checkpoint.GetProperty("team").GetProperty("playerIds").GetArrayLength() == 2,
                "admin spectating sees the authoritative round and its original crew");

            var direct = Enumerable.Range(0, 7).Select(i => Connect($"Extra{i}", new(Id: publicRoom.Id))).ToArray();
            int joined = 0;
            foreach (var socket in direct)
            {
                var first = await socket.ReceiveAny(timeout.Token);
                if (first.GetProperty("type").GetString() == "joined") joined++;
            }
            check(joined == 6 && pool.Browse().Single(lobby => lobby.Id == publicRoom.Id).Players == Protocol.MaxPlayers,
                "concurrent explicit joins respect Unranked lobby capacity");

            var overflow = Connect("Overflow");
            await Roster(overflow, 1);
            check(pool.Browse().Count(lobby => !lobby.Private) == 2,
                "Quick Play opens another public lobby when the existing one is full");
            locked.Dispose();
            crew.Dispose();
            check((await observer.Receive("error", timeout.Token)).GetProperty("reason").GetString()
                == "That lobby has closed.", "an observer cannot keep an empty lobby alive");
        }
        finally
        {
            foreach (var connection in connections) connection.Socket.Dispose();
            await Task.WhenAll(connections.Select(connection => connection.Session)).WaitAsync(timeout.Token);
            check(pool.Browse().Length == 0 && pool.PlayerCount() == 0, "empty Unranked lobbies retire");
            store.Delete(recursive: true);
        }
    }
}
