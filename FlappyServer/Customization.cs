using FlappyCore;

namespace FlappyServer;

public static class Customization
{
    public const string ClassicTheme = "classic";
    public const int PipesPerMilestone = 25;
    public const int MilestoneCoins = 5;

    public sealed record Item(string Id, string Name, string Slot, int Price,
        BirdAccessory Accessory = BirdAccessory.None);

    public static readonly IReadOnlyList<Item> Items =
    [
        new("cloud-cap", "Cloud Cap", "head", 35, BirdAccessory.CloudCap),
        new("berry-beanie", "Berry Beanie", "head", 45, BirdAccessory.BerryBeanie),
        new("flight-goggles", "Flight Goggles", "face", 40, BirdAccessory.FlightGoggles),
        new("stardust", "Stardust Trail", "trail", 65, BirdAccessory.Stardust),
        new(ClassicTheme, "Classic", "theme", 0),
        new("golden-hour", "Golden Hour", "theme", 55),
        new("night-flight", "Night Flight", "theme", 80),
    ];

    public static Item? Find(string? id) => Items.FirstOrDefault(item => item.Id == id);
}
