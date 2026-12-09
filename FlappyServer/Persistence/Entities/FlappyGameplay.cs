using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyGameplay
{
    public string Mode { get; set; } = null!;

    public double StartSpeed { get; set; }

    public double MaxSpeed { get; set; }

    public double SpeedGain { get; set; }

    public int PipesPerLevel { get; set; }

    public double StartGap { get; set; }

    public double MinGap { get; set; }

    public double GapReduction { get; set; }

    public double PipeMargin { get; set; }

    public double MaxGapShift { get; set; }

    public double MinGapShift { get; set; }

    public double PipeWidth { get; set; }

    public double StartSpacing { get; set; }

    public double MinSpacing { get; set; }

    public double SpacingReduction { get; set; }

    public double FirstPipeLead { get; set; }

    public double Gravity { get; set; }

    public double FlapStrength { get; set; }

    public double MaxFallSpeed { get; set; }

    public double BirdX { get; set; }

    public double StartY { get; set; }

    public int StartYspread { get; set; }
}
