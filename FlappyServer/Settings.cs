using System.Text.Json;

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
            if (profile is not null && _byName.TryGetValue(name, out var previous))
                saved.PreserveOtherFlapSounds(previous);
            _byName[name] = saved;
            Save();
        }
        return saved;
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
    };

    private void Load()
    {
        try
        {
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

    private void Save()
    {
        try
        {
            _store.Write(JsonSerializer.Serialize(_byName));
        }
        catch { /* best effort — never crash the server over settings */ }
    }
}
