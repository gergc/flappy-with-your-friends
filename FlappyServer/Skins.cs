namespace FlappyServer;

/// <summary>
/// The bird-skin catalog. Every skin has an id the client renders and an
/// unlock level: the account must be at least that level to equip it. The
/// client fetches this list over GET /api/skins, so adding a skin here (and a
/// matching palette in wwwroot/js/render.js) is all the server needs.
/// </summary>
public sealed record SkinInfo(string Id, string Name, int UnlockLevel);

public static class Skins
{
    public static readonly IReadOnlyList<SkinInfo> All = new SkinInfo[]
    {
        new("default", "Classic", 0),
        new("emerald", "Emerald", 10),
    };

    public const string DefaultId = "default";

    public static SkinInfo? Find(string? id) =>
        All.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
}