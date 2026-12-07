using System.Text.RegularExpressions;

namespace FlappyServer;

/// <summary>
/// Gameplay music phase manifest. The phase list is DERIVED by scanning the
/// audio folder for <c>Phase_N_Entry.wav</c> / <c>Phase_N_Loop.wav</c> pairs —
/// any number of recorded phases is supported, nothing is hard-coded. Each
/// phase's entry accelerates from its start BPM to its arrival BPM, and each
/// phase's arrival BPM is the next phase's start BPM.
///
/// The ramp is configurable for difficulty tuning via environment variables:
///   FWYF_MUSIC_START_BPM — phase 1 entry start tempo (default 116)
///   FWYF_MUSIC_BPM_STEP  — BPM added per phase          (default 12)
/// The recordings themselves carry the ramps; this data is what the client
/// (and any tuning tooling) reads to know what was recorded.
/// </summary>
public static class MusicPhases
{
    public const int DefaultStartBpm = 116;
    public const int DefaultStepBpm = 12;

    public sealed record Phase(int Number, string Entry, string Loop, int StartBpm, int ArrivalBpm);
    public sealed record Manifest(IReadOnlyList<Phase> Phases, int StartBpm, int StepBpm);

    private static readonly Regex EntryRx = new(@"^Phase_(\d+)_Entry\.wav$", RegexOptions.IgnoreCase);
    private static readonly Regex LoopRx = new(@"^Phase_(\d+)_Loop\.wav$", RegexOptions.IgnoreCase);

    public static Manifest Build(string audioDir)
    {
        int start = EnvInt("FWYF_MUSIC_START_BPM", DefaultStartBpm);
        int step = EnvInt("FWYF_MUSIC_BPM_STEP", DefaultStepBpm);

        var phases = new List<Phase>();
        if (Directory.Exists(audioDir))
        {
            var entries = new Dictionary<int, string>();
            var loops = new Dictionary<int, string>();
            foreach (var file in Directory.EnumerateFiles(audioDir))
            {
                var name = Path.GetFileName(file);
                var me = EntryRx.Match(name);
                if (me.Success) { entries[int.Parse(me.Groups[1].Value)] = name; continue; }
                var ml = LoopRx.Match(name);
                if (ml.Success) loops[int.Parse(ml.Groups[1].Value)] = name;
            }
            // A phase only counts when BOTH its entry and its loop exist.
            // Names are reported WITHOUT the .wav extension — the client
            // fetches 'audio/<name>.wav' uniformly for every clip.
            foreach (var n in entries.Keys.OrderBy(k => k))
                if (loops.TryGetValue(n, out var loop))
                    phases.Add(new Phase(n,
                        Path.GetFileNameWithoutExtension(entries[n]),
                        Path.GetFileNameWithoutExtension(loop),
                        start + step * (n - 1), start + step * n));
        }
        return new Manifest(phases, start, step);
    }

    private static int EnvInt(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var v) && v > 0 ? v : fallback;
}