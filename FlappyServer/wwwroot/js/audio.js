import { apiFetch } from './client-build.js';
// WebAudio engine: preloaded, phase-based gameplay soundtrack plus the
// title / lobby / dead loops.
//
// Gameplay music is a chain of difficulty phases. Every phase has two
// recordings (any number of phases is supported — the list comes from the
// server, which scans the audio folder; see GET /api/music):
//   Phase_N_Entry.wav — plays once, accelerates startBpm -> arrivalBpm
//   Phase_N_Loop.wav  — repeats at arrival tempo while the player stays
//                       at that difficulty
// Transitions happen on phrase boundaries — the exact end of an entry or of
// one loop pass, which are bar-aligned downbeats — and are scheduled on the
// AudioContext clock from the WAVs' actual sample lengths, so they are
// gapless. Everything is preloaded at init(): no disk read can ever delay a
// downbeat. The tempo ramps are baked into the recordings and played at
// native speed (playbackRate is never touched).
//
// Difficulty -> phase mapping: the sim's level (= pipes spawned / 4, the same
// value that drives pipe speed/gap/spacing) is spread evenly across the
// recorded phases via phaseForLevel() below — tune MUSIC_MAX_LEVEL / that
// function if difficulty tuning changes.

const XFADE = 0.12;      // crossfade between different tracks
const DEAD_FADE = 0.25;  // death: cancel queued audio, briefly fade the active clip
const CLIP_IN = 0.015;   // tiny fade-in so clip joins never click
const MENU_GAP = 0.3;    // brief silence when moving to/from the main menu

// Tempo of the title track (title.wav is a four-on-the-floor anthem at 128
// BPM). The main menu pulses its logo to this beat clock.
export const TITLE_BPM = 128;

// Difficulty -> music phase mapping (TUNE HERE). The sim's difficulty is
// level = pipes spawned / 4 and effectively caps at level 10 (pipe speed caps
// there; gap/spacing floor out just before). The recorded phases are spread
// evenly across that range: with 5 phases the boundaries are levels
// 0 / 3 / 5 / 8 / 10 (music advances every 12 / 20 / 32 / 40 pipes). Any
// phase count the audio folder contains maps the same way.
export const MUSIC_MAX_LEVEL = 10;

function phaseForLevel(level, phaseCount) {
  if (phaseCount <= 1) return 0;
  const step = MUSIC_MAX_LEVEL / (phaseCount - 1);
  return Math.max(0, Math.min(phaseCount - 1, Math.floor(level / step)));
}

export class AudioEngine {
  constructor() {
    this.ctx = null;
    this.buf = {};            // name -> AudioBuffer (everything preloaded)
    this.phases = [];         // [{ number, entry, loop, startBpm, arrivalBpm }]
    this.mode = 'idle';       // idle | track | gameplay
    this.cur = null;          // { src, gain, name, kind, phase, endAt, handled }
    this.pending = null;      // target phase index while a run is active
    this.timer = null;        // phrase-boundary timer
    this.next = null;         // pre-scheduled gapless loop pass { src, gain, endAt }
    this._initPromise = null;
    this.lastQuack = 0;
    this.activeQuacks = 0;
    this.musicGain = null;    // user-adjustable music volume bus
    this.sfxGain = null;      // user-adjustable sound effects bus
    this.muted = false;       // master mute (menu button); scales both buses
    this._flapMuted = false;
    this._otherFlapMuted = false;
    this._musicPct = 100;     // remembered user settings, re-applied on mute toggle
    this._sfxPct = 100;
    this._titleStartAt = null;   // audio-clock second the title track started
  }

  init() {
    if (!this._initPromise) this._initPromise = this._doInit();
    return this._initPromise;
  }

  async _doInit() {
    this.ctx = new (window.AudioContext || window.webkitAudioContext)();
    this.musicGain = this.ctx.createGain();
    this.sfxGain = this.ctx.createGain();
    // Preferences can arrive before the context exists. Both new gains default to 1.
    this._applyVolumes();
    this.musicGain.connect(this.ctx.destination);
    this.sfxGain.connect(this.ctx.destination);

    // Phase list is derived from the recorded files (server scans the folder,
    // so dropping in more Phase_N pairs just works — no client change).
    let man = { phases: [] };
    try { man = await (await apiFetch('api/music')).json(); } catch { }
    this.phases = (man.phases || []).slice().sort((a, b) => a.number - b.number);

    const names = ['title', 'lobby', 'dead', 'quack'];
    for (const p of this.phases) names.push(p.entry, p.loop);
    // Preload + decode everything up front so no disk read can ever delay a
    // downbeat. Each clip retries once with a freshly-fetched buffer, because
    // a failed decode can leave the ArrayBuffer detached and unusable.
    // Per-file fault tolerance: one bad download/decode must never reject the
    // whole init (which would leave the game running with no music at all —
    // e.g. silence on death) — a missing cue degrades to a fallback instead.
    await Promise.all(names.map(async n => {
      const load = () => fetch('audio/' + n + '.wav').then(r => r.arrayBuffer());
      for (let attempt = 0; ; attempt++) {
        try {
          this.buf[n] = await this.ctx.decodeAudioData(await load());
          return;
        } catch {
          if (attempt >= 1) { console.warn('flappy: audio cue unavailable: ' + n); return; }
        }
      }
    }));
  }

  resume() { if (this.ctx && this.ctx.state === 'suspended') this.ctx.resume(); }

  // The beat pulse and the loop effect both follow the decoded title track.
  titleElapsed() {
    if (this.ctx?.state !== 'running' || this._titleStartAt == null) return null;
    if (this.mode !== 'track' || this.cur?.name !== 'title') return null;
    return Math.max(0, this.ctx.currentTime - this._titleStartAt);
  }

  titleBeats() {
    const elapsed = this.titleElapsed();
    return elapsed == null ? null : elapsed * TITLE_BPM / 60;
  }

  // Null on the original pass. Subsequent passes start at the actual loop
  // boundary, including any difference between the BPM and the sample length.
  titleLoopAge() {
    const elapsed = this.titleElapsed();
    const duration = this.buf.title?.duration;
    return elapsed != null && duration > 0 && elapsed >= duration ? elapsed % duration : null;
  }

  // ---- master mute ----
  setMuted(m) {
    this.muted = !!m;
    this._applyVolumes();
  }
  _applyVolumes() {
    if (this.muted) {
      if (this.musicGain) this.musicGain.gain.value = 0;
      if (this.sfxGain) this.sfxGain.gain.value = 0;
    } else {
      if (this.musicGain) this.musicGain.gain.value = this._musicPct / 100;
      if (this.sfxGain) this.sfxGain.gain.value = this._sfxPct / 100;
    }
  }

  // ---- non-gameplay tracks: title / lobby / dead ----
  setTrack(name) {
    if (!this.ctx) return;
    // A cue whose download/decode failed must never silence the game — e.g.
    // death falling back to silence read as "music stopped". Substitute a
    // track we do have rather than fading into nothing.
    if (!this.buf[name]) {
      const alt = ['lobby', 'title', 'dead'].find(n => n !== name && this.buf[n]);
      if (!alt) return;
      name = alt;
    }
    if (this.mode === 'track' && this.cur?.name === name) return;
    const wasGameplay = this.mode === 'gameplay';
    // Moving to or from the main menu: a brief breath of silence instead of a
    // crossfade, so the title cue never overlaps the lobby / gameplay music.
    const menuSwitch = name === 'title' ||
      (this.mode === 'track' && this.cur?.name === 'title');
    this.mode = 'track';
    // Death (or any leave): cancel queued gameplay audio immediately and
    // briefly fade the active clip instead of letting a phrase finish.
    if (wasGameplay) this._stopGameplay(DEAD_FADE);
    this._start(name, XFADE, menuSwitch ? MENU_GAP : 0);
  }

  // ---- gameplay: phase chain ----

  // New run: clear pending transitions and start at the requested tempo.
  startRun(level = 0) {
    if (!this.ctx || !this.phases.length) return;
    // Coming from the main menu: pause briefly before the first entry so the
    // title cue gets a clean exit (other sources, e.g. the dead track, keep
    // the usual crossfade).
    const fromTitle = this.cur?.kind === 'track' && this.cur.name === 'title';
    this.mode = 'gameplay';
    this._clearQueue();
    const phase = phaseForLevel(level, this.phases.length);
    this.pending = phase;
    this._playClip('entry', phase, fromTitle ? MENU_GAP : 0);
  }

  // Called every frame with the sim's difficulty level (pipes spawned / 4).
  // Maps level -> phase via phaseForLevel and raises the pending target only;
  // the actual switch waits for the current phrase (entry or loop pass) to
  // finish, then lands on its end — a downbeat. If difficulty jumps several
  // levels, the boundary handler chains Entry -> Entry -> ... -> Loop,
  // skipping each intervening hold loop while a higher phase is pending.
  setGameplay(level) {
    if (!this.ctx || this.mode !== 'gameplay') return;
    const target = phaseForLevel(level, this.phases.length);
    if (this.pending === null || target > this.pending) {
      this.pending = target;
      // Difficulty rose: don't let a pre-scheduled loop pass carry on into
      // the next phrase — the boundary handler will enter the next phase.
      this._cancelScheduledPass();
    }
    this._checkBoundary();   // safety net if the timer got throttled (hidden tab)
  }

  _playClip(kind, phaseIdx, delay = 0) {
    const p = this.phases[phaseIdx];
    const name = kind === 'entry' ? p.entry : p.loop;
    const buf = this.buf[name];
    if (!buf) return;
    const now = this.ctx.currentTime;
    const t = now + delay;
    this._cancelScheduledPass();

    const prev = this.cur;
    if (prev && prev.kind !== 'track') {
      // Previous gameplay clip simply reached its phrase end; detach nodes.
      clearTimeout(this.timer);
      setTimeout(() => { try { prev.src.disconnect(); prev.gain.disconnect(); } catch { } }, 100);
    }

    const gain = this.ctx.createGain();
    gain.gain.setValueAtTime(0, t);
    gain.gain.linearRampToValueAtTime(1, t + CLIP_IN);
    gain.connect(this.musicGain);
    const src = this.ctx.createBufferSource();
    src.buffer = buf;
    src.loop = false;            // passes are chained manually so phase
                                 // switches can land on the downbeat
    src.playbackRate.value = 1;  // native speed — ramps are in the recording
    src.connect(gain);
    src.start(t);

    // Coming from a different track (dead -> new run, lobby -> run): fade it
    // out underneath the new clip.
    if (prev && prev.kind === 'track') this._retire(prev, XFADE);

    this.cur = {
      src, gain, name, kind, phase: phaseIdx,
      endAt: t + buf.duration, handled: false,
    };
    // Schedule the phrase boundary on a timer, with the audio-clock values as
    // the source of truth (_checkBoundary catches any drift/throttling).
    this.timer = setTimeout(() => this._onPhraseEnd(), Math.max(0, (this.cur.endAt - now) * 1000));

    // Loop holds repeat: pre-schedule the next pass at the exact end sample
    // of this one, so held phrases are perfectly gapless on the audio clock.
    // (Entries never pre-schedule — whether the next clip is another Entry
    // or a Loop depends on difficulty at the boundary.)
    if (kind === 'loop') this._preSchedulePass();
  }

  _preSchedulePass() {
    const c = this.cur;
    const buf = this.buf[this.phases[c.phase].loop];
    if (!buf) return;
    const gain = this.ctx.createGain();
    gain.gain.setValueAtTime(1, c.endAt);   // no fade: straight end-to-start splice
    gain.connect(this.musicGain);
    const src = this.ctx.createBufferSource();
    src.buffer = buf;
    src.playbackRate.value = 1;
    src.connect(gain);
    src.start(c.endAt);                     // exact downbeat, zero gap
    this.next = { src, gain, endAt: c.endAt + buf.duration };
  }

  _cancelScheduledPass() {
    if (!this.next) return;
    const n = this.next;
    this.next = null;
    try { n.src.stop(); } catch { }          // scheduled in the future -> never sounds
    setTimeout(() => { try { n.src.disconnect(); n.gain.disconnect(); } catch { } }, 50);
  }

  _onPhraseEnd() {
    const c = this.cur;
    if (!c || this.mode !== 'gameplay' || c.handled) return;
    c.handled = true;
    clearTimeout(this.timer);
    this.timer = null;

    if (this.next) {
      // The next pass was pre-scheduled at this exact sample: adopt it and
      // schedule the one after (gapless hold at the current difficulty).
      const n = this.next;
      this.next = null;
      this.cur = {
        src: n.src, gain: n.gain, name: c.name, kind: c.kind,
        phase: c.phase, endAt: n.endAt, handled: false,
      };
      this._preSchedulePass();
      this.timer = setTimeout(() => this._onPhraseEnd(),
        Math.max(0, (this.cur.endAt - this.ctx.currentTime) * 1000));
      return;
    }

    const target = this.pending ?? c.phase;
    if (target > c.phase && c.phase + 1 < this.phases.length) {
      // Difficulty rose: enter the next phase (hold loops of skipped
      // phases are never played while a higher one is pending).
      this._playClip('entry', c.phase + 1);
    } else {
      // Stay (or arrived): hold loop — or the next pass of it.
      this._playClip('loop', c.phase);
    }
  }

  _checkBoundary() {
    const c = this.cur;
    if (!c || this.mode !== 'gameplay' || c.handled) return;
    if (this.ctx.currentTime >= c.endAt) this._onPhraseEnd();
  }

  _clearQueue() {
    clearTimeout(this.timer);
    this.timer = null;
    this._cancelScheduledPass();
    this.pending = null;
  }

  _stopGameplay(fade) {
    this._clearQueue();
    const c = this.cur;
    this.cur = null;
    if (c && c.kind !== 'track') this._retire(c, fade);
  }

  _start(name, fade, delay = 0) {
    const buf = this.buf[name];
    if (!buf) return;
    const now = this.ctx.currentTime;
    const t = now + delay;
    const prev = this.cur;
    const gain = this.ctx.createGain();
    gain.gain.setValueAtTime(0, t);
    gain.gain.linearRampToValueAtTime(1, t + fade);
    gain.connect(this.musicGain);
    const src = this.ctx.createBufferSource();
    src.buffer = buf;
    src.loop = true;               // base cues loop cleanly end-to-start
    src.connect(gain);
    src.start(t);
    if (prev) this._retire(prev, delay > 0 ? XFADE : fade);
    this.cur = { src, gain, name, kind: 'track', phase: -1, endAt: Infinity, handled: true };
    // Beat clock for the menu's title animation: zero at the title's first
    // sample (the scheduled start time, so the MENU_GAP stays in sync).
    this._titleStartAt = name === 'title' ? t : null;
  }

  _retire(clip, fade) {
    const now = this.ctx.currentTime;
    clip.gain.gain.cancelScheduledValues(now);
    clip.gain.gain.setValueAtTime(clip.gain.gain.value, now);
    clip.gain.gain.linearRampToValueAtTime(0, now + fade);
    setTimeout(() => { try { clip.src.stop(); } catch { } }, (fade + 0.05) * 1000);
  }

  // ---- sfx ----
  pilotCue() {
    if (this.ctx?.state !== 'running') return;
    const now = this.ctx.currentTime;
    for (const [index, frequency] of [659, 880].entries()) {
      const start = now + 0.075 * index;
      const tone = this.ctx.createOscillator();
      const gain = this.ctx.createGain();
      tone.frequency.value = frequency;
      gain.gain.setValueAtTime(0, start);
      gain.gain.linearRampToValueAtTime(0.15, start + 0.012);
      gain.gain.linearRampToValueAtTime(0, start + 0.13);
      tone.connect(gain).connect(this.sfxGain);
      tone.start(start);
      tone.stop(start + 0.13);
      tone.onended = () => { tone.disconnect(); gain.disconnect(); };
    }
  }

  playSfxTone(type, frequency, endFrequency, duration, peak, delay = 0) {
    if (this.ctx?.state !== 'running' || this.muted || !this._sfxPct) return;
    const start = this.ctx.currentTime + delay;
    const end = start + duration;
    const tone = this.ctx.createOscillator();
    const gain = this.ctx.createGain();
    tone.type = type;
    tone.frequency.setValueAtTime(frequency, start);
    tone.frequency.exponentialRampToValueAtTime(endFrequency, end);
    gain.gain.setValueAtTime(0.0001, start);
    gain.gain.exponentialRampToValueAtTime(peak, start + 0.006);
    gain.gain.exponentialRampToValueAtTime(0.0001, end);
    tone.connect(gain).connect(this.sfxGain);
    tone.onended = () => { tone.disconnect(); gain.disconnect(); };
    tone.start(start);
    tone.stop(end);
  }

  scoreDing() {
    this.playSfxTone('sine', 1175, 1120, 0.15, 0.1);
  }

  async matchFound() {
    if (!this.ctx || this.muted || !this._sfxPct) return;
    if (this.ctx.state === 'suspended') {
      const received = performance.now();
      try { await this.ctx.resume(); } catch { return; }
      if (performance.now() - received > 2000) return;
    }
    this.playSfxTone('triangle', 660, 740, 0.19, 0.19);
    this.playSfxTone('triangle', 990, 1100, 0.35, 0.2, 0.24);
  }

  pipeBonk() {
    this.playSfxTone('triangle', 228, 96, 0.14, 0.22);
    this.playSfxTone('sine', 440, 180, 0.08, 0.08);
  }

  quack(remote = false) {
    if (!this.ctx || (remote ? this._otherFlapMuted : this._flapMuted)) return;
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

  // ---- user volume settings (0-100); master mute overrides both ----
  setMusicVolume(pct) { this._musicPct = pct; this._applyVolumes(); }
  setSfxVolume(pct) { this._sfxPct = pct; this._applyVolumes(); }
  setFlapMuted(m) { this._flapMuted = !!m; }
  setOtherFlapMuted(m) { this._otherFlapMuted = !!m; }

  // ---- debug/testing hook (console: flappyAudio.debugState()) ----
  debugState() {
    return {
      mode: this.mode,
      clip: this.cur ? { name: this.cur.name, kind: this.cur.kind, phase: this.cur.phase } : null,
      pending: this.pending,
      phases: this.phases.length,
    };
  }
}
