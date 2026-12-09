namespace FlappyServer.Persistence.Entities;

public sealed class GuestDevice
{
    public required string TokenHash { get; init; }
    public required string DisplayName { get; init; }
}
