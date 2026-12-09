using FlappyCore;
using FlappyServer;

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
            check(ratings.Games("Matt") == 2, "PostgreSQL imports competitive ratings");
            ratings.ApplyRound("Matt", [(Glicko2State.Fresh, 1)]);

            var settings = new Settings(storage.Open("Settings", "settings.json"));
            check(settings.Get("Matt") is { Music: 40, Fps: true, FlapSounds: false, OtherFlapSounds: false },
                "PostgreSQL imports the old flap preference for both sound controls");
            settings.Set("Matt", new Settings.Profile { Music = 40, FlapSounds = false, OtherFlapSounds = true });
        }

        using (var storage = new PostgresStorage(connectionString))
        {
            var accounts = new Accounts(storage.Open("Accounts", "accounts.json"));
            check(accounts.ResolveSession(token) == "TestFlyer", "PostgreSQL reloads session hashes after restart");
            check(new Chat(storage.Open("Chat", "chat.json")).History().Count == 0, "PostgreSQL does not reimport cleared chat");
            check(new CrewRecords(storage.Open("CrewRecords", "endurance.json")).Top(1).Single().Score == 5,
                "PostgreSQL reloads crew members and scores");
            using var stats = new Stats(storage.Open("Stats", "flaps.json"));
            check(stats.Flaps == 25 && stats.GetUser("Matt")?.Flaps == 14, "PostgreSQL reloads flushed counters");
            check(new GameplaySettings(storage.Open("Gameplay", "gameplay.json")).ForMode("race").StartSpeed == 240,
                "PostgreSQL reloads tuning changes");
            check(new Leaderboard(storage.Open("Leaderboard", "leaderboard.json")).Best("Matt", Leaderboard.ScoreMode.Multiplayer)?.Score == 8,
                "PostgreSQL reloads scores by mode");
            check(new Ratings(storage.Open("Ratings", "ratings.json")).Games("Matt") == 3,
                "PostgreSQL reloads Competitive round results");
            check(new Settings(storage.Open("Settings", "settings.json")).Get("Matt") is { Music: 40, FlapSounds: false, OtherFlapSounds: true },
                "PostgreSQL reloads settings");
        }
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
