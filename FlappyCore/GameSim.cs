namespace FlappyCore;

/// <summary>
/// Shared, deterministic Flappy Bird simulation. The seed guarantees every
/// client in a multiplayer round sees the exact same pipe layout.
/// Physics run in real-world units (pixels and seconds) at a fixed 240 Hz tick,
/// so game speed is identical no matter the monitor's refresh rate.
/// </summary>
public class GameSim
{
    public const int WorldWidth = 360;
    public const int WorldHeight = 600;
    public const int GroundHeight = 80;

    /// <summary>Simulation ticks per second.</summary>
    public const int TickRate = 240;
    public const double Dt = 1.0 / TickRate;

    // Real-world units: px/s^2, px/s. On-screen speed matches the old 60 Hz
    // per-frame values (0.22*60^2=792 gravity, 7.5*60=450 terminal, 3.5*60=210 pipes).
    // Jump height scales with impulse^2, so halving the *height* (145 px -> ~73 px)
    // means dividing the old -480 px/s impulse by sqrt(2).
    public const double Gravity = 792;
    public const double FlapImpulse = -340;
    public const double TerminalVelocity = 450;
    public const double PipeWidth = 60;
    public const double PipeGap = 160;
    public const double PipeSpacing = 420;
    public const double PipeSpeed = 210;
    public const double BirdX = 90;
    public const double BirdRadius = 14; // playfield boundaries and landing

    public enum Phase { Ready, Countdown, Playing, Dead }

    /// <summary>
    /// When true (multiplayer), a dead bird keeps the world scrolling so the
    /// player can spectate the survivors' ghosts instead of a frozen scene.
    /// </summary>
    public bool Spectate { get; set; }

    /// <summary>Length of the synchronized 3-2-1 countdown before a MP round.</summary>
    public const int CountdownTicks = 240 * 3;
    /// <summary>"GO!" stays visible for this many ticks after the round starts.</summary>
    public const int GoShowTicks = 144;

    public Phase State { get; private set; } = Phase.Ready;
    public double BirdY { get; private set; }
    public double BirdV { get; private set; }
    /// <summary>Clockwise pitch in radians. Birds face forward along the course.</summary>
    public double BirdAngle => Math.Clamp(BirdV / 400, -0.5, 1.2);
    public int Score { get; private set; }
    public int Frame { get; private set; }
    /// <summary>Simulation time in seconds (Frame / TickRate).</summary>
    public double TimeSeconds => Frame / (double)TickRate;
    public long Seed { get; private set; }

    /// <summary>
    /// Small vertical offset applied to this bird's start height (multiplayer:
    /// randomized per round so players don't all stack on the same pixel and
    /// everyone's bird is visible at the start).
    /// </summary>
    public double StartYOffset { get; set; }

    /// <summary>The hover/start height including the offset.</summary>
    private double BaseY => Tuning.StartY + StartYOffset;
    public GameplayTuning Tuning { get; }

    private readonly List<Pipe> _pipes = new();
    private int _rngState;

    /// <summary>
    /// mulberry32 — the exact PRNG the web client uses (wwwroot/js/sim.js).
    /// The server runs its own authoritative copy of this sim, so the pipe
    /// layouts must match the clients' bit-for-bit; System.Random's algorithm
    /// differs from JavaScript's, hence the hand-rolled generator. Seed is
    /// truncated to 32 bits on both sides.
    /// </summary>
    private static int MakeRngSeed(long seed) => unchecked((int)(seed & 0xFFFFFFFFL));

    private double NextDouble()
    {
        _rngState = unchecked(_rngState + 0x6D2B79F5);
        int t = _rngState;
        t = unchecked((t ^ (t >>> 15)) * (t | 1));
        t ^= unchecked(t + ((t ^ (t >>> 7)) * (t | 61)));
        return (uint)(t ^ (t >>> 14)) / 4294967296.0;
    }

    public sealed class Pipe
    {
        public double X;
        public double GapY;   // top of the gap
        public double Gap;    // gap height for THIS pipe (shrinks as difficulty ramps)
        public bool Passed;
    }

    public IReadOnlyList<Pipe> Pipes => _pipes;

    // The spectator camera can trail the simulation and show a wider viewport.
    private const int MultiplayerPipeHistory = 1600;

    public Protocol.CourseState CaptureCourse() => new(_distance, _spawned, _rngState,
        _pipes.Select(p => new Protocol.PipeState(p.X, p.GapY, p.Gap)).ToArray());

    // ----- difficulty ramp -----
    // Keyed to pipes spawned (the shared world timeline), NOT per-player
    // score, so every player faces the identical course ramp.
    private int _spawned;
    private double _distance;

    public bool WideViewport { get; init; }
    public bool FixedDifficulty { get; init; }
    // Only assigned by the server when it creates a Quick Play NPC racer.
    public int? NpcTargetScore { get; init; }
    public NpcTuning NpcSettings { get; init; } = NpcTuning.Default;
    public bool NpcMissHigh { get; init; }
    private int? _npcFinishScore;
    private bool OnFinalApproach => (_npcFinishScore ?? NpcTargetScore) is int finish && Score >= finish;

    public void FinishNpcAfter(int pipes)
    {
        if (NpcTargetScore.HasValue && State != Phase.Dead)
            _npcFinishScore ??= Math.Min(NpcSettings.MaxScore, Score + pipes);
    }

    public bool WantsNpcFlap()
    {
        if (NpcTargetScore is not int target || State != Phase.Playing || BirdV < 0)
            return false;
        if (Frame % NpcSettings.ReactionTicks(target) != 0) return false;
        var pipe = _pipes.Find(p => p.X + Tuning.PipeWidth >= Tuning.BirdX - BirdHitbox.RearClearance);
        double center = pipe is null ? BaseY : pipe.GapY + pipe.Gap / 2;
        // An early flap carries the bird high; a late one leaves it low.
        if (OnFinalApproach && pipe is not null && pipe.X - Tuning.BirdX < Speed * 0.8)
            center += (NpcMissHigh ? -0.48 : 0.48) * pipe.Gap;
        // Aim below center on the downstroke so the apex is inside the opening.
        double apex = Tuning.FlapStrength * Tuning.FlapStrength / (2 * Tuning.Gravity);
        return BirdY >= center + Math.Min(apex * NpcSettings.AimFlapPercent / 100,
            (pipe?.Gap ?? GapSize) * NpcSettings.AimGapPercent / 100);
    }
    public int Level => FixedDifficulty ? 0 : _spawned / Tuning.PipesPerLevel;
    public double Speed => FixedDifficulty ? Tuning.StartSpeed :
        Math.Min(Tuning.MaxSpeed, Tuning.StartSpeed * (1 + Level * (Tuning.SpeedGain / 100)));
    public double GapSize => FixedDifficulty ? Tuning.StartGap :
        Math.Max(Tuning.MinGap, Tuning.StartGap - Level * Tuning.GapReduction);
    public double Spacing => FixedDifficulty ? Tuning.StartSpacing :
        Math.Max(Tuning.MinSpacing, Tuning.StartSpacing - Level * Tuning.SpacingReduction);

    /// <summary>
    /// Legacy tuning reference: BPM the old synthesized soundtrack added per
    /// difficulty level. The current music uses recorded Phase_N entry/loop
    /// clips whose BPM ramps live in the recordings; the client maps
    /// <see cref="Level"/> (pipes spawned / 4) onto those phases, clamped to
    /// the last recorded one. Kept for difficulty-tuning continuity.
    /// </summary>
    public const int MusicBpmPerLevel = 11;
    /// <summary>World distance scrolled (for perfectly-synced ground parallax).</summary>
    public double Distance => _distance;

    /// <summary>This bird's horizontal position in world coordinates.</summary>
    public double WorldX => _distance + Tuning.BirdX;

    /// <summary>World X where the bird died; null while alive. The dead bird
    /// stays pinned here while survivors scroll past (multiplayer spectate).</summary>
    public double? DeathWorldX { get; private set; }
    public Protocol.ImpactState? Impact { get; private set; }

    public GameSim(long seed, GameplayTuning? tuning = null)
    {
        Seed = seed;
        Tuning = tuning ?? GameplayTuning.Race;
        Reset();
    }

    public void Reset()
    {
        _rngState = MakeRngSeed(Seed);
        BirdY = BaseY;
        BirdV = 0;
        Score = 0;
        Flaps = 0;
        Frame = 0;
        _spawned = 0;
        _distance = 0;
        DeathWorldX = null;
        _npcFinishScore = null;
        Impact = null;
        State = Phase.Ready;
        _pipes.Clear();
    }

    /// <summary>Start a brand-new run with a different seed (multiplayer rounds).</summary>
    public void ResetWithSeed(long seed)
    {
        Seed = seed;
        Reset();
    }

    /// <summary>
    /// Multiplayer round start: same course for everyone, preceded by a
    /// synchronized 3-2-1-GO countdown so all players begin flying together
    /// (their ghosts line up).
    /// </summary>
    public void BeginMultiplayerRound(long seed)
    {
        ResetWithSeed(seed);
        State = Phase.Countdown;
    }

    /// <summary>Seconds left in the countdown (0 when not counting down).</summary>
    public double CountdownRemaining =>
        State == Phase.Countdown ? (CountdownTicks - Frame) / (double)TickRate : 0;

    /// <summary>Flaps applied this run (the death screen and profile report it).
    /// Counts only live flaps — dead/countdown taps never get here.</summary>
    public int Flaps;

    /// <summary>First flap starts the run.</summary>
    public void Flap()
    {
        if (State == Phase.Dead || State == Phase.Countdown) return;
        if (State == Phase.Ready) State = Phase.Playing;
        BirdV = -Tuning.FlapStrength;
        Flaps++;
    }

    public void Step(bool advanceCourse = true)
    {
        Frame++;
        if (State == Phase.Countdown)
        {
            // Bird hovers during the countdown; the round begins on GO.
            if (Frame >= CountdownTicks) State = Phase.Playing;
            else BirdY = BaseY + Math.Sin(TimeSeconds * 4.8) * 6;
            return;
        }
        if (State == Phase.Ready)
        {
            BirdY = BaseY + Math.Sin(TimeSeconds * 4.8) * 6;
            return;
        }
        if (State == Phase.Dead && !Spectate) return;

        if (State == Phase.Playing || State == Phase.Dead)
        {
            BirdV = Math.Min(Tuning.MaxFallSpeed, BirdV + Tuning.Gravity * Dt);
            BirdY += BirdV * Dt;
            double floor = WorldHeight - GroundHeight - BirdRadius;
            if (State == Phase.Dead && BirdY >= floor)
            {
                BirdY = floor;
                BirdV = 0;
            }
        }

        if (!advanceCourse) return;
        var last = _pipes.Count > 0 ? _pipes[^1] : null;
        if (last is null || last.X < WorldWidth - Spacing)
            AddPipe(last is null ? WorldWidth + Tuning.FirstPipeLead : last.X + Spacing, last);

        double dx = Speed * Dt, birdX = Tuning.BirdX, pipeWidth = Tuning.PipeWidth;
        _distance += dx;
        foreach (var p in _pipes)
        {
            p.X -= dx;
            if (State == Phase.Playing && !p.Passed && p.X + pipeWidth < birdX - BirdHitbox.RearClearance)
            {
                p.Passed = true;
                Score++;
            }
        }
        double cullAt = Spectate || WideViewport ? -MultiplayerPipeHistory : -10;
        _pipes.RemoveAll(p => p.X + pipeWidth < cullAt);

        if (State != Phase.Playing) return; // spectating: world keeps scrolling, no collisions

        if (NpcTargetScore.HasValue)
        {
            // Extreme admin tuning can make a gap unreachable by flapping.
            // Assist this bird inside the opening until its rolled difficulty
            // expires. From there gravity and the normal collision path take over.
            if (!OnFinalApproach)
            {
                double low = BirdRadius, high = WorldHeight - GroundHeight - BirdRadius - 1;
                foreach (var pipe in _pipes)
                {
                    if (pipe.X - birdX >= BirdHitbox.Reach || pipe.X + pipeWidth - birdX <= -BirdHitbox.RearClearance) continue;
                    low = Math.Max(low, pipe.GapY + BirdHitbox.Reach);
                    high = Math.Min(high, pipe.GapY + pipe.Gap - BirdHitbox.Reach);
                }
                BirdY = Math.Clamp(BirdY, low, Math.Max(low, high));
                return;
            }

            // Wide gaps and extreme flight tuning can forgive even a mistimed flap.
            // Drift toward the missed lip over the approach, reaching it by mid-pipe.
            // A bird already outside the opening keeps its natural trajectory.
            var obstacle = _pipes.Find(p => !p.Passed);
            if (obstacle is not null)
            {
                double seconds = (obstacle.X + pipeWidth * 0.5 - birdX) / Speed;
                if (seconds < 0.45)
                {
                    double lip = NpcMissHigh ? obstacle.GapY : obstacle.GapY + obstacle.Gap;
                    double error = NpcMissHigh ? Math.Min(0, lip - BirdY) : Math.Max(0, lip - BirdY);
                    BirdY += error * Dt / Math.Max(Dt, seconds);
                }
            }
        }

        if (BirdY < -BirdRadius || BirdY >= WorldHeight - GroundHeight - BirdRadius)
        {
            if (BirdY < -BirdRadius) Crash("ceiling", 0);
            else Crash("ground", WorldHeight - GroundHeight);
            return;
        }
        BirdHitbox? hitbox = null;
        foreach (var p in _pipes)
        {
            double left = p.X - birdX, right = p.X + pipeWidth - birdX;
            if (left >= BirdHitbox.Reach || right <= -BirdHitbox.RearClearance) continue;

            hitbox ??= new BirdHitbox(BirdAngle);
            double gapBottom = p.GapY + p.Gap;
            bool upper = hitbox.Value.Overlaps(left, -BirdHitbox.Reach, right, p.GapY - BirdY);
            if (upper || hitbox.Value.Overlaps(left, gapBottom - BirdY, right, BirdHitbox.Reach))
            {
                Crash(upper ? "upperPipe" : "lowerPipe", upper ? p.GapY : gapBottom, _distance + p.X);
                return;
            }
        }
    }

    private void Crash(string surface, double edgeY, double? pipeX = null)
    {
        DeathWorldX = WorldX;
        Impact = new(surface, WorldX, BirdY, edgeY, pipeX);
        State = Phase.Dead;
    }

    private void AddPipe(double x, Pipe? previous)
    {
        double gap = GapSize;
        double minY = Tuning.PipeMargin, maxY = WorldHeight - GroundHeight - Tuning.PipeMargin - gap;
        // The previous opening's center, corrected for the gap's shrinkage:
        // the anchor both gap-shift constraints are measured against.
        double? alignedY = previous is null ? null : previous.GapY + (previous.Gap - gap) / 2;
        if (alignedY is { } center && Tuning.MaxGapShift > 0)
        {
            minY = Math.Max(minY, center - Tuning.MaxGapShift);
            maxY = Math.Min(maxY, center + Tuning.MaxGapShift);
        }
        double gapY = SampleGapY(minY, maxY, alignedY);
        _pipes.Add(new Pipe { X = x, GapY = gapY, Gap = gap });
        _spawned++;
    }

    /// <summary>
    /// Picks this pipe's gap top inside [minY, maxY]. With MinGapShift &gt; 0
    /// the opening's center must also move at least that far from the previous
    /// pipe's center, so the course can't drift in a near-straight line: the
    /// allowed band is split around the excluded zone and one side is chosen
    /// at random (both bands empty — the minimum exceeds what the playfield
    /// allows — falls back to the unconstrained sample). The draw sequence is
    /// part of the shared deterministic course: wwwroot/js/sim.js mirrors it
    /// exactly, and the RNG state is checkpointed, so any change here must be
    /// mirrored there too.
    /// </summary>
    private double SampleGapY(double minY, double maxY, double? alignedY)
    {
        if (alignedY is not { } anchor || Tuning.MinGapShift <= 0)
            return minY + NextDouble() * (maxY - minY);
        // `anchor` is the gap top whose center lands exactly on the previous
        // pipe's center; the minimum shift excludes a band around it.
        double aLo = minY, aHi = Math.Min(maxY, anchor - Tuning.MinGapShift);
        double bLo = Math.Max(minY, anchor + Tuning.MinGapShift), bHi = maxY;
        bool aOk = aHi >= aLo, bOk = bHi >= bLo;
        if (aOk && bOk)
            return NextDouble() < 0.5
                ? aLo + NextDouble() * (aHi - aLo)
                : bLo + NextDouble() * (bHi - bLo);
        if (aOk) return aLo + NextDouble() * (aHi - aLo);
        if (bOk) return bLo + NextDouble() * (bHi - bLo);
        return minY + NextDouble() * (maxY - minY);
    }
}
