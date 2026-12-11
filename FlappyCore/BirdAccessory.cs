namespace FlappyCore;

[Flags]
public enum BirdAccessory
{
    None = 0,
    DetroitCap = 1,
    MagicWand = 2,
    Liopleurodon = 4,
    Bacon = 8,
    Coffee = 16,
    CloudCap = 32,
    BerryBeanie = 64,
    FlightGoggles = 128,
    Stardust = 256,
    Dawnblade = 512,
    Lantern = 1024,
    Lollipop = 2048,
    Pennant = 4096,
    Sunflower = 8192,
    Ember = 16384,
    Bubble = 32768,
    Aurora = 65536,
    Petal = 131072,
    Pulse = 262144,
    StarShades = 1 << 19,
    SharkFin = 1 << 20,
    AntennaHeadband = 1 << 21,
    Pinwheel = 1 << 22,
    PaperPlanes = 1 << 23,
    MoreBirds = 1 << 24,
}
