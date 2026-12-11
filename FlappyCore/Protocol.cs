using System.Text.Json;
using System.Text.Json.Serialization;

namespace FlappyCore;

/// <summary>JSON messages exchanged over the multiplayer WebSocket.</summary>
public static class Protocol
{
    public const int MaxPlayers = 8;
    public const int MinPlayers = 2;
    public const int CompetitivePlayers = 2;
    // v8: the Competitive tuning profile (minGapShift + the "competitive"
    // gameplay mode) changes course generation, so stale bundles must reload.
    public const int MultiplayerVersion = 8;
    public const string Race = "race";
    public const string Endurance = "endurance";
    /// <summary>The Competitive track's own gameplay-tuning profile: rated
    /// rounds fly this mode's settings, separate from the Unranked Race ones.</summary>
    public const string Competitive = "competitive";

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
                "soloJoin" => JsonSerializer.Deserialize<SoloJoinMsg>(line, Json),
                "flap" => JsonSerializer.Deserialize<FlapMsg>(line, Json),
                "setMode" => JsonSerializer.Deserialize<SetModeMsg>(line, Json),
                "passControl" => JsonSerializer.Deserialize<PassControlMsg>(line, Json),
                "score" => JsonSerializer.Deserialize<ScoreMsg>(line, Json),
                "startRound" => new StartRoundMsg(),
                "adminStart" => new AdminStartMsg(),
                "ready" => JsonSerializer.Deserialize<ReadyMsg>(line, Json),
                "roundState" => JsonSerializer.Deserialize<RoundStateMsg>(line, Json),
                "flapSound" => JsonSerializer.Deserialize<FlapSoundMsg>(line, Json),
                "coinProgress" => JsonSerializer.Deserialize<CoinProgressMsg>(line, Json),
                "ping" => JsonSerializer.Deserialize<PingMsg>(line, Json),
                "pong" => JsonSerializer.Deserialize<PongMsg>(line, Json),
                "joined" => JsonSerializer.Deserialize<JoinedMsg>(line, Json),
                "roundStart" => JsonSerializer.Deserialize<RoundStartMsg>(line, Json),
                "roundCanceled" => JsonSerializer.Deserialize<RoundCanceledMsg>(line, Json),
                "lobby" => JsonSerializer.Deserialize<LobbyMsg>(line, Json),
                "roundResult" => JsonSerializer.Deserialize<RoundResultMsg>(line, Json),
                "matchmaking" => JsonSerializer.Deserialize<MatchmakingMsg>(line, Json),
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
        public int Version { get; set; }
        /// <summary>Release build the client was served with. The server stamps
        /// its current version onto the client's script URL (js/main.js?v=X.Y.Z)
        /// and the client reads it back from its own URL; the hub refuses joins
        /// from stale or missing builds so an outdated bundle can't play against
        /// new server code.</summary>
        public string Build { get; set; } = "";
        public LobbySelection? Lobby { get; set; }
    }
    public sealed record LobbySelection(string? Id = null, string? Mode = null, bool Private = false, string? Password = null);
    public sealed class SoloJoinMsg : Message
    {
        public override string Type => "soloJoin";
        public string Build { get; set; } = "";
        public string Difficulty { get; set; } = "";
        public string Name { get; set; } = "";
    }

    public class FlapMsg : Message
    {
        public override string Type => "flap";
        public int RoundId { get; set; }
        public int Seq { get; set; }
        public int ControlEpoch { get; set; }
        /// <summary>Apply before advancing the simulation from this round frame.</summary>
        public int Frame { get; set; }
    }
    public class SetModeMsg : Message
    {
        public override string Type => "setMode";
        public string Mode { get; set; } = Race;
    }
    public class PassControlMsg : Message
    {
        public override string Type => "passControl";
        public int RoundId { get; set; }
        public int ControlEpoch { get; set; }
        public int PlayerId { get; set; }
    }
    public class ScoreMsg : Message
    {
        public override string Type => "score";
        public int Score { get; set; }
        public bool Finished { get; set; }
    }
    public class StartRoundMsg : Message { public override string Type => "startRound"; }
    /// <summary>
    /// Client -&gt; server: an ADMIN asks for the round to start right now,
    /// regardless of ready state and the minimum player count. The server
    /// re-checks adminship from the session account and ignores the message
    /// from anyone else — the red button is a convenience, not the gate.
    /// </summary>
    public class AdminStartMsg : Message { public override string Type => "adminStart"; }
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
    /// <summary>A complete checkpoint at a single simulation frame.</summary>
    public class RoundStateMsg : Message
    {
        public override string Type => "roundState";
        public int RoundId { get; set; }
        public int Frame { get; set; }
        public long ServerTimeMs { get; set; }
        public required CourseState Course { get; set; }
        public int? CourseStopFrame { get; set; }
        public required BirdState[] Players { get; set; }
        public TeamState? Team { get; set; }
    }

    public sealed record CourseState(double Distance, int Spawned, int RngState, PipeState[] Pipes);
    public sealed record PipeState(double X, double GapY, double Gap);
    public sealed record BirdState(int PlayerId, string Name, string Skin, double X, double Y,
        double V, double Angle, int Score, int? DeathFrame, int InputAck, ImpactState? Impact = null, bool Admin = false,
        int? FlapFrame = null, BirdAccessory Accessories = BirdAccessory.None, bool IsNpc = false);
    public sealed record ImpactState(string Surface, double X, double Y, double EdgeY, double? PipeX = null);
    public sealed record TeamState(int PilotId, int ControlEpoch, int[] PlayerIds, int BestScore = 0);

    public class FlapSoundMsg : Message
    {
        public override string Type => "flapSound";
        public int RoundId { get; set; }
    }

    public class CoinProgressMsg : Message
    {
        public override string Type => "coinProgress";
        public int RoundId { get; set; }
        public long Balance { get; set; }
        public long Earned { get; set; }
    }

    // ---- server -> client ----
    public class JoinedMsg : Message
    {
        public override string Type => "joined";
        public int PlayerId { get; set; }
        public int Version { get; set; }
    }
    public class RoundStartMsg : Message
    {
        public override string Type => "roundStart";
        public int RoundId { get; set; }
        public string Mode { get; set; } = Race;
        public GameplayTuning? Tuning { get; set; }
        /// <summary>
        /// Shared round seed. MUST stay within 32 bits (>= 0): the browser
        /// parses JSON numbers as float64, which only represents integers up
        /// to 2^53 exactly — a larger seed loses its low bits in JSON.parse
        /// and every client would generate a different course than the
        /// server's authoritative sim.
        /// </summary>
        public long Seed { get; set; }
        /// <summary>
        /// Server monotonic time at frame zero. GO is CountdownTicks later.
        /// </summary>
        public long StartAtMs { get; set; }
        public long ServerTimeMs { get; set; }
        public bool Spectating { get; set; }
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
        public string Mode { get; set; } = Race;
        public int? HostId { get; set; }
        public long? AutoStartAtMs { get; set; }
        public long ServerTimeMs { get; set; }
        public int MinPlayers { get; set; } = Protocol.MinPlayers;
        public List<PlayerInfo> Players { get; set; } = new();
    }
    public class RoundCanceledMsg : Message
    {
        public override string Type => "roundCanceled";
        public int RoundId { get; set; }
    }
    public sealed record HeadToHead(long Wins, long Losses);
    public sealed record RunProgress(long XpGained, int LevelBefore, int Level, long XpIntoLevel, long XpForNextLevel,
        long CoinsGained, long LevelBonus, string[] UnlockedSkins);

    public class RoundResultMsg : Message
    {
        public override string Type => "roundResult";
        // A forfeit in the ready room has no simulated round state.
        public RoundStateMsg? State { get; set; }
        public List<PlayerInfo> Standings { get; set; } = new();
        public int NextRoundInMs { get; set; }
        public string? SaveWarning { get; set; }
        public int? ForfeitedPlayerId { get; set; }
        public HeadToHead? RankedRecord { get; set; }
        public long? CoinsGained { get; set; }
        public RunProgress? Progress { get; set; }
    }
    public class ErrorMsg : Message
    {
        public override string Type => "error";
        public string Reason { get; set; } = "";
    }

    /// <summary>
    /// Server -&gt; client: the Competitive track is matched, not a single
    /// shared lobby — the matchmaker queues the player and spins up as many
    /// lobbies as needed. Sent while the player waits for a group of nearby
    /// ratings so the client can show a searching state; the first `joined`
    /// replaces it. Additive: older clients simply ignore it.
    /// </summary>
    public class MatchmakingMsg : Message
    {
        public override string Type => "matchmaking";
        /// <summary>Players in the queue right now, this one included.</summary>
        public int Queued { get; set; }
        /// <summary>How long this player has been searching, in ms.</summary>
        public long WaitingMs { get; set; }
        /// <summary>True once this player's wait has passed the close-match
        /// window: the search widened, so any rating can be matched now.</summary>
        public bool Widened { get; set; }
    }

    /// <summary>Client clock probe. The server stamps receipt in its monotonic clock.</summary>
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
        public long ServerTimeMs { get; set; }
    }

    public class PlayerInfo
    {
        public bool IsNpc { get; set; }
        public int PlayerId { get; set; }
        public string Name { get; set; } = "";
        public int Score { get; set; }
        public bool Finished { get; set; }
        public bool Ready { get; set; }
        /// <summary>Account level, null for guests (who have no account).</summary>
        public int? Level { get; set; }
        /// <summary>Equipped bird skin id (default when unset/guest).</summary>
        public string? Skin { get; set; }
        public bool Admin { get; set; }
        public BirdAccessory Accessories { get; set; }
        /// <summary>True = watching, not playing: no ready-up required and
        /// doesn't block round start.</summary>
        public bool Spectator { get; set; }
        /// <summary>Flaps this player registered in the current (or just
        /// finished) round — server-authoritative; the results screen reports
        /// it per card. Additive: older clients simply ignore it.</summary>
        public int Flaps { get; set; }
        /// <summary>Multiplayer race wins, all time (from the stats counters).
        /// The ready-up screen and results board show it per player. Additive:
        /// older clients simply ignore it.</summary>
        public int Wins { get; set; }
        /// <summary>True when this round's score beat the player's all-time
        /// multiplayer best — the results card badges it "Personal Best!".
        /// Race rounds only, accounts only (guests keep no all-time board).
        /// Additive: older clients simply ignore it.</summary>
        public bool NewBest { get; set; }
        /// <summary>Competitive (Glicko-2) rating. Only set in ranked lobbies
        /// for signed-in accounts; null everywhere else. Additive.</summary>
        public double? Rating { get; set; }
        /// <summary>Bird-rank name for the rating above ("Toucan", ...).
        /// Null when the rating is null. Additive.</summary>
        public string? Rank { get; set; }
        /// <summary>Rating movement from the round that just ended
        /// (competitive race rounds only; 0 when the round moved nothing).
        /// Null outside ranked lobbies. Additive.</summary>
        public double? RatingDelta { get; set; }
    }
}
