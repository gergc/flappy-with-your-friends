namespace FlappyServer.Persistence.Entities;

public sealed class StoreOrder
{
    public required string Category { get; set; }
    public required string[] ItemIds { get; set; }
}
