using System;
using System.Collections.Generic;

namespace FlappyServer.Persistence.Entities;

public partial class FlappyAccount
{
    public string Name { get; set; } = null!;

    public string? CrewIdentity { get; set; }

    public string PasswordHash { get; set; } = null!;

    public long Xp { get; set; }

    public string Skin { get; set; } = null!;

    public int Accessories { get; set; }

    public long Coins { get; set; }

    public long CoinPipes { get; set; }

    public string[] OwnedCosmetics { get; set; } = [];

    public int EquippedCosmetics { get; set; }

    public string Theme { get; set; } = Customization.ClassicTheme;

    public bool Admin { get; set; }

    public bool? Banned { get; set; }

    public virtual ICollection<FlappySession> FlappySessions { get; set; } = new List<FlappySession>();
}
