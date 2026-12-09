using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace FlappyServer;

/// <summary>One writer per socket. Only complete state snapshots are coalesced.</summary>
internal sealed class GameOutbox(WebSocket socket) : IDisposable
{
    private const int MaxControls = 32;
    private const int MaxSounds = 8;
    private const int SoundLifetimeMs = 250;
    private readonly object _gate = new();
    private readonly Queue<string> _controls = new();
    private readonly Queue<(string Json, long ExpiresAt)> _sounds = new();
    private string? _snapshot;
    private string? _lobby;
    private bool _closeRequested;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<byte> _wake = Channel.CreateBounded<byte>(1);
    public CancellationToken Token => _lifetime.Token;

    public void Control(string json, bool roundBoundary)
    {
        lock (_gate)
        {
            if (_controls.Count >= MaxControls)
            {
                _ = _lifetime.CancelAsync();
                return;
            }
            if (roundBoundary)
            {
                _snapshot = null;
                _sounds.Clear();
            }
            _controls.Enqueue(json);
        }
        _wake.Writer.TryWrite(0);
    }

    public void Lobby(string json)
    {
        lock (_gate) _lobby = json;
        _wake.Writer.TryWrite(0);
    }

    public void Publish(string json)
    {
        lock (_gate) _snapshot = json;
        _wake.Writer.TryWrite(0);
    }

    public void PlaySound(string json)
    {
        lock (_gate)
        {
            if (_sounds.Count == MaxSounds) _sounds.Dequeue();
            _sounds.Enqueue((json, Environment.TickCount64 + SoundLifetimeMs));
        }
        _wake.Writer.TryWrite(0);
    }

    /// <summary>
    /// Ask the writer to close the socket normally once every queued message
    /// has been flushed. The Competitive track uses this when a round ends:
    /// the standings must reach the player first, and the lobby dissolves
    /// after — the client's results screen then offers Return to Menu /
    /// Requeue instead of keeping anyone in the finished lobby.
    /// </summary>
    public void RequestClose()
    {
        lock (_gate) _closeRequested = true;
        _wake.Writer.TryWrite(0);
    }

    public async Task WriteAsync()
    {
        bool closeRequested = false;
        try
        {
            while (await _wake.Reader.WaitToReadAsync(Token))
            {
                _wake.Reader.TryRead(out _);
                while (!Token.IsCancellationRequested && Take() is { } json)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await socket.SendAsync(Encoding.UTF8.GetBytes(json).AsMemory(),
                        WebSocketMessageType.Text, true, timeout.Token);
                }
                lock (_gate) closeRequested = _closeRequested;
                if (closeRequested) break;
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            Stop();
        }
        if (closeRequested)
        {
            // Normal closure AFTER the flush, so the peer receives everything
            // (the round's standings) before the close frame.
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Round over", timeout.Token);
            }
            catch
            {
                try { socket.Abort(); } catch { /* the socket is already gone */ }
            }
        }
    }

    private string? Take()
    {
        lock (_gate)
        {
            if (_controls.TryDequeue(out var control)) return control;
            if (_lobby is { } lobby) { _lobby = null; return lobby; }
            if (_snapshot is { } snapshot) { _snapshot = null; return snapshot; }
            long now = Environment.TickCount64;
            while (_sounds.TryDequeue(out var sound))
                if (now < sound.ExpiresAt) return sound.Json;
            return null;
        }
    }

    public void Stop() => _lifetime.Cancel();
    public void Dispose() => _lifetime.Dispose();
}
