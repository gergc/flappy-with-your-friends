// Port of FlappyCore GameSim.cs — same physics, same difficulty ramp.
// Every MP client runs this with the shared seed, so everyone sees the
// identical course.

export const W = 360, H = 600, GROUND = 80;
export const TICK = 240, DT = 1 / TICK;
export const GRAV = 792, FLAP = -340, TERM = 450;
export const PIPE_W = 60, PIPE_GAP = 160, PIPE_SPACING = 420, PIPE_SPEED = 210;
export const BIRD_X = 90, BIRD_R = 14;
export const COUNTDOWN = 240 * 3, GO_SHOW = 144;
export const PHASE = { Ready: 0, Countdown: 1, Playing: 2, Dead: 3 };

// Deterministic PRNG (any seeded PRNG is fine: all clients run this same code).
function mulberry32(a) {
  return function () {
    a |= 0; a = a + 0x6D2B79F5 | 0;
    let t = Math.imul(a ^ a >>> 15, 1 | a);
    t = t + Math.imul(t ^ t >>> 7, 61 | t) ^ t;
    return ((t ^ t >>> 14) >>> 0) / 4294967296;
  };
}

export class Sim {
  constructor(seed) {
    this.seed = BigInt.asUintN(32, BigInt(seed));
    this.startYOffset = 0;
    this.spectate = false;
    this.reset();
  }

  reset() {
    this.rng = mulberry32(Number(this.seed));
    this.state = PHASE.Ready;
    this.birdY = this.baseY();
    this.birdV = 0;
    this.score = 0;
    this.frame = 0;
    this.spawned = 0;
    this.distance = 0;
    this.deathWorldX = null;
    this.pipes = [];
    this.landed = false;         // death-drop: bird has hit the ground
    this.cullLeft = 0;           // camera offset (camPan - distance) for pipe culling
    this.reconcile = false;      // server catch-up mode: world advances, bird frozen, no deaths
  }

  baseY() { return H / 2 - 40 + this.startYOffset; }

  level() { return Math.floor(this.spawned / 4); }
  speed() { return PIPE_SPEED * (1 + Math.min(0.8, this.level() * 0.08)); }
  gapSize() { return Math.max(110, PIPE_GAP - this.level() * 8); }
  spacing() { return Math.max(330, PIPE_SPACING - this.level() * 10); }
  timeSeconds() { return this.frame / TICK; }
  worldX() { return this.distance + BIRD_X; }
  countdownRemaining() {
    return this.state === PHASE.Countdown ? (COUNTDOWN - this.frame) / TICK : 0;
  }

  // SP rounds start with a fresh random seed; MP uses the server's.
  static randomSeed() {
    const a = new Uint32Array(1);
    crypto.getRandomValues(a);
    return a[0];
  }

  flap() {
    if (this.state === PHASE.Dead || this.state === PHASE.Countdown) return;
    if (this.state === PHASE.Ready) this.state = PHASE.Playing;
    this.birdV = FLAP;
  }

  // Catch the world up toward the server's authoritative timeline (MP position
  // sync): steps the sim WITHOUT bird physics and WITHOUT death checks, so
  // pipes, distance and score advance to match the server while the bird
  // follows `track` (optional) — the caller re-aims the bird's altitude from
  // the server snapshot right after. Deaths stay the server's call (its ghost
  // says who is dead).
  //
  // `track(frame)` optionally returns { y, v } — the server bird's altitude at
  // that sim frame, interpolated from the ghost snapshot buffer. Without it
  // the bird FREEZES mid-catch-up while the world scrolls, which (a) looks
  // like hanging in the air and then swooping, and (b) can drop it back into
  // a pipe it already cleared — an instant, invisible death the moment
  // collisions resume. Riding the recorded path keeps bird and world on the
  // server's timeline together, so collisions after catch-up are fair.
  fastForward(ticks, track) {
    if (ticks <= 0) return;
    this.reconcile = true;
    try {
      for (let i = 0; i < ticks; i++) {
        if (track) {
          const s = track(this.frame + 1);
          if (s) { this.birdY = s.y; this.birdV = s.v; }
        }
        this.step();
      }
    } finally {
      this.reconcile = false;
    }
  }

  step() {
    this.frame++;
    if (this.state === PHASE.Countdown) {
      if (this.frame >= COUNTDOWN) this.state = PHASE.Playing;
      else this.birdY = this.baseY() + Math.sin(this.timeSeconds() * 4.8) * 6;
      return;
    }
    if (this.state === PHASE.Ready) {
      this.birdY = this.baseY() + Math.sin(this.timeSeconds() * 4.8) * 6;
      return;
    }
    if (this.state === PHASE.Dead) {
      // Death drop: gravity keeps pulling the bird until it rests on the
      // ground — the classic behavior, instead of a corpse hanging frozen
      // mid-air. In MP spectate the world also keeps scrolling below.
      if (!this.landed) {
        this.birdV = Math.min(TERM, this.birdV + GRAV * DT);
        this.birdY += this.birdV * DT;
        const floor = H - GROUND - BIRD_R;
        if (this.birdY >= floor) { this.birdY = floor; this.birdV = 0; this.landed = true; }
      }
      if (!this.spectate) return;   // SP: world stays frozen while the bird drops
    }

    if (this.state === PHASE.Playing && !this.reconcile) {
      this.birdV = Math.min(TERM, this.birdV + GRAV * DT);
      this.birdY += this.birdV * DT;
    }

    const last = this.pipes.length ? this.pipes[this.pipes.length - 1] : null;
    if (!last || last.X < W - this.spacing()) this.addPipe(last ? last.X + this.spacing() : W + 40);

    this.distance += this.speed() * DT;
    for (const p of this.pipes) {
      p.X -= this.speed() * DT;
      if (this.state === PHASE.Playing && !p.passed && p.X + PIPE_W < BIRD_X - BIRD_R) { p.passed = true; this.score++; }
    }
    // Cull pipes that are fully off the LEFT edge of the camera view. p.X is
    // bird-relative; the camera sits at (cullLeft) = camPan - distance world px
    // from the bird, so in normal play cullLeft=0 and this matches the old
    // `>= -10`. While spectating the camera pans, and a bird-relative cull made
    // pipes pop out of existence while still on screen.
    this.pipes = this.pipes.filter(p => p.X + PIPE_W >= this.cullLeft - 10);

    // Spectating or catching up to the server: the world scrolls (and pipes
    // score), but collisions/deaths are skipped — while reconciling the bird
    // is frozen mid-catch-up, so a clip would be an artifact, and death is
    // the server's call anyway (its ghost snapshot says who is dead).
    if (this.state !== PHASE.Playing || this.reconcile) return;

    if (this.birdY < -BIRD_R || this.birdY + BIRD_R >= H - GROUND) {
      this.deathWorldX ??= this.worldX();
      this.state = PHASE.Dead;
      return;
    }
    for (const p of this.pipes) {
      const withinX = BIRD_X + BIRD_R > p.X && BIRD_X - BIRD_R < p.X + PIPE_W;
      if (withinX && (this.birdY - BIRD_R < p.GapY || this.birdY + BIRD_R > p.GapY + p.Gap)) {
        this.deathWorldX ??= this.worldX();
        this.state = PHASE.Dead;
        return;
      }
    }
  }

  addPipe(x) {
    const margin = 60;
    const gap = this.gapSize();
    const range = H - GROUND - margin * 2 - gap;
    const gapY = margin + this.rng() * range;
    this.pipes.push({ X: x, GapY: gapY, Gap: gap, passed: false });
    this.spawned++;
  }
}