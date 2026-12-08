namespace FlappyServer;

/// <summary>
/// The competitive bird-rank ladder: ten bird-named tiers climbed with the
/// Glicko-2 rating earned in Competitive rounds. A rank is the highest tier
/// whose minimum rating the player has reached; new accounts start at 1500
/// (Toucan, the middle bird). GET /api/ranks serves the ladder to clients.
/// </summary>
public sealed record BirdRank(string Id, string Name, double MinRating);

public static class BirdRanks
{
    public static readonly IReadOnlyList<BirdRank> All = new BirdRank[]
    {
        new("sparrow",   "Sparrow",   0),
        new("wren",      "Wren",      1100),
        new("finch",     "Finch",     1200),
        new("starling",  "Starling",  1300),
        new("puffin",    "Puffin",    1400),
        new("toucan",    "Toucan",    1500),
        new("macaw",     "Macaw",     1600),
        new("cockatoo",  "Cockatoo",  1700),
        new("peacock",   "Peacock",   1800),
        new("albatross", "Albatross", 1900),
    };

    /// <summary>The rank a rating sits in: the highest tier the rating reaches.</summary>
    public static BirdRank For(double rating)
    {
        var rank = All[0];
        foreach (var tier in All)
            if (rating >= tier.MinRating) rank = tier;
        return rank;
    }
}