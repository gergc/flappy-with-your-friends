using FlappyCore;

namespace FlappyServer;

/// <summary>
/// The bird-skin catalog. Every skin has an id the client renders and an
/// unlock level: the account must be at least that level to equip it. The
/// client fetches this list over GET /api/skins, so adding a skin here (and a
/// matching model in wwwroot/js/birds.js) is all the server needs.
///
/// Special skins carry a RequiresAccessory flag instead of relying on a
/// level: they equip only for accounts the admins granted that accessory,
/// they are optional (any regular skin can still be equipped over them), and
/// the client lists them at the front of the catalog labelled "Special".
/// </summary>
public sealed record SkinInfo(string Id, string Name, int UnlockLevel,
    BirdAccessory RequiresAccessory = BirdAccessory.None)
{
    /// <summary>True when the skin is unlocked by an accessory, not by level.</summary>
    public bool Special => RequiresAccessory != BirdAccessory.None;
}

public static class Skins
{
    public static readonly IReadOnlyList<SkinInfo> All = new SkinInfo[]
    {
        new("liopleurodon", "Liopleurodon", 0, BirdAccessory.Liopleurodon),
        new("default", "Classic", 0),
        new("pigeon", "Pigeon", 10),
        new("robin", "Robin", 20),
        new("cardinal", "Cardinal", 30),
        new("raven", "Raven", 40),
        new("falcon", "Falcon", 50),
        new("goose", "Goose", 55),
        new("hawk", "Hawk", 60),
        new("eagle", "Eagle", 70),
        new("albatross", "Albatross", 80),
        new("cassowary", "Cassowary", 90),
        new("ostrich", "Ostrich", 100),
        new("quetzalcoatlus", "Quetzalcoatlus", 150),
    };

    public const string DefaultId = "default";

    public static SkinInfo? Find(string? id) =>
        All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
}
