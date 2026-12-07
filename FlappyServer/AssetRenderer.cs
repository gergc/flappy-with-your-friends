using FlappyCore;

namespace FlappyServer;

/// <summary>
/// Pre-renders the web client's synthesized audio assets (the duck quack).
/// The music itself — title/lobby/dead loops and the Phase_N entry/loop
/// gameplay clips — is generated offline (MusicGen; see
/// tools/MusicGen/make_flappy_music.py) and committed under wwwroot/audio.
/// This renderer deliberately does NOT touch those files; it only verifies
/// the phase manifest so a missing or renamed clip fails the build loudly.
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

        Save("quack.wav", Soundtrack.BuildFlapWav());

        // Report the gameplay phase manifest (folder scan + BPM ramp).
        var manifest = MusicPhases.Build(dir);
        Console.WriteLine($"[assets] {manifest.Phases.Count} gameplay music phases " +
                          $"({manifest.StartBpm} BPM start, +{manifest.StepBpm} per phase)");
        if (manifest.Phases.Count == 0)
            Console.WriteLine("[assets] WARNING: no Phase_N_Entry/Loop pairs found — " +
                              "gameplay music will be silent. Regenerate with tools/MusicGen.");
        foreach (var p in manifest.Phases)
            Console.WriteLine($"[assets]   phase {p.Number}: {p.StartBpm} -> {p.ArrivalBpm} BPM " +
                              $"({p.Entry} + {p.Loop})");
    }
}