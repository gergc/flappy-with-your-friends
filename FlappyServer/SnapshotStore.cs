namespace FlappyServer;

internal abstract class SnapshotStore
{
    private readonly HashSet<Guid> _fixtureDuels = new();

    public virtual bool IsFixture => false;
    public abstract string? Read();
    public abstract void Write(string snapshot);
    public virtual void CompleteImport(Func<string> snapshot) { }
    public virtual bool TryWriteDuel(string snapshot, Ratings.Duel duel)
    {
        if (!IsFixture) throw new NotSupportedException();
        if (_fixtureDuels.Contains(duel.Id)) return false;
        Write(snapshot);
        _fixtureDuels.Add(duel.Id);
        return true;
    }
}

internal sealed class MemorySnapshot : SnapshotStore
{
    private string? _snapshot;
    public override bool IsFixture => true;
    public override string? Read() => _snapshot;
    public override void Write(string snapshot) => _snapshot = snapshot;
}
