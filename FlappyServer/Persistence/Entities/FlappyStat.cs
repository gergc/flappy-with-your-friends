using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyStat
{
    public bool Singleton { get; set; }

    public long Flaps { get; set; }
}
