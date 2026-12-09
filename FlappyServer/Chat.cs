using FlappyServer.Persistence;
using FlappyServer.Persistence.Entities;
using System.Text;
using System.Text.Json;

namespace FlappyServer;

/// <summary>
/// The latest global lobby chat messages persist in PostgreSQL.
/// </summary>
public class Chat
{
    public const int MaxHistory = 100;
    public const int MaxTextLength = 200;
    public const int MaxNameLength = 16;

    public sealed class Message
    {
        /// <summary>
        /// Stable id assigned at post time (monotonic for the server's
        /// lifetime), served to clients so admins can delete one message
        /// (POST /api/chat/delete) without matching on text. Logs written
        /// before ids existed load without one and get fresh ids assigned.
        /// </summary>
        public int Id { get; set; }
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

    // The previous release stored a GUID here. Keep parsing the rest of the
    // record when the saved id isn't in the current numeric format.
    private sealed record StoredMessage(JsonElement Id, string Name, string Text, DateTime WhenUtc, int? Level)
    {
        public int NumericId => Id.ValueKind == JsonValueKind.Number && Id.TryGetInt32(out var id) && id > 0 ? id : 0;
        public bool HasGuidId => Id.ValueKind == JsonValueKind.String && Id.TryGetGuid(out _);
    }

    private readonly SnapshotStore _store;
    private readonly object _lock = new();
    private readonly List<Message> _messages = new();
    private int _nextId;   // last id handed out; seeded from the log on load

    /// <summary>
    /// Bumped on every stored message. Live-chat streams (GET /api/chat/stream)
    /// watch it so new messages push to clients instantly instead of waiting
    /// for the next poll.
    /// </summary>
    public long Version { get; private set; }

    public Chat() : this(new MemorySnapshot()) { }

    internal Chat(SnapshotStore store)
    {
        _store = store;
        Load();
        _store.CompleteImport(() => JsonSerializer.Serialize(_messages));
    }

    /// <summary>Store one message. Returns the stored message, or null when rejected (blank name/text).</summary>
    public Message? Post(string? name, string? text, int? level = null)
    {
        name = Clean(name ?? "").Trim();
        text = CleanText(text);
        if (name.Length == 0 || text.Length == 0) return null;
        if (name.Length > MaxNameLength) name = name[..MaxNameLength];

        lock (_lock)
        {
            var msg = new Message { Id = ++_nextId, Name = name, Text = text, WhenUtc = DateTime.UtcNow, Level = level };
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

    /// <summary>Delete a single message by id (admin-only moderation).
    /// Returns false when no message carries that id. A successful delete
    /// bumps the version too, so every live stream repaints without it.</summary>
    public bool Delete(int id)
    {
        lock (_lock)
        {
            var msg = _messages.Find(m => m.Id == id);
            if (msg is null) return false;
            _messages.Remove(msg);
            Version++;
            Save();
            return true;
        }
    }

    /// <summary>Rename the author of stored messages (admin rename) so the
    /// transcript keeps resolving level/admin/rank against the account. Bumps
    /// the version so every live stream repaints with the new name.</summary>
    public void RenameAuthor(string oldName, string newName)
    {
        lock (_lock)
        {
            var changed = false;
            foreach (var msg in _messages)
                if (string.Equals(msg.Name, oldName, StringComparison.OrdinalIgnoreCase))
                {
                    msg.Name = newName;
                    changed = true;
                }
            if (changed)
            {
                Version++;
                Save();
            }
        }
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

    private static string CleanText(string? text)
    {
        var cleaned = ProfanityFilter.CensorChat(Clean(text ?? "").Trim());
        return cleaned.Length > MaxTextLength ? cleaned[..MaxTextLength] : cleaned;
    }

    /// <summary>Strip control characters so messages can't smuggle terminal escapes or newlines.</summary>
    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (!char.IsControl(ch)) sb.Append(ch);
        return sb.ToString();
    }

    internal object SyncRoot => _lock;
    internal void ReloadAfterRollback()
    {
        _messages.Clear(); _nextId = 0; Version++;
        if (_store is RelationalStore store) store.ResetMarker();
        Load();
    }

    private void Load()
    {
        try
        {
            if (_store is RelationalStore rows)
            {
                foreach (var r in rows.Query(rows.Chat.Load).OrderBy(m => m.Id))
                    _messages.Add(new Message { Id = r.Id, Name = r.Name, Text = r.Text, WhenUtc = r.WhenUtc, Level = r.Level });
                _nextId = _messages.LastOrDefault()?.Id ?? 0;
                return;
            }
            if (_store.Read() is not { } snapshot) return;
            var list = JsonSerializer.Deserialize<List<StoredMessage>>(snapshot);
            if (list is null || list.Count == 0) return;
            _nextId = list.Max(m => m.NumericId);
            var used = new HashSet<int>();
            bool assigned = false;
            foreach (var m in list)
            {
                var name = Clean(m.Name ?? "").Trim();
                var text = CleanText(m.Text);
                if (name.Length == 0 || text.Length == 0) continue;
                int id = m.NumericId;
                if (id == 0 || !used.Add(id))
                {
                    id = ++_nextId;
                    used.Add(id);
                    assigned = true;
                }
                _messages.Add(new Message
                {
                    Id = id,
                    Name = name.Length > MaxNameLength ? name[..MaxNameLength] : name,
                    Text = text,
                    WhenUtc = m.WhenUtc == default ? DateTime.UtcNow : m.WhenUtc,
                    // The level is part of the stored log: dropping it here made
                    // history load without levels after a restart, so they only
                    // appeared on messages posted during the current uptime.
                    Level = m.Level,
                });
            }
            if (_messages.Count > MaxHistory)
                _messages.RemoveRange(0, _messages.Count - MaxHistory);
            // A GUID log stays readable by the previous build through startup
            // and its health check. The next chat write saves the numeric ids.
            if (assigned && _store.IsFixture && !list.Any(m => m.HasGuidId)) Save();
        }
        catch when (_store.IsFixture) { /* corrupt or unreadable fixture: start fresh rather than crash */ }
    }

    private bool Save()
    {
        try
        {
            if (_store is RelationalStore rows)
                rows.Save(db => rows.Chat.Stage(db, _messages.Select(r => new FlappyChat { Id = r.Id, Name = r.Name, Text = r.Text, WhenUtc = r.WhenUtc, Level = r.Level })));
            else _store.Write(JsonSerializer.Serialize(_messages));
            return true;
        }
        catch { return false; }
    }
}
