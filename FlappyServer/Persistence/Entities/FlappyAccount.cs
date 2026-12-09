using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyAccount
{
    public string Name { get; set; } = null!;

    public string PasswordHash { get; set; } = null!;

    public long Xp { get; set; }

    public string Skin { get; set; } = null!;

    public int Accessories { get; set; }

    public bool Admin { get; set; }

    public bool? Banned { get; set; }

    public virtual ICollection<FlappySession> FlappySessions { get; set; } = new List<FlappySession>();
}
