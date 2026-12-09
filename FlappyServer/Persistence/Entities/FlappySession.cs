using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappySession
{
    public string Account { get; set; } = null!;

    public long Position { get; set; }

    public string TokenHash { get; set; } = null!;

    public DateTime CreatedUtc { get; set; }

    public virtual FlappyAccount AccountNavigation { get; set; } = null!;
}
