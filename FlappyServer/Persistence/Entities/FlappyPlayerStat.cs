using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyPlayerStat
{
    public string Player { get; set; } = null!;

    public long Flaps { get; set; }

    public int Rounds { get; set; }

    public int Wins { get; set; }

    public long Pipes { get; set; }
}
