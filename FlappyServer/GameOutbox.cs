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

    public async Task WriteAsync()
    {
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
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            Stop();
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
