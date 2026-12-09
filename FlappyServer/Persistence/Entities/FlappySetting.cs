using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappySetting
{
    public string Player { get; set; } = null!;

    public int Music { get; set; }

    public int Sfx { get; set; }

    public bool Fps { get; set; }

    public bool LiveScores { get; set; }

    public bool FlapSounds { get; set; }

    public bool Muted { get; set; }

    public bool OtherFlapSounds { get; set; }

    public bool HideRankedHistory { get; set; }

    public long? ChangelogReadId { get; set; }
}
