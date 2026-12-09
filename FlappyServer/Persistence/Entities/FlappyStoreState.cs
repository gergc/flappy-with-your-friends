using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyStoreState
{
    public string Name { get; set; } = null!;
    public long? LastChangelogId { get; set; }
}
