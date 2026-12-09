using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyScore
{
    public int Mode { get; set; }

    public string Name { get; set; } = null!;

    public int Score { get; set; }

    public DateTime WhenUtc { get; set; }
}
