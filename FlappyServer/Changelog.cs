using System.Text.Json;

namespace FlappyServer;

public sealed class Changelog
{
    public sealed record Draft(string? Title, string? Body);
    public sealed record Entry(long Id, string Title, string Body, DateTime PublishedUtc);

    private readonly SnapshotStore _store;
    private readonly object _gate = new();
    private Entry[] _entries;

    public Changelog() : this(new MemorySnapshot()) { }

    internal Changelog(SnapshotStore store)
    {
        _store = store;
        _entries = store.Read() is { } snapshot
            ? (JsonSerializer.Deserialize<Entry[]>(snapshot) ?? []).OrderByDescending(e => e.Id).ToArray()
            : [];
        store.CompleteImport(() => JsonSerializer.Serialize(_entries));
    }

    public IReadOnlyList<Entry> Entries => Volatile.Read(ref _entries);
    public long LatestId => Entries.FirstOrDefault()?.Id ?? 0;

    public Entry Publish(string title, string body)
    {
        lock (_gate)
        {
            var entry = new Entry(LatestId + 1, title, body, DateTime.UtcNow);
            Entry[] next = [entry, .. _entries];
            _store.Write(JsonSerializer.Serialize(next));
            Volatile.Write(ref _entries, next);
            return entry;
        }
    }
}
