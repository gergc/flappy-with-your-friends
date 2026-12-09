using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using System.Text.Json;

namespace FlappyServer;

public sealed class Changelog
{
    public sealed record Draft(string? Title, string? Body, string? OriginalTitle = null, string? OriginalBody = null);
    public sealed record Entry(long Id, string Title, string Body, DateTime PublishedUtc);

    private readonly SnapshotStore _store;
    private readonly object _gate = new();
    private Entry[] _entries;

    public Changelog() : this(new MemorySnapshot()) { }

    internal Changelog(SnapshotStore store)
    {
        _store = store;
        _entries = store is RelationalStore rows
            ? rows.Query(rows.Changelog.Load).OrderByDescending(r => r.Id).Select(r => new Entry(r.Id,r.Title,r.Body,r.PublishedUtc)).ToArray()
            : store.Read() is { } snapshot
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
            Save(entry, next);
            return entry;
        }
    }

    public (Entry? Updated, bool Conflict) Edit(long id, string title, string body, Draft draft)
    {
        lock (_gate)
        {
            var index = Array.FindIndex(_entries, entry => entry.Id == id);
            if (index < 0) return (null, false);
            var current = _entries[index];
            if ((draft.OriginalTitle != null && draft.OriginalTitle != current.Title) ||
                (draft.OriginalBody != null && draft.OriginalBody != current.Body))
                return (null, true);

            var updated = current with { Title = title, Body = body };
            var next = (Entry[])_entries.Clone();
            next[index] = updated;
            Save(updated, next);
            return (updated, false);
        }
    }

    private void Save(Entry entry, Entry[] next)
    {
        if (_store is RelationalStore rows)
        {
            var record = new FlappyChangelog
            {
                Id = entry.Id, Title = entry.Title, Body = entry.Body, PublishedUtc = entry.PublishedUtc
            };
            rows.Save(db => rows.Changelog.StageChanges(db, [record], []));
        }
        else _store.Write(JsonSerializer.Serialize(next));
        Volatile.Write(ref _entries, next);
    }
}
