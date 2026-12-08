using System.Security.Cryptography;
using System.Text.Json;

namespace FlappyServer;

/// <summary>Persistent Endurance records, keyed by the crew that started a run.</summary>
public sealed class CrewRecords
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly Dictionary<string, int> _scores = new();

    public CrewRecords(string? path = null)
    {
        _path = Path.GetFullPath(path ?? Environment.GetEnvironmentVariable("ENDURANCE_RECORDS_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "endurance.json"));
        try
        {
            if (File.Exists(_path))
                _scores = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(_path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Console.Error.WriteLine($"Unable to load Endurance crew records: {ex.Message}");
        }
    }

    public static string Key(IEnumerable<(string? Account, string Name)> crew)
    {
        // Join order does not matter. Guests using the same display name as
        // a signed-in player never share that player's crew records.
        var roster = crew.Select(member => (member.Account is null ? "guest:" : "account:")
                + (member.Account ?? member.Name).Trim().ToUpperInvariant())
            .OrderBy(identity => identity, StringComparer.Ordinal).ToArray();
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(roster)));
    }

    public int Best(string key)
    {
        lock (_gate) return Math.Max(0, _scores.GetValueOrDefault(key));
    }

    public void Submit(string key, int score)
    {
        lock (_gate)
        {
            if (score <= Math.Max(0, _scores.GetValueOrDefault(key))) return;
            _scores[key] = score;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temporary = _path + ".tmp";
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(_scores));
                File.Move(temporary, _path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Unable to save Endurance crew records: {ex.Message}");
            }
        }
    }
}
