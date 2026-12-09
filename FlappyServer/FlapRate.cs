using FlappyCore;

namespace FlappyServer;

internal static class FlapRate
{
    private const int MaxFlapsPerSecond = 20;

    // Callers submit frames in ascending order on their authoritative timeline.
    public static bool TryAccept(Queue<int> recent, int frame)
    {
        while (recent.TryPeek(out int previous) && frame - previous >= GameSim.TickRate)
            recent.Dequeue();
        if (recent.Count >= MaxFlapsPerSecond) return false;
        recent.Enqueue(frame);
        return true;
    }
}
