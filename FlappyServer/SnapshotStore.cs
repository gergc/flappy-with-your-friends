namespace FlappyServer;

internal abstract class SnapshotStore
{
    protected readonly Dictionary<Guid, Ratings.Duel> _fixtureDuels = new();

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

    /// <summary>Carry a renamed player's duel history rows across (admin
    /// rename). Stores without duel rows can leave this a no-op.</summary>
    public virtual void RenameDuelPlayer(string oldName, string newName) { }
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

    public override void RenameDuelPlayer(string oldName, string newName)
    {
        foreach (var id in _fixtureDuels.Keys.ToArray())
        {
            var duel = _fixtureDuels[id];
            var one = string.Equals(duel.PlayerOne, oldName, StringComparison.OrdinalIgnoreCase);
            var two = string.Equals(duel.PlayerTwo, oldName, StringComparison.OrdinalIgnoreCase);
            if (one || two)
                _fixtureDuels[id] = duel with
                {
                    PlayerOne = one ? newName : duel.PlayerOne,
                    PlayerTwo = two ? newName : duel.PlayerTwo,
                };
        }
    }
}
