using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlappyCore;

/// <summary>JSON-line protocol messages shared by client and server.</summary>
public static class Protocol
{
    public const int MaxPlayers = 8;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(Message m) => JsonSerializer.Serialize(m, m.GetType(), Json) + "\n";

    public static Message? Deserialize(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var type = doc.RootElement.GetProperty("type").GetString();
            return type switch
            {
                "join" => JsonSerializer.Deserialize<JoinMsg>(line, Json),
                "flap" => JsonSerializer.Deserialize<FlapMsg>(line, Json),
                "score" => JsonSerializer.Deserialize<ScoreMsg>(line, Json),
                "startRound" => new StartRoundMsg(),
                "ready" => JsonSerializer.Deserialize<ReadyMsg>(line, Json),
                "ghost" => JsonSerializer.Deserialize<GhostMsg>(line, Json),
                "ping" => JsonSerializer.Deserialize<PingMsg>(line, Json),
                "joined" => JsonSerializer.Deserialize<JoinedMsg>(line, Json),
                "roundStart" => JsonSerializer.Deserialize<RoundStartMsg>(line, Json),
                "lobby" => JsonSerializer.Deserialize<LobbyMsg>(line, Json),
                "roundResult" => JsonSerializer.Deserialize<RoundResultMsg>(line, Json),
                "error" => JsonSerializer.Deserialize<ErrorMsg>(line, Json),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    // ---- base ----
    // Every message carries its wire "type" so the receiver can dispatch.
    // Get-only, so it is serialized but ignored on deserialization.
    public abstract class Message
    {
        public abstract string Type { get; }
    }

    // ---- client -> server ----
    public class JoinMsg : Message
    {
        public override string Type => "join";
        public string Name { get; set; } = "";
    }
    public class FlapMsg : Message
    {
        public override string Type => "flap";
        /// <summary>Player name, so the server can relay flaps to everyone else.</summary>
        public string Name { get; set; } = "";
        /// <summary>
        /// The sender's sim frame at the moment of the flap. The server replays
        /// flaps into its own authoritative sim at the matching tick instead of
        /// trusting client-reported positions, so this timestamp is what keeps
        /// server and client birds in step.
        /// </summary>
        public long F { get; set; }
    }
    public class ScoreMsg : Message
    {
        public override string Type => "score";
        public int Score { get; set; }
        public bool Finished { get; set; }
    }
    public class StartRoundMsg : Message { public override string Type => "startRound"; }
    /// <summary>Client -> server: player toggles ready in the waiting room.</summary>
    public class ReadyMsg : Message
    {
        public override string Type => "ready";
        public bool Ready { get; set; }
        /// <summary>
        /// True = "let me watch instead": the client takes a spectator slot —
        /// no ready-up required, doesn't block round start, watches the round
        /// live. False = a normal ready toggle / "join next game" from a
        /// spectator.
        /// </summary>
        public bool Spectate { get; set; }
    }
    /// <summary>
    /// Server -> client: a player's live bird position. Positions are computed
    /// by the server's own authoritative simulation (clients never report
    /// positions), broadcast at 5 Hz, and smoothed client-side by interpolation.
    /// </summary>
    public class GhostMsg : Message
    {
        public override string Type => "ghost";
        public string Name { get; set; } = "";
        public int Y { get; set; }
        public bool Dead { get; set; }
        /// <summary>Current score, so the sidebar can show dead players' scores live.</summary>
        public int Score { get; set; }
        /// <summary>World X of the bird (frozen at the death spot once dead),
        /// so survivors see the dead bird stay where it died.</summary>
        public double X { get; set; }
        /// <summary>The server sim's frame when this snapshot was taken. The
        /// client compares it against its own frame to measure how far its
        /// prediction has drifted behind the authoritative sim, and fast-forwards
        /// its world (pipes, score) when it falls behind. In healthy sync the
        /// round-start skew and the network latency cancel, so this delta hovers
        /// near zero; a growing delta means the client is lagging.</summary>
        public long Frame { get; set; }
        /// <summary>Equipped bird skin id (server fills this from the client's
        /// account, so ghosts render in the right colors).</summary>
        public string? Skin { get; set; }
    }

    // ---- server -> client ----
    public class JoinedMsg : Message
    {
        public override string Type => "joined";
        public int PlayerId { get; set; }
        public int RoundDelayMs { get; set; }
    }
    public class RoundStartMsg : Message
    {
        public override string Type => "roundStart";
        /// <summary>
        /// Shared round seed. MUST stay within 32 bits (>= 0): the browser
        /// parses JSON numbers as float64, which only represents integers up
        /// to 2^53 exactly — a larger seed loses its low bits in JSON.parse
        /// and every client would generate a different course than the
        /// server's authoritative sim.
        /// </summary>
        public long Seed { get; set; }
        /// <summary>
        /// The server sim's frame at send time: 0 for a fresh round start,
        /// &gt; 0 when a spectator/mid-round joiner catches up to a round
        /// already in progress (the client fast-forwards its own sim that
        /// many ticks so the course lines up with the ghosts).
        /// </summary>
        public long Frame { get; set; }
        /// <summary>
        /// This player's start-height offset, chosen by the SERVER (never the
        /// client) so the authoritative sim and the client sim start at the
        /// same altitude.
        /// </summary>
        public int StartYOffset { get; set; }
    }
    public class LobbyMsg : Message
    {
        public override string Type => "lobby";
        public List<PlayerInfo> Players { get; set; } = new();
    }
    public class RoundResultMsg : Message
    {
        public override string Type => "roundResult";
        public List<PlayerInfo> Standings { get; set; } = new();
        public int NextRoundInMs { get; set; }
    }
    public class ErrorMsg : Message
    {
        public override string Type => "error";
        public string Reason { get; set; } = "";
    }

    /// <summary>
    /// Client -> server: latency probe, echoed back verbatim as a
    /// <see cref="PongMsg"/>. Half the round trip estimates the one-way
    /// delay, which is exactly how stale a ghost snapshot is when it lands
    /// (snapshots are captured at send time) — the client uses it to
    /// extrapolate the server's altitude to "now" instead of guessing a
    /// fixed staleness.
    /// </summary>
    public class PingMsg : Message
    {
        public override string Type => "ping";
        /// <summary>Client-chosen integer id, echoed on the pong.</summary>
        public long T { get; set; }
    }
    public class PongMsg : Message
    {
        public override string Type => "pong";
        public long T { get; set; }
    }

    public class PlayerInfo
    {
        public int PlayerId { get; set; }
        public string Name { get; set; } = "";
        public int Score { get; set; }
        public bool Finished { get; set; }
        public bool Ready { get; set; }
        /// <summary>Account level, null for guests (who have no account).</summary>
        public int? Level { get; set; }
        /// <summary>Equipped bird skin id (default when unset/guest).</summary>
        public string? Skin { get; set; }
        /// <summary>True = watching, not playing: no ready-up required and
        /// doesn't block round start.</summary>
        public bool Spectator { get; set; }
    }
}