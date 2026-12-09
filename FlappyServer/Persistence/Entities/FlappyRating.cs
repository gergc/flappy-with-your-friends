using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyRating
{
    public string Name { get; set; } = null!;

    public double Rating { get; set; }

    public double Rd { get; set; }

    public double Vol { get; set; }

    public int Games { get; set; }
}
