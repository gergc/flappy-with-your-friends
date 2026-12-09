using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FlappyCore;

namespace FlappyServer;

/// <summary>
/// Player accounts (username + password), persisted as a small JSON file so
/// they survive restarts and version updates (mount a volume in Docker — see
/// ACCOUNTS_FILE, mirroring LEADERBOARD_FILE / CHAT_FILE). Passwords are
/// stored as salted PBKDF2 hashes, never in plain text. A successful
/// sign-in opens a long-lived session token whose hash is stored with the
/// account, so a browser stays signed in across server restarts until the
/// player logs out. Never throws: an account problem must not take the game
/// down (failures surface as errors from the auth endpoints).
/// </summary>
public class Accounts
{
    public const int MaxNameLength = 16;
    public const int MaxPasswordLength = 128;
    public const int MaxSessionsPerAccount = 10;
    public const string CookieName = "fwyf-session";

    private const int Pbkdf2Iterations = 100_000;
    private const int Pbkdf2SaltBytes = 16;
    private const int Pbkdf2HashBytes = 32;

    public sealed class Account
    {
        public string Name { get; set; } = "";
        public string PasswordHash { get; set; } = "";
        public List<Session> Sessions { get; set; } = new();
        /// <summary>Lifetime XP; the level is derived from it (never stored).</summary>
        public long Xp { get; set; }
        /// <summary>Id of the equipped bird skin (see Skins.cs).</summary>
        public string Skin { get; set; } = Skins.DefaultId;
        public BirdAccessory Accessories { get; set; }
        /// <summary>
        /// Admins get the red force-start buttons and the Admin menu. Seeded
        /// for the default admins below (on load AND signup) and granted to
        /// more through the Admin menu; persisted with the account.
        /// </summary>
        public bool Admin { get; set; }
    }

    /// <summary>
    /// Accounts that are admins out of the box, matched case-insensitively on
    /// every load and signup — the owners keep their keys even if the flag is
    /// ever lost from accounts.json. More admins are added through the Admin
    /// menu (POST /api/admin/admins).
    /// </summary>
    public static readonly string[] DefaultAdmins = ["Matt", "Greg"];

    public sealed class Session
    {
        public string TokenHash { get; set; } = "";
        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>Outcome of a sign-in attempt: name + session token on success, error message on failure.</summary>
    public sealed record AuthResult(string? Name, string Token, string? Error);

    /// <summary>Level/skin snapshot for one account (what /api/auth/me serves).</summary>
    public sealed record Profile(string Name, int Level, long Xp, long XpIntoLevel, long XpForNextLevel,
        string Skin, bool Admin, BirdAccessory Accessories);
    public sealed record UserPage(IReadOnlyList<Profile> Users, int Page, int Pages, int Total);
    public sealed record LevelEntry(string Name, int Level, long Xp);

    /// <summary>Result of crediting one run's XP to an account.</summary>
    public sealed record XpAward(int Score, long XpGained, int LevelBefore, int LevelAfter, long Xp, long XpIntoLevel, long XpForNextLevel)
    {
        public bool LevelUp => LevelAfter > LevelBefore;
    }

    // ---- XP / level math ----
    // Levels run 0..999. Advancing from level L costs XpToNext(L) XP, so the
    // climb gets steadily longer. A run's XP grows superlinearly with the
    // score, so longer runs are worth distinctly more than several short ones.
    public const int MaxLevel = 999;
    public const long MaxEditableXp = 9_007_199_254_740_991; // Largest integer the browser can edit exactly.

    /// <summary>XP needed to go from `level` to `level + 1`.</summary>
    public static long XpToNext(int level) => 100 + 50L * Math.Clamp(level, 0, MaxLevel);

    /// <summary>Total XP required to reach `level` (level 0 = 0 XP).</summary>
    public static long XpForLevel(int level)
    {
        level = Math.Clamp(level, 0, MaxLevel);
        return 100L * level + 25L * level * (level - 1);
    }

    /// <summary>XP earned for one run of `score` pipes: score plus a quadratic bonus.</summary>
    public static long XpForRun(int score)
    {
        score = Math.Clamp(score, 0, Leaderboard.MaxScore);
        return score + (long)Math.Floor(score * (double)score / 20.0);
    }

    /// <summary>Highest level whose XP threshold the total has passed, capped at MaxLevel.</summary>
    public static int LevelForXp(long xp)
    {
        if (xp <= 0) return 0;
        int level = 0;
        while (level < MaxLevel && xp >= XpForLevel(level + 1)) level++;
        return level;
    }

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, Account> _accounts = new(StringComparer.OrdinalIgnoreCase);

    public Accounts(string? path = null)
    {
        _path = path
            ?? Environment.GetEnvironmentVariable("ACCOUNTS_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "accounts.json");
        Load();
    }

    /// <summary>Create an account and open its first session.</summary>
    public AuthResult Signup(string? name, string? password)
    {
        name = CleanName(name);
        password ??= "";
        if (name.Length == 0) return new AuthResult(null, "", "Pick a username.");
        if (ProfanityFilter.IsProfaneUsername(name))
            return new AuthResult(null, "", "Choose a username without profanity.");
        if (password.Length == 0) return new AuthResult(null, "", "Pick a password.");
        if (password.Length > MaxPasswordLength) password = password[..MaxPasswordLength];

        lock (_lock)
        {
            if (_accounts.ContainsKey(name))
                return new AuthResult(null, "", "That username is taken.");
            var acc = new Account { Name = name, PasswordHash = HashPassword(password), Admin = IsDefaultAdmin(name) };
            var token = NewToken();
            acc.Sessions.Add(new Session { TokenHash = HashToken(token), CreatedUtc = DateTime.UtcNow });
            _accounts[name] = acc;
            Save();
            return new AuthResult(acc.Name, token, null);
        }
    }

    /// <summary>Verify credentials and open a new session.</summary>
    public AuthResult Login(string? name, string? password)
    {
        name = CleanName(name);
        password ??= "";
        if (name.Length == 0 || password.Length == 0)
            return new AuthResult(null, "", "Enter your username and password.");

        lock (_lock)
        {
            if (!_accounts.TryGetValue(name, out var acc) || !VerifyPassword(password, acc.PasswordHash))
                return new AuthResult(null, "", "Wrong username or password.");
            var token = NewToken();
            acc.Sessions.Add(new Session { TokenHash = HashToken(token), CreatedUtc = DateTime.UtcNow });
            TrimSessions(acc);
            Save();
            return new AuthResult(acc.Name, token, null);
        }
    }

    /// <summary>Map a session token (cookie) to its account name; null when unknown.</summary>
    public string? ResolveSession(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var hash = HashToken(token);
        lock (_lock)
        {
            foreach (var acc in _accounts.Values)
                if (acc.Sessions.Any(s => s.TokenHash == hash)) return acc.Name;
        }
        return null;
    }

    /// <summary>Close the session a token belongs to (log out).</summary>
    public void Logout(string? token)
    {
        if (string.IsNullOrEmpty(token)) return;
        var hash = HashToken(token);
        lock (_lock)
        {
            foreach (var acc in _accounts.Values)
            {
                if (acc.Sessions.RemoveAll(s => s.TokenHash == hash) > 0)
                {
                    Save();
                    return;
                }
            }
        }
    }

    public int Count { get { lock (_lock) return _accounts.Count; } }

    public List<LevelEntry> TopLevels(int n)
    {
        lock (_lock)
        {
            return _accounts.Values.OrderByDescending(account => account.Xp)
                .ThenBy(account => account.Name, StringComparer.OrdinalIgnoreCase)
                .Take(n)
                .Select(account => new LevelEntry(account.Name, LevelForXp(account.Xp), account.Xp))
                .ToList();
        }
    }

    /// <summary>Level/skin snapshot for an account, or null when no such account.</summary>
    public Profile? GetProfile(string? name)
    {
        name = CleanName(name);
        if (name.Length == 0) return null;
        lock (_lock)
        {
            if (!_accounts.TryGetValue(name, out var acc)) return null;
            return MakeProfile(acc);
        }
    }

    /// <summary>True when `name` belongs to a registered account
    /// (case-insensitive) — the leaderboard uses this to show users only.</summary>
    public bool IsRegistered(string? name)
    {
        name = CleanName(name);
        if (name.Length == 0) return false;
        lock (_lock) return _accounts.ContainsKey(name);
    }

    // ---- admins ----

    private static bool IsDefaultAdmin(string name) =>
        DefaultAdmins.Any(d => string.Equals(name, d, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the account exists and carries the admin flag.</summary>
    public bool IsAdmin(string? name)
    {
        name = CleanName(name);
        if (name.Length == 0) return false;
        lock (_lock) return _accounts.TryGetValue(name, out var acc) && acc.Admin;
    }

    /// <summary>Every admin's account name, alphabetical (for the Admin menu).</summary>
    public List<string> AdminNames()
    {
        lock (_lock)
        {
            return _accounts.Values.Where(a => a.Admin)
                .Select(a => a.Name)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public UserPage FindUsers(string? query, int page)
    {
        const int pageSize = 10;
        query = CleanName(query);
        lock (_lock)
        {
            var matching = _accounts.Values
                .Where(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            int pages = Math.Max(1, (matching.Length + pageSize - 1) / pageSize);
            page = Math.Clamp(page, 1, pages);
            return new(matching.Skip((page - 1) * pageSize).Take(pageSize).Select(MakeProfile).ToArray(),
                page, pages, matching.Length);
        }
    }

    public const BirdAccessory AvailableAccessories =
        BirdAccessory.DetroitCap | BirdAccessory.MagicWand | BirdAccessory.Liopleurodon;

    public Profile? UpdateUser(string? name, bool grantAdmin, BirdAccessory accessories, long? xp = null)
    {
        lock (_lock)
        {
            if (!_accounts.TryGetValue(CleanName(name), out var account)) return null;
            var oldAccessories = account.Accessories;
            var oldAdmin = account.Admin;
            var oldXp = account.Xp;
            var oldSkin = account.Skin;
            account.Accessories = accessories;
            account.Admin |= grantAdmin;
            if (xp is { } total)
            {
                account.Xp = total;
                if (Skins.Find(account.Skin) is { } skin && skin.UnlockLevel > LevelForXp(total))
                    account.Skin = Skins.DefaultId;
            }
            if (!Save())
            {
                account.Accessories = oldAccessories;
                account.Admin = oldAdmin;
                account.Xp = oldXp;
                account.Skin = oldSkin;
                throw new IOException("Could not save changes to the account.");
            }
            return MakeProfile(account);
        }
    }

    /// <summary>
    /// Promote an existing account to admin (the Admin menu's "add admin").
    /// The target must already have an account — you can't promote a name
    /// nobody has signed up with yet.
    /// </summary>
    public (bool Ok, string Name, string? Error) AddAdmin(string? name)
    {
        name = CleanName(name);
        if (name.Length == 0) return (false, "", "Pick a username to promote.");
        lock (_lock)
        {
            if (!_accounts.TryGetValue(name, out var acc))
                return (false, name, $"No account named '{name}' yet — they need to sign up first.");
            if (acc.Admin)
                return (false, acc.Name, $"{acc.Name} is already an admin.");
            acc.Admin = true;
            Save();
            return (true, acc.Name, null);
        }
    }

    /// <summary>
    /// Credit a completed run to the account (server-authoritative: only ever
    /// called with the session-resolved name). Returns null for guests.
    /// </summary>
    public XpAward? AwardXp(string? name, int score)
    {
        name = CleanName(name);
        if (name.Length == 0 || score < 0) return null;
        lock (_lock)
        {
            if (!_accounts.TryGetValue(name, out var acc)) return null;
            var before = LevelForXp(acc.Xp);
            var gained = XpForRun(score);
            acc.Xp = Math.Min(long.MaxValue / 2, acc.Xp + gained);   // absurd cap: never overflow
            var after = LevelForXp(acc.Xp);
            Save();
            return new XpAward(score, gained, before, after, acc.Xp, acc.Xp - XpForLevel(after),
                after >= MaxLevel ? 0 : XpToNext(after));
        }
    }

    /// <summary>
    /// Equip a skin, verified server-side: it must exist in the catalog and
    /// the account must have reached its unlock level. True when equipped.
    /// </summary>
    public bool SetSkin(string? name, string? skinId)
    {
        name = CleanName(name);
        var skin = Skins.Find(skinId);
        if (name.Length == 0 || skin is null) return false;
        lock (_lock)
        {
            if (!_accounts.TryGetValue(name, out var acc)) return false;
            if (LevelForXp(acc.Xp) < skin.UnlockLevel) return false;
            acc.Skin = skin.Id;
            Save();
            return true;
        }
    }

    private static Profile MakeProfile(Account acc)
    {
        var level = LevelForXp(acc.Xp);
        return new Profile(acc.Name, level, acc.Xp,
            acc.Xp - XpForLevel(level),
            level >= MaxLevel ? 0 : XpToNext(level),
            Skins.Find(acc.Skin) is null ? Skins.DefaultId : acc.Skin,
            acc.Admin, acc.Accessories);
    }

    private void TrimSessions(Account acc)
    {
        if (acc.Sessions.Count <= MaxSessionsPerAccount) return;
        acc.Sessions = acc.Sessions
            .OrderByDescending(s => s.CreatedUtc)
            .Take(MaxSessionsPerAccount)
            .ToList();
    }

    private static string CleanName(string? name)
    {
        var s = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length > MaxNameLength ? s[..MaxNameLength] : s;
    }

    private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(Pbkdf2SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, Pbkdf2HashBytes);
        return $"pbkdf2${Pbkdf2Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    private static bool VerifyPassword(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2" || !int.TryParse(parts[1], out var iterations))
            return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var list = JsonSerializer.Deserialize<List<Account>>(File.ReadAllText(_path));
            if (list is null) return;
            bool seeded = false;
            foreach (var acc in list)
            {
                var name = CleanName(acc.Name);
                if (name.Length == 0 || string.IsNullOrEmpty(acc.PasswordHash)) continue;
                // Default admins keep their powers even if accounts.json was
                // hand-edited or restored from an older backup.
                var admin = acc.Admin || IsDefaultAdmin(name);
                seeded |= admin && !acc.Admin;
                _accounts[name] = new Account
                {
                    Name = name,
                    PasswordHash = acc.PasswordHash,
                    Sessions = acc.Sessions?.Where(s => !string.IsNullOrEmpty(s.TokenHash)).ToList() ?? new List<Session>(),
                    Xp = Math.Max(0, acc.Xp),
                    Skin = Skins.Find(acc.Skin)?.Id ?? Skins.DefaultId,
                    Accessories = acc.Accessories & AvailableAccessories,
                    Admin = admin,
                };
                TrimSessions(_accounts[name]);
            }
            if (seeded) Save();
        }
        catch { /* corrupt or unreadable file: start fresh rather than crash */ }
    }

    private bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(_accounts.Values.ToList(), new JsonSerializerOptions { WriteIndented = true });
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch { return false; }
    }
}
