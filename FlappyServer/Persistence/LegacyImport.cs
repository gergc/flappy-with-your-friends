using System.Text.Json;
using System.Security.Cryptography;

namespace FlappyServer.Persistence;

internal static class LegacyImport
{
    private static readonly string[] Files = ["accounts.json","settings.json","chat.json","changelog.json",
        "endurance.json","gameplay.json","ratings.json","leaderboard.json","flaps.json"];

    private static readonly Dictionary<string, string> Tables = new()
    {
        ["accounts.json"] = "flappy_accounts",
        ["settings.json"] = "flappy_settings",
        ["chat.json"] = "flappy_chat",
        ["changelog.json"] = "flappy_changelog",
        ["endurance.json"] = "flappy_crews",
        ["gameplay.json"] = "flappy_gameplay",
        ["ratings.json"] = "flappy_ratings",
        ["leaderboard.json"] = "flappy_scores"
    };

    private static string Receipt(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Expected a regular legacy file: " + Path.GetFileName(path));
        using var stream = File.OpenRead(path);
        return "LegacyImport:" + Path.GetFileName(path) + ":" + Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static void Run(string connectionString, string directory, bool cleanup = false)
    {
        var source = Path.GetFullPath(directory);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException(source);
        var files = Files.Where(name => File.Exists(Path.Combine(source, name))).ToArray();
        if (files.Length == 0 && cleanup) return;
        if (files.Length == 0) throw new InvalidOperationException("No recognized legacy files.");
        var receipts = files.ToDictionary(name => name, name => Receipt(Path.Combine(source, name)));
        var checks = new List<(string Sql, long Expected, bool Minimum)>();
        foreach (var name in files)
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(source, name)));
            var expected = name is "accounts.json" or "chat.json" or "changelog.json" or "ratings.json" or "leaderboard.json"
                ? JsonValueKind.Array : JsonValueKind.Object;
            if (json.RootElement.ValueKind != expected) throw new InvalidDataException("Unexpected format in " + name);
            var value = json.RootElement;
            if (Tables.TryGetValue(name, out var table))
                checks.Add(("SELECT count(*) FROM " + table, expected == JsonValueKind.Array ? value.GetArrayLength() :
                    value.EnumerateObject().Count(), name == "gameplay.json"));
            if (name == "accounts.json")
                checks.Add(("SELECT count(*) FROM flappy_sessions", value.EnumerateArray().Sum(a =>
                    a.TryGetProperty("Sessions", out var sessions) && sessions.ValueKind == JsonValueKind.Array ? sessions.GetArrayLength() : 0), false));
            if (name == "flaps.json")
            {
                checks.Add(("SELECT coalesce(max(flaps),0) FROM flappy_stats", value.TryGetProperty("flaps", out var total) ? total.GetInt64() : 0, false));
                checks.Add(("SELECT count(*) FROM flappy_player_stats", value.TryGetProperty("users", out var users) ? users.EnumerateObject().Count() : 0, false));
            }
        }
        DatabaseMigration.Run(connectionString, null);
        using var storage = new LegacyDatabase(connectionString, source);
        if (cleanup || receipts.Values.All(storage.HasReceipt))
        {
            if (!receipts.Values.All(storage.HasReceipt)) throw new InvalidDataException("Source differs from the verified import.");
            if (cleanup)
                foreach (var (name, receipt) in receipts)
                {
                    var path = Path.Combine(source, name);
                    if (Receipt(path) != receipt) throw new InvalidDataException("Legacy source changed: " + name);
                    File.Delete(path);
                }
            return;
        }
        storage.BeginImport();
        _ = new Accounts(storage.Open("Accounts", "accounts.json"));
        _ = new Settings(storage.Open("Settings", "settings.json"));
        _ = new Chat(storage.Open("Chat", "chat.json"));
        _ = new Changelog(storage.Open("Changelog", "changelog.json"));
        _ = new CrewRecords(storage.Open("CrewRecords", "endurance.json"));
        _ = new GameplaySettings(storage.Open("Gameplay", "gameplay.json"));
        _ = new Ratings(storage.Open("Ratings", "ratings.json"));
        _ = new Leaderboard(storage.Open("Leaderboard", "leaderboard.json"));
        using (var stats = new Stats(storage.Open("Stats", "flaps.json"))) { }
        foreach (var (sql, expected, minimum) in checks) storage.ValidateCount(sql, expected, minimum);
        foreach (var (name, receipt) in receipts)
        {
            if (Receipt(Path.Combine(source, name)) != receipt) throw new InvalidDataException("Legacy source changed during import.");
            storage.RecordReceipt(receipt);
        }
        storage.CommitImport();
        Console.WriteLine($"Imported {files.Length} legacy files in one transaction.");
    }
}
