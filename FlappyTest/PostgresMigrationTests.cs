using FlappyCore;
using FlappyServer;
using Npgsql;

internal static class PostgresMigrationTests
{
    public static void Run(string connectionString, Action<bool, string> check)
    {
        using var directory = new ImportDirectory();
        directory.Write("accounts.json", """[{"Name":"Matt","PasswordHash":"legacy-hash","Xp":12}]""");
        directory.Write("chat.json", """[{"Id":"f19e8a55-6e00-42a2-a673-22d5fced3714","Name":"Matt","Text":"legacy chat"}]""");
        directory.Write("endurance.json", """{"crew":4}""");
        directory.Write("flaps.json", """{"flaps":23,"users":{"Matt":{"flaps":12,"rounds":3}}}""");
        directory.Write("gameplay.json", """{"race":{"startSpeed":230}}""");
        directory.Write("leaderboard.json", """[{"Name":"Matt","Score":7}]""");
        directory.Write("ratings.json", """[{"Name":"Matt","Rating":1600,"Games":2}]""");
        directory.Write("settings.json", """{"Matt":{"Music":40,"FlapSounds":false}}""");

        string token;
        string bannedToken;
        var completedId = Guid.NewGuid();
        var forfeitedId = Guid.NewGuid();
        const BirdAccessory accessories = BirdAccessory.DetroitCap | BirdAccessory.Bacon | BirdAccessory.Coffee;
        double mattRating;
        double flyerRating;
        using (var storage = new PostgresStorage(connectionString))
        {
            try
            {
                using var duplicate = new PostgresStorage(connectionString);
                check(false, "PostgreSQL rejects a second writer");
            }
            catch (InvalidOperationException ex) when (ex.Message.StartsWith("Another Flappy server"))
            {
                check(true, "PostgreSQL rejects a second writer");
            }

            var accounts = new Accounts(storage.Open("Accounts", "accounts.json"));
            check(accounts.GetProfile("matt") is { Admin: true, Xp: 12 }, "PostgreSQL imports legacy account data");
            var signup = accounts.Signup("TestFlyer", "test-secret");
            check(signup.Error is null, "PostgreSQL saves new accounts");
            token = signup.Token;
            var banned = accounts.Signup("ModeratedFlyer", "fixture-password");
            bannedToken = banned.Token;
            check(banned.Error is null && accounts.SetBan("ModeratedFlyer", true, "Matt").Ok,
                "PostgreSQL saves an account ban");
            check(accounts.UpdateUser("Matt", false, accessories)?.Accessories == accessories,
                "PostgreSQL accepts bacon and coffee alongside an existing accessory");

            var chat = new Chat(storage.Open("Chat", "chat.json"));
            check(chat.History().Single() is { Id: > 0, Text: "legacy chat" }, "PostgreSQL assigns numeric IDs to legacy chat");
            chat.Clear();

            var crews = new CrewRecords(storage.Open("CrewRecords", "endurance.json"));
            check(crews.Best("crew") == 4, "PostgreSQL imports score-only crew records");
            crews.Submit("crew", 5, ["Matt", "TestFlyer"]);

            using var stats = new Stats(storage.Open("Stats", "flaps.json"));
            check(stats.Flaps == 23 && stats.GetUser("Matt")?.Rounds == 3, "PostgreSQL imports global and player statistics");
            stats.RecordFlaps("Matt", 2);
            stats.Flush();

            var gameplay = new GameplaySettings(storage.Open("Gameplay", "gameplay.json"));
            check(gameplay.ForMode("race").StartSpeed == 230, "PostgreSQL imports gameplay tuning");
            gameplay.Save("race", gameplay.ForMode("race") with { StartSpeed = 240 });

            var leaderboard = new Leaderboard(storage.Open("Leaderboard", "leaderboard.json"));
            check(leaderboard.Best("Matt", Leaderboard.ScoreMode.Legacy)?.Score == 7, "PostgreSQL imports untagged scores");
            leaderboard.Submit("Matt", 8, Leaderboard.ScoreMode.Multiplayer);

            var ratings = new Ratings(storage.Open("Ratings", "ratings.json"));
            check(ratings.Games("Matt") == 2 && ratings.Get("Matt").Rating == 1600,
                "PostgreSQL imports existing competitive ratings before the first duel");
            var completed = ratings.ApplyDuel(completedId, "Matt", "TestFlyer", Ratings.DuelOutcome.PlayerOneWin);
            var forfeited = ratings.ApplyDuel(forfeitedId, "Matt", "TestFlyer", Ratings.DuelOutcome.PlayerOneForfeit);
            check(completed.HasValue && forfeited.HasValue && completed.Value.One.After.Rating > 1600
                && forfeited.Value.One.After.Rating < completed.Value.One.After.Rating,
                "PostgreSQL finalizes completed and forfeited ranked duels");
            mattRating = ratings.Get("Matt").Rating;
            flyerRating = ratings.Get("TestFlyer").Rating;

            var settings = new Settings(storage.Open("Settings", "settings.json"));
            check(settings.Get("Matt") is { Music: 40, Fps: true, FlapSounds: false, OtherFlapSounds: false },
                "PostgreSQL imports the old flap preference for both sound controls");
            settings.Set("Matt", new Settings.Profile { Music = 40, FlapSounds = false, OtherFlapSounds = true });
            settings.SetRankedHistoryPrivacy("Matt", true);
            var changelog = new Changelog(storage.Open("Changelog", "changelog.json"));
            var published = changelog.Publish("Fixture update", "Migration rehearsal");
            settings.MarkChangelogRead("Matt", published.Id);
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

        using (var storage = new PostgresStorage(connectionString))
        {
            var accounts = new Accounts(storage.Open("Accounts", "accounts.json"));
            check(accounts.ResolveSession(token) == "TestFlyer", "PostgreSQL reloads session hashes after restart");
            check(accounts.GetProfile("ModeratedFlyer") is { Banned: true }
                && accounts.ResolveSession(bannedToken) is null
                && accounts.Login("ModeratedFlyer", "fixture-password").Error == "This account has been banned.",
                "PostgreSQL keeps bans and session restrictions after restart");
            check(accounts.GetProfile("Matt") is
                { Admin: true, Accessories: accessories },
                "PostgreSQL reloads both new accessories and preserves admin status");
            check(new Chat(storage.Open("Chat", "chat.json")).History().Count == 0, "PostgreSQL does not reimport cleared chat");
            check(new CrewRecords(storage.Open("CrewRecords", "endurance.json")).Top(1).Single().Score == 5,
                "PostgreSQL reloads crew members and scores");
            using var stats = new Stats(storage.Open("Stats", "flaps.json"));
            check(stats.Flaps == 25 && stats.GetUser("Matt")?.Flaps == 14, "PostgreSQL reloads flushed counters");
            check(new GameplaySettings(storage.Open("Gameplay", "gameplay.json")).ForMode("race").StartSpeed == 240,
                "PostgreSQL reloads tuning changes");
            check(new Leaderboard(storage.Open("Leaderboard", "leaderboard.json")).Best("Matt", Leaderboard.ScoreMode.Multiplayer)?.Score == 8,
                "PostgreSQL reloads scores by mode");
            var ratings = new Ratings(storage.Open("Ratings", "ratings.json"));
            var duplicate = ratings.ApplyDuel(forfeitedId, "Matt", "TestFlyer", Ratings.DuelOutcome.PlayerTwoForfeit);
            check(duplicate is null && ratings.Games("Matt") == 4 && ratings.Games("TestFlyer") == 2
                && ratings.Get("Matt").Rating == mattRating && ratings.Get("TestFlyer").Rating == flyerRating,
                "PostgreSQL rejects duplicate finalization after restart and reloads both ratings");
            var settings = new Settings(storage.Open("Settings", "settings.json"));
            check(settings.Get("Matt") is
                { Music: 40, FlapSounds: false, OtherFlapSounds: true, HideRankedHistory: true, ChangelogReadId: 1 },
                "PostgreSQL reloads settings including ranked history privacy and the changelog read marker");
            check(settings.Get("LegacyWriter") is { Music: 40, ChangelogReadId: 0 },
                "PostgreSQL loads settings saved by the previous image with the default changelog read marker");
            check(new Changelog(storage.Open("Changelog", "changelog.json")).Entries.Single() is
                { Id: 1, Title: "Fixture update" }, "PostgreSQL reloads changelog entries after restart");
            var history = ratings.History("Matt", 1);
            check(history.Matches.Count == 2
                && history.Matches.Any(match => match is { Result: "Loss", Forfeit: true })
                && history.Matches.Any(match => match is { Result: "Win", Forfeit: false })
                && ratings.HeadToHead("Matt", "TestFlyer") == new Protocol.HeadToHead(1, 1),
                "PostgreSQL reads stored ranked matches and head-to-head after restart");
        }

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

    private sealed class ImportDirectory : IDisposable
    {
        private readonly string _path = Directory.CreateTempSubdirectory("flappy-import-").FullName;
        private readonly string? _previous = Environment.GetEnvironmentVariable("FLAPPY_IMPORT_DIR");

        public ImportDirectory() => Environment.SetEnvironmentVariable("FLAPPY_IMPORT_DIR", _path);
        public void Write(string file, string json) => File.WriteAllText(Path.Combine(_path, file), json);

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("FLAPPY_IMPORT_DIR", _previous);
            Directory.Delete(_path, recursive: true);
        }
    }
}
