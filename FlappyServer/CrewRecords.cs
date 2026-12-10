using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using System.Security.Cryptography;
using System.Text.Json;

namespace FlappyServer;

/// <summary>Persistent Endurance records, keyed by the crew that started a run.</summary>
public sealed class CrewRecords
{
    public sealed record Entry(IReadOnlyList<string> Members, int Score)
    {
        internal string?[] Accounts { get; init; } = [];
    }

    // Longer than every legal display name, including legacy bare roster entries.
    private const string AccountPrefix = "verified-account:";
    internal static string EncodeMember(string name, bool signedIn) => signedIn ? AccountPrefix + name : name;

    private static Entry PublicEntry(StoredEntry entry)
    {
        var members = entry.Members!.Select(raw =>
        {
            bool verified = raw.StartsWith(AccountPrefix, StringComparison.Ordinal);
            return (Name: verified ? raw[AccountPrefix.Length..] : raw, Verified: verified);
        }).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        return new(members.Select(m => m.Name).ToArray(), entry.Score)
            { Accounts = members.Select(m => m.Verified ? m.Name : null).ToArray() };
    }
    private sealed record StoredEntry(int Score, string[]? Members, DateTime? WhenUtc);

    private readonly object _gate = new();
    private readonly SnapshotStore _store;
    private readonly Dictionary<string, StoredEntry> _scores = new();

    public CrewRecords() : this(new MemorySnapshot()) { }

    internal CrewRecords(SnapshotStore store)
    {
        _store = store;
        Load();
        _store.CompleteImport(() => JsonSerializer.Serialize(_scores));
    }

    private void Load()
    {
        try
        {
            if (_store is RelationalStore rows)
            {
                foreach (var r in rows.Query(rows.Crews.Load))
                    _scores.Add(r.Crew,new StoredEntry(r.Score,r.Members?.ToArray(),r.WhenUtc));
                return;
            }
            if (_store.Read() is not { } snapshot) return;
            using var json = JsonDocument.Parse(snapshot);
            if (json.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var property in json.RootElement.EnumerateObject())
            {
                // The first 2.0.2 deployment stored only a score per crew hash.
                var entry = property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out int score)
                    ? new StoredEntry(score, null, null)
                    : property.Value.ValueKind == JsonValueKind.Object ? property.Value.Deserialize<StoredEntry>() : null;
                if (entry is { Score: > 0 }) _scores[property.Name] = entry;
            }
        }
        catch (Exception ex) when (_store.IsFixture && ex is (IOException or UnauthorizedAccessException or JsonException))
        {
            ServerLog.Error($"Unable to load Endurance crew records: {ex.Message}");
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

    internal object SyncRoot => _gate;
    internal void ReloadAfterRollback()
    {
        _scores.Clear();
        if (_store is RelationalStore store) store.ResetMarker();
        Load();
    }

    public int Best(string key)
    {
        lock (_gate) return _scores.GetValueOrDefault(key)?.Score ?? 0;
    }

    public List<Entry> Top(int n)
    {
        lock (_gate)
        {
            return _scores.OrderByDescending(e => e.Value.Score)
                .ThenBy(e => e.Value.WhenUtc)
                .ThenBy(e => e.Key, StringComparer.Ordinal)
                .Where(e => e.Value.Members is { Length: > 0 })
                .Take(n)
                .Select(e => PublicEntry(e.Value))
                .ToList();
        }
    }

    internal void RenameMember(string oldName, string newName)
    {
        lock (_gate)
        {
            var old = EncodeMember(oldName, true);
            var affected = _scores.Where(pair => pair.Value.Members?.Contains(old, StringComparer.OrdinalIgnoreCase) == true).ToArray();
            if (affected.Length == 0) return;
            foreach (var (key, entry) in affected)
                _scores[key] = entry with { Members = entry.Members!.Select(m =>
                    string.Equals(m, old, StringComparison.OrdinalIgnoreCase) ? EncodeMember(newName, true) : m).ToArray() };
            try { Save(); }
            catch
            {
                foreach (var (key, entry) in affected) _scores[key] = entry;
                throw;
            }
        }
    }

    private void Save()
    {
        if (_store is RelationalStore rows)
            rows.Save(db => rows.Crews.Stage(db, _scores.Select(e => new FlappyCrew { Crew = e.Key, Score = e.Value.Score, Members = e.Value.Members?.ToList(), WhenUtc = e.Value.WhenUtc })));
        else _store.Write(JsonSerializer.Serialize(_scores));
    }

    public void Submit(string key, int score, IReadOnlyList<string> members)
    {
        lock (_gate)
        {
            var previous = _scores.GetValueOrDefault(key);
            var best = previous?.Score ?? 0;
            if (score <= best && (best == 0 || previous?.Members is { Length: > 0 })) return;
            _scores[key] = new StoredEntry(Math.Max(score, best),
                members.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
                score > best ? DateTime.UtcNow : previous?.WhenUtc);
            try
            {
                Save();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ServerLog.Error($"Unable to save Endurance crew records: {ex.Message}");
            }
        }
    }
}
