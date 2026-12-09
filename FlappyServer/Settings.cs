using System.Text.Json;

namespace FlappyServer;

/// <summary>
/// Per-account client settings (music/sfx volume, FPS counter, live scores,
/// local and remote flap sounds, master mute). The client also keeps a localStorage copy for
/// guests and offline play, but the server copy is the source of truth for
/// signed-in accounts so settings follow the account to any browser — the
/// localStorage copy only ever survived on one machine. Persisted as a small
/// JSON file with the same rules as Chat/Leaderboard: never throws (a settings
/// problem must not take the game down), atomic tmp+move writes, and an
/// env-var override (SETTINGS_FILE) for tests and Docker volumes.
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

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, Profile> _byName = new(StringComparer.OrdinalIgnoreCase);

    public Settings(string? path = null)
    {
        _path = path
            ?? Environment.GetEnvironmentVariable("SETTINGS_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "settings.json");
        Load();
    }

    /// <summary>The account's settings; an account that never saved anything
    /// gets fresh defaults (not stored — the file only holds real changes).</summary>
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
            if (!File.Exists(_path)) return;
            var map = JsonSerializer.Deserialize<Dictionary<string, Profile>>(File.ReadAllText(_path));
            if (map is null) return;
            foreach (var (name, profile) in map)
            {
                if (string.IsNullOrWhiteSpace(name) || profile is null) continue;
                _byName[name] = profile.Clamped();
            }
        }
        catch { /* corrupt or unreadable file: start fresh rather than crash */ }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(_byName);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* best effort — never crash the server over settings */ }
    }
}
