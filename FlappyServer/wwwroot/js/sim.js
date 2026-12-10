// Port of FlappyCore GameSim.cs — same physics, same difficulty ramp.
// Every MP client runs this with the shared seed, so everyone sees the
// identical course.

import { BirdHitbox, BIRD_PIPE_REACH, BIRD_REAR_CLEARANCE } from './bird-hitbox.js';

export const W = 360, H = 600, GROUND = 80;
export const MAX_VIEW_WIDTH = 1280;
export const TICK = 240, DT = 1 / TICK;
export const GRAV = 792, FLAP = -340, TERM = 450;
export const PIPE_W = 60, PIPE_GAP = 160, PIPE_SPACING = 420, PIPE_SPEED = 210;
export const BIRD_X = 90, BIRD_R = 14; // playfield boundaries and landing
export const COUNTDOWN = 240 * 3, GO_SHOW = 144;
export const PHASE = { Ready: 0, Countdown: 1, Playing: 2, Dead: 3 };
const PIPE_HISTORY = 1600;
const DEFAULT_TUNING = Object.freeze({
  startSpeed: PIPE_SPEED, maxSpeed: PIPE_SPEED * 1.8, speedGain: 8, pipesPerLevel: 4,
  startGap: PIPE_GAP, minGap: 110, gapReduction: 8, pipeMargin: 60, maxGapShift: 0, minGapShift: 0, pipeWidth: PIPE_W,
  startSpacing: PIPE_SPACING, minSpacing: 330, spacingReduction: 10, firstPipeLead: 40,
  gravity: GRAV, flapStrength: -FLAP, maxFallSpeed: TERM, birdX: BIRD_X, startY: H / 2 - 40, startYSpread: 0,
});
const HARD_TUNING = Object.freeze({
  ...DEFAULT_TUNING, startSpeed: 378, speedGain: 0, startSpacing: 330, firstPipeLead: 120, maxGapShift: 90, birdX: 44,
});

export function clampBirdAngle(angle) {
  return Math.max(-0.5, Math.min(1.2, angle));
}

function gravityStep(v, tuning, dt) {
  return Math.min(tuning.maxFallSpeed, v + tuning.gravity * dt);
}

export function fallingPose(y, v, tuning, ticks) {
  const floor = H - GROUND - BIRD_R;
  for (let remaining = ticks; remaining > 0 && y < floor; remaining--) {
    const dt = Math.min(remaining, 1) * DT;
    v = gravityStep(v, tuning, dt);
    y += v * dt;
  }
  return y >= floor ? { y: floor, v: 0, angle: 0 } : { y, v, angle: clampBirdAngle(v / 400) };
}

export class Sim {
  constructor(seed, { difficulty = 'easy', tuning = null, startYOffset = 0 } = {}) {
    this.seed = BigInt.asUintN(32, BigInt(seed));
    this.difficulty = difficulty;
    this.profile = tuning && { ...tuning };
    this.startYOffset = startYOffset;
    this.multiplayer = false;
    this.widePipeHistory = false;
    this.visibleWidth = W;
    this.predictCollisions = true;
    this.fixedDifficulty = false;
    this.reset();
  }

  reset() {
    this.courseStopFrame = null;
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

  baseY() { return this.tuning.startY + this.startYOffset; }

  get hardSolo() { return !this.multiplayer && this.difficulty === 'hard'; }
  get tuning() { return this.profile ?? (this.hardSolo ? HARD_TUNING : DEFAULT_TUNING); }
  get birdX() { return this.tuning.birdX; }

  level() { return this.fixedDifficulty ? 0 : Math.floor(this.spawned / this.tuning.pipesPerLevel); }
  speed() {
    const { startSpeed, maxSpeed, speedGain } = this.tuning;
    return this.fixedDifficulty ? startSpeed : Math.min(maxSpeed, startSpeed * (1 + this.level() * (speedGain / 100)));
  }
  gapSize() {
    const { startGap, minGap, gapReduction } = this.tuning;
    return this.fixedDifficulty ? startGap : Math.max(minGap, startGap - this.level() * gapReduction);
  }
  spacing() {
    const { startSpacing, minSpacing, spacingReduction } = this.tuning;
    return this.fixedDifficulty ? startSpacing : Math.max(minSpacing, startSpacing - this.level() * spacingReduction);
  }
  timeSeconds() { return (this.courseStopFrame ?? this.frame) / TICK; }
  worldX() { return this.distance + this.birdX; }

  flap() {
    if (this.state === PHASE.Dead || this.state === PHASE.Countdown) return;
    if (this.state === PHASE.Ready) this.state = PHASE.Playing;
    this.setBirdVelocity(-this.tuning.flapStrength);
    this.flapFrame = this.frame;
    this.flaps++;
  }

  setBirdVelocity(velocity) {
    this.birdV = velocity;
    this.birdAngle = clampBirdAngle(velocity / 400);
  }

  advanceBird() {
    this.setBirdVelocity(gravityStep(this.birdV, this.tuning, DT));
    this.birdY += this.birdV * DT;
  }

  restoreCourse(frame, course) {
    this.frame = frame;
    this.distance = course.distance;
    this.spawned = course.spawned;
    this.rngState = course.rngState;
    const { birdX, pipeWidth } = this.tuning;
    this.pipes = course.pipes.map(p => ({ X: p.x, GapY: p.gapY, Gap: p.gap,
      passed: p.x + pipeWidth < birdX - BIRD_REAR_CLEARANCE }));
  }

  fallAfterDeath(ticks = 1) {
    const pose = fallingPose(this.birdY, this.birdV, this.tuning, ticks);
    this.birdY = pose.y;
    this.birdV = pose.v;
    this.birdAngle = pose.angle;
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

    if (this.courseStopFrame != null) return;
    if (this.state === PHASE.Playing) this.advanceBird();

    const { birdX, firstPipeLead, pipeWidth } = this.tuning;
    const last = this.pipes.length ? this.pipes[this.pipes.length - 1] : null;
    // Leave room after the opening flap for the bird to descend into low gaps.
    if (!last) this.addPipe(W + firstPipeLead);
    else if (last.X < W - this.spacing()) this.addPipe(last.X + this.spacing());

    const dx = this.speed() * DT;
    this.distance += dx;
    for (const p of this.pipes) {
      p.X -= dx;
      if (!this.multiplayer && this.predictCollisions && !p.passed && p.X + pipeWidth < birdX - BIRD_REAR_CLEARANCE) {
        p.passed = true;
        this.score++;
      }
    }
    // Widescreen reveals course behind the bird. Keep enough history for the
    // widest viewport so a resize can still reveal pipes already passed.
    const history = this.multiplayer || this.widePipeHistory ? PIPE_HISTORY : MAX_VIEW_WIDTH - W + 10;
    const cullAt = -Math.max(history, this.visibleWidth - W + 10);
    this.pipes = this.pipes.filter(p => p.X + pipeWidth >= cullAt);

    if (this.state !== PHASE.Playing || !this.predictCollisions) return;

    if (this.birdY < -BIRD_R || this.birdY >= H - GROUND - BIRD_R) {
      if (this.birdY < -BIRD_R) this.crash('ceiling', 0);
      else this.crash('ground', H - GROUND);
      return;
    }
    let hitbox;
    for (const p of this.pipes) {
      const left = p.X - birdX, right = p.X + pipeWidth - birdX;
      if (left >= BIRD_PIPE_REACH || right <= -BIRD_REAR_CLEARANCE) continue;

      hitbox ??= new BirdHitbox(this.birdAngle);
      const gapBottom = p.GapY + p.Gap;
      const upper = hitbox.overlaps(left, -BIRD_PIPE_REACH, right, p.GapY - this.birdY);
      if (upper || hitbox.overlaps(left, gapBottom - this.birdY, right, BIRD_PIPE_REACH)) {
        this.crash(upper ? 'upperPipe' : 'lowerPipe', upper ? p.GapY : gapBottom, this.distance + p.X);
        return;
      }
    }
  }

  crash(surface, edgeY, pipeX) {
    this.deathWorldX = this.worldX();
    this.impact = { surface, x: this.deathWorldX, y: this.birdY, edgeY, pipeX };
    this.state = PHASE.Dead;
  }

  // mulberry32. Store its state so a checkpoint can resume the pipe stream.
  nextRandom() {
    this.rngState = (this.rngState + 0x6D2B79F5) | 0;
    let t = Math.imul(this.rngState ^ this.rngState >>> 15, 1 | this.rngState);
    t ^= t + Math.imul(t ^ t >>> 7, 61 | t);
    return ((t ^ t >>> 14) >>> 0) / 4294967296;
  }

  addPipe(x) {
    const { pipeMargin: margin, maxGapShift } = this.tuning;
    const gap = this.gapSize();
    let minY = margin;
    let maxY = H - GROUND - margin - gap;
    const previous = this.pipes.at(-1);
    // The previous opening's center, corrected for the gap's shrinkage:
    // the anchor both gap-shift constraints are measured against.
    const alignedY = previous ? previous.GapY + (previous.Gap - gap) / 2 : null;
    if (alignedY != null && maxGapShift > 0) {
      // Constrain the opening's center even when the gap shrinks.
      minY = Math.max(minY, alignedY - maxGapShift);
      maxY = Math.min(maxY, alignedY + maxGapShift);
    }
    const gapY = this.sampleGapY(minY, maxY, alignedY);
    this.pipes.push({ X: x, GapY: gapY, Gap: gap, passed: false });
    this.spawned++;
  }

  // Mirror of FlappyCore GameSim.SampleGapY: the draw sequence is part of the
  // shared deterministic course, so any change there must land here too.
  sampleGapY(minY, maxY, alignedY) {
    const minGapShift = this.tuning.minGapShift;
    if (alignedY == null || !(minGapShift > 0))
      return minY + this.nextRandom() * (maxY - minY);
    // `alignedY` is the gap top whose center lands exactly on the previous
    // pipe's center; the minimum shift excludes a band around it.
    const aLo = minY, aHi = Math.min(maxY, alignedY - minGapShift);
    const bLo = Math.max(minY, alignedY + minGapShift), bHi = maxY;
    const aOk = aHi >= aLo, bOk = bHi >= bLo;
    if (aOk && bOk)
      return this.nextRandom() < 0.5
        ? aLo + this.nextRandom() * (aHi - aLo)
        : bLo + this.nextRandom() * (bHi - bLo);
    if (aOk) return aLo + this.nextRandom() * (aHi - aLo);
    if (bOk) return bLo + this.nextRandom() * (bHi - bLo);
    return minY + this.nextRandom() * (maxY - minY);
  }
}
