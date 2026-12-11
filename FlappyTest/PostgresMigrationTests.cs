using FlappyServer.Persistence;
using FlappyCore;
using FlappyServer;
using Npgsql;

internal static class PostgresMigrationTests
{
    public static void Run(string connectionString, Action<bool, string> check)
    {
        using var directory = new ImportDirectory();
        directory.Write("accounts.json", """[{"Name":"Matt","PasswordHash":"legacy-hash","Admin":true,"Xp":12}]""");
        directory.Write("chat.json", """[{"Id":"f19e8a55-6e00-42a2-a673-22d5fced3714","Name":"Matt","Text":"legacy chat"}]""");
        directory.Write("endurance.json", """{"crew":4}""");
        directory.Write("flaps.json", """{"flaps":23,"users":{"Matt":{"flaps":12,"rounds":3}}}""");
        directory.Write("gameplay.json", """{"race":{"startSpeed":230}}""");
        directory.Write("leaderboard.json", """[{"Name":"Matt","Score":7}]""");
        directory.Write("ratings.json", """[{"Name":"Matt","Rating":1600,"Games":2}]""");
        directory.Write("settings.json", """{"Matt":{"Music":40,"FlapSounds":false}}""");

        directory.Write("changelog.json","[]");
        // A late invalid store must roll back earlier account/session writes.
        directory.Write("leaderboard.json", """[{"Name":"","Score":7}]""");
        try
        {
            LegacyImport.Migrate(connectionString, directory.DirectoryPath);
            throw new Exception("Expected invalid legacy score to fail verification");
        }
        catch (InvalidDataException) { }
        check(Directory.GetFiles(directory.DirectoryPath, "*.json").Length == 9,
            "Failed Genesis import preserves every legacy source");
        const string scores = """[{"Name":"Matt","Score":7}]""";
        directory.Write("leaderboard.json", scores);
        directory.Write("keep.json","unrelated");
        LegacyImport.Migrate(connectionString, directory.DirectoryPath);
        check(Directory.GetFiles(directory.DirectoryPath).Select(Path.GetFileName).SequenceEqual(["keep.json"]),
            "Successful Genesis migration removes only verified legacy files");

        // Simulate a restart after the DB commit but before filesystem cleanup finished.
        directory.Write("leaderboard.json", scores);
        directory.Write("changelog.json","[ ]"); // Same records, different bytes from the imported file.
        try
        {
            LegacyImport.Migrate(connectionString, directory.DirectoryPath);
            throw new Exception("Expected changed source to stop cleanup");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("differs from the verified import")) { }
        check(Directory.GetFiles(directory.DirectoryPath).Length == 3, "A mismatched receipt preserves remaining files");
        directory.Write("changelog.json","[]");
        LegacyImport.Migrate(connectionString, directory.DirectoryPath);
        LegacyImport.Migrate(connectionString, directory.DirectoryPath);
        check(Directory.GetFiles(directory.DirectoryPath).Select(Path.GetFileName).SequenceEqual(["keep.json"]),
            "Retry removes remaining verified files and accepts completed cleanup");
        directory.Write("changelog.json", "[]");
        LegacyImport.Run(connectionString, directory.DirectoryPath);
        check(File.Exists(Path.Combine(directory.DirectoryPath, "changelog.json")), "Import-only preserves a verified backup source");
        LegacyImport.Run(connectionString, directory.DirectoryPath, cleanup: true);
        check(!File.Exists(Path.Combine(directory.DirectoryPath, "changelog.json")), "Explicit cleanup removes verified source");
        string token;
        string bannedToken;
        var completedId = Guid.NewGuid();
        var forfeitedId = Guid.NewGuid();
        var coinAwardId = Guid.NewGuid();
        const BirdAccessory accessories = BirdAccessory.DetroitCap | BirdAccessory.Bacon | BirdAccessory.Coffee;
        double mattRating;
        double flyerRating;
        using (var storage = new GameDatabase(connectionString))
        {
            try
            {
                using var duplicate = new GameDatabase(connectionString);
                check(false, "PostgreSQL rejects a second writer");
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Another Flappy server"))
            {
                check(true, "PostgreSQL rejects a second writer");
            }

            var accounts = new Accounts(new RelationalStore(storage, "Accounts"));
            check(accounts.GetProfile("matt") is { Admin: true, Xp: 12 }, "PostgreSQL imports legacy account data");
            check(accounts.GetWallet("Matt") is { Coins: 0, Owned.Length: 0, Theme: Customization.ClassicTheme },
                "legacy accounts start with an empty wallet and the Classic theme");
            var signup = accounts.Signup("TestFlyer", "test-secret-test-passphrase");
            check(signup.Error is null, "PostgreSQL saves new accounts");
            token = signup.Token;
            accounts.UpdateUser("TestFlyer", false, BirdAccessory.None, coins: 532);
            check(accounts.AwardXp("TestFlyer", 2700, coinAwardId, earnsXp: false) is { CoinsGained: 25 }
                && accounts.ChangeCustomization("TestFlyer", "golden-hour", "buy").Wallet is { Coins: 7 }
                && accounts.ChangeCustomization("TestFlyer", "golden-hour", "equip").Wallet is { Theme: "golden-hour" },
                "PostgreSQL saves coin earnings, purchases, and equipped themes");
            var banned = accounts.Signup("ModeratedFlyer", "fixture-password");
            bannedToken = banned.Token;
            check(banned.Error is null && accounts.SetBan("ModeratedFlyer", true, "Matt").Ok,
                "PostgreSQL saves an account ban");
            check(accounts.UpdateUser("Matt", false, accessories)?.Accessories == accessories,
                "PostgreSQL accepts bacon and coffee alongside an existing accessory");

            var chat = new Chat(new RelationalStore(storage, "Chat"));
            check(chat.History().Single() is { Id: > 0, Text: "legacy chat" }, "PostgreSQL assigns numeric IDs to legacy chat");
            chat.Clear();

            var crews = new CrewRecords(new RelationalStore(storage, "CrewRecords"));
            check(crews.Best("crew") == 4, "PostgreSQL imports score-only crew records");
            crews.Submit("crew", 5, ["Matt", "TestFlyer"]);

            using var stats = new Stats(new RelationalStore(storage, "Stats"));
            check(stats.Flaps == 23 && stats.GetUser("Matt")?.Rounds == 3, "PostgreSQL imports global and player statistics");
            stats.RecordFlaps("Matt", 2);
            stats.Flush();

            var gameplay = new GameplaySettings(new RelationalStore(storage, "Gameplay"));
            check(gameplay.ForMode("race").StartSpeed == 230, "PostgreSQL imports gameplay tuning");
            gameplay.Save("race", gameplay.ForMode("race") with { StartSpeed = 240 });
            gameplay.SaveNpcs(NpcTuning.Default with { MinScore = 10, MaxScore = 44 });
            gameplay.SaveNpcs(gameplay.Npcs with { MaxScore = 55 });

            var leaderboard = new Leaderboard(new RelationalStore(storage, "Leaderboard"));
            check(leaderboard.Best("Matt", Leaderboard.ScoreMode.Legacy)?.Score == 7, "PostgreSQL imports untagged scores");
            leaderboard.Submit("Matt", 8, Leaderboard.ScoreMode.Multiplayer);

            var ratings = new Ratings(new RelationalStore(storage, "Ratings"));
            check(ratings.Games("Matt") == 2 && ratings.Get("Matt").Rating == 1600,
                "PostgreSQL imports existing competitive ratings before the first duel");
            var completed = ratings.ApplyDuel(completedId, "Matt", "TestFlyer", Ratings.DuelOutcome.PlayerOneWin);
            var forfeited = ratings.ApplyDuel(forfeitedId, "Matt", "TestFlyer", Ratings.DuelOutcome.PlayerOneForfeit);
            check(completed.HasValue && forfeited.HasValue && completed.Value.One.After.Rating > 1600
                && forfeited.Value.One.After.Rating < completed.Value.One.After.Rating,
                "PostgreSQL finalizes completed and forfeited ranked duels");
            mattRating = ratings.Get("Matt").Rating;
            flyerRating = ratings.Get("TestFlyer").Rating;

            var settings = new Settings(new RelationalStore(storage, "Settings"));
            check(settings.Get("Matt") is { Music: 40, Fps: true, FlapSounds: false, OtherFlapSounds: false },
                "PostgreSQL imports the old flap preference for both sound controls");
            settings.Set("Matt", new Settings.Profile { Music = 40, FlapSounds = false, OtherFlapSounds = true });
            settings.SetRankedHistoryPrivacy("Matt", true);
            var changelog = new Changelog(new RelationalStore(storage, "Changelog"));
            var published = changelog.Publish("Fixture update", "Migration rehearsal");
            settings.MarkChangelogRead("Matt", published.Id);
            var corrected = changelog.Edit(published.Id, "Updated fixture", "Revised notes",
                new Changelog.Draft("Updated fixture", "Revised notes", published.Title, published.Body));
            check(corrected.Updated?.PublishedUtc == published.PublishedUtc, "Editing a stored entry preserves its original timestamp");
            var obsolete = changelog.Publish("Obsolete", "Delete this fixture");
            check(changelog.Delete(obsolete.Id), "PostgreSQL deletes the newest changelog entry");
        }

        // The previous image's snapshot writer inserts the populated row as-is.
        using (var legacy = new NpgsqlConnection(connectionString))
        {
            legacy.Open();
            using var write = new NpgsqlCommand("""
                INSERT INTO flappy_settings
                SELECT * FROM jsonb_populate_record(NULL::flappy_settings,
                    '{"player":"LegacyWriter","Music":40,"Sfx":100,"Fps":true,"LiveScores":true,
                      "FlapSounds":true,"Muted":false,"OtherFlapSounds":true,"HideRankedHistory":false}'::jsonb)
                """, legacy);
            check(write.ExecuteNonQuery() == 1, "PostgreSQL still accepts settings snapshots from the previous image");
        }

        using (var storage = new GameDatabase(connectionString))
        {
            var accounts = new Accounts(new RelationalStore(storage, "Accounts"));
            check(accounts.ResolveSession(token) == "TestFlyer", "PostgreSQL reloads session hashes after restart");
            check(accounts.AwardXp("TestFlyer", 2700, coinAwardId) is null
                && accounts.GetWallet("TestFlyer") is { Coins: 7, Owned: ["golden-hour"], Theme: "golden-hour" },
                "PostgreSQL reloads the wallet and rejects a duplicate coin award after restart");
            check(accounts.GetProfile("ModeratedFlyer") is { Banned: true }
                && accounts.ResolveSession(bannedToken) is null
                && accounts.Login("ModeratedFlyer", "fixture-password").Error == "This account has been banned.",
                "PostgreSQL keeps bans and session restrictions after restart");
            check(accounts.GetProfile("Matt") is
                { Admin: true, Accessories: accessories },
                "PostgreSQL reloads both new accessories and preserves admin status");
            check(new Chat(new RelationalStore(storage, "Chat")).History().Count == 0, "PostgreSQL does not reimport cleared chat");
            check(new CrewRecords(new RelationalStore(storage, "CrewRecords")).Top(1).Single().Score == 5,
                "PostgreSQL reloads crew members and scores");
            using var stats = new Stats(new RelationalStore(storage, "Stats"));
            check(stats.Flaps == 25 && stats.GetUser("Matt")?.Flaps == 14, "PostgreSQL reloads flushed counters");
            var savedGameplay = new GameplaySettings(new RelationalStore(storage, "Gameplay"));
            check(savedGameplay.Npcs == (NpcTuning.Default with { MinScore = 10, MaxScore = 55 }),
                "PostgreSQL persists inserted and updated NPC tuning across restart");
            check(savedGameplay.ForMode("race").StartSpeed == 240,
                "PostgreSQL reloads tuning changes");
            check(new Leaderboard(new RelationalStore(storage, "Leaderboard")).Best("Matt", Leaderboard.ScoreMode.Multiplayer)?.Score == 8,
                "PostgreSQL reloads scores by mode");
            var ratings = new Ratings(new RelationalStore(storage, "Ratings"));
            var duplicate = ratings.ApplyDuel(forfeitedId, "Matt", "TestFlyer", Ratings.DuelOutcome.PlayerTwoForfeit);
            check(duplicate is null && ratings.Games("Matt") == 4 && ratings.Games("TestFlyer") == 2
                && ratings.Get("Matt").Rating == mattRating && ratings.Get("TestFlyer").Rating == flyerRating,
                "PostgreSQL rejects duplicate finalization after restart and reloads both ratings");
            var settings = new Settings(new RelationalStore(storage, "Settings"));
            check(settings.Get("Matt") is
                { Music: 40, FlapSounds: false, OtherFlapSounds: true, HideRankedHistory: true, ChangelogReadId: 1 },
                "PostgreSQL reloads settings including ranked history privacy and the changelog read marker");
            check(settings.Get("LegacyWriter") is { Music: 40, ChangelogReadId: 0 },
                "PostgreSQL loads settings saved by the previous image with the default changelog read marker");
            var reopenedChangelog = new Changelog(new RelationalStore(storage, "Changelog"));
            check(reopenedChangelog.Entries.Single() is
                { Id: 1, Title: "Updated fixture", Body: "Revised notes" }, "PostgreSQL reloads changelog entries after restart");
            var nextEntry = reopenedChangelog.Publish("Next update", "Fresh notes");
            check(nextEntry.Id == 3 && reopenedChangelog.Delete(1) && reopenedChangelog.Entries.Single() == nextEntry,
                "PostgreSQL preserves deleted IDs across restart and can remove an older entry independently");
            var mattBeforeEdit = ratings.Get("Matt");
            ratings.SetRating("Matt", 1875.5);
            var editedRatings = new Ratings(new RelationalStore(storage, "Ratings"));
            check(editedRatings.Get("Matt") == (mattBeforeEdit with { Rating = 1875.5 }) && editedRatings.Games("Matt") == 4,
                "PostgreSQL reloads the admin rating edit and preserves competitive games, deviation and volatility");
            var combinedBoard = new Leaderboard(new RelationalStore(storage, "Leaderboard"));
            storage.Atomic(() =>
            {
                ratings.SetRating("Matt", 1742);
                combinedBoard.SetScore("Matt", 38, Leaderboard.ScoreMode.SinglePlayerEasy);
                return true;
            });
            check(new Ratings(new RelationalStore(storage, "Ratings")).Get("Matt").Rating == 1742
                && new Leaderboard(new RelationalStore(storage, "Leaderboard")).Best("Matt", Leaderboard.ScoreMode.SinglePlayerEasy)?.Score == 38,
                "PostgreSQL commits the admin Elo and leaderboard edits in a shared transaction");
            var history = ratings.History("Matt", 1);
            check(history.Matches.Count == 2
                && history.Matches.Any(match => match is { Result: "Loss", Forfeit: true })
                && history.Matches.Any(match => match is { Result: "Win", Forfeit: false })
                && ratings.HeadToHead("Matt", "TestFlyer") == new Protocol.HeadToHead(1, 1),
                "PostgreSQL reads stored ranked matches and head-to-head after restart");
        }

        MediumAuditTests.Database(connectionString, check).GetAwaiter().GetResult();
        ConcurrentStorageTests.Run(connectionString,check);
        CheckFailedRound(connectionString, check).GetAwaiter().GetResult();
        using var connection = new NpgsqlConnection(connectionString);
        connection.Open();
        using var command = new NpgsqlCommand("""
            SELECT "Id", "Outcome", "PlayerOneBefore", "PlayerOneAfter", "PlayerTwoBefore", "PlayerTwoAfter"
            FROM flappy_ranked_duels
            WHERE "PlayerOne" = 'Matt' AND "PlayerTwo" = 'TestFlyer' AND "WhenUtc" <= now()
            """, connection);
        using var reader = command.ExecuteReader();
        var duels = new Dictionary<Guid, (int Outcome, double OneBefore, double OneAfter, double TwoBefore, double TwoAfter)>();
        while (reader.Read())
            duels.Add(reader.GetGuid(0), (reader.GetInt32(1), reader.GetDouble(2), reader.GetDouble(3),
                reader.GetDouble(4), reader.GetDouble(5)));
        check(duels.Count == 2 && duels.TryGetValue(completedId, out var normal)
            && duels.TryGetValue(forfeitedId, out var forfeit)
            && normal.Outcome == (int)Ratings.DuelOutcome.PlayerOneWin
            && normal.OneBefore == 1600 && normal.TwoBefore == 1500
            && forfeit.Outcome == (int)Ratings.DuelOutcome.PlayerOneForfeit
            && forfeit.OneBefore == normal.OneAfter && forfeit.TwoBefore == normal.TwoAfter
            && forfeit.OneAfter == mattRating && forfeit.TwoAfter == flyerRating,
            "PostgreSQL stores one typed match record per duel with timestamps and both rating changes");
    }

    private static async Task CheckFailedRound(string connectionString, Action<bool, string> check)
    {
        using var database = new GameDatabase(connectionString);
        RelationalStore Store(string name) => new(database, name);
        var accounts = new Accounts(Store("Accounts"));
        var board = new Leaderboard(Store("Leaderboard"));
        using var stats = new Stats(Store("Stats"));
        var hub = new GameHub(_ => { }, board, accounts, new CrewRecords(Store("CrewRecords")), stats);
        const string first = "CommitPilot", second = "RollbackPilot";
        accounts.Signup(first, "fixture-password");
        accounts.Signup(second, "fixture-password");
        using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        async Task Sql(string sql)
        {
            using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        using var one = new MultiplayerTimingTests.TestSocket();
        using var two = new MultiplayerTimingTests.TestSocket();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        var sessions = new[] { hub.HandleAsync(one, first), hub.HandleAsync(two, second) };
        async Task<System.Text.Json.JsonElement> Round()
        {
            one.Input(new Protocol.ReadyMsg { Ready = true });
            two.Input(new Protocol.ReadyMsg { Ready = true });
            return await one.Receive("roundResult", token);
        }
        try
        {
            one.Input(new Protocol.JoinMsg { Name = first, Version = Protocol.MultiplayerVersion });
            two.Input(new Protocol.JoinMsg { Name = second, Version = Protocol.MultiplayerVersion });
            await one.Receive("lobby", token, m => m.GetProperty("players").GetArrayLength() == 2);
            // Fail the final counter write after scores and accounts have been staged.
            await Sql("ALTER TABLE flappy_player_stats ADD CONSTRAINT test_round_failure CHECK (player <> 'RollbackPilot')");
            var failed = await Round();
            check(failed.TryGetProperty("saveWarning", out _) && board.Best(first, Leaderboard.ScoreMode.Multiplayer) == null
                && stats.GetUser(first) == null && stats.GetUser(second) == null
                && new Leaderboard(Store("Leaderboard")).Best(first, Leaderboard.ScoreMode.Multiplayer) == null,
                "a failed final counter write rolls back earlier scores and counters and delivers a terminal result");
            await Sql("ALTER TABLE flappy_player_stats DROP CONSTRAINT test_round_failure");
            var next = await Round();
            check(!next.TryGetProperty("saveWarning", out _) && stats.GetUser(first)?.Rounds == 1
                && stats.GetUser(second)?.Rounds == 1 && board.Best(first, Leaderboard.ScoreMode.Multiplayer) != null,
                "the same room plays again and commits each player's next result exactly once");
        }
        finally
        {
            one.Dispose();
            two.Dispose();
            await Task.WhenAll(sessions).WaitAsync(token);
            await Sql("ALTER TABLE flappy_player_stats DROP CONSTRAINT IF EXISTS test_round_failure");
        }
    }

    private sealed class ImportDirectory : IDisposable
    {
        private readonly string _path = Directory.CreateTempSubdirectory("flappy-import-").FullName;
        private readonly string? _previous = Environment.GetEnvironmentVariable("FLAPPY_IMPORT_DIR");

        public string DirectoryPath => _path;
        public ImportDirectory() => Environment.SetEnvironmentVariable("FLAPPY_IMPORT_DIR", _path);
        public void Write(string file, string json) => File.WriteAllText(Path.Combine(_path, file), json);

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("FLAPPY_IMPORT_DIR", _previous);
            Directory.Delete(_path, recursive: true);
        }
    }
}
