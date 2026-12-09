namespace FlappyServer;

internal abstract class SnapshotStore
{
    private readonly Dictionary<Guid, Ratings.Duel> _fixtureDuels = new();

    public virtual IReadOnlyList<Ratings.Duel> ReadHistory(string player, long offset, int limit) =>
        offset >= _fixtureDuels.Count ? [] : _fixtureDuels.Values
            .Where(d => d.PlayerOne == player || d.PlayerTwo == player)
            .OrderByDescending(d => d.WhenUtc).ThenByDescending(d => d.Id)
            .Skip((int)offset).Take(limit).ToArray();

    public virtual FlappyCore.Protocol.HeadToHead ReadHeadToHead(string player, string opponent)
    {
        var results = _fixtureDuels.Values
            .Where(d => (d.PlayerOne == player && d.PlayerTwo == opponent) ||
                        (d.PlayerTwo == player && d.PlayerOne == opponent))
            .Select(d => Ratings.ResultFor(d.Outcome, d.PlayerOne == player)).ToArray();
        return new(results.LongCount(r => r == "Win"), results.LongCount(r => r == "Loss"));
    }

    public virtual bool IsFixture => false;
    public abstract string? Read();
    public abstract void Write(string snapshot);
    public virtual void CompleteImport(Func<string> snapshot) { }
    public virtual bool TryWriteDuel(string snapshot, Ratings.Duel duel)
    {
        if (!IsFixture) throw new NotSupportedException();
        if (_fixtureDuels.ContainsKey(duel.Id)) return false;
        Write(snapshot);
        _fixtureDuels.Add(duel.Id, duel);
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
