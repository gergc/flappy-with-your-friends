using System.Text;
using System.Text.Json;

namespace FlappyServer;

/// <summary>
/// The global lobby chat shown on the main menu. Persisted as a small JSON
/// file so history survives restarts (mount a volume in Docker to keep it
/// across containers — see CHAT_FILE, mirroring LEADERBOARD_FILE). Capped to
/// the most recent MaxHistory messages; never throws: a chat problem must not
/// take the game down.
/// </summary>
public class Chat
{
    public const int MaxHistory = 100;
    public const int MaxTextLength = 200;
    public const int MaxNameLength = 16;

    public sealed class Message
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = "";
        public string Text { get; set; } = "";
        public DateTime WhenUtc { get; set; }
        /// <summary>
        /// Account level at post time, stamped server-side (never client-supplied).
        /// Only signed-in accounts can post, so new messages always carry one;
        /// it stays nullable for history stored before chat went signed-in-only.
        /// Rendered as "&lt;Name - Level X&gt;" by the client. Persisted with the
        /// message log so levels survive server restarts.
        /// </summary>
        public int? Level { get; set; }
    }

    private readonly string _path;
    private readonly object _lock = new();
    private readonly List<Message> _messages = new();

    /// <summary>
    /// Bumped on every stored message. Live-chat streams (GET /api/chat/stream)
    /// watch it so new messages push to clients instantly instead of waiting
    /// for the next poll.
    /// </summary>
    public long Version { get; private set; }

    public Chat(string? path = null)
    {
        _path = path
            ?? Environment.GetEnvironmentVariable("CHAT_FILE")
            ?? Path.Combine(AppContext.BaseDirectory, "data", "chat.json");
        Load();
    }

    /// <summary>Store one message. Returns the stored message, or null when rejected (blank name/text).</summary>
    public Message? Post(string? name, string? text, int? level = null)
    {
        name = Clean(name ?? "").Trim();
        text = Clean(text ?? "").Trim();
        if (name.Length == 0 || text.Length == 0) return null;
        if (name.Length > MaxNameLength) name = name[..MaxNameLength];
        if (text.Length > MaxTextLength) text = text[..MaxTextLength];

        lock (_lock)
        {
            var msg = new Message { Id = Guid.NewGuid(), Name = name, Text = text, WhenUtc = DateTime.UtcNow, Level = level };
            _messages.Add(msg);
            if (_messages.Count > MaxHistory)
                _messages.RemoveRange(0, _messages.Count - MaxHistory);
            Version++;
            Save();
            return msg;
        }
    }

    /// <summary>The most recent messages, oldest first.</summary>
    public List<Message> History(int n = MaxHistory)
    {
        lock (_lock)
            return _messages.Skip(Math.Max(0, _messages.Count - n)).ToList();
    }

    /// <summary>Drop the entire transcript (admin-only moderation). The
    /// version still bumps so every live stream repaints to the empty log.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _messages.Clear();
            Version++;
            Save();
        }
    }

    public bool Remove(Guid id)
    {
        lock (_lock)
        {
            int index = _messages.FindIndex(m => m.Id == id);
            if (index < 0) return false;
            var message = _messages[index];
            _messages.RemoveAt(index);
            if (!Save())
            {
                _messages.Insert(index, message);
                throw new IOException("Could not save the chat history.");
            }
            Version++;
            return true;
        }
    }

    /// <summary>Strip control characters so messages can't smuggle terminal escapes or newlines.</summary>
    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (!char.IsControl(ch)) sb.Append(ch);
        return sb.ToString();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var list = JsonSerializer.Deserialize<List<Message>>(File.ReadAllText(_path));
            if (list is null) return;
            var ids = new HashSet<Guid>();
            bool migrated = false;
            foreach (var m in list)
            {
                var name = Clean(m.Name).Trim();
                var text = Clean(m.Text).Trim();
                if (name.Length == 0 || text.Length == 0) continue;
                if (m.Id == Guid.Empty || !ids.Add(m.Id))
                {
                    m.Id = Guid.NewGuid();
                    ids.Add(m.Id);
                    migrated = true;
                }
                _messages.Add(new Message
                {
                    Id = m.Id,
                    Name = name.Length > MaxNameLength ? name[..MaxNameLength] : name,
                    Text = text.Length > MaxTextLength ? text[..MaxTextLength] : text,
                    WhenUtc = m.WhenUtc == default ? DateTime.UtcNow : m.WhenUtc,
                    // The level is part of the stored log: dropping it here made
                    // history load without levels after a restart, so they only
                    // appeared on messages posted during the current uptime.
                    Level = m.Level,
                });
            }
            if (_messages.Count > MaxHistory)
                _messages.RemoveRange(0, _messages.Count - MaxHistory);
            if (migrated) Save();
        }
        catch { /* corrupt or unreadable file: start fresh rather than crash */ }
    }

    private bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(_messages);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
            return true;
        }
        catch { return false; }
    }
}
