using System.Text.Json;
using FlappyCore;

namespace FlappyServer;

/// <summary>
/// Pre-renders the web client's audio: every soundtrack (with a baked
/// overlap-add loop point so browser loop=true wraps are inaudible), the
/// duck quack, and the bar-start table used for tempo-matched crossfades.
/// Run once at build time: FlappyServer --render-assets &lt;wwwroot-dir&gt;.
/// </summary>
public static class AssetRenderer
{
    public static void Render(string wwwroot)
    {
        var dir = Path.Combine(wwwroot, "audio");
        Directory.CreateDirectory(dir);

        void Save(string name, byte[] wav)
        {
            var path = Path.Combine(dir, name);
            File.WriteAllBytes(path, wav);
            Console.WriteLine($"[assets] {name} ({wav.Length / 1024} KB)");
        }

        Save("menu.wav", Soundtrack.BakeSeamlessLoop(Soundtrack.BuildLoopWav()));
        Save("waiting.wav", Soundtrack.BakeSeamlessLoop(Soundtrack.BuildWaitingWav()));
        Save("sad.wav", Soundtrack.BakeSeamlessLoop(Soundtrack.BuildSadWav()));
        Save("quack.wav", Soundtrack.BuildFlapWav());

        // Gameplay variants: cap = 140 + 11 per difficulty level, capped 250,
        // matching GameSim.MusicBpmPerLevel on the client side.
        var bars = new Dictionary<string, double[]>();
        for (int level = 0; level <= 10; level++)
        {
            int cap = Math.Min(250, 140 + level * GameSim.MusicBpmPerLevel);
            var (wav, barStarts) = Soundtrack.BuildGameplayWav(Soundtrack.Rate, cap);
            Save($"gameplay_{cap}.wav", Soundtrack.BakeSeamlessLoop(wav));
            bars[$"gameplay_{cap}"] = barStarts;
        }

        File.WriteAllText(Path.Combine(dir, "bars.json"), JsonSerializer.Serialize(bars));
        Console.WriteLine($"[assets] bars.json ({bars.Count} variants)");
    }
}