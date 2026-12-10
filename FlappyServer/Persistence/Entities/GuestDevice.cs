namespace FlappyServer.Persistence.Entities;

public sealed class GuestDevice
{
    public DateTime LastActiveUtc { get; set; }
    public required string TokenHash { get; init; }
    public required string DisplayName { get; init; }
}
