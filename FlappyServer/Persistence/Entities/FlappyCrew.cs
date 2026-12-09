using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyCrew
{
    public string Crew { get; set; } = null!;

    public int Score { get; set; }

    public List<string>? Members { get; set; }

    public DateTime? WhenUtc { get; set; }
}
