namespace FlappyServer;

internal abstract class SnapshotStore
{
    public virtual bool IsFixture => false;
    public abstract string? Read();
    public abstract void Write(string snapshot);
    public virtual void CompleteImport(Func<string> snapshot) { }
}

internal sealed class MemorySnapshot : SnapshotStore
{
    private string? _snapshot;
    public override bool IsFixture => true;
    public override string? Read() => _snapshot;
    public override void Write(string snapshot) => _snapshot = snapshot;
}
