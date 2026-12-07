// WebAudio engine: plays the pre-rendered WAVs with the same behavior the
// C# mixer had — looping tracks with baked-in seamless loop points, 120 ms
// crossfades on track changes, tempo-matched bar-aligned swaps when the
// difficulty ramps, and rate-limited duck quacks.

const XFADE = 0.12;

export class AudioEngine {
  constructor() {
    this.ctx = null;
    this.buf = {};          // name -> AudioBuffer
    this.bars = {};         // gameplay_N -> bar start seconds
    this.cap = null;        // names of loaded gameplay variants
    this.cur = null;        // { src, gain, name, offset, t0 }
    this.lastQuack = 0;
    this.activeQuacks = 0;
    this.wantGameplay = false;
    this.musicGain = null;   // user-adjustable music volume bus
    this.sfxGain = null;     // user-adjustable flap-sound bus
  }

  async init() {
    if (this.ctx) return;
    this.ctx = new (window.AudioContext || window.webkitAudioContext)();
    this.musicGain = this.ctx.createGain();
    this.musicGain.connect(this.ctx.destination);
    this.sfxGain = this.ctx.createGain();
    this.sfxGain.connect(this.ctx.destination);
    const names = ['menu', 'waiting', 'sad', 'quack'];
    for (let level = 0; level <= 10; level++) {
      names.push('gameplay_' + Math.min(250, 140 + level * 11));
    }
    await Promise.all(names.map(async n => {
      const res = await fetch('audio/' + n + '.wav');
      this.buf[n] = await this.ctx.decodeAudioData(await res.arrayBuffer());
    }));
    this.bars = await (await fetch('audio/bars.json')).json();
  }

  resume() { if (this.ctx && this.ctx.state === 'suspended') this.ctx.resume(); }

  // ---- music ----
  setTrack(name) {
    if (!this.ctx || this.cur?.name === name) return;
    this.wantGameplay = false;
    this._start(name, 0);
  }

  // Gameplay with difficulty-scaled tempo ceiling; ramps glide via bar-matched
  // crossfades, never restarting the song.
  setGameplay(level) {
    if (!this.ctx) return;
    this.wantGameplay = true;
    const cap = Math.min(250, 140 + level * 11);
    const name = 'gameplay_' + cap;
    if (this.cur?.name === name) return;

    if (this.cur && this.cur.name.startsWith('gameplay_')) {
      // Tempo-matched swap: continue on the same musical bar.
      const pos = (this.ctx.currentTime - this.cur.t0 + this.cur.offset) % this.buf[this.cur.name].duration;
      const k = this._barAt(this.bars[this.cur.name], pos);
      const startAt = this.bars[name]?.[k] ?? 0;
      this._start(name, startAt);
      return;
    }
    this._start(name, 0);
  }

  _barAt(bars, pos) {
    let k = 0;
    for (let i = 0; i < bars.length - 1; i++) if (pos >= bars[i]) k = i;
    return k;
  }

  _start(name, offset) {
    const buf = this.buf[name];
    if (!buf) return;
    const prev = this.cur;
    const gain = this.ctx.createGain();
    gain.gain.setValueAtTime(0, this.ctx.currentTime);
    gain.gain.linearRampToValueAtTime(1, this.ctx.currentTime + XFADE);
    gain.connect(this.musicGain);
    const src = this.ctx.createBufferSource();
    src.buffer = buf;
    src.loop = true; // WAVs have baked overlap-add loop points
    src.connect(gain);
    src.start(0, offset);
    if (prev) {
      const g = prev.gain;
      g.gain.setValueAtTime(g.gain.value, this.ctx.currentTime);
      g.gain.linearRampToValueAtTime(0, this.ctx.currentTime + XFADE);
      setTimeout(() => { try { prev.src.stop(); } catch { } }, (XFADE + 0.05) * 1000);
    }
    this.cur = { src, gain, name, offset, t0: this.ctx.currentTime };
  }

  // ---- sfx ----
  quack() {
    if (!this.ctx) return;
    const now = performance.now();
    if (now - this.lastQuack < 70) return;   // no mashed-flap noise walls
    if (this.activeQuacks >= 3) return;
    this.lastQuack = now;
    this.activeQuacks++;
    const src = this.ctx.createBufferSource();
    src.buffer = this.buf['quack'];
    const gain = this.ctx.createGain();
    gain.gain.value = 0.9;
    src.connect(gain).connect(this.sfxGain);
    src.onended = () => { this.activeQuacks--; };
    src.start();
  }

  // ---- user volume settings (0-100) ----
  setMusicVolume(pct) { if (this.musicGain) this.musicGain.gain.value = pct / 100; }
  setSfxVolume(pct) { if (this.sfxGain) this.sfxGain.gain.value = pct / 100; }
}