using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyChat
{
    public int Id { get; set; }

    public string Name { get; set; } = null!;

    public string Text { get; set; } = null!;

    public DateTime WhenUtc { get; set; }

    public int? Level { get; set; }
}
