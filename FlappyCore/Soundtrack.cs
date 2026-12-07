namespace FlappyCore;

/// <summary>
/// Procedurally generated chiptune soundtrack — no audio assets. Each track
/// is synthesized into a 16-bit PCM WAV. Shared by the server (which
/// pre-renders the web client's audio files) and any test harness.
/// </summary>
public static class Soundtrack
{
    public const int Rate = 22050;

    // ----- shared synth helpers -----

    private static void Tone(double[] buf, int total, int rate, double start, double dur,
        double freq, int wave, double gain, double decay = 2.5)
    {
        int s0 = (int)(start * rate);
        if (s0 < 0) s0 = 0;
        int s1 = Math.Min(total, (int)((start + dur) * rate));
        for (int i = s0; i < s1; i++)
        {
            double t = (i - s0) / (double)rate;
            double env = Math.Min(1, t / 0.008) * Math.Exp(-decay * t / dur);
            double phase = 2 * Math.PI * freq * t;
            double v = wave switch
            {
                0 => Math.Tanh(2.5 * Math.Sin(phase)),          // soft square (lead)
                1 => 2 / Math.PI * Math.Asin(Math.Sin(phase)),  // triangle (bass)
                _ => Math.Sin(phase),                            // sine (soft)
            };
            buf[i] += v * gain * env;
        }
    }

    private static void Noise(double[] buf, int total, int rate, double start, double dur, double gain)
    {
        int s0 = (int)(start * rate);
        int s1 = Math.Min(total, (int)((start + dur) * rate));
        var rnd = new Random(s0 * 31 + 7);
        for (int i = s0; i < s1; i++)
        {
            double t = (i - s0) / (double)rate;
            buf[i] += (rnd.NextDouble() * 2 - 1) * gain * Math.Exp(-t * 180);
        }
    }

    private static void Kick(double[] buf, int total, int rate, double start, double gain = 0.22)
    {
        int s0 = (int)(start * rate);
        int s1 = Math.Min(total, s0 + (int)(0.09 * rate));
        for (int i = s0; i < s1; i++)
        {
            double t = (i - s0) / (double)rate;
            double env = Math.Exp(-t * 40);
            double freq = 110 - 65 * (t / 0.09); // downward sweep
            buf[i] += Math.Sin(2 * Math.PI * freq * t) * gain * env;
        }
    }

    public static byte[] EncodeWav(double[] samples, int rate, double master)
    {
        var data = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            double v = Math.Clamp(samples[i] * master, -1, 1);
            short s = (short)(v * 32767);
            data[i * 2] = (byte)(s & 0xFF);
            data[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        void Tag(string s) => w.Write(System.Text.Encoding.ASCII.GetBytes(s));
        Tag("RIFF");
        w.Write(36 + data.Length);
        Tag("WAVE");
        Tag("fmt ");
        w.Write(16);
        w.Write((short)1);              // PCM
        w.Write((short)1);              // mono
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        Tag("data");
        w.Write(data.Length);
        w.Write(data);
        w.Flush();
        return ms.ToArray();
    }

    private static double Freq(int midi) => 440 * Math.Pow(2, (midi - 69) / 12.0);

    // ----- 1. menu / title: the original friendly pop loop -----
    public static byte[] BuildLoopWav(int rate = Rate)
    {
        const double bpm = 132;
        double beat = 60.0 / bpm;
        int[] progression = { 48, 55, 57, 53, 48, 55, 53, 55 }; // C G Am F, twice
        int bars = progression.Length;
        int total = (int)Math.Ceiling(bars * 4 * beat * rate);
        var buf = new double[total];

        for (int bar = 0; bar < bars; bar++)
        {
            int root = progression[bar];
            double barStart = bar * 4 * beat;
            int[] chord = { root + 12, root + 16, root + 19, root + 24 };
            int[] pattern = { 0, 2, 1, 3, 2, 1, 0, 2 };

            for (int b = 0; b < 4; b++)
            {
                double t0 = barStart + b * beat;
                Kick(buf, total, rate, t0);
                Tone(buf, total, rate, t0, beat * 0.95, Freq(root - 12), 1, 0.22);
                Noise(buf, total, rate, t0 + beat / 2, 0.04, 0.06);
            }
            for (int e = 0; e < 8; e++)
                Tone(buf, total, rate, barStart + e * beat / 2, beat / 2 * 0.85, Freq(chord[pattern[e]]), 0, 0.13);
        }
        return EncodeWav(buf, rate, 0.9);
    }

    // ----- 2. waiting room: short, intense, minor-key drive -----
    public static byte[] BuildWaitingWav(int rate = Rate)
    {
        const double bpm = 156;
        double beat = 60.0 / bpm;
        int[] progression = { 45, 45, 41, 43 }; // A A F G (minor tension)
        int bars = progression.Length;
        int total = (int)Math.Ceiling(bars * 4 * beat * rate);
        var buf = new double[total];

        for (int bar = 0; bar < bars; bar++)
        {
            int root = progression[bar];
            double barStart = bar * 4 * beat;
            int[] chord = { root + 12, root + 15, root + 19, root + 24 }; // minor third = tense
            int[] pattern = { 0, 1, 2, 3, 2, 1, 0, 1 };

            for (int b = 0; b < 4; b++)
            {
                double t0 = barStart + b * beat;
                Kick(buf, total, rate, t0, 0.26);
                // driving eighth-note bass
                for (int e = 0; e < 2; e++)
                    Tone(buf, total, rate, t0 + e * beat / 2, beat / 2 * 0.9, Freq(root - 12), 1, 0.2, decay: 3.5);
                Noise(buf, total, rate, t0 + beat / 2, 0.03, 0.07);
            }
            for (int e = 0; e < 8; e++)
                Tone(buf, total, rate, barStart + e * beat / 2, beat / 2 * 0.8, Freq(chord[pattern[e]]), 0, 0.11, decay: 3.5);
        }
        return EncodeWav(buf, rate, 0.9);
    }

    // ----- 3. gameplay: the in-game song (distinct from the menu theme) -----
    // A driving Andalusian loop (Am G F E) with four-on-the-floor kick,
    // backbeat snare, octave tuba bass and a 16th-note arpeggio — darker and
    // busier than the menu's cheerful loop. Tempo is constant per variant;
    // the difficulty ramp raises the cap and players crossfade variants on
    // the same bar, so BPM climbs smoothly as the game progresses.
    public static (byte[] Wav, double[] BarStarts) BuildGameplayWav(int rate = Rate, int capBpm = 140)
    {
        int[] roots = { 57, 55, 53, 52 };            // A3 G3 F3 E3
        bool[] minor = { true, false, false, false };
        int bars = 8;
        double beat = 60.0 / capBpm;
        var barStart = new double[bars + 1];
        for (int bar = 0; bar < bars; bar++)
            barStart[bar + 1] = barStart[bar] + 4 * beat;
        int total = (int)Math.Ceiling(barStart[bars] * rate);
        var buf = new double[total];

        for (int bar = 0; bar < bars; bar++)
        {
            int r = roots[bar % 4];
            int[] ch = { r, r + (minor[bar % 4] ? 3 : 4), r + 7, r + 12 };
            double bs = barStart[bar];

            for (int b = 0; b < 4; b++)
            {
                double t0 = bs + b * beat;
                Kick(buf, total, rate, t0, 0.22);                              // four on the floor
                if (b == 1 || b == 3) Noise(buf, total, rate, t0, 0.09, 0.14); // backbeat snare
                for (int h = 0; h < 2; h++)                                     // eighth hats
                    Noise(buf, total, rate, t0 + h * beat / 2, 0.03, h == 1 ? 0.06 : 0.04);
                for (int e = 0; e < 2; e++)                                     // octave tuba bass
                    Tone(buf, total, rate, t0 + e * beat / 2, beat / 2 * 0.9,
                         Freq(r - 12 + (e == 1 ? 12 : 0)), 1, 0.2);
            }
            for (int s16 = 0; s16 < 16; s16++)                                  // 16th arpeggio lead
                Tone(buf, total, rate, bs + s16 * beat / 4, beat / 4 * 0.8,
                     Freq(ch[s16 % 4]), 0, 0.1);
            if (bar == 3 || bar == 7)                                           // fill before the turn
                for (int f = 0; f < 8; f++)
                    Noise(buf, total, rate, bs + 3 * beat + f * beat / 8, 0.03, 0.05 + 0.012 * f);
        }
        return (EncodeWav(buf, rate, 0.9), barStart);
    }

    // ----- 4. death: very sad, slow, sparse -----
    public static byte[] BuildSadWav(int rate = Rate)
    {
        const double bpm = 66;
        double beat = 60.0 / bpm;
        int total = (int)Math.Ceiling(16 * beat * rate); // 4 bars of long notes
        var buf = new double[total];

        // A slow descending lament over Am - F - C - E.
        int[] roots = { 45, 41, 48, 52 };
        (int Note, double Beats)[] melody =
        {
            (76, 2), (72, 2), (74, 2), (72, 2),
            (69, 2), (65, 2), (64, 3), (0, 1),
            (67, 2), (64, 2), (65, 2), (64, 2),
            (63, 4), (0, 4),
        };
        double t = 0;
        foreach (var (note, beats) in melody)
        {
            if (note > 0)
                Tone(buf, total, rate, t, beats * beat * 0.95, Freq(note), 2, 0.16, decay: 1.2);
            t += beats * beat;
        }
        for (int bar = 0; bar < 4; bar++)
        {
            // soft whole-note bass
            Tone(buf, total, rate, bar * 4 * beat, 4 * beat * 0.98, Freq(roots[bar] - 12), 1, 0.12, decay: 1.0);
        }
        return EncodeWav(buf, rate, 0.9);
    }

    // ----- 5. flap sfx: cartoon duck quack -----
    public static byte[] BuildFlapWav(int rate = Rate)
    {
        int n = (int)(0.22 * rate);
        var buf = new double[n];
        var rnd = new Random(4);
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)rate;
            double k = t / 0.22;
            // Sharp downward blip with a reedy wobble = the classic duck "qua".
            double f = 240 + 620 * Math.Exp(-7 * k)
                     + 40 * Math.Sin(2 * Math.PI * 30 * t) * Math.Exp(-t * 10);
            phase += 2 * Math.PI * f / rate;
            double v = Math.Tanh(3 * Math.Sin(phase)); // reedy square-ish timbre
            // Quack envelope: sharp attack plus a smaller second "ck" bounce.
            double env = Math.Exp(-t * 22);
            if (t > 0.09) env += 0.45 * Math.Exp(-(t - 0.09) * 26);
            env *= Math.Min(1, t / 0.004);
            buf[i] += v * 0.5 * env;
            // Tiny breath of noise at the front for body.
            if (t < 0.04) buf[i] += (rnd.NextDouble() * 2 - 1) * 0.08 * Math.Exp(-t * 80);
        }
        return EncodeWav(buf, rate, 0.9);
    }

    // ----- loop baking helpers (for the web client's seamless loops) -----

    /// <summary>Extract raw 16-bit PCM samples from a WAV produced by EncodeWav.</summary>
    public static short[] ParsePcm(byte[] wav)
    {
        for (int i = 0; i + 8 < wav.Length; i++)
        {
            if (wav[i] == (byte)'d' && wav[i + 1] == (byte)'a' && wav[i + 2] == (byte)'t' && wav[i + 3] == (byte)'a')
            {
                int len = BitConverter.ToInt32(wav, i + 4);
                int start = i + 8;
                int count = Math.Min(len / 2, (wav.Length - start) / 2);
                var pcm = new short[count];
                Buffer.BlockCopy(wav, start, pcm, 0, count * 2);
                return pcm;
            }
        }
        return Array.Empty<short>();
    }

    /// <summary>
    /// Bake an overlap-add crossfade into the track's tail so a plain
    /// loop=true wrap is inaudible: the last <paramref name="fadeSec"/>
    /// seconds get the track head faded in underneath their fade-out.
    /// </summary>
    public static byte[] BakeSeamlessLoop(byte[] wav, double fadeSec = 0.25, int rate = Rate)
    {
        var pcm = ParsePcm(wav);
        int fade = (int)(fadeSec * rate);
        if (pcm.Length <= fade * 2) return wav;

        var buf = new double[pcm.Length];
        for (int i = 0; i < pcm.Length; i++) buf[i] = pcm[i] / 32768.0;
        int loopEnd = pcm.Length - fade;
        for (int i = loopEnd; i < pcm.Length; i++)
        {
            double g = (i - loopEnd) / (double)fade;
            buf[i] += g * buf[i - loopEnd];
        }
        return EncodeWav(buf, rate, 1.0);
    }
}