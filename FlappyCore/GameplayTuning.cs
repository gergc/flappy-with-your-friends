using System.ComponentModel.DataAnnotations;

namespace FlappyCore;

// All distances are game units. The tick rate and bird radius are shared by every mode.
public sealed record GameplayTuning
{
    [Display(Name = "Starting speed (units/s)", GroupName = "Speed"), Range(80.0, 650.0)]
    public double StartSpeed { get; init; } = GameSim.PipeSpeed;
    [Display(Name = "Maximum speed (units/s)", GroupName = "Speed"), Range(80.0, 650.0)]
    public double MaxSpeed { get; init; } = GameSim.PipeSpeed * 1.8;
    [Display(Name = "Speed gain per level (%)", GroupName = "Speed"), Range(0.0, 40.0)]
    public double SpeedGain { get; init; } = 8;
    [Display(Name = "Pipes per difficulty level", GroupName = "Speed"), Range(1, 50)]
    public int PipesPerLevel { get; init; } = 4;

    [Display(Name = "Starting gap height", GroupName = "Pipes"), Range(42.0, 420.0)]
    public double StartGap { get; init; } = GameSim.PipeGap;
    [Display(Name = "Minimum gap height", GroupName = "Pipes"), Range(42.0, 420.0)]
    public double MinGap { get; init; } = 110;
    [Display(Name = "Gap reduction per level", GroupName = "Pipes"), Range(0.0, 40.0)]
    public double GapReduction { get; init; } = 8;
    [Display(Name = "Vertical pipe margin", GroupName = "Pipes"), Range(16.0, 130.0)]
    public double PipeMargin { get; init; } = 60;
    [Display(Name = "Max gap center shift (0 = any)", GroupName = "Pipes"), Range(0.0, 420.0)]
    public double MaxGapShift { get; init; }
    [Display(Name = "Min gap center shift (0 = off)", GroupName = "Pipes"), Range(0.0, 420.0)]
    public double MinGapShift { get; init; }
    [Display(Name = "Pipe width", GroupName = "Pipes"), Range(28.0, 120.0)]
    public double PipeWidth { get; init; } = GameSim.PipeWidth;

    [Display(Name = "Starting pipe spacing", GroupName = "Spacing"), Range(100.0, 900.0)]
    public double StartSpacing { get; init; } = GameSim.PipeSpacing;
    [Display(Name = "Minimum pipe spacing", GroupName = "Spacing"), Range(100.0, 900.0)]
    public double MinSpacing { get; init; } = 330;
    [Display(Name = "Spacing reduction per level", GroupName = "Spacing"), Range(0.0, 100.0)]
    public double SpacingReduction { get; init; } = 10;
    [Display(Name = "First pipe lead beyond the field", GroupName = "Spacing"), Range(0.0, 700.0)]
    public double FirstPipeLead { get; init; } = 40;

    [Display(Name = "Gravity (units/s²)", GroupName = "Bird physics"), Range(100.0, 2200.0)]
    public double Gravity { get; init; } = GameSim.Gravity;
    [Display(Name = "Flap strength (units/s)", GroupName = "Bird physics"), Range(80.0, 850.0)]
    public double FlapStrength { get; init; } = -GameSim.FlapImpulse;
    [Display(Name = "Maximum fall speed (units/s)", GroupName = "Bird physics"), Range(120.0, 950.0)]
    public double MaxFallSpeed { get; init; } = GameSim.TerminalVelocity;
    [Display(Name = "Bird starting X", GroupName = "Starting position"), Range(20.0, 180.0)]
    public double BirdX { get; init; } = GameSim.BirdX;
    [Display(Name = "Bird starting Y", GroupName = "Starting position"), Range(40.0, 460.0)]
    public double StartY { get; init; } = GameSim.WorldHeight / 2.0 - 40;
    [Display(Name = "Starting Y variation (± units)", GroupName = "Starting position"), Range(0, 100)]
    public int StartYSpread { get; init; } = 30;

    public static GameplayTuning Race { get; } = new();
    public static GameplayTuning Easy { get; } = Race with { StartYSpread = 0 };
    public static GameplayTuning Hard { get; } = Easy with
    {
        StartSpeed = 378, SpeedGain = 0, StartSpacing = 330, FirstPipeLead = 120,
        MaxGapShift = 90, BirdX = 44,
    };
    public static GameplayTuning Endurance { get; } = Easy;
}
