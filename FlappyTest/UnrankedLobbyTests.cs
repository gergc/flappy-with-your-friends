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
        accounts.ProvisionAdmin("Matt", "fixture-password");
        var leaderboard = new Leaderboard(new TestSnapshot(PathFor("scores.json")));
        var records = new CrewRecords(new TestSnapshot(PathFor("crew.json")));
        var pool = new UnrankedLobbies((mode, allowModeChanges) => new GameHub(_ => { }, leaderboard,
            accounts, records, gameplay: settings, initialMode: mode, allowModeChanges: allowModeChanges));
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
        async Task<string?> Rejection(string name, Protocol.LobbySelection lobby) =>
            (await Connect(name, lobby).Receive("error", timeout.Token)).GetProperty("reason").GetString();

        try
        {
            foreach (var password in new[] { null, "", " \t", new string('x', 65) })
                check(await Rejection("Invalid", new(Mode: Protocol.Race, Password: password)) ==
                    "Enter a password of 1 to 64 characters for a private lobby.",
                    "creation requires a valid password even without the private flag");

            var locked = Connect("Host", new(Mode: Protocol.Endurance, Password: "crew-pass"));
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
            var race = await Roster(quick, 4);
            var quickRoom = pool.ActiveGames().Single(lobby => !lobby.Private);
            check(race.GetProperty("mode").GetString() == Protocol.Race &&
                pool.Browse().Select(lobby => lobby.Id).SequenceEqual(new[] { listing.Id }) &&
                pool.QuickPlayPlayerCount() == 1,
                "Quick Play creates a hidden Race lobby and excludes private players from its count");
            check(await Rejection("Direct", new(Id: quickRoom.Id, Password: "crew-pass")) == "That lobby has closed." &&
                pool.QuickPlayPlayerCount() == 1, "a direct join cannot reserve a hidden Quick Play seat");

            quick.Input(new Protocol.SetModeMsg { Mode = Protocol.Endurance });
            quick.Input(new Protocol.PingMsg { T = 1 });
            await quick.Receive("pong", timeout.Token);
            check(pool.ActiveGames().Single(lobby => lobby.Id == quickRoom.Id).Mode == Protocol.Race,
                "the Quick Play host cannot switch the lobby to Endurance");

            var quickFriend = Connect("Friend");
            await Roster(quickFriend, 4);
            check(pool.ActiveGames().Single(lobby => lobby.Id == quickRoom.Id).Players.Count(p => !p.IsNpc) == 2,
                "Quick Play joins an existing hidden lobby with room");

            foreach (var password in new[] { null, "incorrect", "crew-pass " })
                check(await Rejection("Wrong", new(Id: listing.Id, Password: password)) == "Incorrect lobby password." &&
                    pool.Browse().Single(lobby => lobby.Id == listing.Id).Players == 1,
                    "a missing or incorrect password cannot enter a private lobby or consume a seat");

            var crew = Connect("Crew", new(Id: listing.Id, Password: "crew-pass"));
            await Roster(crew, 2);
            locked.Input(new Protocol.ReadyMsg { Ready = true });
            crew.Input(new Protocol.ReadyMsg { Ready = true });
            var round = await crew.Receive("roundStart", timeout.Token);
            var observedRound = await observer.Receive("roundStart", timeout.Token);
            var checkpoint = await observer.Receive("roundState", timeout.Token);
            check(round.GetProperty("mode").GetString() == Protocol.Endurance &&
                pool.Browse().Single(lobby => lobby.Id == listing.Id).InProgress &&
                !pool.ActiveGames().Single(lobby => lobby.Id == quickRoom.Id).InProgress,
                "a locked lobby opens its own Endurance round after both players ready up");
            check(observedRound.GetProperty("spectating").GetBoolean() &&
                observedRound.GetProperty("roundId").GetInt32() == round.GetProperty("roundId").GetInt32() &&
                checkpoint.GetProperty("team").GetProperty("playerIds").GetArrayLength() == 2,
                "admin spectating sees the authoritative round and its original crew");

            quick.Input(new Protocol.ReadyMsg { Ready = true });
            quickFriend.Input(new Protocol.ReadyMsg { Ready = true });
            var quickRound = await quick.Receive("roundStart", timeout.Token);
            var late = Connect("LateQuick");
            var lateRound = await late.Receive("roundStart", timeout.Token);
            check(lateRound.GetProperty("spectating").GetBoolean() &&
                lateRound.GetProperty("roundId").GetInt32() == quickRound.GetProperty("roundId").GetInt32() &&
                pool.ActiveGames().Single(lobby => !lobby.Private).Id == quickRoom.Id,
                "Quick Play reuses a running session with room and sends the late joiner in as a spectator");

            var overflow = Enumerable.Range(0, 6).Select(i => Connect($"Quick{i}")).ToArray();
            foreach (var socket in overflow) await socket.Receive("joined", timeout.Token);
            check(pool.QuickPlayPlayerCount() == 9 &&
                pool.ActiveGames().Where(lobby => !lobby.Private).Select(lobby => lobby.Players.Length)
                    .OrderBy(count => count).SequenceEqual(new[] { 1, Protocol.MaxPlayers }) &&
                pool.Browse().Length == 1,
                "simultaneous Quick Play joins fill the existing room before creating hidden overflow");

            var direct = Enumerable.Range(0, 7).Select(i => Connect($"Extra{i}", new(Id: listing.Id, Password: "crew-pass"))).ToArray();
            int joined = 0;
            foreach (var socket in direct)
            {
                var first = await socket.ReceiveAny(timeout.Token);
                if (first.GetProperty("type").GetString() == "joined") joined++;
                else check(first.GetProperty("reason").GetString() == "That lobby is full.",
                    "the excess private join receives the full-room error");
            }
            check(joined == 6 && pool.Browse().Single().Players == Protocol.MaxPlayers,
                "simultaneous password-authenticated joins respect private room capacity");

            foreach (var socket in direct) socket.Dispose();
            locked.Dispose();
            crew.Dispose();
            check((await observer.Receive("error", timeout.Token)).GetProperty("reason").GetString()
                == "That lobby has closed.", "an observer cannot keep an empty lobby alive");
        }
        finally
        {
            foreach (var connection in connections) connection.Socket.Dispose();
            await Task.WhenAll(connections.Select(connection => connection.Session)).WaitAsync(timeout.Token);
            check(pool.Browse().Length == 0 && pool.PlayerCount() == 0 && pool.QuickPlayPlayerCount() == 0,
                "empty Unranked lobbies retire and clear the Quick Play count");
            store.Delete(recursive: true);
        }
    }
}
