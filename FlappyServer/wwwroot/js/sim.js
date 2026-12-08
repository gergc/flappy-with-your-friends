// Port of FlappyCore GameSim.cs — same physics, same difficulty ramp.
// Every MP client runs this with the shared seed, so everyone sees the
// identical course.

export const W = 360, H = 600, GROUND = 80;
export const MAX_VIEW_WIDTH = 1280;
export const TICK = 240, DT = 1 / TICK;
export const GRAV = 792, FLAP = -340, TERM = 450;
export const PIPE_W = 60, PIPE_GAP = 160, PIPE_SPACING = 420, PIPE_SPEED = 210;
export const BIRD_X = 90, BIRD_R = 14;
export const COUNTDOWN = 240 * 3, GO_SHOW = 144;
export const PHASE = { Ready: 0, Countdown: 1, Playing: 2, Dead: 3 };
const MAX_SPEED_LEVEL = 10;
const MULTIPLAYER_PIPE_HISTORY = 1600;
const HARD_BIRD_X = 44;
const HARD_FIRST_PIPE_LEAD = 120;
const HARD_MAX_GAP_SHIFT = 90;

export function clampBirdAngle(angle) {
  return Math.max(-0.5, Math.min(1.2, angle));
}

export class Sim {
  constructor(seed, { difficulty = 'easy' } = {}) {
    this.seed = BigInt.asUintN(32, BigInt(seed));
    this.difficulty = difficulty;
    this.startYOffset = 0;
    this.multiplayer = false;
    this.fixedDifficulty = false;
    this.reset();
  }

  reset() {
    this.rngState = Number(this.seed) | 0;
    this.state = PHASE.Ready;
    this.birdY = this.baseY();
    this.birdV = 0;
    this.birdAngle = 0;
    this.score = 0;
    this.flaps = 0;            // live flaps this run (death screen reports it)
    this.flapFrame = null;
    this.frame = 0;
    this.spawned = 0;
    this.distance = 0;
    this.deathWorldX = null;
    this.impact = null;
    this.pipes = [];
  }

  baseY() { return H / 2 - 40 + this.startYOffset; }

  get hardSolo() { return !this.multiplayer && this.difficulty === 'hard'; }
  get birdX() { return this.hardSolo ? HARD_BIRD_X : BIRD_X; }

  level() { return this.fixedDifficulty ? 0 : Math.floor(this.spawned / 4); }
  speedLevel() { return this.hardSolo ? MAX_SPEED_LEVEL : Math.min(MAX_SPEED_LEVEL, this.level()); }
  speed() { return PIPE_SPEED * (1 + this.speedLevel() * 0.08); }
  gapSize() { return Math.max(110, PIPE_GAP - this.level() * 8); }
  spacing() { return Math.max(330, PIPE_SPACING - this.speedLevel() * 10); }
  timeSeconds() { return this.frame / TICK; }
  worldX() { return this.distance + this.birdX; }

  // SP rounds start with a fresh random seed; MP uses the server's.
  static randomSeed() {
    const a = new Uint32Array(1);
    crypto.getRandomValues(a);
    return a[0];
  }

  flap() {
    if (this.state === PHASE.Dead || this.state === PHASE.Countdown) return;
    if (this.state === PHASE.Ready) this.state = PHASE.Playing;
    this.setBirdVelocity(FLAP);
    this.flapFrame = this.frame;
    this.flaps++;
  }

  setBirdVelocity(velocity) {
    this.birdV = velocity;
    this.birdAngle = clampBirdAngle(velocity / 400);
  }

  advanceBird() {
    this.setBirdVelocity(Math.min(TERM, this.birdV + GRAV * DT));
    this.birdY += this.birdV * DT;
  }

  restoreCourse(frame, course) {
    this.frame = frame;
    this.distance = course.distance;
    this.spawned = course.spawned;
    this.rngState = course.rngState;
    this.pipes = course.pipes.map(p => ({ X: p.x, GapY: p.gapY, Gap: p.gap }));
  }

  fallAfterDeath() {
    this.advanceBird();
    const floor = H - GROUND - BIRD_R;
    if (this.birdY >= floor) {
      this.birdY = floor;
      this.setBirdVelocity(0);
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
      this.fallAfterDeath();
      if (!this.multiplayer) return;
    }

    if (this.state === PHASE.Playing) this.advanceBird();

    const birdX = this.birdX;
    const last = this.pipes.length ? this.pipes[this.pipes.length - 1] : null;
    // Leave room after the opening flap for the bird to descend into low gaps.
    if (!last) this.addPipe(W + (this.hardSolo ? HARD_FIRST_PIPE_LEAD : 40));
    else if (last.X < W - this.spacing()) this.addPipe(last.X + this.spacing());

    this.distance += this.speed() * DT;
    for (const p of this.pipes) {
      p.X -= this.speed() * DT;
      if (!this.multiplayer && !p.passed && p.X + PIPE_W < birdX - BIRD_R) {
        p.passed = true;
        this.score++;
      }
    }
    // Widescreen reveals course behind the bird. Keep enough history for the
    // widest viewport so a resize can still reveal pipes already passed.
    const cullAt = this.multiplayer ? -MULTIPLAYER_PIPE_HISTORY : W - MAX_VIEW_WIDTH - 10;
    this.pipes = this.pipes.filter(p => p.X + PIPE_W >= cullAt);

    // Multiplayer only predicts motion. The server decides collisions and score.
    if (this.multiplayer) return;

    if (this.birdY < -BIRD_R || this.birdY + BIRD_R >= H - GROUND) {
      if (this.birdY < -BIRD_R) this.crash('ceiling', 0);
      else this.crash('ground', H - GROUND);
      return;
    }
    for (const p of this.pipes) {
      const withinX = birdX + BIRD_R > p.X && birdX - BIRD_R < p.X + PIPE_W;
      if (withinX && (this.birdY - BIRD_R < p.GapY || this.birdY + BIRD_R > p.GapY + p.Gap)) {
        const upper = this.birdY - BIRD_R < p.GapY;
        this.crash(upper ? 'upperPipe' : 'lowerPipe', upper ? p.GapY : p.GapY + p.Gap, this.distance + p.X);
        return;
      }
    }
  }

  crash(surface, edgeY, pipeX) {
    this.deathWorldX = this.worldX();
    this.impact = { surface, x: this.deathWorldX, y: this.birdY, edgeY, pipeX };
    this.state = PHASE.Dead;
  }

  addPipe(x) {
    const margin = 60;
    const gap = this.gapSize();
    let minY = margin;
    let maxY = H - GROUND - margin - gap;
    const previous = this.pipes.at(-1);
    if (this.hardSolo && previous) {
      // Constrain the opening's center even when the gap shrinks.
      const alignedY = previous.GapY + (previous.Gap - gap) / 2;
      minY = Math.max(minY, alignedY - HARD_MAX_GAP_SHIFT);
      maxY = Math.min(maxY, alignedY + HARD_MAX_GAP_SHIFT);
    }
    // mulberry32. Store its state so a checkpoint can resume the pipe stream.
    this.rngState = (this.rngState + 0x6D2B79F5) | 0;
    let t = Math.imul(this.rngState ^ this.rngState >>> 15, 1 | this.rngState);
    t ^= t + Math.imul(t ^ t >>> 7, 61 | t);
    const gapY = minY + ((t ^ t >>> 14) >>> 0) / 4294967296 * (maxY - minY);
    this.pipes.push({ X: x, GapY: gapY, Gap: gap, passed: false });
    this.spawned++;
  }
}
