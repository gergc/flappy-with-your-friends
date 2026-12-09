using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyRankedDuel
{
    public Guid Id { get; set; }

    public DateTime WhenUtc { get; set; }

    public string PlayerOne { get; set; } = null!;

    public string PlayerTwo { get; set; } = null!;

    public int Outcome { get; set; }

    public double PlayerOneBefore { get; set; }

    public double PlayerOneAfter { get; set; }

    public double PlayerTwoBefore { get; set; }

    public double PlayerTwoAfter { get; set; }
}
