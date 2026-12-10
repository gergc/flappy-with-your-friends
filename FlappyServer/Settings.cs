using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace FlappyServer;

/// <summary>
/// PostgreSQL stores signed-in players' settings, including separate controls
/// for their own flap sounds and other players' flap sounds.
/// </summary>
public class Settings
{
    public const int MaxVolume = 100;

    /// <summary>One account's settings. The defaults match the client's
    /// out-of-the-box state, so an account that never saved anything reads
    /// back exactly what a fresh browser starts with.</summary>
    public sealed class Profile
    {
        public int Music { get; set; } = MaxVolume;
        public int Sfx { get; set; } = MaxVolume;
        public bool Fps { get; set; } = true;
        public bool LiveScores { get; set; } = true;
        public bool FlapSounds { get; set; } = true;
        private bool? _otherFlapSounds;
        public bool OtherFlapSounds
        {
            get => _otherFlapSounds ?? FlapSounds;
            set => _otherFlapSounds = value;
        }
        public bool Muted { get; set; }
        public bool HideRankedHistory { get; set; }
        public long ChangelogReadId { get; set; }

        internal void PreserveOtherFlapSounds(Profile previous) => _otherFlapSounds ??= previous._otherFlapSounds;

        /// <summary>Keep stored volumes inside the 0-100 the sliders allow.</summary>
        public Profile Clamped()
        {
            Music = Math.Clamp(Music, 0, MaxVolume);
            Sfx = Math.Clamp(Sfx, 0, MaxVolume);
            return this;
        }
    }

    private readonly SnapshotStore _store;
    private readonly object _lock = new();
    private readonly Dictionary<string, Profile> _byName = new(StringComparer.OrdinalIgnoreCase);

    public Settings() : this(new MemorySnapshot()) { }

    internal Settings(SnapshotStore store)
    {
        _store = store;
        Load();
        _store.CompleteImport(() => JsonSerializer.Serialize(_byName));
    }

    /// <summary>The account's settings; an account that never saved anything
    /// gets fresh defaults.</summary>
    public Profile Get(string name)
    {
        if (_store is RelationalStore rows)
            return rows.Query(db => Find(db, name) is { } row ? FromRow(row) : new Profile());
        lock (_lock)
            return _byName.TryGetValue(name, out var p) ? Clone(p) : new Profile();
    }

    /// <summary>Store (overwrite) one account's settings, clamped to the
    /// slider range. Returns what was stored so the caller can echo it back.</summary>
    public Profile Set(string name, Profile? profile)
    {
        var saved = (profile ?? new Profile()).Clamped();
        lock (_lock)
        {
            var previous = Get(name);
            saved.PreserveOtherFlapSounds(previous);
            saved.HideRankedHistory = previous.HideRankedHistory;
            saved.ChangelogReadId = previous.ChangelogReadId;
            WriteProfile(name, saved);
        }
        return saved;
    }

    /// <summary>Move one account's settings to a new name (admin rename).
    /// A profile already stored under the new name wins — settings are
    /// per-account, and the rename target is a fresh identity.</summary>
    internal void Rename(string oldName, string newName)
    {
        if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)) return;
        lock (_lock)
        {
            if (_store is RelationalStore rows)
            {
                rows.Save(db =>
                {
                    if (Find(db, oldName) is { } old)
                    {
                        if (Find(db, newName) == null) db.Add(ToRow(newName, FromRow(old)));
                        db.Remove(old);
                    }
                    return () => { };
                });
                return;
            }
            if (!_byName.TryGetValue(oldName, out var profile)) return;
            var next = new Dictionary<string, Profile>(_byName, StringComparer.OrdinalIgnoreCase);
            next.Remove(oldName);
            next.TryAdd(newName, profile);
            _store.Write(JsonSerializer.Serialize(next));
            _byName.Remove(oldName);
            _byName.TryAdd(newName, profile);
        }
    }

    internal void SetRankedHistoryPrivacy(string name, bool hidden)
    {
        lock (_lock)
        {
            var updated = Get(name);
            updated.HideRankedHistory = hidden;
            WriteProfile(name, updated);
        }
    }

    internal void MarkChangelogRead(string name, long id)
    {
        lock (_lock)
        {
            var updated = Get(name);
            if (updated.ChangelogReadId >= id) return;
            updated.ChangelogReadId = id;
            WriteProfile(name, updated);
        }
    }

    private void WriteProfile(string name, Profile updated)
    {
        if (_store is RelationalStore rows)
        {
            rows.Save(db =>
            {
                var row = Find(db, name);
                if (row == null) db.Add(ToRow(name, updated));
                else db.Entry(row).CurrentValues.SetValues(ToRow(row.Player, updated));
                return () => { };
            });
            return;
        }
        var next = new Dictionary<string, Profile>(_byName, StringComparer.OrdinalIgnoreCase) { [name] = updated };
        _store.Write(JsonSerializer.Serialize(next));
        _byName[name] = updated;
    }

    private static Profile Clone(Profile p) => new()
    {
        Music = p.Music,
        Sfx = p.Sfx,
        Fps = p.Fps,
        LiveScores = p.LiveScores,
        FlapSounds = p.FlapSounds,
        OtherFlapSounds = p.OtherFlapSounds,
        Muted = p.Muted,
        HideRankedHistory = p.HideRankedHistory,
        ChangelogReadId = p.ChangelogReadId,
    };

    private static FlappySetting? Find(FlappyDbContext db, string name) =>
        db.FlappySettings.FirstOrDefault(row => row.Player.ToLower() == name.ToLower());

    private static FlappySetting ToRow(string name, Profile p) => new()
    {
        Player = name, Music = p.Music, Sfx = p.Sfx, Fps = p.Fps, LiveScores = p.LiveScores,
        Muted = p.Muted, FlapSounds = p.FlapSounds, OtherFlapSounds = p.OtherFlapSounds,
        HideRankedHistory = p.HideRankedHistory, ChangelogReadId = p.ChangelogReadId
    };

    private static Profile FromRow(FlappySetting p) => new()
    {
        Music = p.Music, Sfx = p.Sfx, Fps = p.Fps, LiveScores = p.LiveScores,
        Muted = p.Muted, FlapSounds = p.FlapSounds, OtherFlapSounds = p.OtherFlapSounds,
        HideRankedHistory = p.HideRankedHistory, ChangelogReadId = p.ChangelogReadId ?? 0
    };

    internal object SyncRoot => _lock;
    internal void ReloadAfterRollback()
    {
        _byName.Clear();
        if (_store is RelationalStore store) store.ResetMarker();
        Load();
    }

    private void Load()
    {
        try
        {
            if (_store is RelationalStore) return;
            if (_store.Read() is not { } snapshot) return;
            var map = JsonSerializer.Deserialize<Dictionary<string, Profile>>(snapshot);
            if (map is null) return;
            foreach (var (name, profile) in map)
            {
                if (string.IsNullOrWhiteSpace(name) || profile is null) continue;
                _byName[name] = profile.Clamped();
            }
        }
        catch when (_store.IsFixture) { /* corrupt or unreadable fixture: start fresh rather than crash */ }
    }

}
