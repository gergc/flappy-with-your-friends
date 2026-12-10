import { Sim, PHASE, TICK, COUNTDOWN, H, GROUND, BIRD_R, fallingPose } from './sim.js';

// Keep in sync with Protocol.MultiplayerVersion (FlappyCore/Protocol.cs).
export const MULTIPLAYER_VERSION = 8;
export const ENDURANCE = 'endurance';
const TICKS_PER_MS = TICK / 1000;
const SNAPSHOT_MS = 50;
const MAX_PREDICTION_TICKS = TICK;
const MAX_SOLO_SPECTATOR_TICKS = Math.ceil(2 * SNAPSHOT_MS * TICKS_PER_MS);
const MAX_PENDING_INPUTS = 64;

// Keeps clock offset and packet delay separate. The lowest RTT sample is
// least affected by queues; the recent RTT spread sets the jitter allowance.
export class ServerClock {
  constructor() {
    this.offset = -Infinity;
    this.samples = [];
    this.leadMs = 100;
  }

  observe(serverTimeMs, receivedAt) {
    if (!this.samples.length) this.offset = Math.max(this.offset, serverTimeMs - receivedAt);
  }

  sample(sentAt, receivedAt, serverTimeMs) {
    const rtt = receivedAt - sentAt;
    if (rtt < 0 || rtt > 2000) return;
    this.samples = this.samples.filter(s => receivedAt - s.at < 16000);
    this.samples.push({ rtt, offset: serverTimeMs - (sentAt + receivedAt) / 2, at: receivedAt });
    const best = this.samples.reduce((a, b) => a.rtt < b.rtt ? a : b);
    const worst = Math.max(...this.samples.map(s => s.rtt));
    this.offset = best.offset;
    this.leadMs = Math.min(300, Math.max(40, best.rtt / 2 + (worst - best.rtt) + 25));
  }

  frame(startAtMs, now) {
    return Math.max(0, Math.floor((now + this.offset - startAtMs) * TICKS_PER_MS));
  }
}

export class RoundPrediction {
  constructor(start, playerId, clock, soloDifficulty = null) {
    this.solo = soloDifficulty !== null;
    this.id = start.roundId;
    this.startAtMs = start.startAtMs;
    this.playerId = playerId;
    this.spectating = start.spectating;
    this.endurance = start.mode === ENDURANCE;
    this.team = null;
    this.clock = clock;
    this.sim = new Sim(start.seed, { difficulty: soloDifficulty ?? 'easy', tuning: start.tuning, startYOffset: start.startYOffset });
    this.sim.multiplayer = !this.solo;
    this.sim.widePipeHistory = this.solo;
    this.sim.predictCollisions = this.controlsBird;
    this.sim.fixedDifficulty = this.endurance;
    this.sim.reset();
    this.sim.state = this.solo ? PHASE.Ready : PHASE.Countdown;

    this.pending = [];
    this.recentFlaps = [];
    this.nextSeq = 1;
    this.applied = 0;
    this.checkpointFrame = -1;
    this.checkpointTime = -Infinity;
    this.clockFrame = 0;
    this.remoteFrame = null;
    this.remoteTime = null;
    this.finished = false;
    this.resultAt = null;
    this.yOffset = 0;
    this.angleOffset = 0;
    this.visualTime = null;
    this.soloClockAt = null;
    this.fall = null;
    this.confirmedDead = false;
  }

  get controlsBird() {
    return !this.spectating && (!this.endurance || this.team?.pilotId === this.playerId);
  }

  passTo(playerId) {
    if (!this.endurance || !this.controlsBird || this.finished || this.confirmedDead
      || playerId === this.playerId || !this.team.playerIds.includes(playerId)) return null;
    return { type: 'passControl', roundId: this.id, controlEpoch: this.team.controlEpoch, playerId };
  }

  timeline(now) {
    if (this.solo) {
      if (this.soloClockAt == null) return 0;
      const elapsed = Math.floor(Math.max(0, now - this.soloClockAt) * TICKS_PER_MS);
      // Players have a local takeoff timestamp. Observers join an ongoing run
      // and extrapolate briefly from the latest authoritative checkpoint.
      return this.spectating ? this.checkpointFrame + elapsed : Math.max(this.checkpointFrame, elapsed);
    }
    const clockFrame = this.clock.frame(this.startAtMs, now);
    this.clockFrame = Math.max(this.clockFrame, this.checkpointFrame, clockFrame);
    return this.clockFrame;
  }

  renderFrame(now) {
    const target = this.timeline(now) - Math.ceil((this.clock.leadMs + 2 * SNAPSHOT_MS) * TICKS_PER_MS);
    if (this.remoteFrame == null) {
      this.remoteFrame = target;
    } else {
      const elapsed = Math.max(0, now - this.remoteTime) * TICKS_PER_MS;
      this.remoteFrame = Math.max(this.remoteFrame, Math.min(target, this.remoteFrame + 1.25 * elapsed));
    }
    this.remoteTime = now;
    return this.remoteFrame;
  }

  targetFrame(now) {
    const frame = this.timeline(now);
    const lead = this.solo || frame < COUNTDOWN || !this.controlsBird ? 0 : Math.ceil(this.clock.leadMs * TICKS_PER_MS);
    const limit = this.solo && this.spectating ? MAX_SOLO_SPECTATOR_TICKS : MAX_PREDICTION_TICKS;
    return Math.min(frame + lead, Math.max(0, this.checkpointFrame) + limit);
  }

  decayVisual(now) {
    if (this.visualTime != null) {
      if (now <= this.visualTime) return;
      const factor = Math.exp(-(now - this.visualTime) / 65);
      this.yOffset *= factor;
      this.angleOffset *= factor;
    }
    this.visualTime = now;
  }

  advance(now) {
    this.decayVisual(now);
    if (!this.finished) this.advanceTo(this.targetFrame(now));
    this.advanceFall(now);
  }

  advanceFall(now) {
    if (this.sim.state !== PHASE.Dead) {
      this.fall = null;
      return;
    }
    const pipeHit = this.sim.impact?.pipeX != null;
    if (!this.fall || this.fall.pipeHit !== pipeHit)
      this.fall = { startedAt: now, ticks: 0, pipeHit };
    // Confirmed multiplayer checkpoints already include gravity after death.
    // While predicting, or after a solo result, start from the contact pose.
    const multiplayerDeath = this.confirmedDead && !this.solo;
    if (multiplayerDeath && !this.finished) return;
    const fall = this.fall;
    // The last MP pose already includes the fall up to the results snapshot.
    const target = Math.floor((now - (multiplayerDeath ? this.resultAt : fall.startedAt)) * TICKS_PER_MS);
    if (fall.ticks < target) {
      this.sim.fallAfterDeath(target - fall.ticks);
      fall.ticks = target;
    }
  }

  advanceTo(frame) {
    while (this.sim.frame < frame) {
      if (this.sim.state === PHASE.Dead && (this.solo || !this.confirmedDead)) break;
      this.applyInputs();
      this.sim.step();
    }
    this.applyInputs();
  }

  applyInputs() {
    while (this.applied < this.pending.length && this.pending[this.applied].frame <= this.sim.frame) {
      this.sim.flap();
      this.applied++;
    }
  }

  flap(now) {
    this.advance(now);
    const ready = this.solo && this.sim.state === PHASE.Ready;
    const provisional = this.sim.state === PHASE.Dead && !this.confirmedDead;
    if (this.finished || !this.controlsBird || this.pending.length >= MAX_PENDING_INPUTS
      || (!ready && !provisional && this.sim.state !== PHASE.Playing)
      || (this.solo && this.timeline(now) > this.targetFrame(now))
      || (!this.solo && (this.clockFrame < COUNTDOWN
        || this.clockFrame - this.checkpointFrame >= MAX_PREDICTION_TICKS))) return null;

    while (this.recentFlaps.length && now - this.recentFlaps[0] >= 1000) this.recentFlaps.shift();
    if (this.recentFlaps.length >= 18) return null;
    this.recentFlaps.push(now);
    // Keep the tap at its actual tick if the server later overturns the hit.
    const frame = provisional ? this.targetFrame(now) : this.sim.frame;
    const input = { type: 'flap', roundId: this.id, seq: this.nextSeq++, frame };
    if (this.endurance) input.controlEpoch = this.team.controlEpoch;
    if (ready) this.soloClockAt = now;
    this.pending.push(input);
    this.applyInputs();
    return input;
  }

  reconcile(state, now, final = false) {
    const epoch = state.team?.controlEpoch ?? 0;
    const previousEpoch = this.team?.controlEpoch ?? 0;
    if (this.finished || state.roundId !== this.id || state.frame < this.checkpointFrame
      || epoch < previousEpoch || (this.endurance && !state.team)
      || (!final && epoch === previousEpoch && state.frame === this.checkpointFrame
        && state.serverTimeMs <= this.checkpointTime)) return false;
    const own = this.endurance ? state.players[0] : state.players.find(p => p.playerId === this.playerId);
    if ((!this.spectating || this.solo || this.endurance) && !own) return false;

    const sim = this.sim;
    this.advance(now);
    const previousFrame = sim.frame;
    const wasFlying = sim.state === PHASE.Playing;
    const wasFalling = sim.state === PHASE.Dead && !this.solo && this.controlsBird;
    const predictedFall = wasFalling && !this.confirmedDead;
    const visibleY = sim.birdY + this.yOffset;
    const visibleAngle = sim.birdAngle + this.angleOffset;

    if (!this.solo) this.clock.observe(state.serverTimeMs, now);
    this.checkpointFrame = state.frame;
    this.checkpointTime = state.serverTimeMs;
    if (this.solo) {
      if (this.spectating) this.soloClockAt = now;
      this.soloLevel = Math.floor(state.course.spawned / sim.tuning.pipesPerLevel);
    }
    sim.deathWorldX = null;
    sim.impact = null;
    if (epoch !== previousEpoch) {
      this.pending = [];
      this.recentFlaps = [];
      this.nextSeq = 1;
    }
    this.team = state.team ?? null;
    sim.predictCollisions = this.controlsBird;
    this.confirmedDead = own?.deathFrame != null;
    sim.courseStopFrame = state.courseStopFrame ?? null;
    sim.restoreCourse(state.frame, state.course);
    sim.state = !this.solo && state.frame < COUNTDOWN ? PHASE.Countdown : PHASE.Playing;
    if (own) {
      sim.birdY = own.y;
      sim.birdV = own.v;
      sim.birdAngle = own.angle;
      sim.score = own.score;
      sim.flapFrame = own.flapFrame ?? null;
      if (own.deathFrame != null) {
        sim.state = PHASE.Dead;
        sim.deathWorldX = own.x;
        sim.impact = own.impact ?? null;
      }
    }
    this.pending = !own || own.deathFrame != null || final
      ? [] : this.pending.filter(input => input.seq > own.inputAck);
    this.applied = 0;
    if (final) {
      this.finished = true;
      this.resultAt = now;
      // A delayed result can arrive after we have already shown later fall ticks.
      if (wasFalling && !predictedFall && this.confirmedDead && previousFrame > state.frame)
        sim.fallAfterDeath(previousFrame - state.frame);
    } else {
      this.advanceTo(Math.max(previousFrame, this.targetFrame(now)));
    }
    if (this.fall) this.fall.ticks = 0;
    this.advanceFall(now);

    const smoothPose = (wasFlying && sim.state === PHASE.Playing && (!this.spectating || this.solo))
      || (wasFalling && sim.state === PHASE.Dead && !final && sim.birdY < H - GROUND - BIRD_R);
    if (smoothPose && ((predictedFall && this.confirmedDead)
      || Math.abs(previousFrame - sim.frame) <= Math.ceil(2 * SNAPSHOT_MS * TICKS_PER_MS))) {
      this.yOffset = Math.max(-60, Math.min(60, visibleY - sim.birdY));
      this.angleOffset = Math.max(-0.45, Math.min(0.45, visibleAngle - sim.birdAngle));
    } else {
      this.yOffset = 0;
      this.angleOffset = 0;
    }
    return true;
  }
}

// Timestamp the remote tracks with the simulation frame, so a burst of
// arrivals retains the original spacing and a dead bird stays at its last X.
export function updateGhosts(ghosts, state) {
  const present = new Set();
  for (const player of state.players) {
    present.add(player.playerId);
    let ghost = ghosts.get(player.playerId);
    if (!ghost) {
      ghost = { id: player.playerId, name: player.name, buf: [] };
      ghosts.set(player.playerId, ghost);
    }
    ghost.skin = player.skin;
    ghost.accessories = player.accessories ?? 0;
    ghost.admin = !!player.admin;
    ghost.isNpc = !!player.isNpc;
    ghost.dead = player.deathFrame != null;
    ghost.deathFrame = player.deathFrame;
    ghost.impact = player.impact;
    ghost.score = player.score;
    const sample = {
      frame: state.frame, x: player.x, y: player.y, v: player.v, angle: player.angle,
      deathFrame: player.deathFrame, flapFrame: player.flapFrame,
    };
    if (ghost.buf.at(-1)?.frame === state.frame) ghost.buf.pop();
    ghost.buf.push(sample);
    if (ghost.buf.length > 16) ghost.buf.shift();
  }
  for (const id of ghosts.keys()) if (!present.has(id)) ghosts.delete(id);
}

export function ghostFlapFrame(ghost, frame) {
  // A checkpoint can arrive before the render clock reaches its flap.
  // Keep the previous stroke visible until the newer one is due.
  return ghost.buf.findLast(sample => sample.flapFrame != null && sample.flapFrame <= frame)?.flapFrame;
}

export function ghostPosition(ghost, frame, tuning) {
  const buf = ghost.buf;
  const oldest = buf[0];
  const newest = buf.at(-1);
  if (frame > newest.frame && newest.deathFrame != null && tuning && Number.isFinite(newest.v)) {
    // A confirmed dead bird cannot flap again. Its fall remains deterministic
    // even if the next network snapshot takes longer than one interval.
    const pose = fallingPose(newest.y, newest.v, tuning, frame - newest.frame);
    return { x: newest.x, y: pose.y, angle: pose.angle, dead: true };
  }
  if (frame <= oldest.frame || buf.length === 1)
    return { x: oldest.x, y: oldest.y, angle: oldest.angle, dead: oldest.deathFrame != null };
  if (frame >= newest.frame && newest.deathFrame != null)
    return { x: newest.x, y: newest.y, angle: newest.angle, dead: true };

  let i = buf.length - 1;
  while (i > 1 && buf[i - 1].frame > frame) i--;
  const a = buf[i - 1], b = buf[i];
  const target = Math.min(frame, b.frame + SNAPSHOT_MS * TICKS_PER_MS);
  const f = (target - a.frame) / (b.frame - a.frame);
  const death = b.deathFrame;
  const xProgress = death == null ? f
    : death <= a.frame ? 1 : Math.min(1, (target - a.frame) / (death - a.frame));
  return {
    x: a.x + (b.x - a.x) * xProgress,
    y: a.y + (b.y - a.y) * f,
    angle: a.angle + (b.angle - a.angle) * Math.min(1, f),
    dead: death != null && frame >= death,
  };
}
