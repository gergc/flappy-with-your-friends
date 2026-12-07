"""Generate + process the Flappy With Your Friends EDM/Techno soundtrack.

Outputs into the game's wwwroot/audio:
  title.wav / lobby.wav / dead.wav        base loops (seamless-baked)
  Phase_N_Entry.wav                       4 bars, accelerates startBpm -> arrivalBpm
  Phase_N_Loop.wav                        repeats at arrival tempo (seamless-baked)

Phase ramp: phase k starts at START_BPM + STEP*(k-1) and arrives at
START_BPM + STEP*k (e.g. 116->128, 128->140, ...). The entry's ramp is baked
into the recording via variable-rate resampling (tape-riser style: tempo and
pitch glide up together, landing exactly on the loop's native tempo).
"""
import os
import re
import sys
import time

import numpy as np
import soundfile as sf
from scipy.signal import butter, filtfilt

HERE = os.path.dirname(os.path.abspath(__file__))
RAW = os.path.join(HERE, "flappy_raw")
OUT = r"C:\Users\matth\OneDrive\Documents\Strata\FlappyWithYourFriends\FlappyServer\wwwroot\audio"

START_BPM = 116
STEP_BPM = 12
N_PHASES = 11

INTENSITY = ["groovy", "driving", "darker", "grimy", "hungry", "relentless",
             "frantic", "frenetic", "scorched", "apocalyptic", "maximum energy"]


def log(msg):
    print(f"[{time.strftime('%H:%M:%S')}] {msg}", flush=True)


# ---------- generation ----------

def load_model(device):
    from transformers import AutoProcessor, MusicgenForConditionalGeneration
    log("Loading facebook/musicgen-large ...")
    t0 = time.time()
    processor = AutoProcessor.from_pretrained("facebook/musicgen-large")
    model = MusicgenForConditionalGeneration.from_pretrained("facebook/musicgen-large").to(device)
    log(f"Model loaded in {time.time() - t0:.1f}s")
    return processor, model


def generate(processor, model, device, prompt, seconds, path):
    if os.path.exists(path) and os.path.getsize(path) > 10000:
        log(f"skip (exists): {os.path.basename(path)}")
        return
    import torch
    log(f"generating {os.path.basename(path)} ({seconds:.0f}s) ...")
    t0 = time.time()
    inputs = processor(text=[prompt], padding=True, return_tensors="pt").to(device)
    with torch.no_grad():
        audio_values = model.generate(**inputs, do_sample=True, guidance_scale=3.0,
                                      max_new_tokens=int(seconds * 50))
    audio = audio_values[0, 0].cpu().numpy().astype(np.float64)
    peak = np.abs(audio).max()
    if peak > 0:
        audio = audio / peak * 0.95
    sf.write(path, audio, model.config.audio_encoder.sampling_rate, subtype="PCM_16")
    log(f"  done in {time.time() - t0:.1f}s")


# ---------- analysis / processing ----------

def estimate_bpm(x, sr, nominal):
    """Kick-driven tempo estimate via lowband envelope autocorrelation."""
    try:
        b, a = butter(4, min(200.0 / (sr / 2.0), 0.95), "low")
        low = filtfilt(b, a, x)
        env = np.abs(low)
        win = max(2, int(sr * 0.01))
        env = np.convolve(env, np.ones(win) / win, mode="same")
        env -= env.mean()
        ac = np.correlate(env, env, "full")[len(env) - 1:]
        lo = max(1, int(sr * 60.0 / 320))
        hi = min(len(ac) - 1, int(sr * 60.0 / 60))
        if hi <= lo:
            return nominal
        lag = lo + int(np.argmax(ac[lo:hi]))
        bpm = 60.0 * sr / lag
        while bpm < nominal * 0.7:
            bpm *= 2
        while bpm >= nominal * 1.5:
            bpm /= 2
        if abs(bpm - nominal) > nominal * 0.35:
            return nominal
        return bpm
    except Exception:
        return nominal


def trim_bars(x, sr, bpm, cap_bars=8):
    """Trim to a whole number of 4-bar phrases (cap 8 bars = 'short loop')."""
    bar = 4 * 60.0 / bpm
    total_bars = (len(x) / sr) / bar
    n_bars = max(4, min(cap_bars, int(total_bars) // 4 * 4))
    return x[: int(n_bars * bar * sr)]


def bake_loop(x, fade=0.3):
    """Overlap-add the head underneath the tail fade (same as Soundtrack.cs)."""
    f = int(fade * 32000)
    if len(x) <= 2 * f:
        return x
    y = x.copy()
    y[-f:] += (np.arange(f) / f) * x[:f]
    return y


def make_entry(loop4, sr, ratio):
    """4 bars of loop resampled so tempo glides ratio*native -> native.

    rho(t) ramps linearly from `ratio` to 1 over the output; the input music
    position is the integral of rho, so the clip ends exactly at the loop's
    native tempo and pitch glides up with it (tape-riser effect).
    """
    tau = len(loop4) / sr                 # seconds of source music
    T = 2.0 * tau / (ratio + 1.0)         # output duration
    n = int(T * sr)
    t = np.arange(n) / sr
    rho = ratio + (1.0 - ratio) * t / T
    pos = np.concatenate(([0.0], np.cumsum(rho)[:-1]))
    y = np.interp(pos, np.arange(len(loop4)), loop4)
    peak = np.abs(y).max()
    if peak > 0:
        y = y / peak * 0.95
    return y


def write_wav(path, x, sr):
    x = np.clip(x, -1.0, 1.0)
    sf.write(path, (x * 32767).astype(np.int16), sr, subtype="PCM_16")
    log(f"wrote {os.path.basename(path)} ({len(x) / sr:.2f}s)")


def main():
    os.makedirs(RAW, exist_ok=True)
    os.makedirs(OUT, exist_ok=True)

    import torch
    device = "cuda" if torch.cuda.is_available() else "cpu"
    processor, model = load_model(device)
    sr = model.config.audio_encoder.sampling_rate

    # ---- base tracks ----
    # NOTE: title/lobby/dead are now user-provided tracks installed directly
    # into the audio folder. Never overwrite them — only generate if missing.
    base = [
        ("title", "energetic EDM festival anthem, driving four-on-the-floor kick at 128 BPM, "
                  "bright supersaw lead melody, uplifting big-room energy, punchy claps and hi-hats, "
                  "instrumental loopable dance track", 16.0, 128),
        ("lobby", "calm smooth elevator lounge music, mellow electric piano chords, soft gentle "
                  "brushed percussion, warm upright bass, relaxed easy-listening bossa groove, "
                  "peaceful instrumental", 14.0, 90),
        ("dead", "slow monotonous ambient drone, very slow sparse minimal pulse, dark melancholic "
                 "sustained pads, somber endless loop, no energy, instrumental", 16.0, 70),
    ]
    for name, prompt, secs, nominal in base:
        out_path = os.path.join(OUT, f"{name}.wav")
        if os.path.exists(out_path):
            log(f"skip {name} (user-provided track already installed)")
            continue
        raw = os.path.join(RAW, f"{name}_raw.wav")
        generate(processor, model, device, prompt, secs, raw)
        x, rsr = sf.read(raw, always_2d=False)
        if x.ndim > 1:
            x = x.mean(axis=1)
        bpm = estimate_bpm(x, rsr, nominal)
        x = trim_bars(x, rsr, bpm)
        write_wav(os.path.join(OUT, f"{name}.wav"), bake_loop(x, 0.4), rsr)
        log(f"  {name}: est {bpm:.1f} bpm (nominal {nominal})")

    # ---- gameplay phases ----
    for k in range(1, N_PHASES + 1):
        out_loop = os.path.join(OUT, f"Phase_{k}_Loop.wav")
        out_entry = os.path.join(OUT, f"Phase_{k}_Entry.wav")
        if os.path.exists(out_loop) and os.path.exists(out_entry):
            log(f"skip phase {k} (already installed — never overwrite shipped audio)")
            continue
        arrival = START_BPM + STEP_BPM * k
        start = arrival - STEP_BPM
        raw = os.path.join(RAW, f"phase_{k}_raw.wav")
        prompt = (f"driving warehouse techno loop at {arrival} BPM, hypnotic rolling acid bassline, "
                  f"four-on-the-floor kick, offbeat hi-hats, {INTENSITY[(k - 1) % len(INTENSITY)]} "
                  f"dark rave energy, relentless instrumental loop")
        generate(processor, model, device, prompt, 12.0, raw)

        x, rsr = sf.read(raw, always_2d=False)
        if x.ndim > 1:
            x = x.mean(axis=1)
        bpm = estimate_bpm(x, rsr, arrival)
        loop = trim_bars(x, rsr, bpm, cap_bars=8)
        loop = bake_loop(loop, 0.3)

        bar = 4 * 60.0 / bpm
        loop4 = x[: int(4 * bar * rsr)] if len(loop) >= 4 * bar * rsr else loop
        entry = make_entry(loop4, rsr, start / arrival)

        write_wav(os.path.join(OUT, f"Phase_{k}_Loop.wav"), loop, rsr)
        write_wav(os.path.join(OUT, f"Phase_{k}_Entry.wav"), entry, rsr)
        log(f"  phase {k}: {start}->{arrival} nominal, est {bpm:.1f} bpm")

    # ---- remove retired assets ----
    retired = ["menu.wav", "waiting.wav", "sad.wav", "bars.json"]
    retired += [f for f in os.listdir(OUT) if re.fullmatch(r"gameplay_\d+\.wav", f)]
    for f in retired:
        p = os.path.join(OUT, f)
        if os.path.exists(p):
            os.remove(p)
            log(f"removed retired asset {f}")

    log("ALL DONE")


if __name__ == "__main__":
    main()