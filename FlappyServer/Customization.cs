using FlappyCore;

namespace FlappyServer;

public static class Customization
{
    public const string ClassicTheme = "classic";
    public const int PipesBeforeCoins = 10;
    public const int PipesPerMilestone = 25;
    public const int MilestoneCoins = 5;

    public sealed record Item(string Id, string Name, string Slot, int Price,
        BirdAccessory Accessory = BirdAccessory.None)
    {
        public bool IsStoreItem { get; } = Price > 0;
    }

    public static readonly IReadOnlyList<Item> Items =
    [
        new("cloud-cap", "Cloud Cap", "head", 350, BirdAccessory.CloudCap),
        new("berry-beanie", "Berry Beanie", "head", 450, BirdAccessory.BerryBeanie),
        new("flight-goggles", "Flight Goggles", "face", 400, BirdAccessory.FlightGoggles),
        new("stardust", "Stardust Trail", "trail", 650, BirdAccessory.Stardust),
        new("dawnblade", "Dawnblade", "hand", 750, BirdAccessory.Dawnblade),
        new("lantern", "Firefly Lantern", "hand", 600, BirdAccessory.Lantern),
        new("lollipop", "Berry Swirl Pop", "hand", 350, BirdAccessory.Lollipop),
        new("pennant", "Race Pennant", "hand", 450, BirdAccessory.Pennant),
        new("sunflower", "Sunflower", "hand", 400, BirdAccessory.Sunflower),
        new("ember", "Ember Wake", "trail", 650, BirdAccessory.Ember),
        new("bubble", "Bubble Parade", "trail", 500, BirdAccessory.Bubble),
        new("aurora", "Aurora Ribbon", "trail", 850, BirdAccessory.Aurora),
        new("petal", "Cherry Petals", "trail", 650, BirdAccessory.Petal),
        new("pulse", "Arcade Pulse", "trail", 750, BirdAccessory.Pulse),
        new(ClassicTheme, "Classic", "theme", 0),
        new("golden-hour", "Golden Hour", "theme", 550),
        new("winter", "Winter", "theme", 800),
        new("underwater", "Underwater", "theme", 800),
        new("cityscape", "Cityscape", "theme", 800),
        new("night-flight", "Night Flight", "theme", 800),
    ];

    public sealed record AdminEdit(string? Skin, Dictionary<string, string?>? Slots, Dictionary<string, bool>? Ownership)
    {
        public string? Validate()
        {
            if (Skin != null && Skins.Find(Skin) == null) return "Unknown bird skin.";
            foreach (var (id, _) in Ownership ?? [])
                if (Find(id) is not { Price: > 0 }) return "Choose a shop item to grant or remove.";
            foreach (var (slot, id) in Slots ?? [])
            {
                if (!Items.Any(item => item.Slot == slot)) return "Unknown customization slot.";
                if (id == null && slot != "theme") continue;
                if (Find(id) is not { } item || item.Slot != slot) return "Choose an item from the correct slot.";
                if (Ownership?.TryGetValue(item.Id, out var granted) == true && !granted)
                    return "An equipped item must be owned.";
            }
            return null;
        }
    }

    public static Item? Find(string? id) => Items.FirstOrDefault(item => item.Id == id);

    internal static string StoreCategory(Item item) => item.Slot switch { "theme" => "themes", "trail" => "trails", _ => "accessories" };

    internal static Item[] OrderStoreItems(IEnumerable<Item> items, IReadOnlyDictionary<string, string[]> orders) =>
        items.OrderBy(item => item.Slot switch { "theme" => 2, "trail" => 1, _ => 0 }).ThenBy(item =>
        {
            var index = orders.TryGetValue(StoreCategory(item), out var ids) ? Array.IndexOf(ids, item.Id) : -1;
            return index < 0 ? int.MaxValue : index;
        }).ToArray();
}
