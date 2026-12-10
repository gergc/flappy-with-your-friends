namespace FlappyServer.Persistence.Entities;

public sealed class StorePrice
{
    public required string ItemId { get; set; }
    public int Price { get; set; }
}
