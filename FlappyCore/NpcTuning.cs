using System.ComponentModel.DataAnnotations;

namespace FlappyCore;

public sealed record NpcTuning
{
    public static NpcTuning Default { get; } = new();
    public const string DefaultNames = "Pip\nWren\nSkipper\nJuniper\nPebble\nMango\nClover\nSunny\nNimbus\nPogo\nKiki\nScout";

    [Display(Name = "Bird names (one per line)", GroupName = "Name pool")]
    public string Names { get; init; } = DefaultNames;

    [Display(Name = "Enable Quick Play NPCs", GroupName = "Lobby seats")]
    public bool Enabled { get; init; } = true;
    [Display(Name = "NPCs with one human", GroupName = "Lobby seats"), Range(0, 3)]
    public int OneHuman { get; init; } = 3;
    [Display(Name = "NPCs with two humans", GroupName = "Lobby seats"), Range(0, 2)]
    public int TwoHumans { get; init; } = 2;
    [Display(Name = "NPCs with three humans", GroupName = "Lobby seats"), Range(0, 1)]
    public int ThreeHumans { get; init; } = 1;

    [Display(Name = "Minimum elimination score (pipes)", GroupName = "Race difficulty"), Range(1, 1000)]
    public int MinScore { get; init; } = 5;
    [Display(Name = "Maximum elimination score (pipes)", GroupName = "Race difficulty"), Range(1, 1000)]
    public int MaxScore { get; init; } = 30;
    [Display(Name = "Minimum extra pipes after the last human crashes", GroupName = "Race finish"), Range(0, 1000)]
    public int MinExtraPipes { get; init; } = 3;
    [Display(Name = "Maximum extra pipes after the last human crashes", GroupName = "Race finish"), Range(0, 1000)]
    public int MaxExtraPipes { get; init; } = 5;
    [Display(Name = "Fastest reaction (simulation ticks)", GroupName = "Flight"), Range(1, GameSim.TickRate)]
    public int FastReaction { get; init; } = 1;
    [Display(Name = "Slowest reaction (simulation ticks)", GroupName = "Flight"), Range(1, GameSim.TickRate)]
    public int SlowReaction { get; init; } = 13;
    [Display(Name = "Flap threshold below gap center (% of flap height)", GroupName = "Flight"), Range(0, 100)]
    public int AimFlapPercent { get; init; } = 50;
    [Display(Name = "Maximum threshold below center (% of gap height)", GroupName = "Flight"), Range(0, 50)]
    public int AimGapPercent { get; init; } = 25;

    public int Seats(int humans) => Enabled ? humans switch
    {
        1 => OneHuman, 2 => TwoHumans, 3 => ThreeHumans, _ => 0,
    } : 0;

    public int ReactionTicks(int score) => MaxScore == MinScore ? FastReaction :
        FastReaction + (int)Math.Round((double)(MaxScore - score) / (MaxScore - MinScore) * (SlowReaction - FastReaction));
}
