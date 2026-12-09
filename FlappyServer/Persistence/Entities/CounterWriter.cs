namespace FlappyServer.Persistence.Entities;

// One high-water mark per server run makes a retried batch idempotent.
public sealed class CounterWriter
{
    public Guid Id { get; init; }
    public long Sequence { get; set; }
}
