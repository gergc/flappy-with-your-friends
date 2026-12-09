using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using System.Text.Json;

namespace FlappyServer;

public sealed class Changelog
{
    public sealed record Draft(string? Title, string? Body, string? OriginalTitle = null, string? OriginalBody = null);
    public sealed record Entry(long Id, string Title, string Body, DateTime PublishedUtc);
    private sealed record Snapshot(long LastIssuedId, Entry[] Entries);

    private readonly SnapshotStore _store;
    private readonly object _gate = new();
    private Entry[] _entries;
    private long _lastIssuedId;

    public Changelog() : this(new MemorySnapshot()) { }

    internal Changelog(SnapshotStore store)
    {
        _store = store;
        IEnumerable<Entry> entries = [];
        if (store is RelationalStore rows)
        {
            entries = rows.Query(rows.Changelog.Load).Select(r => new Entry(r.Id, r.Title, r.Body, r.PublishedUtc));
            _lastIssuedId = rows.Query(db => db.FlappyStoreStates.Find("Changelog")?.LastChangelogId ?? 0);
        }
        else if (store.Read() is { } snapshot)
        {
            if (snapshot.TrimStart().StartsWith('[')) entries = JsonSerializer.Deserialize<Entry[]>(snapshot) ?? [];
            else if (JsonSerializer.Deserialize<Snapshot>(snapshot) is { } state)
                (_lastIssuedId, entries) = (state.LastIssuedId, state.Entries);
        }
        _entries = entries.OrderByDescending(e => e.Id).ToArray();
        _lastIssuedId = Math.Max(_lastIssuedId, LatestId);
        store.CompleteImport(() => JsonSerializer.Serialize(_entries));
    }

    public IReadOnlyList<Entry> Entries => Volatile.Read(ref _entries);
    public long LatestId => Entries.FirstOrDefault()?.Id ?? 0;

    public Entry Publish(string title, string body)
    {
        lock (_gate)
        {
            var entry = new Entry(checked(_lastIssuedId + 1), title, body, DateTime.UtcNow);
            Entry[] next = [entry, .. _entries];
            Save(entry, next);
            _lastIssuedId = entry.Id;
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
        else _store.Write(JsonSerializer.Serialize(new Snapshot(Math.Max(_lastIssuedId, entry.Id), next)));
        Volatile.Write(ref _entries, next);
    }

    public bool Delete(long id)
    {
        lock (_gate)
        {
            var next = _entries.Where(entry => entry.Id != id).ToArray();
            if (next.Length == _entries.Length) return false;
            if (_store is RelationalStore rows)
            {
                rows.Save(db =>
                {
                    // Read markers outlive deleted entries, including across restarts.
                    if (id == _lastIssuedId) rows.StoreState(db).LastChangelogId = id;
                    return rows.Changelog.StageChanges(db, [], [id]);
                });
            }
            else _store.Write(JsonSerializer.Serialize(new Snapshot(_lastIssuedId, next)));
            Volatile.Write(ref _entries, next);
            return true;
        }
    }
}
