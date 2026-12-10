using System.Net.WebSockets;
using System.Text;
using FlappyCore;

namespace FlappyServer;

/// <summary>
/// Competitive matchmaking: instead of one shared lobby, the matchmaker
/// queues signed-in players and spins up as many lobbies as the queue needs.
/// A lobby is grouped around its longest-waiting player and filled with the
/// CLOSEST ratings available (within <see cref="MatchWindow"/> points); once
/// a player has waited longer than <see cref="DefaultWidenAfter"/>, the
/// matchmaker gives up on close matches and deals them into the nearest
/// lobby that will take them, so nobody waits forever for a perfect match.
///
/// Lobbies live and die on demand: an emptied lobby is retired, and a lobby
/// left short-handed by a departure is topped up from the queue first, so a
/// player never ends up stranded waiting for lobbies that will never come.
/// Once matched, a player's lobby behaves exactly like any other Competitive
/// lobby (ready-up, rounds, ratings) — matchmaking only decides who flies
/// together.
/// </summary>
public sealed class Matchmaker : IDisposable
{
    /// <summary>Two ratings this many points apart still count as a close
    /// match.</summary>
    public const double MatchWindow = 300;

    /// <summary>How long a player waits for a close match before the search
    /// widens to any rating.</summary>
    public static readonly TimeSpan DefaultWidenAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultTick = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly List<Ticket> _queue = new();
    private readonly List<Lobby> _lobbies = new();
    private readonly HashSet<string> _activeAccounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string> _log;
    private readonly Leaderboard _leaderboard;
    private readonly Accounts _accounts;
    private readonly CrewRecords? _records;
    private readonly Stats? _stats;
    private readonly string? _serverVersion;
    private readonly GameplaySettings? _gameplay;
    private readonly Ratings _ratings;
    private readonly TimeSpan _widenAfter;
    private readonly TimeSpan _tick;
    private readonly CancellationToken _stopping;
    private readonly CancellationTokenSource _cts;
    private readonly Task _loop;
    private bool _disposed;

    /// <summary>One player waiting in the queue, from socket open to lobby
    /// handoff. `Dispatched` fires when a lobby has been found; the awaiting
    /// <see cref="AcceptAsync"/> then hands the socket to the lobby itself,
    /// so the socket's whole life stays owned by exactly one reader/writer.</summary>
    private sealed class Ticket
    {
        public required WebSocket Socket { get; init; }
        public required string? AccountName { get; init; }
        public required Protocol.JoinMsg Join { get; init; }
        public long EnqueuedAtMs { get; } = Environment.TickCount64;
        /// <summary>The player's Glicko-2 rating, snapshotted at queue time —
        /// the match is judged on the rating they brought with them.</summary>
        public double Rating { get; set; }
        public Lobby? Lobby { get; set; }
        public TaskCompletionSource<bool> Dispatched { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Lobby(GameHub hub)
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public GameHub Hub { get; } = hub;
        public List<Ticket> Players { get; } = [];
        public long VacancySinceMs { get; set; }
    }

    public Matchmaker(Action<string> log, Leaderboard leaderboard, Accounts accounts,
        CrewRecords? records = null, Stats? stats = null, string? serverVersion = null,
        GameplaySettings? gameplay = null, Ratings? ratings = null,
        TimeSpan? widenAfter = null, TimeSpan? tick = null, CancellationToken stopping = default)
    {
        _log = log;
        _leaderboard = leaderboard;
        _accounts = accounts;
        _records = records;
        _stats = stats;
        _serverVersion = serverVersion;
        _gameplay = gameplay;
        _ratings = ratings ?? throw new ArgumentNullException(nameof(ratings));
        _widenAfter = widenAfter ?? DefaultWidenAfter;
        _tick = tick ?? DefaultTick;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        _stopping = _cts.Token;
        _loop = Task.Run(LoopAsync);
    }

    /// <summary>Players currently reachable: the queue plus everyone inside
    /// the live lobbies (for the online counter and /health).</summary>
    public int PlayerCount()
    {
        lock (_gate) return _queue.Count + _lobbies.Sum(l => l.Players.Count);
    }

    /// <summary>Live lobbies right now — the "as many as we need" count.</summary>
    public int LobbyCount() { lock (_gate) return _lobbies.Count; }

    public GameHub.AdminGame[] ActiveGames()
    {
        Lobby[] lobbies;
        lock (_gate) lobbies = _lobbies.ToArray();
        return lobbies.Select(lobby => lobby.Hub.DescribeForAdmin(lobby.Id)).OfType<GameHub.AdminGame>().ToArray();
    }

    public GameHub? FindGame(string id)
    {
        lock (_gate) return _lobbies.Find(lobby => lobby.Id == id)?.Hub;
    }

    /// <summary>Skin/accessory/admin changes must reach players already
    /// matched into lobbies, the same way they reach the Unranked lobby.</summary>
    public void RefreshAppearance(string accountName)
    {
        Lobby[] lobbies;
        lock (_gate)
        {
            var ticket = _queue.Find(t => string.Equals(t.AccountName, accountName, StringComparison.OrdinalIgnoreCase));
            if (ticket != null) ticket.Rating = _ratings.Get(accountName).Rating;
            lobbies = _lobbies.ToArray();
        }
        foreach (var lobby in lobbies) lobby.Hub.RefreshAppearance(accountName);
    }

    /// <summary>
    /// Takes over a ranked-track WebSocket: validates the join (the same gate
    /// the lobby uses), queues the player, and blocks until a lobby has been
    /// found — then hands the socket to that lobby for the rest of the
    /// session. Returns when the lobby session ends (or immediately, for an
    /// invalid join / a player who goes away while queued).
    /// </summary>
    public async Task AcceptAsync(WebSocket socket, string? accountName, Func<bool>? moderated = null, CancellationToken revoked = default)
    {
        Protocol.JoinMsg? join;
        try
        {
            join = Protocol.Deserialize(await GameHub.ReceiveTextAsync(socket, revoked) ?? "")
                as Protocol.JoinMsg;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            return;   // the player went away before joining
        }
        if (GameHub.ValidateJoin(join, accountName, _serverVersion, ranked: true) is { } error)
        {
            await GameHub.SendErrorAsync(socket, error);
            return;
        }

        var ticket = new Ticket
        {
            Socket = socket,
            AccountName = accountName,
            Join = join!,
            Rating = _ratings.Get(accountName).Rating,
        };
        bool admitted;
        int queued;
        lock (_gate)
        {
            admitted = !revoked.IsCancellationRequested && _activeAccounts.Add(accountName!);
            if (admitted) _queue.Add(ticket);
            queued = _queue.Count;
        }
        if (!admitted)
        {
            await GameHub.SendErrorAsync(socket, "This account is already in Competitive.");
            return;
        }
        _log($"'{accountName}' entered the competitive queue. ({queued} waiting)");

        try
        {
            // Observe disconnects as soon as they happen. Hand the pending
            // read to the hub when matched so neither reader aborts the socket.
            var incoming = ReceiveQueuedAsync(socket);
            while (await Task.WhenAny(ticket.Dispatched.Task, incoming) == incoming)
            {
                if (await incoming is null) return;
                incoming = ReceiveQueuedAsync(socket);
            }
            await ticket.Dispatched.Task;
            await ticket.Lobby!.Hub.HandleAsync(socket, accountName, ticket.Join, incoming, moderated, revoked: revoked);
        }
        catch (TaskCanceledException)
        {
            return;   // shut down, or the formation pass dropped a dead socket
        }
        finally
        {
            lock (_gate)
            {
                _queue.Remove(ticket);
                _activeAccounts.Remove(accountName!);
                if (ticket.Lobby is { } lobby)
                {
                    lobby.Players.Remove(ticket);
                    if (lobby.Players.Count == 1) lobby.VacancySinceMs = Environment.TickCount64;
                }
            }
        }
    }

    private static async Task<string?> ReceiveQueuedAsync(WebSocket socket)
    {
        try { return await GameHub.ReceiveTextAsync(socket, CancellationToken.None); }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            return null;
        }
    }

    private async Task LoopAsync()
    {
        using var timer = new PeriodicTimer(_tick);
        try
        {
            while (await timer.WaitForNextTickAsync(_cts.Token))
            {
                RetireEmptyLobbies();
                await UpdateQueuedStatusAsync();
                FormLobbies();
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Lobbies whose last player left are dropped — the next match
    /// simply spins up a fresh hub, so nothing accumulates while idle.</summary>
    private void RetireEmptyLobbies()
    {
        List<Lobby> empty;
        lock (_gate)
        {
            empty = _lobbies.Where(l => l.Players.Count == 0).ToList();
            foreach (var lobby in empty) _lobbies.Remove(lobby);
        }
        if (empty.Count > 0) _log("Retired an emptied competitive lobby.");
    }

    /// <summary>Queue status for every player still waiting, so the client
    /// can show how long the search has been running and whether it widened.
    /// Sent from the loop thread only: a ticket here is by definition not
    /// dispatched yet, so no lobby outbox can be writing to the socket.</summary>
    private async Task UpdateQueuedStatusAsync()
    {
        Ticket[] queued;
        long now = Environment.TickCount64;
        lock (_gate) queued = _queue.ToArray();
        foreach (var ticket in queued)
        {
            if (ticket.Socket.State != WebSocketState.Open) continue;
            long waited = now - ticket.EnqueuedAtMs;
            var json = Protocol.Serialize(new Protocol.MatchmakingMsg
            {
                Queued = queued.Length,
                WaitingMs = waited,
                Widened = waited >= _widenAfter.TotalMilliseconds,
            });
            try
            {
                using var timeout = new CancellationTokenSource(SendTimeout);
                await ticket.Socket.SendAsync(Encoding.UTF8.GetBytes(json),
                    WebSocketMessageType.Text, true, timeout.Token);
            }
            catch { /* the socket died between queueing and this sweep */ }
        }
    }

    private void FormLobbies()
    {
        bool formed;
        do
        {
            formed = false;
            lock (_gate)
            {
                long now = Environment.TickCount64;
                // Sockets that closed while queued can never fly: drop them so
                // they stop blocking the players behind them, and release their
                // parked AcceptAsync so the connection is closed out.
                var stale = _queue.Where(t => t.Socket.State != WebSocketState.Open).ToArray();
                foreach (var ticket in stale)
                {
                    _queue.Remove(ticket);
                    ticket.Dispatched.TrySetCanceled();
                }

                // The remaining player's replacement search starts when the seat opens.
                // As with a new pair, the longer of the two waits determines the window.
                foreach (var lobby in _lobbies.ToArray())
                {
                    if (lobby.Players.Count != 1 || !lobby.Hub.CanTopUp || _queue.Count == 0) continue;
                    var remainingRating = _ratings.Get(lobby.Players[0].AccountName).Rating;
                    var pick = _queue
                        .Where(t => Math.Abs(t.Rating - remainingRating) <= MatchWindow
                            || now - Math.Min(t.EnqueuedAtMs, lobby.VacancySinceMs) >= _widenAfter.TotalMilliseconds)
                        .OrderBy(t => Math.Abs(t.Rating - remainingRating))
                        .ThenBy(t => t.EnqueuedAtMs)
                        .FirstOrDefault();
                    if (pick is null) continue;
                    _queue.Remove(pick);
                    Dispatch(pick, lobby);
                    _log($"'{pick.AccountName}' topped up a short-handed competitive lobby.");
                    formed = true;
                    break;
                }
                if (formed) continue;

                // 2) New lobbies: the longest-waiting player seeds the next
                //    lobby, filled with the closest ratings available. Their
                //    wait decides how wide the search may be — past
                //    WidenAfter the window opens completely and the nearest
                //    opponents win, whatever the rating gap.
                foreach (var seed in _queue.OrderBy(t => t.EnqueuedAtMs).ToArray())
                {
                    bool widened = now - seed.EnqueuedAtMs >= _widenAfter.TotalMilliseconds;
                    double window = widened ? double.PositiveInfinity : MatchWindow;
                    var mates = _queue
                        .Where(t => !ReferenceEquals(t, seed) && Math.Abs(t.Rating - seed.Rating) <= window)
                        .OrderBy(t => Math.Abs(t.Rating - seed.Rating))
                        .ThenBy(t => t.EnqueuedAtMs)
                        .Take(Protocol.CompetitivePlayers - 1)
                        .ToArray();
                    if (mates.Length < Protocol.MinPlayers - 1) continue;   // seed waits on; try the next waiter

                    var group = new[] { seed }.Concat(mates).ToArray();
                    foreach (var ticket in group) _queue.Remove(ticket);
                    var lobby = new Lobby(CreateHub());
                    _lobbies.Add(lobby);
                    foreach (var ticket in group) Dispatch(ticket, lobby);
                    _log($"Matched {group.Length} players ({string.Join(", ", group.Select(t => t.AccountName))}) " +
                         $"into a new competitive lobby{(widened ? " — search widened." : ".")}");
                    formed = true;
                    break;   // re-snapshot the queue for the next lobby
                }
            }
        } while (formed);
    }

    /// <summary>Hands a ticket to its lobby: the parked <see cref="AcceptAsync"/>
    /// wakes and starts the lobby session on the socket. Called under _gate;
    /// the continuation runs on the thread pool.</summary>
    private static void Dispatch(Ticket ticket, Lobby lobby)
    {
        ticket.Lobby = lobby;
        lobby.Players.Add(ticket);
        ticket.Dispatched.TrySetResult(true);
    }

    private GameHub CreateHub() =>
        new(_log, _leaderboard, _accounts, _records, _stats, _serverVersion, _gameplay, _ratings, stopping: _stopping);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        List<Ticket> stranded;
        lock (_gate)
        {
            stranded = _queue.ToList();
            _queue.Clear();
        }
        // Nobody is coming for queued players anymore: release their
        // AcceptAsync so the hosting pipeline can close the sockets.
        foreach (var ticket in stranded) ticket.Dispatched.TrySetCanceled();
        try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { /* shutting down */ }
        _cts.Dispose();
    }
}
