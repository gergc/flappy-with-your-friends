namespace FlappyServer;

public sealed record RunRewards(int MaxCoins, decimal XpMultiplier, int CoinsPerLevel, decimal CoinMultiplier)
{
    public long ScaleCoins(long amount) => (long)decimal.Floor(amount * CoinMultiplier);
}

internal static class StoreRewards
{
    internal sealed record Field(string Key, string Label, string Group, decimal DefaultValue, decimal Step, decimal Max, decimal Min = 0, bool Optional = false);
    public static readonly Field[] Fields = BuildFields();

    private static Field[] BuildFields()
    {
        var fields = new List<Field> { new("levelCoins", "Coins per level gained", "Level rewards", 25, 1, int.MaxValue) };
        foreach (var (key, label, multiplier, cap) in new[] {
            ("easy", "Single Player · Easy", 1m, 25), ("hard", "Single Player · Hard", 1.5m, 25),
            ("quick", "Quick Play", 1.2m, 30), ("ranked", "Ranked 1v1", 2m, 30), ("private", "Private lobbies", .5m, 30) })
        {
            fields.Add(new(key + "Cap", "Maximum pipe coins per run", label, cap, 1, int.MaxValue));
            fields.Add(new(key + "Coins", "Coin multiplier", label, multiplier, .01m, 100));
            fields.Add(new(key + "Xp", "XP multiplier", label, multiplier, .01m, 100));
        }
        return fields.ToArray();
    }
}
