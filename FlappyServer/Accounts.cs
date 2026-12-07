using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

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
    }

    public sealed class Session
    {
        public string TokenHash { get; set; } = "";
        public DateTime CreatedUtc { get; set; }
    }

    /// <summary>Outcome of a sign-in attempt: name + session token on success, error message on failure.</summary>
    public sealed record AuthResult(string? Name, string Token, string? Error);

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
        if (password.Length == 0) return new AuthResult(null, "", "Pick a password.");
        if (password.Length > MaxPasswordLength) password = password[..MaxPasswordLength];

        lock (_lock)
        {
            if (_accounts.ContainsKey(name))
                return new AuthResult(null, "", "That username is taken.");
            var acc = new Account { Name = name, PasswordHash = HashPassword(password) };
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
            foreach (var acc in list)
            {
                var name = CleanName(acc.Name);
                if (name.Length == 0 || string.IsNullOrEmpty(acc.PasswordHash)) continue;
                _accounts[name] = new Account
                {
                    Name = name,
                    PasswordHash = acc.PasswordHash,
                    Sessions = acc.Sessions?.Where(s => !string.IsNullOrEmpty(s.TokenHash)).ToList() ?? new List<Session>(),
                };
                TrimSessions(_accounts[name]);
            }
        }
        catch { /* corrupt or unreadable file: start fresh rather than crash */ }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(_accounts.Values.ToList(), new JsonSerializerOptions { WriteIndented = true });
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch { /* best effort — never crash the server over accounts */ }
    }
}