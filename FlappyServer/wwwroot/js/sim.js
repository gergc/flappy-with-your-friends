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
const MULTIPLAYER_PIPE_HISTORY = 1600;

export function clampBirdAngle(angle) {
  return Math.max(-0.5, Math.min(1.2, angle));
}

export class Sim {
  constructor(seed) {
    this.seed = BigInt.asUintN(32, BigInt(seed));
    this.startYOffset = 0;
    this.multiplayer = false;
    // Visible world width in world px. Widescreen views (main.js fit()) are
    // wider than W, so SP pipe culling must keep pipes until they leave the
    // wider view instead of the 360-wide play column.
    this.viewW = W;
    this.reset();
  }

  reset() {
    this.rngState = Number(this.seed) | 0;
    this.state = PHASE.Ready;
    this.birdY = this.baseY();
    this.birdV = 0;
    this.birdAngle = 0;
    this.score = 0;
    this.frame = 0;
    this.spawned = 0;
    this.distance = 0;
    this.deathWorldX = null;
    this.pipes = [];
  }

  baseY() { return H / 2 - 40 + this.startYOffset; }

  level() { return Math.floor(this.spawned / 4); }
  speed() { return PIPE_SPEED * (1 + Math.min(0.8, this.level() * 0.08)); }
  gapSize() { return Math.max(110, PIPE_GAP - this.level() * 8); }
  spacing() { return Math.max(330, PIPE_SPACING - this.level() * 10); }
  timeSeconds() { return this.frame / TICK; }
  worldX() { return this.distance + BIRD_X; }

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

    const last = this.pipes.length ? this.pipes[this.pipes.length - 1] : null;
    if (!last || last.X < W - this.spacing()) this.addPipe(last ? last.X + this.spacing() : W + 40);

    this.distance += this.speed() * DT;
    for (const p of this.pipes) {
      p.X -= this.speed() * DT;
      if (!this.multiplayer && !p.passed && p.X + PIPE_W < BIRD_X - BIRD_R) {
        p.passed = true;
        this.score++;
      }
    }
    // SP: a pipe stays in the list until it is fully off the LEFT edge of the
    // view. Widescreen renders the world shifted right by (viewW - W)
    // (render.js drawPipes: x = p.X + (viewW - W)), so the left edge in sim
    // coordinates is W - viewW, not 0. Culling at a fixed -10 deleted pipes
    // while they were still visible on wide screens; MP keeps a long history
    // instead because the spectate camera can pan back over flown course.
    const cullAt = this.multiplayer ? -MULTIPLAYER_PIPE_HISTORY : (W - this.viewW) - 10;
    this.pipes = this.pipes.filter(p => p.X + PIPE_W >= cullAt);

    // Multiplayer only predicts motion. The server decides collisions and score.
    if (this.multiplayer) return;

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
    // mulberry32. Store its state so a checkpoint can resume the pipe stream.
    this.rngState = (this.rngState + 0x6D2B79F5) | 0;
    let t = Math.imul(this.rngState ^ this.rngState >>> 15, 1 | this.rngState);
    t ^= t + Math.imul(t ^ t >>> 7, 61 | t);
    const gapY = margin + ((t ^ t >>> 14) >>> 0) / 4294967296 * range;
    this.pipes.push({ X: x, GapY: gapY, Gap: gap, passed: false });
    this.spawned++;
  }
}
